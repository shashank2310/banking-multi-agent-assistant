using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net.Http.Json;

namespace Banking_Multi_Agent_Assistant.Infrastructure;

public sealed class OllamaChatCompatibilityHandler(string ollamaEndpoint, ILogger<OllamaChatCompatibilityHandler>? logger = null) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) != true || request.Content is null)
            return await base.SendAsync(request, cancellationToken);

        var openAiPayload = JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))?.AsObject()
            ?? throw new InvalidDataException("The Semantic Kernel chat request was empty.");
        var nativePayload = new JsonObject
        {
            ["model"] = openAiPayload["model"]?.DeepClone(),
            ["messages"] = openAiPayload["messages"]?.DeepClone(),
            ["think"] = false,
            ["stream"] = false
        };
        var responseFormat = openAiPayload["response_format"];
        if (responseFormat?["type"]?.GetValue<string>() == "json_object")
            nativePayload["format"] = "json";
        if (responseFormat?["json_schema"]?["schema"] is { } schema)
            nativePayload["format"] = schema.DeepClone();
        var options = new JsonObject();
        CopyOption(openAiPayload, options, "temperature");
        CopyOption(openAiPayload, options, "top_p");
        CopyOption(openAiPayload, options, "stop");
        options["num_predict"] = (openAiPayload["max_completion_tokens"] ?? openAiPayload["max_tokens"])?.DeepClone()
            ?? JsonValue.Create(512);
        if (options.Count > 0) nativePayload["options"] = options;

        request.RequestUri = new Uri(new Uri(ollamaEndpoint, UriKind.Absolute), "api/chat");
        request.Content = JsonContent.Create(nativePayload);
        request.Headers.Authorization = null;
        var response = await base.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return response;

        var nativeResponse = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("Ollama returned an empty chat response.");
        if (nativeResponse.Message is null)
            throw new InvalidDataException("Ollama returned no assistant message.");

        logger?.LogInformation("Ollama {Model} completed with {FinishReason} in {TotalMs:F0} ms (load {LoadMs:F0} ms, prompt {PromptTokens} tokens in {PromptMs:F0} ms, output {OutputTokens} tokens in {OutputMs:F0} ms).",
            nativeResponse.Model, nativeResponse.DoneReason, nativeResponse.TotalDuration / 1_000_000d,
            nativeResponse.LoadDuration / 1_000_000d, nativeResponse.PromptEvalCount, nativeResponse.PromptEvalDuration / 1_000_000d,
            nativeResponse.EvalCount, nativeResponse.EvalDuration / 1_000_000d);

        var openAiResponse = new
        {
            id = $"chatcmpl-{Guid.NewGuid():N}",
            @object = "chat.completion",
            created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            model = nativeResponse.Model,
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = new { role = "assistant", content = nativeResponse.Message.Content },
                    finish_reason = nativeResponse.DoneReason == "length" ? "length" : "stop"
                }
            },
            usage = new { prompt_tokens = nativeResponse.PromptEvalCount, completion_tokens = nativeResponse.EvalCount,
                total_tokens = nativeResponse.PromptEvalCount + nativeResponse.EvalCount }
        };
        response.Content = new StringContent(JsonSerializer.Serialize(openAiResponse), Encoding.UTF8, "application/json");
        return response;
    }

    private static void CopyOption(JsonObject source, JsonObject destination, string name)
    {
        if (source[name] is { } value) destination[name] = value.DeepClone();
    }

    private sealed record OllamaChatResponse(string Model, OllamaChatMessage? Message,
        [property: JsonPropertyName("done_reason")] string? DoneReason,
        [property: JsonPropertyName("total_duration")] long TotalDuration,
        [property: JsonPropertyName("load_duration")] long LoadDuration,
        [property: JsonPropertyName("prompt_eval_count")] int PromptEvalCount,
        [property: JsonPropertyName("prompt_eval_duration")] long PromptEvalDuration,
        [property: JsonPropertyName("eval_count")] int EvalCount,
        [property: JsonPropertyName("eval_duration")] long EvalDuration);
    private sealed record OllamaChatMessage(string Role, string Content);
}
