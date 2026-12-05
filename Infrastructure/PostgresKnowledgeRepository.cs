using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Banking_Multi_Agent_Assistant.Models;
using Npgsql;
using NpgsqlTypes;

namespace Banking_Multi_Agent_Assistant.Infrastructure;

public sealed record IndexedChunk(string Content, string Section, string SourceUri, float[] Embedding);

public sealed record IndexedKnowledgeDocument(
    string Title,
    string SourceUri,
    string Checksum,
    string Content,
    string? Xml,
    string EmbeddingProfile,
    IReadOnlyList<IndexedChunk> Chunks,
    Guid? ExpectedId,
    DateTimeOffset? ExpectedUpdatedAt);

public sealed record StoredKnowledgeDocument(
    Guid Id,
    string Title,
    string SourceUri,
    string Checksum,
    string Content,
    int ChunkCount,
    DateTimeOffset UpdatedAt,
    string? Xml);

public sealed record KnowledgeDocumentSummary(
    Guid Id,
    string Title,
    string SourceUri,
    string Checksum,
    int ChunkCount,
    DateTimeOffset UpdatedAt,
    [property: JsonIgnore] string? EmbeddingProfile = null,
    [property: JsonIgnore] bool HasXml = false);

public sealed class PostgresKnowledgeRepository(NpgsqlDataSource? dataSource, bool initializeLocalSchema)
{
    private readonly SemaphoreSlim schemaLock = new(1, 1);
    private volatile bool schemaInitialized;

    public async Task<IReadOnlyList<KnowledgeDocumentSummary>> ListAsync(string tenantId, CancellationToken cancellationToken)
    {
        var source = await RequireDataSourceAsync(cancellationToken);
        await using var command = source.CreateCommand("""
            SELECT document_id, title, source_uri, checksum, chunk_count, updated_at, embedding_profile, source_xml IS NOT NULL
            FROM knowledge_documents
            WHERE tenant_id = @tenant_id
            ORDER BY updated_at DESC, title
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);

        var documents = new List<KnowledgeDocumentSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            documents.Add(new KnowledgeDocumentSummary(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt32(4), reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetBoolean(7)));
        }

        return documents;
    }

    public async Task<IReadOnlyList<StoredKnowledgeDocument>> ListContentAsync(string tenantId, CancellationToken cancellationToken)
    {
        var source = await RequireDataSourceAsync(cancellationToken);
        await using var command = source.CreateCommand("""
            SELECT document_id, title, source_uri, checksum, source_content, chunk_count, updated_at, source_xml
            FROM knowledge_documents
            WHERE tenant_id = @tenant_id
            ORDER BY title
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);

        var documents = new List<StoredKnowledgeDocument>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            documents.Add(new StoredKnowledgeDocument(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetInt32(5), reader.GetFieldValue<DateTimeOffset>(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return documents;
    }

    public async Task<IReadOnlyList<KnowledgeDocumentSummary>> ReplaceAllAsync(
        string tenantId,
        string actorId,
        IReadOnlyList<IndexedKnowledgeDocument> documents,
        CancellationToken cancellationToken)
    {
        var source = await RequireDataSourceAsync(cancellationToken);
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var summaries = new List<KnowledgeDocumentSummary>(documents.Count);

        foreach (var document in documents)
        {
            if (document.ExpectedId is { } expectedId)
            {
                await using var current = new NpgsqlCommand("""
                    SELECT updated_at FROM knowledge_documents
                    WHERE tenant_id = @tenant_id AND document_id = @id FOR UPDATE
                    """, connection, transaction);
                current.Parameters.AddWithValue("tenant_id", tenantId);
                current.Parameters.AddWithValue("id", expectedId);
                await using var row = await current.ExecuteReaderAsync(cancellationToken);
                if (!await row.ReadAsync(cancellationToken) ||
                    row.GetFieldValue<DateTimeOffset>(0) != document.ExpectedUpdatedAt) continue;
            }

            var documentId = Guid.NewGuid();
            await using (var upsert = new NpgsqlCommand("""
                INSERT INTO knowledge_documents
                    (document_id, tenant_id, title, source_uri, checksum, source_content, source_xml, embedding_profile, chunk_count, uploaded_by, updated_at)
                VALUES (@document_id, @tenant_id, @title, @source_uri, @checksum, @source_content, @source_xml, @embedding_profile, @chunk_count, @uploaded_by, now())
                ON CONFLICT (tenant_id, source_uri) DO UPDATE SET
                    title = EXCLUDED.title,
                    checksum = EXCLUDED.checksum,
                    source_content = EXCLUDED.source_content,
                    source_xml = EXCLUDED.source_xml,
                    embedding_profile = EXCLUDED.embedding_profile,
                    chunk_count = EXCLUDED.chunk_count,
                    uploaded_by = EXCLUDED.uploaded_by,
                    updated_at = now()
                RETURNING document_id, updated_at
                """, connection, transaction))
            {
                upsert.Parameters.AddWithValue("document_id", documentId);
                upsert.Parameters.AddWithValue("tenant_id", tenantId);
                upsert.Parameters.AddWithValue("title", document.Title);
                upsert.Parameters.AddWithValue("source_uri", document.SourceUri);
                upsert.Parameters.AddWithValue("checksum", document.Checksum);
                upsert.Parameters.AddWithValue("source_content", document.Content);
                upsert.Parameters.AddWithValue("source_xml", NpgsqlDbType.Text, (object?)document.Xml ?? DBNull.Value);
                upsert.Parameters.AddWithValue("embedding_profile", document.EmbeddingProfile);
                upsert.Parameters.AddWithValue("chunk_count", document.Chunks.Count);
                upsert.Parameters.AddWithValue("uploaded_by", actorId);
                await using var reader = await upsert.ExecuteReaderAsync(cancellationToken);
                await reader.ReadAsync(cancellationToken);
                documentId = reader.GetGuid(0);
                var updatedAt = reader.GetFieldValue<DateTimeOffset>(1);
                await reader.DisposeAsync();

                await using var remove = new NpgsqlCommand("DELETE FROM knowledge_chunks WHERE document_id = @document_id", connection, transaction);
                remove.Parameters.AddWithValue("document_id", documentId);
                await remove.ExecuteNonQueryAsync(cancellationToken);

                summaries.Add(new KnowledgeDocumentSummary(
                    documentId, document.Title, document.SourceUri, document.Checksum, document.Chunks.Count, updatedAt,
                    document.EmbeddingProfile, document.Xml is not null));
            }

            await using var batch = new NpgsqlBatch(connection, transaction);
            foreach (var chunk in document.Chunks)
            {
                var insert = new NpgsqlBatchCommand("""
                    INSERT INTO knowledge_chunks
                        (document_id, tenant_id, allowed_roles, title, source_uri, section, content, embedding)
                    VALUES (@document_id, @tenant_id, @allowed_roles, @title, @source_uri, @section, @content, @embedding)
                    """);
                insert.Parameters.AddWithValue("document_id", documentId);
                insert.Parameters.AddWithValue("tenant_id", tenantId);
                insert.Parameters.Add(new NpgsqlParameter("allowed_roles", NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = new[] { "Assistant.User", "Assistant.Reviewer" }
                });
                insert.Parameters.AddWithValue("title", document.Title);
                insert.Parameters.AddWithValue("source_uri", chunk.SourceUri);
                insert.Parameters.AddWithValue("section", chunk.Section);
                insert.Parameters.AddWithValue("content", chunk.Content);
                insert.Parameters.Add(new NpgsqlParameter("embedding", NpgsqlDbType.Array | NpgsqlDbType.Real)
                {
                    Value = chunk.Embedding
                });
                batch.BatchCommands.Add(insert);
            }
            if (document.Chunks.Count > 0) await batch.ExecuteNonQueryAsync(cancellationToken);

            await RecordDocumentEventAsync(connection, transaction, tenantId, actorId, "document.indexed", new
            {
                documentId,
                document.Title,
                document.SourceUri,
                document.Checksum,
                ChunkCount = document.Chunks.Count
            }, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return summaries;
    }

    public async Task<bool> DeleteAsync(Guid documentId, string tenantId, string actorId, CancellationToken cancellationToken)
    {
        var source = await RequireDataSourceAsync(cancellationToken);
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string? title = null;
        await using (var delete = new NpgsqlCommand("""
            DELETE FROM knowledge_documents
            WHERE document_id = @document_id AND tenant_id = @tenant_id
            RETURNING title
            """, connection, transaction))
        {
            delete.Parameters.AddWithValue("document_id", documentId);
            delete.Parameters.AddWithValue("tenant_id", tenantId);
            title = await delete.ExecuteScalarAsync(cancellationToken) as string;
        }

        if (title is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await RecordDocumentEventAsync(connection, transaction, tenantId, actorId, "document.deleted", new { documentId, title }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<RetrievedDocument>> SearchAsync(
        string query,
        string tenantId,
        IReadOnlyCollection<string> roles,
        float[] queryEmbedding,
        string embeddingProfile,
        double minimumCosineSimilarity,
        int topK,
        CancellationToken cancellationToken,
        string[]? sectionSources = null,
        IReadOnlyDictionary<string, string[]>? sectionParagraphs = null)
    {
        if (roles.Count == 0) return Array.Empty<RetrievedDocument>();
        var source = await RequireDataSourceAsync(cancellationToken);
        await using var command = source.CreateCommand("""
            SELECT c.chunk_id, c.title, c.content, c.source_uri, c.section, c.embedding,
                   ts_rank_cd(to_tsvector('english', c.content), plainto_tsquery('english', @query), 32)::double precision, d.checksum
            FROM knowledge_chunks c
            JOIN knowledge_documents d ON d.document_id = c.document_id AND d.tenant_id = c.tenant_id
            WHERE c.tenant_id = @tenant_id AND c.allowed_roles && @roles
                AND (d.embedding_profile = @embedding_profile OR (d.embedding_profile IS NULL AND @allow_legacy))
                AND (cardinality(@section_sources) = 0 OR c.source_uri = ANY(@section_sources))
            """);
        command.Parameters.AddWithValue("query", query);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("embedding_profile", embeddingProfile);
        command.Parameters.AddWithValue("allow_legacy", embeddingProfile == "Ollama:nomic-embed-text");
        command.Parameters.AddWithValue("section_sources", sectionSources ?? Array.Empty<string>());
        command.Parameters.Add(new NpgsqlParameter("roles", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = roles.Where(role => !string.IsNullOrWhiteSpace(role)).Distinct(StringComparer.Ordinal).ToArray()
        });

        var candidates = new List<RetrievedDocument>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var embedding = reader.GetFieldValue<float[]>(5);
            if (embedding.Length != queryEmbedding.Length) continue;
            var semantic = CosineSimilarity(queryEmbedding, embedding);
            if (!double.IsFinite(semantic) || semantic < minimumCosineSimilarity) continue;
            var score = (0.85d * semantic) + (0.15d * reader.GetDouble(6));
            var sourceUri = reader.GetString(3);
            var content = reader.GetString(2);
            var section = reader.GetString(4);
            var exactParagraph = false;
            if (sectionParagraphs?.TryGetValue(sourceUri, out var paragraphs) == true)
            {
                var (excerpt, labels) = GetParagraphExcerpts(content, paragraphs);
                if (excerpt.Length == 0) continue;
                content = excerpt;
                section = $"{section} — {labels}";
                exactParagraph = true;
            }
            candidates.Add(new RetrievedDocument(
                reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                reader.GetString(1), content, sourceUri, section,
                Math.Round(score, 6), reader.GetString(7), semantic, exactParagraph));
        }

        var ranked = candidates.OrderByDescending(document => document.SearchScore);
        return (sectionSources is { Length: > 0 } ? ranked.DistinctBy(document => (document.Source, document.Section)) : ranked)
            .Take(topK).ToArray();
    }

    private static (string Excerpt, string Labels) GetParagraphExcerpts(string content, string[] paragraphs)
    {
        var matches = Regex.Matches(content, @"(?<!\S)\([a-z]\)\s+(?=[A-Z]|\([0-9]+\))");
        var excerpts = new List<string>();
        var labels = new List<string>();
        for (var index = 0; index < matches.Count; index++)
        {
            var paragraph = matches[index].Value.Trim();
            if (!paragraphs.Contains(paragraph, StringComparer.Ordinal)) continue;
            var start = matches[index].Index;
            var end = index + 1 < matches.Count ? matches[index + 1].Index : content.Length;
            var excerpt = Regex.Replace(content[start..end], @"\s+\[[0-9]+\s+FR\b.*$", "").Trim();
            excerpts.Add(excerpt);
            labels.Add(paragraph);
        }
        return (string.Join(' ', excerpts), string.Join(", ", labels));
    }

    private async Task<NpgsqlDataSource> RequireDataSourceAsync(CancellationToken cancellationToken)
    {
        if (dataSource is null) throw new Services.DependencyNotConfiguredException("PostgreSQL connection string for local knowledge storage");
        if (!initializeLocalSchema || schemaInitialized) return dataSource;

        await schemaLock.WaitAsync(cancellationToken);
        try
        {
            if (!schemaInitialized)
            {
                await using var command = dataSource.CreateCommand("""
                    CREATE TABLE IF NOT EXISTS knowledge_documents (
                        document_id UUID PRIMARY KEY,
                        tenant_id TEXT NOT NULL,
                        title TEXT NOT NULL,
                        source_uri TEXT NOT NULL,
                        checksum TEXT NOT NULL,
                        source_content TEXT NOT NULL,
                        chunk_count INTEGER NOT NULL DEFAULT 0,
                        uploaded_by TEXT NOT NULL,
                        updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
                    );
                    ALTER TABLE knowledge_documents DROP CONSTRAINT IF EXISTS knowledge_documents_tenant_id_checksum_key;
                    ALTER TABLE knowledge_documents ADD COLUMN IF NOT EXISTS source_xml TEXT;
                    ALTER TABLE knowledge_documents ADD COLUMN IF NOT EXISTS embedding_profile TEXT;
                    CREATE UNIQUE INDEX IF NOT EXISTS ix_knowledge_documents_tenant_source
                        ON knowledge_documents (tenant_id, source_uri);
                    CREATE TABLE IF NOT EXISTS knowledge_chunks (
                        chunk_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                        document_id UUID NOT NULL REFERENCES knowledge_documents(document_id) ON DELETE CASCADE,
                        tenant_id TEXT NOT NULL,
                        allowed_roles TEXT[] NOT NULL,
                        title TEXT NOT NULL,
                        source_uri TEXT NOT NULL,
                        section TEXT NOT NULL,
                        content TEXT NOT NULL,
                        embedding REAL[] NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS ix_knowledge_chunks_tenant ON knowledge_chunks (tenant_id);
                    CREATE INDEX IF NOT EXISTS ix_knowledge_chunks_roles ON knowledge_chunks USING GIN (allowed_roles);
                    CREATE INDEX IF NOT EXISTS ix_knowledge_chunks_content ON knowledge_chunks USING GIN (to_tsvector('english', content));
                    CREATE TABLE IF NOT EXISTS document_audit_events (
                        event_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                        tenant_id TEXT NOT NULL,
                        actor_id TEXT NOT NULL,
                        event_type TEXT NOT NULL,
                        payload JSONB NOT NULL,
                        occurred_at TIMESTAMPTZ NOT NULL DEFAULT now()
                    );
                    CREATE INDEX IF NOT EXISTS ix_document_audit_events_tenant ON document_audit_events (tenant_id, occurred_at DESC);
                    """);
                await command.ExecuteNonQueryAsync(cancellationToken);
                schemaInitialized = true;
            }
        }
        finally
        {
            schemaLock.Release();
        }

        return dataSource;
    }

    private static async Task RecordDocumentEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string actorId,
        string eventType,
        object payload,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO document_audit_events (tenant_id, actor_id, event_type, payload)
            VALUES (@tenant_id, @actor_id, @event_type, @payload)
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("actor_id", actorId);
        command.Parameters.AddWithValue("event_type", eventType);
        command.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static double CosineSimilarity(float[] left, float[] right)
    {
        double dot = 0;
        double leftMagnitude = 0;
        double rightMagnitude = 0;
        for (var index = 0; index < left.Length; index++)
        {
            dot += left[index] * right[index];
            leftMagnitude += left[index] * left[index];
            rightMagnitude += right[index] * right[index];
        }

        return leftMagnitude == 0 || rightMagnitude == 0 ? 0 : dot / (Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude));
    }
}
