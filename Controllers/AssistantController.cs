using Banking_Multi_Agent_Assistant.Models;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Banking_Multi_Agent_Assistant.Controllers;

[ApiController]
[Route("api/assistant")]
[Authorize]
[EnableRateLimiting("assistant")]
public sealed class AssistantController(IAssistantOrchestrator orchestrator, IAuditRepository auditRepository) : ControllerBase
{
    [HttpPost("queries")]
    [Authorize(Policy = "AssistantUser")]
    [ProducesResponseType<AssistantAnswer>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AssistantAnswer>> Ask([FromBody] AskRequest request, CancellationToken cancellationToken)
    {
        if (AssistantIdentity.FromClaims(User) is null) return Forbid();

        var answer = await orchestrator.AskAsync(request.Question, User, cancellationToken);
        return Ok(answer);
    }

    [HttpGet("queries")]
    [Authorize(Policy = "AssistantUser")]
    public async Task<ActionResult<IReadOnlyList<QuerySummary>>> ListQueries(CancellationToken cancellationToken)
    {
        var identity = AssistantIdentity.FromClaims(User);
        if (identity is null) return Forbid();
        return Ok(await auditRepository.ListQueriesAsync(identity, cancellationToken));
    }

    [HttpGet("queries/{queryId:guid}")]
    [Authorize(Policy = "AssistantUser")]
    [ProducesResponseType<AssistantAnswer>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AssistantAnswer>> GetQuery(Guid queryId, CancellationToken cancellationToken)
    {
        var identity = AssistantIdentity.FromClaims(User);
        if (identity is null) return Forbid();

        var answer = await auditRepository.GetQueryAsync(queryId, identity, cancellationToken);
        return answer is null ? NotFound() : Ok(answer);
    }

    [HttpGet("reviews")]
    [Authorize(Policy = "AssistantReviewer")]
    [ProducesResponseType<IReadOnlyList<AssistantAnswer>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AssistantAnswer>>> ListPendingReviews(CancellationToken cancellationToken)
    {
        var reviewer = AssistantIdentity.FromClaims(User);
        if (reviewer is null) return Forbid();

        var pending = await auditRepository.ListPendingReviewsAsync(reviewer, cancellationToken);
        return Ok(pending);
    }

    [HttpPost("queries/{queryId:guid}/review")]
    [Authorize(Policy = "AssistantReviewer")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Review(Guid queryId, [FromBody] ReviewRequest request, CancellationToken cancellationToken)
    {
        var reviewer = AssistantIdentity.FromClaims(User);
        if (reviewer is null) return Forbid();

        var rationale = string.IsNullOrWhiteSpace(request.Rationale) ? null : request.Rationale.Trim();
        var updated = await auditRepository.ReviewQueryAsync(queryId, reviewer, request.Approve!.Value, rationale, cancellationToken);
        return updated ? NoContent() : Conflict(new ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = "Review unavailable",
            Detail = "The request is not pending, is outside the reviewer's tenant, or was submitted by the reviewer."
        });
    }
}
