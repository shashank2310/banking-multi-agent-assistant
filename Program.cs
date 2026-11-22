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
builder.Services.Configure<AssistantOptions>(builder.Configuration.GetSection(AssistantOptions.SectionName));
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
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
if (!string.IsNullOrWhiteSpace(entraTenantId) && !string.IsNullOrWhiteSpace(entraClientId))
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"));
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
if (Uri.TryCreate(assistantOptions.AzureOpenAIEndpoint, UriKind.Absolute, out var openAiEndpoint) &&
    !string.IsNullOrWhiteSpace(assistantOptions.ChatDeployment))
{
    var credential = new DefaultAzureCredential();
    kernelBuilder.AddAzureOpenAIChatCompletion(assistantOptions.ChatDeployment, openAiEndpoint.ToString(), credential);
}
builder.Services.AddSingleton(kernelBuilder.Build());

if (!string.IsNullOrWhiteSpace(assistantOptions.PostgreSqlConnectionString))
{
    builder.Services.AddSingleton(NpgsqlDataSource.Create(assistantOptions.PostgreSqlConnectionString));
}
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
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
app.MapControllers();
app.Run();
