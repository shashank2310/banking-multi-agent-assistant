using System.ComponentModel.DataAnnotations;
using System.Security.Claims;

namespace Banking_Multi_Agent_Assistant.Models;

public sealed record AskRequest(
    [Required, StringLength(4000, MinimumLength = 5)] string Question);

public sealed record ReviewRequest([Required] bool? Approve, [StringLength(1000)] string? Rationale = null);

public sealed record QuerySummary(Guid QueryId, string Intent, string Status, DateTimeOffset CreatedAt);

public sealed record AgentStep(string Name, string Status, long? ElapsedMilliseconds = null, bool SharedModelCall = false);

public sealed record AgentRun(string ModelProvider, string RetrievalProvider, IReadOnlyList<AgentStep> Steps);

public sealed record Citation(
    string Reference,
    string DocumentId,
    string Title,
    string Source,
    string? Section,
    double SearchScore,
    string? Excerpt = null,
    string? SourceVersion = null);

public sealed record AssistantAnswer(
    Guid QueryId,
    string Intent,
    string Answer,
    double ConfidenceScore,
    string ConfidenceMethod,
    bool RequiresHumanReview,
    string ReviewReason,
    string Status,
    IReadOnlyList<Citation> Citations,
    string[] Topics,
    AgentFinding ComplianceAssessment,
    AgentFinding RiskAssessment,
    DateTimeOffset CreatedAt,
    string? ReviewRationale = null,
    DateTimeOffset? ReviewedAt = null,
    AgentRun? AgentRun = null);

public sealed record QueryAnalysis(string Intent, string[] Topics, bool HighImpact);

public sealed record AgentFinding(string Summary, string[] Flags);

public sealed record RetrievedDocument(
    string Id,
    string Title,
    string Content,
    string Source,
    string? Section,
    double SearchScore,
    string? SourceVersion = null,
    double? Relevance = null,
    bool ExactParagraph = false);

public sealed record AssistantIdentity(string UserId, string TenantId, string[] Roles)
{
    public static AssistantIdentity? FromClaims(ClaimsPrincipal principal)
    {
        var userId = principal.FindFirst("oid")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var tenantId = principal.FindFirst("tid")?.Value;
        var roles = principal.FindAll("roles")
            .Concat(principal.FindAll(ClaimTypes.Role))
            .Select(claim => claim.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(tenantId)
            ? null
            : new AssistantIdentity(userId, tenantId, roles);
    }
}
