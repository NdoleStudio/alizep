using System.Security.Cryptography;
using System.Text.Json;
using Google.Cloud.Tasks.V2;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.IdentityModel.Tokens;
using Task = System.Threading.Tasks.Task;
using HttpRequest = Google.Cloud.Tasks.V2.HttpRequest;

namespace Api.Reporting;

internal sealed record ReportQueueOptions(string Queue, string Origin, string TaskIdentity, string RecoveryIdentity);

internal sealed class CloudReportQueue(ReportQueueOptions options, Func<CancellationToken, Task<CloudTasksClient>> createClient)
    : IReportQueue, IDisposable
{
    public bool Enabled => true;
    private readonly SemaphoreSlim gate = new(1, 1);
    private CloudTasksClient? client;

    public void Dispose() => gate.Dispose();

    private async Task<CloudTasksClient> ClientAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            return client ??= await createClient(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task EnqueueAsync(ReportDelivery task, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var body = JsonSerializer.SerializeToUtf8Bytes(task, JsonSerializerOptions.Web);
        var request = new CreateTaskRequest
        {
            Parent = options.Queue,
            Task = new Google.Cloud.Tasks.V2.Task
            {
                Name = $"{options.Queue}/tasks/{Convert.ToHexStringLower(SHA256.HashData(body))}",
                HttpRequest = new HttpRequest
                {
                    Url = options.Origin + "/internal/reports/process",
                    HttpMethod = Google.Cloud.Tasks.V2.HttpMethod.Post,
                    Headers = { ["Content-Type"] = "application/json" },
                    Body = ByteString.CopyFrom(body),
                    OidcToken = new OidcToken { ServiceAccountEmail = options.TaskIdentity, Audience = options.Origin }
                },
                DispatchDeadline = Google.Protobuf.WellKnownTypes.Duration.FromTimeSpan(TimeSpan.FromMinutes(2))
            }
        };
        try
        {
            var tasks = await ClientAsync(deadline.Token);
            await tasks.CreateTaskAsync(request, deadline.Token);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.AlreadyExists)
        {
            // The deterministic delivery is already enqueued.
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException or OperationCanceledException)
        {
            throw new HttpRequestException("Cloud Tasks could not accept the report delivery.");
        }
    }
}

internal static class ReportQueueRegistration
{
    internal const string Scheme = "ReportWorker";

    public static void AddReportQueue(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("ReportJobs:Enabled"))
        {
            services.AddSingleton<IReportQueue, DisabledQueue>();
            return;
        }
        var settings = configuration.GetSection("ReportJobs").Get<ReportQueueOptions>()
            ?? throw new InvalidOperationException("Configure the report queue.");
        if (!Uri.TryCreate(settings.Origin, UriKind.Absolute, out var origin) || origin.Scheme != "https"
            || origin.GetLeftPart(UriPartial.Authority) != settings.Origin || origin.UserInfo.Length != 0
            || !System.Text.RegularExpressions.Regex.IsMatch(settings.Queue, @"\Aprojects/[\w-]+/locations/[\w-]+/queues/[\w-]+\z")
            || !settings.TaskIdentity.EndsWith(".iam.gserviceaccount.com", StringComparison.Ordinal)
            || !settings.RecoveryIdentity.EndsWith(".iam.gserviceaccount.com", StringComparison.Ordinal)
            || settings.TaskIdentity == settings.RecoveryIdentity)
            throw new InvalidOperationException("Configure a queue, HTTPS service origin and distinct Google service accounts.");
        services.AddSingleton(settings);
        services.AddSingleton<Func<CancellationToken, Task<CloudTasksClient>>>(ct => CloudTasksClient.CreateAsync(ct));
        services.AddSingleton<IReportQueue, CloudReportQueue>();
        services.AddAuthentication().AddJwtBearer(Scheme, options =>
        {
            options.Authority = "https://accounts.google.com";
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = "https://accounts.google.com", ValidAudience = settings.Origin,
                ValidateIssuerSigningKey = true, ValidateIssuer = true, ValidateAudience = true,
                IgnoreTrailingSlashWhenValidatingAudience = false, ValidateLifetime = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ClockSkew = TimeSpan.FromSeconds(15)
            };
        });
        foreach (var (name, email) in new[] { ("ProcessReport", settings.TaskIdentity), ("RecoverReport", settings.RecoveryIdentity) })
            services.AddAuthorizationBuilder().AddPolicy(name, policy => policy.AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser().RequireClaim("email", email).RequireClaim("email_verified", "true", "True"));
    }

    public static void MapReportWorkers(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("ReportJobs:Enabled")) return;
        app.MapPost("/internal/reports/process", async (ReportDelivery delivery, ReportJobRunner runner, CancellationToken ct) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            await runner.ProcessAsync(delivery, deadline.Token);
            return Results.NoContent();
        }).RequireAuthorization("ProcessReport").ExcludeFromDescription();
        app.MapPost("/internal/reports/recover", async (ReportJobRunner runner, CancellationToken ct) =>
        {
            await runner.RecoverAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization("RecoverReport").ExcludeFromDescription();
    }

    private sealed class DisabledQueue : IReportQueue
    {
        public bool Enabled => false;
        public Task EnqueueAsync(ReportDelivery task, CancellationToken ct) =>
            throw new InvalidOperationException("Report jobs are disabled.");
    }
}
