using System.Globalization;
using System.Security.Claims;
using Api.Identity;
using Api.Ledger;
using Microsoft.AspNetCore.Mvc;
using static Api.Ledger.LedgerAdministration;

namespace Api.Reporting;

public sealed record ReportJobReceipt(Guid Id, DateOnly Date, long SourceRevision);
public sealed record ReportJobDay(bool Enabled, long LedgerRevision, ReportJobStatus? Job);
public sealed record ReportJobStatus(Guid Id, DateOnly Date, long SourceRevision, DateTimeOffset CreatedAt,
    string State, int CompletedChunks, int Attempts, Guid? PublicationId, string? Failure);

internal static class ReportJobEndpoints
{
    public static void MapReportJobs(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/reports/jobs").WithTags("Reports");
        Describe<ReportJobDay>(group.MapGet("", DayAsync), "GetReportJobDay", AuthConstants.FinancialRead);
        Describe<ReportJobReceipt>(group.MapPost("", StartAsync), "StartReportJob", AuthConstants.ClerkAdmin, 202);
        Describe<ReportJobReceipt>(group.MapPost("/{id:guid}/resume", ResumeAsync), "ResumeReportJob", AuthConstants.ClerkAdmin, 202);
        Describe<ReportJobStatus>(group.MapGet("/{id:guid}", GetAsync), "GetReportJob", AuthConstants.FinancialRead);
    }

    private static Task<IResult> DayAsync(Guid organisationId, string date, ClaimsPrincipal user, LedgerAdministration ledger,
        IReportJobRepository jobs, IReportQueue queue, CancellationToken ct) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return Invalid("date", "Use an ISO date (YYYY-MM-DD).");
            var job = await jobs.LatestAsync(organisationId, day, current, ct);
            return Results.Ok(new ReportJobDay(queue.Enabled, current, job is null ? null : Status(job)));
        }, ct);

    private static ReportJobStatus Status(ReportJob job) => new(job.Id, job.Date, job.SourceRevision,
        job.CreatedAt, job.State, job.Chunk, job.Attempts, job.PublicationId, job.Failure);

    private static Task<IResult> GetAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        LedgerAdministration ledger, IReportJobRepository jobs, CancellationToken ct) =>
        ledger.ReadAsync(organisationId, user, async (_, _) =>
        {
            var job = await jobs.FindAsync(organisationId, id, ct);
            return job is null ? Results.NotFound() : Results.Ok(Status(job));
        }, ct);

    private static async Task<IResult> StartAsync(Guid organisationId, PublishDailyMovementsRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, ClaimsPrincipal user, LedgerAdministration ledger,
        IReportJobRepository jobs, IReportQueue queue, ReportJobRunner runner, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(request.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return Invalid("date", "Use an ISO date (YYYY-MM-DD).");
        Guid? created = null;
        var result = await ledger.WriteAsync(organisationId, user, key, "reportJob.requested", date, async cmd =>
        {
            if (!queue.Enabled) return Unavailable();
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(cmd.Organisation.TimeZone, out var zone))
                return Unavailable();
            if (date >= DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(cmd.RecordedAt, zone).DateTime))
                return Invalid("date", "Select a completed day in the workspace time zone.");
            if (await jobs.ExistsAsync(organisationId, date, cmd.Revision, ct))
                return Conflict("report_job_exists", "This day and revision already have a report job.");
            var job = new ReportJob
            {
                OrganisationId = organisationId, Date = date, SourceRevision = cmd.Revision, Actor = cmd.Actor,
                CreatedAt = cmd.RecordedAt, DueAt = cmd.RecordedAt
            };
            jobs.Add(job);
            created = job.Id;
            return Accepted(cmd, job);
        }, ct);
        if (created is { } id) await runner.DispatchAsync(organisationId, id, ct);
        return result;
    }

    private static async Task<IResult> ResumeAsync(Guid organisationId, Guid id,
        [FromHeader(Name = "Idempotency-Key")] string key, ClaimsPrincipal user, LedgerAdministration ledger,
        IReportJobRepository jobs, IReportQueue queue, ReportJobRunner runner, CancellationToken ct)
    {
        var resumed = false;
        var result = await ledger.WriteAsync(organisationId, user, key, "reportJob.resumed", id, async cmd =>
        {
            if (!queue.Enabled) return Unavailable();
            var job = await jobs.FindAsync(organisationId, id, ct);
            if (job is null) return Results.NotFound();
            resumed = await jobs.ResumeAsync(organisationId, id, cmd.RecordedAt, ct);
            return resumed ? Accepted(cmd, job) : Conflict("job_not_failed", "Only failed jobs can be resumed.");
        }, ct);
        if (resumed) await runner.DispatchAsync(organisationId, id, ct);
        return result;
    }

    private static IResult Accepted(LedgerCommand cmd, ReportJob job) =>
        cmd.Accept(job.Id, new ReportJobReceipt(job.Id, job.Date, job.SourceRevision), 202,
            location: $"/v1/organisations/{job.OrganisationId}/reports/jobs/{job.Id}");

    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Report jobs are not configured.",
        extensions: new Dictionary<string, object?> { ["code"] = "jobs_unavailable" });
}
