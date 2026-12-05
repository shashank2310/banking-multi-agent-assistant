using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Banking_Multi_Agent_Assistant.Infrastructure;
using Banking_Multi_Agent_Assistant.Models;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;

namespace Banking_Multi_Agent_Assistant.Tests;

[TestClass]
public sealed class OllamaChatCompatibilityHandlerTests
{
    [TestMethod]
    public async Task ConfiguredOllama_HandlesAgentChatAndEmbeddings()
    {
        var endpoint = Environment.GetEnvironmentVariable("ASSISTANT_TEST_OLLAMA_ENDPOINT");
        if (string.IsNullOrWhiteSpace(endpoint)) Assert.Inconclusive("Set ASSISTANT_TEST_OLLAMA_ENDPOINT to run the Ollama smoke test.");

        var settings = new AssistantOptions { OllamaEndpoint = endpoint! };
        var chatModel = Environment.GetEnvironmentVariable("ASSISTANT_TEST_OLLAMA_CHAT_MODEL");
        if (!string.IsNullOrWhiteSpace(chatModel)) settings.OllamaChatModel = chatModel;
        using var chatClient = new HttpClient(new OllamaChatCompatibilityHandler(settings.OllamaEndpoint)
        {
            InnerHandler = new HttpClientHandler()
        });
        var builder = Kernel.CreateBuilder();
        builder.AddOpenAIChatCompletion(settings.OllamaChatModel, new Uri(new Uri(settings.OllamaEndpoint), "v1"),
            apiKey: "ollama", httpClient: chatClient);
        var kernel = builder.Build();
        var analysis = await new QueryUnderstandingAgent(kernel)
            .AnalyzeAsync("Where can I find the public investment securities guidance?", CancellationToken.None);
        Assert.IsFalse(string.IsNullOrWhiteSpace(analysis.Intent));

        var finding = await new OllamaEvidenceAgent(kernel).AnalyzeAsync("What color is the sample policy folder?",
            [new RetrievedDocument("1", "Training exercise", "The sample policy folder is blue.", "", "Demo", 1)], CancellationToken.None);
        StringAssert.Contains(finding.Answer, "[C1]");
        Assert.IsTrue(finding.Answer.Contains("blue", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(string.IsNullOrWhiteSpace(finding.Compliance.Summary));
        Assert.IsFalse(string.IsNullOrWhiteSpace(finding.Risk.Summary));

        using var embeddingClient = new HttpClient();
        var embeddings = await new OllamaQueryEmbeddingService(embeddingClient, Options.Create(settings))
            .GenerateManyAsync(["public investment securities guidance", "audit records"], CancellationToken.None);
        Assert.AreEqual(2, embeddings.Count);
        Assert.AreEqual(768, embeddings[0].Length);
        Assert.IsTrue(embeddings.All(embedding => embedding.All(float.IsFinite)));
    }

    [TestMethod]
    public async Task SendAsync_UsesNativeChatApiWithThinkingDisabled_AndReturnsOpenAiCompatibleResponse()
    {
        var innerHandler = new CapturingHandler();
        var adapter = new OllamaChatCompatibilityHandler("http://ollama:11434")
        {
            InnerHandler = innerHandler
        };
        using var client = new HttpClient(adapter);
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://ollama:11434/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "qwen3:1.7b",
                messages = new[] { new { role = "user", content = "Return a cited answer." } },
                max_completion_tokens = 96,
                response_format = new { type = "json_object" },
                temperature = 0.1
            })
        };

        using var response = await client.SendAsync(request);
        var responseBody = await response.Content.ReadAsStringAsync();
        using var responseJson = JsonDocument.Parse(responseBody);

        Assert.AreEqual(HttpMethod.Post, innerHandler.Method);
        Assert.AreEqual("http://ollama:11434/api/chat", innerHandler.Uri?.ToString());
        Assert.IsNotNull(innerHandler.Payload);
        Assert.IsFalse(innerHandler.Payload["think"]!.GetValue<bool>());
        Assert.IsFalse(innerHandler.Payload["stream"]!.GetValue<bool>());
        Assert.AreEqual("json", innerHandler.Payload["format"]!.GetValue<string>());
        Assert.AreEqual(0.1, innerHandler.Payload["options"]!["temperature"]!.GetValue<double>());
        Assert.AreEqual(96, innerHandler.Payload["options"]!["num_predict"]!.GetValue<int>());
        Assert.AreEqual("grounded answer", responseJson.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString());
        Assert.AreEqual("length", responseJson.RootElement.GetProperty("choices")[0].GetProperty("finish_reason").GetString());
        Assert.AreEqual(24, responseJson.RootElement.GetProperty("usage").GetProperty("total_tokens").GetInt32());
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public JsonObject? Payload { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri;
            Payload = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    model = "qwen3:1.7b",
                    message = new { role = "assistant", content = "grounded answer" },
                    done = true,
                    done_reason = "length",
                    prompt_eval_count = 20,
                    eval_count = 4
                })
            };
        }
    }
}
