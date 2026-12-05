using System.Text;
using Banking_Multi_Agent_Assistant.Infrastructure;
using Banking_Multi_Agent_Assistant.Models;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Banking_Multi_Agent_Assistant.Tests;

[TestClass]
public sealed class PostgresWorkflowTests
{
    [TestMethod]
    public async Task ScopedEvidenceAndIndependentReview_SurviveRoundTrip()
    {
        var connectionString = Environment.GetEnvironmentVariable("ASSISTANT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) Assert.Inconclusive("Set ASSISTANT_TEST_POSTGRES to run the PostgreSQL workflow test.");

        var schema = $"assistant_test_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString!);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}"))
            await create.ExecuteNonQueryAsync();

        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var database = NpgsqlDataSource.Create(settings.ConnectionString);
            var schemaSql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "schema.pgsql"));
            await using (var migrate = database.CreateCommand(schemaSql))
                await migrate.ExecuteNonQueryAsync();

            var owner = new AssistantIdentity("requester", "tenant-a", ["Assistant.User", "Assistant.Reviewer"]);
            var reviewer = new AssistantIdentity("reviewer", "tenant-a", ["Assistant.Reviewer"]);
            var outsider = reviewer with { TenantId = "tenant-b" };
            var options = Options.Create(new AssistantOptions());
            var knowledge = new PostgresKnowledgeRepository(database, initializeLocalSchema: false);
            var documents = new KnowledgeDocumentService(knowledge, new FixedEmbedding(), options);
            const string xml = """
                <ROOT TYPE="PART" N="1"><HEAD>Sample source</HEAD>
                <ENTRY TYPE="SECTION" N="1.1"><HEAD>Section one</HEAD><P>Sample glossary entry.</P></ENTRY>
                <ENTRY TYPE="SECTION" N="1.2"><HEAD>Section two</HEAD><P>(a) Sample retention entry.</P><P>(b) Retention records need a catalog.</P></ENTRY></ROOT>
                """;
            using var content = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var file = new FormFile(content, 0, content.Length, "files", "title-12-part-1.xml");
            var document = (await documents.UploadAndIndexAsync([file], reviewer, CancellationToken.None)).Single();
            Assert.AreEqual(2, document.ChunkCount);
            const string publicLink = "https://www.ecfr.gov/current/title-12/part-1";
            Assert.AreEqual(publicLink, document.SourceUri);
            await using (var legacy = database.CreateCommand("UPDATE knowledge_documents SET source_uri = @uri WHERE document_id = @id"))
            {
                legacy.Parameters.AddWithValue("uri", "https://www.ecfr.gov/current/title-12/part/1");
                legacy.Parameters.AddWithValue("id", document.Id);
                await legacy.ExecuteNonQueryAsync();
            }
            Assert.AreEqual(publicLink, (await documents.ListAsync(reviewer, CancellationToken.None)).Single().SourceUri);
            var duplicate = (await documents.UploadAndIndexAsync([file], reviewer, CancellationToken.None)).Single();
            Assert.AreEqual(document.Id, duplicate.Id);
            Assert.AreEqual(publicLink, duplicate.SourceUri);
            Assert.AreEqual(2, (await documents.ReindexAllAsync(reviewer, CancellationToken.None)).Single().ChunkCount);

            var retrieval = new RetrievalAgent(options, new FixedEmbedding(), knowledge);
            var evidence = await retrieval.RetrieveAsync("retention", owner.TenantId, owner.Roles, CancellationToken.None);
            Assert.AreEqual("Section two", evidence[0].Section);
            StringAssert.EndsWith(evidence[0].Source, "/section-1.2");
            Assert.AreEqual(document.Checksum, evidence[0].SourceVersion);
            var citedEvidence = await retrieval.RetrieveAsync("Find retention under 12 CFR §§ 1.1–1.3.",
                owner.TenantId, owner.Roles, CancellationToken.None);
            Assert.AreEqual("https://www.ecfr.gov/current/title-12/section-1.2", citedEvidence.Single().Source);
            Assert.IsEmpty(await retrieval.RetrieveAsync("Find retention under 12 CFR § 1.9.",
                owner.TenantId, owner.Roles, CancellationToken.None));
            var paragraph = (await retrieval.RetrieveAsync("Find retention under 12 CFR § 1.2(b).",
                owner.TenantId, owner.Roles, CancellationToken.None)).Single();
            Assert.AreEqual("(b) Retention records need a catalog.", paragraph.Content);
            Assert.IsTrue(paragraph.ExactParagraph);
            StringAssert.EndsWith(paragraph.Section, "(b)");
            Assert.IsEmpty(await retrieval.RetrieveAsync("Find retention under 12 CFR § 1.2(c).",
                owner.TenantId, owner.Roles, CancellationToken.None));
            Assert.IsTrue(evidence.All(chunk => !chunk.Content.Contains("Section one", StringComparison.Ordinal) ||
                !chunk.Content.Contains("Section two", StringComparison.Ordinal)));
            Assert.IsEmpty(await retrieval.RetrieveAsync("unrelated", owner.TenantId, owner.Roles, CancellationToken.None));
            Assert.IsEmpty(await retrieval.RetrieveAsync("retention", outsider.TenantId, outsider.Roles, CancellationToken.None));
            Assert.IsEmpty(await retrieval.RetrieveAsync("retention", owner.TenantId, ["Other.Role"], CancellationToken.None));

            var audit = new PostgresAuditRepository(database);
            var finding = new AgentFinding("Assessment", []);
            var draft = new AssistantAnswer(Guid.NewGuid(), "policy_lookup", "Draft answer [C1]", 0.8, "Heuristic",
                true, "High impact", "Pending", [], [], finding, finding, DateTimeOffset.UtcNow,
                AgentRun: new AgentRun("Ollama", "PostgreSql", [new AgentStep("query-understanding", "Completed", 42)]));
            await audit.SaveQueryAsync(owner, draft, CancellationToken.None);
            Assert.AreEqual("Pending", (await audit.ListQueriesAsync(owner, CancellationToken.None)).Single().Status);
            Assert.IsEmpty(await audit.ListQueriesAsync(reviewer, CancellationToken.None));
            Assert.IsNull(await audit.GetQueryAsync(draft.QueryId, outsider, CancellationToken.None));
            Assert.IsEmpty(await audit.ListPendingReviewsAsync(owner, CancellationToken.None));
            Assert.AreEqual(draft.QueryId, (await audit.ListPendingReviewsAsync(reviewer, CancellationToken.None)).Single().QueryId);
            Assert.IsFalse(await audit.ReviewQueryAsync(draft.QueryId, owner, true, null, CancellationToken.None));
            Assert.IsFalse(await audit.ReviewQueryAsync(draft.QueryId, outsider, true, null, CancellationToken.None));
            Assert.IsTrue(await audit.ReviewQueryAsync(draft.QueryId, reviewer, true, "Verified the evidence.", CancellationToken.None));
            Assert.IsFalse(await audit.ReviewQueryAsync(draft.QueryId, reviewer, false, null, CancellationToken.None));
            var reviewed = await audit.GetQueryAsync(draft.QueryId, owner, CancellationToken.None);
            Assert.AreEqual("Approved", reviewed!.Status);
            Assert.AreEqual("Verified the evidence.", reviewed.ReviewRationale);
            Assert.AreEqual(new AgentStep("query-understanding", "Completed", 42), reviewed.AgentRun?.Steps.Single());
            Assert.IsNotNull(reviewed.ReviewedAt);
            Assert.IsEmpty(await audit.ListPendingReviewsAsync(reviewer, CancellationToken.None));

            var second = draft with { QueryId = Guid.NewGuid() };
            await audit.SaveQueryAsync(owner, second, CancellationToken.None);
            Assert.IsTrue(await audit.ReviewQueryAsync(second.QueryId, reviewer, false, "Insufficient evidence.", CancellationToken.None));
            Assert.AreEqual("Rejected", (await audit.GetQueryAsync(second.QueryId, owner, CancellationToken.None))!.Status);
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    private sealed class FixedEmbedding : IQueryEmbeddingService
    {
        public Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult<float[]>(text switch
            {
                "unrelated" => [0, 0, 1],
                _ when text.Contains("retention", StringComparison.OrdinalIgnoreCase) => [1, 0, 0],
                _ => [0, 1, 0]
            });
    }
}
