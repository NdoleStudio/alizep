using Api.ApiKeys;
using Api.Data;
using Api.Http;
using Api.Identity;
using Api.Ledger;
using Api.Reporting;
using Api.Organisations;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
// JwtBearer's diagnostic exception messages can include untrusted token claim values.
builder.Logging.AddFilter("Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler", LogLevel.None);
// EF diagnostics include provider exception details; the API emits sanitized failures instead.
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
builder.Services.AddSingleton<IProblemDetailsWriter, ApiProblemDetailsWriter>();
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = ApiExceptionHandler.CustomizeProblemDetails);
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddClerkAuthentication();
var reportWorkersEnabled = builder.Configuration.GetValue<bool>("ReportJobs:Enabled");
builder.Services.AddAuthentication(AuthConstants.DefaultScheme)
    .AddPolicyScheme(AuthConstants.DefaultScheme, null, options =>
        options.ForwardDefaultSelector = context => reportWorkersEnabled && context.Request.Path.StartsWithSegments("/internal/reports")
            ? ReportQueueRegistration.Scheme : context.Request.Headers.ContainsKey("X-Api-Key")
            ? AuthConstants.ApiKeyScheme : AuthConstants.ClerkScheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(AuthConstants.ApiKeyScheme, null);
builder.Services.AddScoped<ApiKeyService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ClerkDirectoryCache>();
builder.Services.AddScoped<OrganisationAccess>();
builder.Services.AddScoped<LedgerAdministration>();
builder.Services.AddScoped<CorrectionReplay>();
builder.Services.AddScoped<ReportJobRunner>();
builder.Services.AddReportQueue(builder.Configuration);
builder.Services.AddHttpClient<ClerkDirectory>("ClerkDirectory", (services, client) =>
{
    var options = services.GetRequiredService<IOptions<ClerkOptions>>().Value;
    client.BaseAddress = new Uri(options.BackendApiUrl);
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.BackendSecret);
    client.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddCors(options =>
{
    var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
    if (origins.Length == 0 || !origins.All(ClerkOptions.IsOrigin))
        throw new InvalidOperationException("Cors:Origins must contain exact HTTP(S) frontend origins.");
    options.AddDefaultPolicy(policy => policy.WithOrigins(origins)
        .WithMethods("GET", "POST", "DELETE")
        .WithHeaders("Authorization", "Content-Type", "X-Api-Key", "Idempotency-Key"));
});
builder.Services.AddStorage(builder.Configuration);
builder.Services.AddOpenApi(options =>
{
    options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_0;
    options.ShouldInclude = description =>
        description.RelativePath?.StartsWith("v1/", StringComparison.Ordinal) == true;
    options.AddDocumentTransformer<OpenApiSecurityTransformer>();
    options.AddSchemaTransformer<OpenApiProblemTransformer>();
});

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMiddleware<CredentialHeadersMiddleware>();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapIdentityEndpoints();
app.MapOrganisationEndpoints();
app.MapApiKeyEndpoints();
app.MapAccountEndpoints();
app.MapRateEndpoints();
app.MapJournalEndpoints();
app.MapCorrections();
app.MapDailyMovementEndpoints();
app.MapReportJobs();
app.MapReportWorkers();
app.MapStatementEndpoints();
app.MapClerkWebhookEndpoint();
app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }))
    .AllowAnonymous().ExcludeFromDescription();
app.MapGet("/health/ready", async (IStorageHealth storage, CancellationToken ct) =>
{
    return await storage.ReadyAsync(ct)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "unavailable" }, statusCode: 503);
})
    .AllowAnonymous().ExcludeFromDescription();

if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
    app.MapOpenApi();

app.Run();

public partial class Program { }
