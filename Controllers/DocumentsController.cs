using Banking_Multi_Agent_Assistant.Infrastructure;
using Banking_Multi_Agent_Assistant.Models;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Banking_Multi_Agent_Assistant.Controllers;

[ApiController]
[Route("api/documents")]
[Authorize(Policy = "AssistantReviewer")]
[EnableRateLimiting("assistant")]
public sealed class DocumentsController(
    KnowledgeDocumentService documentService,
    IOptions<AssistantOptions> options) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<KnowledgeDocumentSummary>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<KnowledgeDocumentSummary>>> List(CancellationToken cancellationToken)
    {
        if (!UsesPostgresRetrieval()) return RetrievalProviderConflict();
        var identity = AssistantIdentity.FromClaims(User);
        if (identity is null) return Forbid();
        return Ok(await documentService.ListAsync(identity, cancellationToken));
    }

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Upload(
        [FromForm] List<IFormFile> files,
        CancellationToken cancellationToken)
    {
        if (!UsesPostgresRetrieval()) return RetrievalProviderConflict();
        var identity = AssistantIdentity.FromClaims(User);
        if (identity is null) return Forbid();
        try
        {
            var indexed = await documentService.UploadAndIndexAsync(files, identity, cancellationToken);
            return Ok(new { indexedCount = indexed.Count, documents = indexed });
        }
        catch (InvalidDataException exception)
        {
            return BadRequest(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "Documents could not be indexed", Detail = exception.Message });
        }
    }

    [HttpPost("reindex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reindex(CancellationToken cancellationToken)
    {
        if (!UsesPostgresRetrieval()) return RetrievalProviderConflict();
        var identity = AssistantIdentity.FromClaims(User);
        if (identity is null) return Forbid();
        var indexed = await documentService.ReindexAllAsync(identity, cancellationToken);
        return Ok(new { indexedCount = indexed.Count, documents = indexed });
    }

    [HttpDelete("{documentId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid documentId, CancellationToken cancellationToken)
    {
        if (!UsesPostgresRetrieval()) return RetrievalProviderConflict();
        var identity = AssistantIdentity.FromClaims(User);
        if (identity is null) return Forbid();
        var deleted = await documentService.DeleteAsync(documentId, identity, cancellationToken);
        return deleted ? NoContent() : NotFound();
    }

    private bool UsesPostgresRetrieval() =>
        string.Equals(options.Value.RetrievalProvider, "PostgreSql", StringComparison.OrdinalIgnoreCase);

    private ConflictObjectResult RetrievalProviderConflict() => Conflict(new ProblemDetails
    {
        Status = StatusCodes.Status409Conflict,
        Title = "Document management is unavailable",
        Detail = "The Documents workspace manages the PostgreSQL index. Select Assistant:RetrievalProvider=PostgreSql or use the Azure AI Search ingestion pipeline."
    });
}
