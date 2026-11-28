using System.Collections.Concurrent;
using System.Security.Claims;
using Banking_Multi_Agent_Assistant.Models;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.Extensions.Options;

namespace Banking_Multi_Agent_Assistant.Tests;

[TestClass]
public sealed class AssistantOrchestratorTests
{
    [TestMethod]
    public async Task AskAsync_HighImpactQuestion_RequiresIndependentReviewAndRecordsDecision()
    {
        var audit = new RecordingAuditAgent();
        var orchestrator = CreateOrchestrator(
            [CreateDocument("doc-1", 0.84)],
            highImpact: true,
            audit);

        var progress = new ConcurrentQueue<AgentStep>();
        var answer = await orchestrator.AskAsync("Can this exception be approved?", CreatePrincipal(), CancellationToken.None, progress.Enqueue);

        Assert.IsTrue(answer.RequiresHumanReview);
        Assert.AreEqual("Pending", answer.Status);
        StringAssert.Contains(answer.ReviewReason, "high impact");
        Assert.AreEqual(1, audit.RecordCount);
        Assert.AreEqual(answer.QueryId, audit.Answer?.QueryId);
        CollectionAssert.AreEqual(new[] { "policy" }, answer.Topics);
        Assert.AreEqual("No compliance concern found in evidence.", answer.ComplianceAssessment.Summary);
        Assert.AreEqual("No operational risk found in evidence.", answer.RiskAssessment.Summary);
        Assert.AreEqual("C1", answer.Citations.Single().Reference);
        Assert.AreEqual("doc-1", answer.Citations.Single().DocumentId);
        var run = answer.AgentRun!;
        Assert.AreEqual("Ollama", run.ModelProvider);
        CollectionAssert.AreEqual(new[] { "query-understanding", "retrieval", "compliance", "risk", "summarization", "review-policy", "audit" },
            run.Steps.Select(step => step.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "Completed", "Completed", "Completed", "Completed", "Completed", "ReviewRequired", "Recorded" },
            run.Steps.Select(step => step.Status).ToArray());
        Assert.IsTrue(run.Steps.Take(6).All(step => step.ElapsedMilliseconds is >= 0));
        Assert.AreSame(run, audit.Answer?.AgentRun);
        foreach (var step in run.Steps)
            CollectionAssert.AreEqual(new[] { "Running", step.Status }, progress.Where(update => update.Name == step.Name).Select(update => update.Status).ToArray());
        Assert.AreEqual("audit", progress.Last().Name);
        Assert.AreEqual("Recorded", progress.Last().Status);
    }

    [TestMethod]
    public async Task AskAsync_NoAuthorizedEvidence_AbstainsAndDoesNotRunEvidenceAgents()
    {
        var compliance = new RecordingComplianceAgent();
        var risk = new RecordingRiskAgent();
        var summary = new RecordingSummarizationAgent();
        var audit = new RecordingAuditAgent();
        var orchestrator = CreateOrchestrator(
            [],
            highImpact: false,
            audit,
            compliance,
            risk,
            summary);

        var progress = new ConcurrentQueue<AgentStep>();
        var answer = await orchestrator.AskAsync("How do we process an exception?", CreatePrincipal(), CancellationToken.None, progress.Enqueue);

        Assert.AreEqual(0, answer.ConfidenceScore);
        Assert.AreEqual(0, answer.Citations.Count);
        CollectionAssert.AreEqual(new[] { "policy" }, answer.Topics);
        CollectionAssert.Contains(answer.ComplianceAssessment.Flags, "insufficient-evidence");
        CollectionAssert.Contains(answer.RiskAssessment.Flags, "insufficient-evidence");
        Assert.IsTrue(answer.RequiresHumanReview);
        Assert.AreEqual("Pending", answer.Status);
        StringAssert.Contains(answer.Answer, "No authorized source documents");
        Assert.AreEqual(0, compliance.CallCount);
        Assert.AreEqual(0, risk.CallCount);
        Assert.AreEqual(0, summary.CallCount);
        Assert.AreEqual(1, audit.RecordCount);
        Assert.IsFalse(answer.ReviewReason.Contains("agent identified", StringComparison.Ordinal));
        var steps = answer.AgentRun!.Steps;
        CollectionAssert.AreEqual(new[] { "Completed", "NoEvidence", "Skipped", "Skipped", "Skipped", "ReviewRequired", "Recorded" },
            steps.Select(step => step.Status).ToArray());
        Assert.IsTrue(steps.Skip(2).Take(3).All(step => step.ElapsedMilliseconds is null));
        CollectionAssert.AreEqual(new[] { "compliance", "risk", "summarization" },
            progress.Where(step => step.Status == "Skipped").Select(step => step.Name).ToArray());
    }

    [TestMethod]
    public async Task AskAsync_SufficientEvidenceAndNoFlags_ReturnsCitedAnswerWithoutReview()
    {
        var audit = new RecordingAuditAgent();
        var orchestrator = CreateOrchestrator(
            Enumerable.Range(1, 5).Select(index => CreateDocument($"doc-{index}", 0.84)).ToArray(),
            highImpact: false,
            audit);

        var answer = await orchestrator.AskAsync("Where is the procedure documented?", CreatePrincipal(), CancellationToken.None);

        Assert.IsFalse(answer.RequiresHumanReview);
        Assert.AreEqual("NotRequired", answer.Status);
        Assert.AreEqual(0.84, answer.ConfidenceScore);
        Assert.AreEqual(5, answer.Citations.Count);
        Assert.AreEqual("C1", answer.Citations[0].Reference);
        Assert.AreEqual("C5", answer.Citations[4].Reference);
        Assert.IsTrue(answer.Answer.Contains("[C1]", StringComparison.Ordinal));
        Assert.AreEqual(1, audit.RecordCount);
    }

    private static AssistantOrchestrator CreateOrchestrator(
        IReadOnlyList<RetrievedDocument> documents,
        bool highImpact,
        RecordingAuditAgent audit,
        RecordingComplianceAgent? compliance = null,
        RecordingRiskAgent? risk = null,
        RecordingSummarizationAgent? summary = null) =>
        new(
            new FixedQueryAgent(highImpact),
            new FixedRetrievalAgent(documents),
            compliance ?? new RecordingComplianceAgent(),
            risk ?? new RecordingRiskAgent(),
            summary ?? new RecordingSummarizationAgent(),
            audit,
            Options.Create(new AssistantOptions { HumanReviewConfidenceThreshold = 0.72 }));

    private static ClaimsPrincipal CreatePrincipal() => new(new ClaimsIdentity(
    [
        new Claim("oid", "employee-1"),
        new Claim("tid", "tenant-1"),
        new Claim("roles", "Assistant.User")
    ], "test"));

    [TestMethod]
    public async Task AskAsync_SeveralWeakMatches_StillRequiresReview()
    {
        var audit = new RecordingAuditAgent();
        var documents = Enumerable.Range(1, 5).Select(index => CreateDocument($"doc-{index}", 0.58)).ToArray();
        var assistant = CreateOrchestrator(documents, highImpact: false, audit);

        var answer = await assistant.AskAsync("Where is the procedure documented?", CreatePrincipal(), CancellationToken.None);

        Assert.AreEqual(0.58, answer.ConfidenceScore);
        Assert.AreEqual("Pending", answer.Status);
        Assert.AreEqual(documents[0].Content, answer.Citations[0].Excerpt);
        Assert.AreEqual("demo-version", answer.Citations[0].SourceVersion);
    }

    private static RetrievedDocument CreateDocument(string id, double relevance) =>
        new(id, $"Title {id}", "The approved procedure is documented here.", "https://bank.example/policy", "Section 1", 0.84,
            "demo-version", relevance);

    private sealed class FixedQueryAgent(bool highImpact) : IQueryUnderstandingAgent
    {
        public Task<QueryAnalysis> AnalyzeAsync(string question, CancellationToken cancellationToken) =>
            Task.FromResult(new QueryAnalysis("policy_lookup", ["policy"], highImpact));
    }

    private sealed class FixedRetrievalAgent(IReadOnlyList<RetrievedDocument> documents) : IRetrievalAgent
    {
        public Task<IReadOnlyList<RetrievedDocument>> RetrieveAsync(
            string query,
            string tenantId,
            IReadOnlyCollection<string> roles,
            CancellationToken cancellationToken)
        {
            Assert.AreEqual("tenant-1", tenantId);
            CollectionAssert.Contains(roles.ToArray(), "Assistant.User");
            return Task.FromResult(documents);
        }
    }

    private sealed class RecordingComplianceAgent : IComplianceAgent
    {
        public int CallCount { get; private set; }

        public Task<AgentFinding> AnalyzeAsync(string question, IReadOnlyList<RetrievedDocument> documents, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new AgentFinding("No compliance concern found in evidence.", []));
        }
    }

    private sealed class RecordingRiskAgent : IRiskAgent
    {
        public int CallCount { get; private set; }

        public Task<AgentFinding> AnalyzeAsync(string question, IReadOnlyList<RetrievedDocument> documents, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new AgentFinding("No operational risk found in evidence.", []));
        }
    }

    private sealed class RecordingSummarizationAgent : ISummarizationAgent
    {
        public int CallCount { get; private set; }

        public Task<string> SummarizeAsync(
            string question,
            QueryAnalysis intent,
            IReadOnlyList<RetrievedDocument> documents,
            AgentFinding compliance,
            AgentFinding risk,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult("The approved procedure is documented here [C1]. This answer is advisory.");
        }
    }

    private sealed class RecordingAuditAgent : IAuditAgent
    {
        public int RecordCount { get; private set; }
        public AssistantAnswer? Answer { get; private set; }

        public Task RecordCompletionAsync(AssistantIdentity owner, AssistantAnswer answer, CancellationToken cancellationToken)
        {
            Assert.AreEqual("employee-1", owner.UserId);
            Assert.AreEqual("tenant-1", owner.TenantId);
            RecordCount++;
            Answer = answer;
            return Task.CompletedTask;
        }
    }
}
