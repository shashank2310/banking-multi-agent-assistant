using System.Security.Claims;
using Banking_Multi_Agent_Assistant.Models;

namespace Banking_Multi_Agent_Assistant.Services;

public interface IQueryUnderstandingAgent
{
    Task<QueryAnalysis> AnalyzeAsync(string question, CancellationToken cancellationToken);
}

public interface IRetrievalAgent
{
    Task<IReadOnlyList<RetrievedDocument>> RetrieveAsync(
        string query,
        string tenantId,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken);
}

public interface IComplianceAgent
{
    Task<AgentFinding> AnalyzeAsync(string question, IReadOnlyList<RetrievedDocument> documents, CancellationToken cancellationToken);
}

public interface IRiskAgent
{
    Task<AgentFinding> AnalyzeAsync(string question, IReadOnlyList<RetrievedDocument> documents, CancellationToken cancellationToken);
}

public interface ISummarizationAgent
{
    Task<string> SummarizeAsync(
        string question,
        QueryAnalysis intent,
        IReadOnlyList<RetrievedDocument> documents,
        AgentFinding compliance,
        AgentFinding risk,
        CancellationToken cancellationToken);
}

public interface IAssistantOrchestrator
{
    Task<AssistantAnswer> AskAsync(string question, ClaimsPrincipal principal, CancellationToken cancellationToken,
        Action<AgentStep>? reportStep = null);
}

public interface IAuditAgent
{
    Task RecordCompletionAsync(AssistantIdentity owner, AssistantAnswer answer, CancellationToken cancellationToken);
}

public interface IAuditRepository
{
    Task SaveQueryAsync(AssistantIdentity owner, AssistantAnswer answer, CancellationToken cancellationToken);
    Task<AssistantAnswer?> GetQueryAsync(Guid queryId, AssistantIdentity identity, CancellationToken cancellationToken);
    Task<IReadOnlyList<QuerySummary>> ListQueriesAsync(AssistantIdentity identity, CancellationToken cancellationToken);
    Task<IReadOnlyList<AssistantAnswer>> ListPendingReviewsAsync(AssistantIdentity reviewer, CancellationToken cancellationToken);
    Task<bool> ReviewQueryAsync(Guid queryId, AssistantIdentity reviewer, bool approve, string? rationale, CancellationToken cancellationToken);
}
