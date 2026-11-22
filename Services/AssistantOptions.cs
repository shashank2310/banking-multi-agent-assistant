namespace Banking_Multi_Agent_Assistant.Services;

public sealed class AssistantOptions
{
    public const string SectionName = "Assistant";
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
