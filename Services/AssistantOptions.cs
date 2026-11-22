namespace Banking_Multi_Agent_Assistant.Services;

public sealed class AssistantOptions
{
    public const string SectionName = "Assistant";
    public string AiProvider { get; set; } = "Ollama";
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";
    public string OllamaChatModel { get; set; } = "qwen3:1.7b";
    public string OllamaEmbeddingModel { get; set; } = "nomic-embed-text";
    public double HumanReviewConfidenceThreshold { get; set; } = 0.72;
    public int RetrievalTopK { get; set; } = 8;
    public string ChatDeployment { get; set; } = string.Empty;
    public string EmbeddingDeployment { get; set; } = string.Empty;
    public string AzureOpenAIEndpoint { get; set; } = string.Empty;
    public string SearchEndpoint { get; set; } = string.Empty;
    public string SearchIndex { get; set; } = string.Empty;
    public string SearchContentVectorField { get; set; } = "contentVector";
    public string PostgreSqlConnectionString { get; set; } = string.Empty;
}
