using System.Text.Json;
using Banking_Multi_Agent_Assistant.Models;
using Banking_Multi_Agent_Assistant.Services;
using Npgsql;
using NpgsqlTypes;

namespace Banking_Multi_Agent_Assistant.Infrastructure;

public sealed class PostgresAuditRepository(NpgsqlDataSource? dataSource) : IAuditRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task SaveQueryAsync(AssistantIdentity owner, AssistantAnswer answer, CancellationToken cancellationToken)
    {
        var dataSource = RequireDataSource();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var query = new NpgsqlCommand("""
            INSERT INTO assistant_queries
                (query_id, tenant_id, owner_id, result_json, review_status, created_at)
            VALUES
                (@query_id, @tenant_id, @owner_id, @result_json, @review_status, @created_at)
            """, connection, transaction))
        {
            query.Parameters.AddWithValue("query_id", answer.QueryId);
            query.Parameters.AddWithValue("tenant_id", owner.TenantId);
            query.Parameters.AddWithValue("owner_id", owner.UserId);
            query.Parameters.Add(new NpgsqlParameter("result_json", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(answer, JsonOptions) });
            query.Parameters.AddWithValue("review_status", answer.Status);
            query.Parameters.AddWithValue("created_at", answer.CreatedAt);
            await query.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertAuditEventAsync(connection, transaction, answer.QueryId, owner, "query.completed", new
        {
            answer.Intent,
            answer.ConfidenceScore,
            answer.RequiresHumanReview,
            answer.ReviewReason,
            answer.Status,
            AgentNames = answer.AgentRun?.Steps.Where(step => step.Status != "Skipped" && step.Name != "review-policy")
                .Select(step => step.Name).ToArray() ?? [],
            CitationIds = answer.Citations.Select(citation => citation.DocumentId).ToArray()
        }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<AssistantAnswer?> GetQueryAsync(Guid queryId, AssistantIdentity identity, CancellationToken cancellationToken)
    {
        var dataSource = RequireDataSource();
        await using var command = dataSource.CreateCommand("""
            SELECT result_json::text
            FROM assistant_queries
            WHERE query_id = @query_id AND tenant_id = @tenant_id AND owner_id = @owner_id
            """);
        command.Parameters.AddWithValue("query_id", queryId);
        command.Parameters.AddWithValue("tenant_id", identity.TenantId);
        command.Parameters.AddWithValue("owner_id", identity.UserId);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is string json ? JsonSerializer.Deserialize<AssistantAnswer>(json, JsonOptions) : null;
    }

    public async Task<IReadOnlyList<QuerySummary>> ListQueriesAsync(AssistantIdentity identity, CancellationToken cancellationToken)
    {
        await using var command = RequireDataSource().CreateCommand("""
            SELECT query_id, COALESCE(result_json->>'intent', 'Knowledge request'), review_status, created_at
            FROM assistant_queries
            WHERE tenant_id = @tenant_id AND owner_id = @owner_id
            ORDER BY created_at DESC, query_id
            LIMIT 50
            """);
        command.Parameters.AddWithValue("tenant_id", identity.TenantId);
        command.Parameters.AddWithValue("owner_id", identity.UserId);

        var queries = new List<QuerySummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            queries.Add(new QuerySummary(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3)));
        return queries;
    }

    public async Task<IReadOnlyList<AssistantAnswer>> ListPendingReviewsAsync(AssistantIdentity reviewer, CancellationToken cancellationToken)
    {
        var dataSource = RequireDataSource();
        await using var command = dataSource.CreateCommand("""
            SELECT result_json::text
            FROM assistant_queries
            WHERE tenant_id = @tenant_id AND review_status = 'Pending' AND owner_id <> @reviewer_id
            ORDER BY created_at
            LIMIT 100
            """);
        command.Parameters.AddWithValue("tenant_id", reviewer.TenantId);
        command.Parameters.AddWithValue("reviewer_id", reviewer.UserId);

        var answers = new List<AssistantAnswer>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var answer = JsonSerializer.Deserialize<AssistantAnswer>(reader.GetString(0), JsonOptions);
            if (answer is not null) answers.Add(answer);
        }

        return answers;
    }

    public async Task<bool> ReviewQueryAsync(Guid queryId, AssistantIdentity reviewer, bool approve, string? rationale, CancellationToken cancellationToken)
    {
        var dataSource = RequireDataSource();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var status = approve ? "Approved" : "Rejected";

        await using var update = new NpgsqlCommand("""
            UPDATE assistant_queries
            SET review_status = @status,
                reviewed_by = @reviewer_id,
                reviewed_at = now(),
                result_json = result_json || jsonb_build_object('status', @status::text, 'reviewRationale', @rationale::text, 'reviewedAt', now())
            WHERE query_id = @query_id AND tenant_id = @tenant_id
                AND review_status = 'Pending' AND owner_id <> @reviewer_id
            """, connection, transaction);
        update.Parameters.AddWithValue("status", status);
        update.Parameters.AddWithValue("rationale", NpgsqlDbType.Text, (object?)rationale ?? DBNull.Value);
        update.Parameters.AddWithValue("reviewer_id", reviewer.UserId);
        update.Parameters.AddWithValue("query_id", queryId);
        update.Parameters.AddWithValue("tenant_id", reviewer.TenantId);
        var updated = await update.ExecuteNonQueryAsync(cancellationToken);
        if (updated != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await InsertAuditEventAsync(connection, transaction, queryId, reviewer, "query.reviewed", new
        {
            Status = status
        }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private NpgsqlDataSource RequireDataSource() =>
        dataSource ?? throw new DependencyNotConfiguredException("PostgreSQL connection string");

    private static async Task InsertAuditEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid queryId,
        AssistantIdentity actor,
        string eventType,
        object payload,
        CancellationToken cancellationToken)
    {
        await using var audit = new NpgsqlCommand("""
            INSERT INTO audit_events (query_id, tenant_id, actor_id, event_type, payload, occurred_at)
            VALUES (@query_id, @tenant_id, @actor_id, @event_type, @payload, now())
            """, connection, transaction);
        audit.Parameters.AddWithValue("query_id", queryId);
        audit.Parameters.AddWithValue("tenant_id", actor.TenantId);
        audit.Parameters.AddWithValue("actor_id", actor.UserId);
        audit.Parameters.AddWithValue("event_type", eventType);
        audit.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(payload, JsonOptions) });
        await audit.ExecuteNonQueryAsync(cancellationToken);
    }
}
