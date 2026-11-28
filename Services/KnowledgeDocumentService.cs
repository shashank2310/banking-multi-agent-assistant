using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Banking_Multi_Agent_Assistant.Infrastructure;
using Banking_Multi_Agent_Assistant.Models;
using Microsoft.Extensions.Options;

namespace Banking_Multi_Agent_Assistant.Services;

public sealed class KnowledgeDocumentService(
    PostgresKnowledgeRepository repository,
    IQueryEmbeddingService embeddingService,
    IOptions<AssistantOptions> options)
{
    private const int MaximumFilesPerBatch = 100;
    private const long MaximumFileBytes = 15 * 1024 * 1024;
    private const int ChunkSize = 1800;
    private const int ChunkOverlap = 220;
    private const string EcfrTitle12 = "https://www.ecfr.gov/current/title-12/";
    private const string LegacyPartPrefix = EcfrTitle12 + "part/";

    public async Task<IReadOnlyList<KnowledgeDocumentSummary>> ListAsync(AssistantIdentity identity, CancellationToken cancellationToken) =>
        (await repository.ListAsync(identity.TenantId, cancellationToken)).Select(WithPublicSourceLink).ToArray();

    public async Task<IReadOnlyList<KnowledgeDocumentSummary>> UploadAndIndexAsync(
        IReadOnlyList<IFormFile> files,
        AssistantIdentity identity,
        CancellationToken cancellationToken)
    {
        if (files.Count == 0) throw new InvalidDataException("Select one or more XML, TXT, or Markdown documents to index.");
        if (files.Count > MaximumFilesPerBatch) throw new InvalidDataException($"A single batch can contain at most {MaximumFilesPerBatch} documents.");

        var sourceDocuments = new List<SourceDocument>(files.Count);
        foreach (var file in files)
        {
            if (file.Length is <= 0 or > MaximumFileBytes)
                throw new InvalidDataException($"{Path.GetFileName(file.FileName)} is empty or exceeds the 15 MB per-file limit.");

            var extension = Path.GetExtension(file.FileName);
            if (!new[] { ".xml", ".txt", ".md" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"{Path.GetFileName(file.FileName)} has an unsupported type. Upload XML, TXT, or Markdown files.");

            await using var input = file.OpenReadStream();
            using var memory = new MemoryStream();
            await input.CopyToAsync(memory, cancellationToken);
            var bytes = memory.ToArray();
            var checksum = Convert.ToHexString(SHA256.HashData(bytes));
            var source = ExtractDocument(file.FileName, extension, bytes, checksum);
            if (string.IsNullOrWhiteSpace(source.Content))
                throw new InvalidDataException($"{Path.GetFileName(file.FileName)} contains no indexable text.");
            sourceDocuments.Add(source);
        }

        var existing = (await repository.ListAsync(identity.TenantId, cancellationToken))
            .DistinctBy(document => PublicSourceLink(document.SourceUri), StringComparer.Ordinal)
            .ToDictionary(document => PublicSourceLink(document.SourceUri), StringComparer.Ordinal);
        var indexed = new List<KnowledgeDocumentSummary>(sourceDocuments.Count);
        foreach (var source in sourceDocuments)
        {
            if (existing.TryGetValue(source.SourceUri, out var current) &&
                current.EmbeddingProfile == options.Value.EmbeddingProfile &&
                (source.Xml is null || current.HasXml) &&
                string.Equals(current.Checksum, source.Checksum, StringComparison.Ordinal))
            {
                indexed.Add(current);
                continue;
            }

            // Preserve the existing database key when replacing a document indexed with a legacy URL.
            var document = current is null ? source : source with { SourceUri = current.SourceUri };
            var saved = await EmbedAndReplaceAsync([document], identity, cancellationToken);
            indexed.AddRange(saved);
            existing[source.SourceUri] = saved.Single();
        }

        return indexed.Select(WithPublicSourceLink).ToArray();
    }

    public async Task<IReadOnlyList<KnowledgeDocumentSummary>> ReindexAllAsync(
        AssistantIdentity identity,
        CancellationToken cancellationToken)
    {
        var existing = await repository.ListContentAsync(identity.TenantId, cancellationToken);
        if (existing.Count == 0) return Array.Empty<KnowledgeDocumentSummary>();

        var sourceDocuments = existing.Select(document =>
            new SourceDocument(document.Title, document.SourceUri, document.Checksum, document.Content, document.Xml,
                document.Id, document.UpdatedAt)).ToArray();
        var indexed = await EmbedAndReplaceAsync(sourceDocuments, identity, cancellationToken);
        return indexed.Select(WithPublicSourceLink).ToArray();
    }

    public Task<bool> DeleteAsync(Guid documentId, AssistantIdentity identity, CancellationToken cancellationToken) =>
        repository.DeleteAsync(documentId, identity.TenantId, identity.UserId, cancellationToken);

    private async Task<IReadOnlyList<KnowledgeDocumentSummary>> EmbedAndReplaceAsync(
        IReadOnlyList<SourceDocument> sourceDocuments,
        AssistantIdentity identity,
        CancellationToken cancellationToken)
    {
        var indexed = new List<KnowledgeDocumentSummary>(sourceDocuments.Count);
        foreach (var source in sourceDocuments)
        {
            var chunks = CreateChunks(source);
            if (chunks.Count == 0) throw new InvalidDataException($"{source.Title} contains no indexable text.");

            var embeddings = await embeddingService.GenerateManyAsync(
                chunks.Select(chunk => chunk.Content).ToArray(), cancellationToken);
            if (embeddings.Count != chunks.Count || embeddings.Any(embedding => embedding.Length == 0 || embedding.Any(value => !float.IsFinite(value))))
                throw new InvalidDataException($"The embedding provider returned an incomplete or invalid embedding batch for {source.Title}.");

            var indexedChunks = chunks.Select((chunk, index) =>
                new IndexedChunk(chunk.Content, chunk.Section, chunk.SourceUri, embeddings[index])).ToArray();
            var document = new IndexedKnowledgeDocument(source.Title, source.SourceUri, source.Checksum, source.Content,
                source.Xml, options.Value.EmbeddingProfile, indexedChunks, source.ExpectedId, source.ExpectedUpdatedAt);
            var saved = await repository.ReplaceAllAsync(identity.TenantId, identity.UserId, [document], cancellationToken);
            indexed.AddRange(saved);
        }

        return indexed;
    }

    private static IReadOnlyList<TextChunk> CreateChunks(SourceDocument source)
    {
        var sourceLink = PublicSourceLink(source.SourceUri);
        if (source.Xml is not null)
        {
            using var input = new StringReader(source.Xml);
            using var reader = XmlReader.Create(input, SafeXmlSettings);
            var document = XDocument.Load(reader);
            var sections = document.Descendants().Where(element => (string?)element.Attribute("TYPE") is "SECTION" or "APPENDIX")
                .SelectMany(element =>
                {
                    var heading = Head(element);
                    var number = (string?)element.Attribute("N");
                    var uri = sourceLink.StartsWith(EcfrTitle12, StringComparison.Ordinal) &&
                        (string?)element.Attribute("TYPE") == "SECTION" && number is not null &&
                        Regex.IsMatch(number, @"^[0-9]+\.[0-9]+[A-Za-z0-9-]*$")
                        ? $"{EcfrTitle12}section-{number}" : sourceLink;
                    return SplitIntoChunks(Flatten(element)).Select(content => new TextChunk(content, heading ?? number ?? source.Title, uri));
                }).ToArray();
            if (sections.Length > 0) return sections;
        }

        return SplitIntoChunks(source.Content)
            .Select((content, index) => new TextChunk(content, $"Excerpt {index + 1}", sourceLink)).ToArray();
    }

    private static KnowledgeDocumentSummary WithPublicSourceLink(KnowledgeDocumentSummary document) =>
        document with { SourceUri = PublicSourceLink(document.SourceUri) };

    private static string PublicSourceLink(string sourceUri) => sourceUri.StartsWith(LegacyPartPrefix, StringComparison.Ordinal)
        ? $"{EcfrTitle12}part-{sourceUri[LegacyPartPrefix.Length..]}"
        : sourceUri;

    private static IEnumerable<string> SplitIntoChunks(string content)
    {
        var normalized = Regex.Replace(content, @"\s+", " ").Trim();
        var start = 0;
        while (start < normalized.Length)
        {
            var end = Math.Min(start + ChunkSize, normalized.Length);
            if (end < normalized.Length)
            {
                var boundary = normalized.LastIndexOf(' ', end - 1, end - start);
                if (boundary > start + (ChunkSize / 2)) end = boundary;
            }

            var text = normalized[start..end].Trim();
            if (text.Length > 0) yield return text;
            if (end >= normalized.Length) break;
            start = Math.Max(end - ChunkOverlap, start + 1);
        }

    }

    private static XmlReaderSettings SafeXmlSettings => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    private static string? Head(XElement element) => element.Elements().FirstOrDefault(child => child.Name.LocalName == "HEAD")?.Value.Trim();

    private static string Flatten(XElement element) => string.Join(' ', element.DescendantNodes().OfType<XText>()
        .Select(text => text.Value.Trim()).Where(text => text.Length > 0));

    private static SourceDocument ExtractDocument(string fileName, string extension, byte[] bytes, string checksum)
    {
        var fallbackTitle = Path.GetFileNameWithoutExtension(fileName);
        if (extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, SafeXmlSettings);
            try
            {
                var root = XDocument.Load(reader).Root!;
                var match = Regex.Match(fallbackTitle, @"^title-12-part-(\d+)$", RegexOptions.IgnoreCase);
                var uri = match.Success && (string?)root.Attribute("TYPE") == "PART" &&
                    (string?)root.Attribute("N") == match.Groups[1].Value
                    ? $"{EcfrTitle12}part-{match.Groups[1].Value}"
                    : UploadUri(fileName);
                return new SourceDocument(Head(root) ?? fallbackTitle, uri, checksum, Flatten(root), root.ToString(SaveOptions.DisableFormatting));
            }
            catch (XmlException exception)
            {
                throw new InvalidDataException($"{Path.GetFileName(fileName)} is not valid XML.", exception);
            }
        }

        var textContent = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        return new SourceDocument(fallbackTitle, UploadUri(fileName), checksum, textContent, null);
    }

    private static string UploadUri(string fileName) => $"upload://{Uri.EscapeDataString(Path.GetFileName(fileName))}";

    private sealed record SourceDocument(string Title, string SourceUri, string Checksum, string Content, string? Xml,
        Guid? ExpectedId = null, DateTimeOffset? ExpectedUpdatedAt = null);
    private sealed record TextChunk(string Content, string Section, string SourceUri);
}
