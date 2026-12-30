using System.Globalization;
using System.Security.Claims;
using Api.Identity;
using Api.Ledger;
using Microsoft.AspNetCore.Mvc;
using static Api.Ledger.LedgerAdministration;

namespace Api.Reporting;

public sealed record ReportJobReceipt(Guid Id, DateOnly Date, long SourceRevision);
public sealed record ReportMonthRequest(string Month);
public sealed record ReportMonthReceipt(string Month, long SourceRevision, int Created);
public sealed record ReportMonthStatus(bool Enabled, long SourceRevision, long LedgerRevision, int Days, int Published,
    int Pending, ReportJobReceipt[] Failed);
public sealed record ReportJobDay(bool Enabled, long LedgerRevision, ReportJobStatus? Job);
public sealed record ReportJobStatus(Guid Id, DateOnly Date, long SourceRevision, DateTimeOffset CreatedAt,
    string State, int CompletedChunks, int Attempts, Guid? PublicationId, string? Failure);

internal static class ReportJobEndpoints
{
    public static void MapReportJobs(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/reports/jobs").WithTags("Reports");
        Describe<ReportMonthReceipt>(group.MapPost("/month", StartMonthAsync), "StartReportMonth", AuthConstants.ClerkAdmin, 202);
        Describe<ReportMonthStatus>(group.MapGet("/month", MonthAsync), "GetReportMonth", AuthConstants.FinancialRead);
        Describe<ReportJobDay>(group.MapGet("", DayAsync), "GetReportJobDay", AuthConstants.FinancialRead);
        Describe<ReportJobReceipt>(group.MapPost("", StartAsync), "StartReportJob", AuthConstants.ClerkAdmin, 202);
        Describe<ReportJobReceipt>(group.MapPost("/{id:guid}/resume", ResumeAsync), "ResumeReportJob", AuthConstants.ClerkAdmin, 202);
        Describe<ReportJobStatus>(group.MapGet("/{id:guid}", GetAsync), "GetReportJob", AuthConstants.FinancialRead);
    }

    private static bool TryMonth(string month, out DateOnly first, out DateOnly last)
    {
        last = default;
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out first))
            return false;
        last = first.AddDays(DateTime.DaysInMonth(first.Year, first.Month) - 1);
        return true;
    }

    private static Task<IResult> MonthAsync(Guid organisationId, string month, ClaimsPrincipal user, LedgerAdministration ledger,
        IReportJobRepository jobs, IReportQueue queue, CancellationToken ct, long? revision = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (!TryMonth(month, out var first, out var last)) return Invalid("month", "Use YYYY-MM.");
            var selected = revision ?? current;
            if (selected < 0 || selected > current) return Invalid("revision", "Select an existing ledger revision.");
            var coverage = await jobs.MonthAsync(organisationId, first, last, selected, ct);
            var outstanding = coverage.Jobs.Where(x => !coverage.Published.Contains(x.Date)).ToArray();
            return Results.Ok(new ReportMonthStatus(queue.Enabled, selected, current, last.Day, coverage.Published.Length,
                outstanding.Count(x => x.State is "queued" or "running"),
                outstanding.Where(x => x.State == "failed").Select(x => new ReportJobReceipt(x.Id, x.Date, x.SourceRevision)).ToArray()));
        }, ct);

    private static async Task<IResult> StartMonthAsync(Guid organisationId, ReportMonthRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, ClaimsPrincipal user, LedgerAdministration ledger,
        IReportJobRepository jobs, IReportQueue queue, ReportJobRunner runner, CancellationToken ct)
    {
        if (!TryMonth(request.Month, out var first, out var last)) return Invalid("month", "Use YYYY-MM.");
        Guid? dispatch = null;
        var result = await ledger.WriteAsync(organisationId, user, key, "reportMonth.requested", first, async cmd =>
        {
            if (!queue.Enabled || !TimeZoneInfo.TryFindSystemTimeZoneById(cmd.Organisation.TimeZone, out var zone))
                return Unavailable();
            if (last >= DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(cmd.RecordedAt, zone).DateTime))
                return Invalid("month", "Select a completed month in the organisation's time zone.");
            var coverage = await jobs.MonthAsync(organisationId, first, last, cmd.Revision, ct);
            var covered = coverage.Published.Concat(coverage.Jobs.Select(x => x.Date)).ToHashSet();
            var created = 0;
            for (var day = 0; day < last.Day; day++)
            {
                var date = first.AddDays(day);
                if (covered.Contains(date)) continue;
                var job = new ReportJob
                {
                    OrganisationId = organisationId, Date = date, SourceRevision = cmd.Revision, Actor = cmd.Actor,
                    CreatedAt = cmd.RecordedAt, DueAt = cmd.RecordedAt
                };
                jobs.Add(job);
                dispatch ??= job.Id;
                created++;
            }
            return cmd.Accept(cmd.Key, new ReportMonthReceipt(request.Month, cmd.Revision, created), 202,
                location: $"/v1/organisations/{organisationId}/reports/jobs/month?month={request.Month}&revision={cmd.Revision}");
        }, ct);
        if (dispatch is { } id) await runner.DispatchAsync(organisationId, id, ct);
        return result;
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
                return Invalid("date", "Select a completed day in the organisation's time zone.");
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
