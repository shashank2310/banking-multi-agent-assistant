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
}

public sealed class OllamaQueryEmbeddingService(
    HttpClient httpClient,
    IOptions<AssistantOptions> options) : IQueryEmbeddingService
{
    public async Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken)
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
        using var response = await httpClient.PostAsJsonAsync(requestUri,
            new OllamaEmbeddingRequest(settings.OllamaEmbeddingModel, text), cancellationToken);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<OllamaEmbeddingResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("Ollama returned an empty embedding response.");
        if (result.Embeddings is not { Length: > 0 } || result.Embeddings[0] is not { Length: > 0 })
        {
            throw new InvalidDataException("Ollama returned no query embedding.");
        }

        return result.Embeddings[0];
    }

    private sealed record OllamaEmbeddingRequest(string Model, string Input);
    private sealed record OllamaEmbeddingResponse(float[][] Embeddings);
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
