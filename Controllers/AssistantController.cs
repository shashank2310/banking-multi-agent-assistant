using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Banking_Multi_Agent_Assistant.Models;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Banking_Multi_Agent_Assistant.Controllers;

[ApiController]
[Route("api/assistant")]
[Authorize]
[EnableRateLimiting("assistant")]
public sealed class AssistantController(IAssistantOrchestrator orchestrator, IAuditRepository auditRepository,
    IOptions<AssistantOptions> options, ILogger<AssistantController> logger) : ControllerBase
{
    private static readonly JsonSerializerOptions StreamJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [HttpPost("queries")]
    [Authorize(Policy = "AssistantUser")]
    [ProducesResponseType<AssistantAnswer>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AssistantAnswer>> Ask([FromBody] AskRequest request, CancellationToken cancellationToken)
    {
        if (AssistantIdentity.FromClaims(User) is null) return Forbid();

        using var run = StartRun(cancellationToken);
        try
        {
            return Ok(await orchestrator.AskAsync(request.Question, User, run.Token));
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return Problem(statusCode: StatusCodes.Status504GatewayTimeout, detail: TimeoutMessage());
        }
    }

    [HttpPost("queries/stream")]
    [Authorize(Policy = "AssistantUser")]
    public async Task<IActionResult> Stream([FromBody] AskRequest request, CancellationToken cancellationToken)
    {
        if (AssistantIdentity.FromClaims(User) is null) return Forbid();

        Response.ContentType = "application/x-ndjson; charset=utf-8";
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await Response.StartAsync(cancellationToken);

        using var run = StartRun(cancellationToken);
        var updates = Channel.CreateUnbounded<StreamEvent>(new UnboundedChannelOptions { SingleReader = true });
        var work = ExecuteAsync();
        try
        {
            await foreach (var update in updates.Reader.ReadAllAsync(cancellationToken))
            {
                await Response.WriteAsync(JsonSerializer.Serialize(update, StreamJson) + "\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client closed the stream.
        }
        finally
        {
            await run.CancelAsync();
            await work;
        }
        return new EmptyResult();

        async Task ExecuteAsync()
        {
            try
            {
                var answer = await orchestrator.AskAsync(request.Question, User, run.Token,
                    step => updates.Writer.TryWrite(new("step", Step: step)));
                updates.Writer.TryWrite(new("answer", Answer: answer));
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested)
            {
                if (!cancellationToken.IsCancellationRequested)
                    updates.Writer.TryWrite(new("error", Message: TimeoutMessage()));
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Assistant stream failed for trace {TraceId}.", HttpContext.TraceIdentifier);
                var message = exception is DependencyNotConfiguredException
                    ? "An assistant dependency is unavailable. Check the model and database configuration."
                    : "An assistant step failed. Try again.";
                updates.Writer.TryWrite(new("error", Message: $"{message} Trace ID: {HttpContext.TraceIdentifier}"));
            }
            finally
            {
                updates.Writer.TryComplete();
            }
        }
    }

    private CancellationTokenSource StartRun(CancellationToken cancellationToken)
    {
        var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        run.CancelAfter(TimeSpan.FromSeconds(options.Value.QueryTimeoutSeconds));
        return run;
    }

    private string TimeoutMessage() => $"The run exceeded {options.Value.QueryTimeoutSeconds} seconds and stopped. Try a narrower question.";

    private sealed record StreamEvent(string Type, AgentStep? Step = null, AssistantAnswer? Answer = null, string? Message = null);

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
