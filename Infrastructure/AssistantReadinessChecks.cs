using System.Net.Http.Json;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Banking_Multi_Agent_Assistant.Infrastructure;

public sealed class PostgresReadinessCheck(IServiceProvider services, IOptions<AssistantOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var source = services.GetService<NpgsqlDataSource>();
        if (source is null) return HealthCheckResult.Unhealthy("PostgreSQL is not configured.");

        await using var command = source.CreateCommand("""
            SELECT to_regclass('assistant_queries') IS NOT NULL AND to_regclass('audit_events') IS NOT NULL
            """);
        command.CommandTimeout = 5;
        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
            return HealthCheckResult.Unhealthy("Apply the PostgreSQL schema before serving requests.");
        if (!string.Equals(options.Value.RetrievalProvider, "PostgreSql", StringComparison.OrdinalIgnoreCase))
            return HealthCheckResult.Healthy();

        // A fresh Development database can initialize the knowledge schema on the first document request.
        if (services.GetRequiredService<IWebHostEnvironment>().IsDevelopment()) return HealthCheckResult.Healthy();
        command.CommandText = """
            SELECT to_regclass('knowledge_chunks') IS NOT NULL AND to_regclass('document_audit_events') IS NOT NULL
                AND (SELECT count(*) FROM pg_attribute
                     WHERE attrelid = to_regclass('knowledge_documents') AND NOT attisdropped
                       AND attname IN ('source_xml', 'embedding_profile')) = 2
            """;
        return await command.ExecuteScalarAsync(cancellationToken) is true
            ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Apply the PostgreSQL knowledge schema.");
    }
}

public sealed class OllamaReadinessCheck(IHttpClientFactory clients, IOptions<AssistantOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        using var httpClient = clients.CreateClient(nameof(OllamaReadinessCheck));
        var tags = await httpClient.GetFromJsonAsync<OllamaTags>(new Uri(new Uri(settings.OllamaEndpoint), "api/tags"), cancellationToken);
        var installed = tags?.Models?.Select(model => model.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        return ContainsModel(installed, settings.OllamaChatModel) && ContainsModel(installed, settings.OllamaEmbeddingModel)
            ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Install the configured Ollama chat and embedding models.");
    }

    private static bool ContainsModel(HashSet<string> installed, string name) =>
        installed.Contains(name) || installed.Contains($"{name}:latest");

    private sealed record OllamaTags(OllamaTag[] Models);
    private sealed record OllamaTag(string Name);
}
