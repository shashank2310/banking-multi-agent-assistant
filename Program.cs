using System.Threading.RateLimiting;
using Azure.Identity;
using Banking_Multi_Agent_Assistant.Infrastructure;
using Banking_Multi_Agent_Assistant.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Identity.Web;
using Microsoft.SemanticKernel;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var assistantOptions = builder.Configuration.GetSection(AssistantOptions.SectionName).Get<AssistantOptions>() ?? new AssistantOptions();
if (!double.IsFinite(assistantOptions.MinimumCosineSimilarity) || assistantOptions.MinimumCosineSimilarity is <= 0 or > 1)
    throw new InvalidOperationException("Assistant:MinimumCosineSimilarity must be greater than zero and at most one.");
if (assistantOptions.QueryTimeoutSeconds is < 1 or > 300)
    throw new InvalidOperationException("Assistant:QueryTimeoutSeconds must be between 1 and 300.");
if (assistantOptions.OllamaEvidenceTimeoutSeconds is < 1 or > 300)
    throw new InvalidOperationException("Assistant:OllamaEvidenceTimeoutSeconds must be between 1 and 300.");
builder.Services.Configure<AssistantOptions>(builder.Configuration.GetSection(AssistantOptions.SectionName));
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks().AddCheck<PostgresReadinessCheck>("postgres");
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
    options.MultipartBodyLengthLimit = 100 * 1024 * 1024);
builder.Services.AddRateLimiter(rateLimiter => rateLimiter.AddPolicy("assistant", context =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst("oid")?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        })));

var entraTenantId = builder.Configuration["AzureAd:TenantId"];
var entraClientId = builder.Configuration["AzureAd:ClientId"];
var hasEntraConfiguration = !string.IsNullOrWhiteSpace(entraTenantId) && !string.IsNullOrWhiteSpace(entraClientId);
var enableDevelopmentAuthentication = builder.Configuration.GetValue<bool>("Authentication:EnableDevelopmentAuthentication");
if (enableDevelopmentAuthentication && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("Development authentication can only be enabled when ASPNETCORE_ENVIRONMENT is Development.");
}

if (hasEntraConfiguration)
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"));
}
else if (builder.Environment.IsDevelopment() && enableDevelopmentAuthentication)
{
    builder.Services.AddAuthentication("LocalDevelopment")
        .AddScheme<AuthenticationSchemeOptions, DevelopmentAuthenticationHandler>("LocalDevelopment", _ => { });
}
else
{
    builder.Services.AddAuthentication("EntraNotConfigured")
        .AddScheme<AuthenticationSchemeOptions, RejectingAuthenticationHandler>("EntraNotConfigured", _ => { });
    builder.Logging.AddConsole();
}

builder.Services.AddAuthorization(authorization =>
{
    authorization.AddPolicy("AssistantUser", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => context.User.IsInRole("Assistant.User") ||
            context.User.Claims.Any(claim => claim.Type == "roles" && claim.Value == "Assistant.User")));
    authorization.AddPolicy("AssistantReviewer", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => context.User.IsInRole("Assistant.Reviewer") ||
            context.User.Claims.Any(claim => claim.Type == "roles" && claim.Value == "Assistant.Reviewer")));
});

var kernelBuilder = Kernel.CreateBuilder();
var aiProvider = assistantOptions.AiProvider.Trim();
switch (aiProvider)
{
    case "Ollama":
        if (!Uri.TryCreate(assistantOptions.OllamaEndpoint, UriKind.Absolute, out var ollamaEndpoint) ||
            (ollamaEndpoint.Scheme != Uri.UriSchemeHttp && ollamaEndpoint.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(assistantOptions.OllamaChatModel))
        {
            throw new InvalidOperationException("Configure a valid Assistant:OllamaEndpoint and Assistant:OllamaChatModel.");
        }
        builder.Services.AddHttpClient("ollama-chat", client => client.Timeout = TimeSpan.FromMinutes(5))
            .AddHttpMessageHandler(services => new OllamaChatCompatibilityHandler(assistantOptions.OllamaEndpoint,
                services.GetRequiredService<ILogger<OllamaChatCompatibilityHandler>>()));
        builder.Services.AddSingleton(services => kernelBuilder.AddOpenAIChatCompletion(
            assistantOptions.OllamaChatModel, new Uri(ollamaEndpoint, "v1"), apiKey: "ollama",
            httpClient: services.GetRequiredService<IHttpClientFactory>().CreateClient("ollama-chat")).Build());
        builder.Services.AddHttpClient<OllamaQueryEmbeddingService>();
        builder.Services.AddHttpClient(nameof(OllamaReadinessCheck), client => client.Timeout = TimeSpan.FromSeconds(5));
        builder.Services.AddHealthChecks().AddCheck<OllamaReadinessCheck>("ollama");
        builder.Services.AddScoped<IQueryEmbeddingService, OllamaQueryEmbeddingService>();
        builder.Services.AddScoped<OllamaEvidenceAgent>();
        break;
    case "OpenAI":
        var openAiKey = builder.Configuration["Assistant:OpenAIApiKey"];
        if (string.IsNullOrWhiteSpace(openAiKey) || string.IsNullOrWhiteSpace(assistantOptions.OpenAIChatModel) ||
            string.IsNullOrWhiteSpace(assistantOptions.OpenAIEmbeddingModel))
        {
            throw new InvalidOperationException("Configure Assistant:OpenAIApiKey, OpenAIChatModel, and OpenAIEmbeddingModel when AiProvider is OpenAI.");
        }
        kernelBuilder.AddOpenAIChatCompletion(assistantOptions.OpenAIChatModel, apiKey: openAiKey);
        builder.Services.AddSingleton(new OpenAI.Embeddings.EmbeddingClient(assistantOptions.OpenAIEmbeddingModel, openAiKey));
        builder.Services.AddScoped<IQueryEmbeddingService, OpenAIQueryEmbeddingService>();
        break;
    case "AzureOpenAI":
        if (!Uri.TryCreate(assistantOptions.AzureOpenAIEndpoint, UriKind.Absolute, out var openAiEndpoint) ||
            string.IsNullOrWhiteSpace(assistantOptions.ChatDeployment) ||
            string.IsNullOrWhiteSpace(assistantOptions.EmbeddingDeployment))
        {
            throw new InvalidOperationException("Configure Assistant:AzureOpenAIEndpoint, ChatDeployment, and EmbeddingDeployment when AiProvider is AzureOpenAI.");
        }
        var credential = new DefaultAzureCredential();
        kernelBuilder.AddAzureOpenAIChatCompletion(assistantOptions.ChatDeployment, openAiEndpoint.ToString(), credential);
        builder.Services.AddScoped<IQueryEmbeddingService, AzureOpenAIQueryEmbeddingService>();
        break;
    default:
        throw new InvalidOperationException("Assistant:AiProvider must be 'Ollama', 'OpenAI', or 'AzureOpenAI'.");
}
if (aiProvider != "Ollama") builder.Services.AddSingleton(kernelBuilder.Build());

if (!string.IsNullOrWhiteSpace(assistantOptions.PostgreSqlConnectionString))
{
    builder.Services.AddSingleton(NpgsqlDataSource.Create(assistantOptions.PostgreSqlConnectionString));
}
builder.Services.AddSingleton(serviceProvider =>
    new PostgresKnowledgeRepository(serviceProvider.GetService<NpgsqlDataSource>(), builder.Environment.IsDevelopment()));
builder.Services.AddScoped<KnowledgeDocumentService>();
builder.Services.AddScoped<IAuditRepository>(serviceProvider =>
    new PostgresAuditRepository(serviceProvider.GetService<NpgsqlDataSource>()));
builder.Services.AddScoped<IQueryUnderstandingAgent, QueryUnderstandingAgent>();
builder.Services.AddScoped<IRetrievalAgent, RetrievalAgent>();
builder.Services.AddScoped<IComplianceAgent, ComplianceAgent>();
builder.Services.AddScoped<IRiskAgent, RiskAgent>();
builder.Services.AddScoped<ISummarizationAgent, SummarizationAgent>();
builder.Services.AddScoped<IAuditAgent, AuditAgent>();
builder.Services.AddScoped<IAssistantOrchestrator, AssistantOrchestrator>();

var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self' https://login.microsoftonline.com https://*.login.microsoftonline.com; frame-src https://login.microsoftonline.com https://*.login.microsoftonline.com; form-action 'self' https://login.microsoftonline.com https://*.login.microsoftonline.com; base-uri 'self'; object-src 'none'; frame-ancestors 'none'";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    await next();
});
app.UseExceptionHandler(exceptionHandler => exceptionHandler.Run(async context =>
{
    var exception = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var status = exception is DependencyNotConfiguredException ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError;
    if (exception is DependencyNotConfiguredException missingDependency)
    {
        app.Logger.LogError(exception, "Required dependency is not configured: {Dependency}", missingDependency.Dependency);
    }
    else
    {
        app.Logger.LogError(exception, "Unhandled assistant request failure. TraceId: {TraceId}", context.TraceIdentifier);
    }

    context.Response.StatusCode = status;
    await Results.Problem(
        statusCode: status,
        title: status == StatusCodes.Status503ServiceUnavailable ? "Required service unavailable" : "Request could not be completed",
        detail: status == StatusCodes.Status503ServiceUnavailable ? exception?.Message : "The request failed. Use the trace ID when contacting support.",
        extensions: new Dictionary<string, object?> { ["traceId"] = context.TraceIdentifier })
        .ExecuteAsync(context);
}));
if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
});
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
app.MapHealthChecks("/health/ready").AllowAnonymous();
app.MapGet("/ui-config.json", (IConfiguration configuration, IWebHostEnvironment environment, HttpContext context) =>
{
    var clientId = configuration["AzureAd:UiClientId"];
    var apiScope = configuration["AzureAd:UiApiScope"];
    var tenantId = configuration["AzureAd:TenantId"];
    var entraUiConfigured = !string.IsNullOrWhiteSpace(clientId) &&
        !string.IsNullOrWhiteSpace(apiScope) && !string.IsNullOrWhiteSpace(tenantId);
    var developmentAuthentication = environment.IsDevelopment() &&
        configuration.GetValue<bool>("Authentication:EnableDevelopmentAuthentication") && !hasEntraConfiguration;
    return Results.Json(new
    {
        configured = entraUiConfigured || developmentAuthentication,
        authMode = developmentAuthentication ? "development" : "entra",
        canSwitchDemoRole = developmentAuthentication && DevelopmentAuthenticationHandler.IsLoopback(context),
        aiProvider = assistantOptions.AiProvider,
        retrievalProvider = assistantOptions.RetrievalProvider,
        clientId,
        apiScope,
        tenantId,
        message = developmentAuthentication
            ? "Local development identity is active. It bypasses Entra and must never be used outside local development."
            : entraUiConfigured ? null : "Set the Entra SPA client ID, API scope, and tenant to enable sign-in."
    });
}).AllowAnonymous();
app.MapControllers();
app.Run();
