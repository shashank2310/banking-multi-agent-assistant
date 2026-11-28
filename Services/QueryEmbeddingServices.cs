using System.Net.Http.Json;
using System.Text.Json;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.Options;
using OpenAI.Embeddings;

namespace Banking_Multi_Agent_Assistant.Services;

public interface IQueryEmbeddingService
{
    Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken);

    async Task<IReadOnlyList<float[]>> GenerateManyAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var embeddings = new List<float[]>(texts.Count);
        foreach (var text in texts)
        {
            embeddings.Add(await GenerateAsync(text, cancellationToken));
        }
        return embeddings;
    }
}

public sealed class OllamaQueryEmbeddingService(
    HttpClient httpClient,
    IOptions<AssistantOptions> options) : IQueryEmbeddingService
{
    public async Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken)
    {
        var embeddings = await GenerateManyAsync([text], cancellationToken);
        return embeddings[0];
    }

    public async Task<IReadOnlyList<float[]>> GenerateManyAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!Uri.TryCreate(settings.OllamaEndpoint, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new DependencyNotConfiguredException("A valid Ollama endpoint");
        }

        if (string.IsNullOrWhiteSpace(settings.OllamaEmbeddingModel))
        {
            throw new DependencyNotConfiguredException("An Ollama embedding model");
        }

        var requestUri = new Uri(endpoint, "api/embed");
        var embeddings = new List<float[]>(texts.Count);
        for (var offset = 0; offset < texts.Count; offset += 64)
        {
            var batch = texts.Skip(offset).Take(64).ToArray();
            using var response = await httpClient.PostAsJsonAsync(requestUri,
                new OllamaEmbeddingRequest(settings.OllamaEmbeddingModel, batch), cancellationToken);
            response.EnsureSuccessStatusCode();

            var result = await response.Content.ReadFromJsonAsync<OllamaEmbeddingResponse>(cancellationToken: cancellationToken)
                ?? throw new InvalidDataException("Ollama returned an empty embedding response.");
            if (result.Embeddings is null || result.Embeddings.Length != batch.Length ||
                result.Embeddings.Any(embedding => embedding is not { Length: > 0 }))
            {
                throw new InvalidDataException("Ollama returned an incomplete embedding batch.");
            }
            embeddings.AddRange(result.Embeddings);
        }

        return embeddings;
    }

    private sealed record OllamaEmbeddingRequest(string Model, string[] Input);
    private sealed record OllamaEmbeddingResponse(float[][] Embeddings);
}

public sealed class OpenAIQueryEmbeddingService(EmbeddingClient client) : IQueryEmbeddingService
{
    public async Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken)
    {
        var embedding = await client.GenerateEmbeddingAsync(text, cancellationToken: cancellationToken);
        return embedding.Value.ToFloats().ToArray();
    }

    public async Task<IReadOnlyList<float[]>> GenerateManyAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var embeddings = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(64))
        {
            var response = await client.GenerateEmbeddingsAsync(batch, cancellationToken: cancellationToken);
            if (response.Value.Count != batch.Length)
                throw new InvalidDataException("OpenAI returned an incomplete embedding batch.");
            embeddings.AddRange(response.Value.OrderBy(embedding => embedding.Index).Select(embedding => embedding.ToFloats().ToArray()));
        }
        return embeddings;
    }
}

public sealed class AzureOpenAIQueryEmbeddingService(
    IOptions<AssistantOptions> options) : IQueryEmbeddingService
{
    public async Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!Uri.TryCreate(settings.AzureOpenAIEndpoint, UriKind.Absolute, out var endpoint) ||
            string.IsNullOrWhiteSpace(settings.EmbeddingDeployment))
        {
            throw new DependencyNotConfiguredException("Azure OpenAI endpoint and embedding deployment");
        }

        var credential = new DefaultAzureCredential();
        var client = new AzureOpenAIClient(endpoint, credential).GetEmbeddingClient(settings.EmbeddingDeployment);
        var embedding = await client.GenerateEmbeddingAsync(text, cancellationToken: cancellationToken);
        return embedding.Value.ToFloats().ToArray();
    }
}
