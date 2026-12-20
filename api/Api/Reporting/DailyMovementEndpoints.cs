using System.Globalization;
using System.Security.Claims;
using Api.Data;
using Api.Identity;
using Api.Ledger;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Api.Ledger.LedgerAdministration;

namespace Api.Reporting;

public sealed record PublishDailyMovementsRequest(string Date);
public sealed record DailyMovementPublication(Guid Id, DateOnly Date, long SourceRevision, DateTimeOffset? SourceRecordedAt,
    DateTimeOffset PublishedAt);
public sealed record DailyMovementItem(Guid AccountId, string Currency, string NativeDebit, string NativeCredit, string NativeNet,
    string BookDebit, string BookCredit, string BookNet);
public sealed record DailyMovementPage(Guid Id, DateOnly Date, string TimeZone, string BaseCurrency, long SourceRevision,
    DateTimeOffset? SourceRecordedAt, DateTimeOffset PublishedAt, long LedgerRevision, DailyMovementItem[] Items, Guid? Next);

internal static class DailyMovementEndpoints
{
    public static void MapDailyMovementEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/reports/daily-movements").WithTags("Reports");
        Describe<DailyMovementPage>(group.MapGet("", GetAsync), "GetDailyMovements", AuthConstants.FinancialRead);
        Describe<DailyMovementPublication>(group.MapPost("", PublishAsync), "PublishDailyMovements", AuthConstants.ClerkAdmin, 201);
    }

    private static Task<IResult> GetAsync(Guid organisationId, string date, ClaimsPrincipal user, LedgerAdministration ledger,
        AlizepDbContext db, CancellationToken ct, long? revision = null, Guid? after = null, int limit = 50,
        string? recordedThrough = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (!TryDate(date, out var day))
                return Invalid("date", "Use an ISO date (YYYY-MM-DD).");
            if (limit is < 1 or > 100)
                return Invalid("limit", "Use a page size from 1 to 100.");
            if (after.HasValue && !revision.HasValue)
                return Invalid("revision", "Supply the sourceRevision returned by the first page.");
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            var snapshots = db.DailyMovementReports.AsNoTracking()
                .Where(x => x.OrganisationId == organisationId && x.Date == day && x.SourceRevision <= selected);
            if (recordedThrough is not null)
            {
                if (!DateTimeOffset.TryParseExact(recordedThrough,
                        ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var cutoff))
                    return Invalid("recordedThrough", "Use an ISO timestamp with an explicit offset.");
                snapshots = snapshots.Where(x => x.PublishedAt <= cutoff
                    && (x.SourceRecordedAt == null || x.SourceRecordedAt <= cutoff));
            }
            var report = await snapshots.OrderByDescending(x => x.SourceRevision).FirstOrDefaultAsync(ct);
            if (report is null)
                return Results.NotFound();
            var query = db.DailyMovementRows.AsNoTracking().Where(x => x.OrganisationId == organisationId && x.ReportId == report.Id);
            if (after is { } cursor)
            {
                if (selected != report.SourceRevision || !await query.AnyAsync(x => x.AccountId == cursor, ct))
                    return Invalid("after", "Use a cursor and sourceRevision from this report.");
                query = query.Where(x => x.AccountId.CompareTo(cursor) > 0);
            }
            var rows = await query.OrderBy(x => x.AccountId).Take(limit + 1).ToArrayAsync(ct);
            return Results.Ok(new DailyMovementPage(report.Id, report.Date, report.TimeZone, report.BaseCurrency,
                report.SourceRevision, report.SourceRecordedAt, report.PublishedAt, current,
                rows.Take(limit).Select(Item).ToArray(), rows.Length > limit ? rows[limit - 1].AccountId : null));
        }, ct);

    private static Task<IResult> PublishAsync(Guid organisationId, PublishDailyMovementsRequest request, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, AlizepDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (!TryDate(request.Date, out var date))
            return Task.FromResult(Invalid("date", "Use an ISO date (YYYY-MM-DD)."));
        return ledger.WriteAsync(organisationId, user, key, "dailyMovements.published", date,
            (org, revision, _) => PrepareAsync(db, org, date, revision, clock.GetUtcNow(), ct),
            async (cmd, prepared) =>
            {
                if (prepared is null)
                    return Invalid("date", "Select a completed day in the workspace time zone.");
                var existing = await db.DailyMovementReports.AsNoTracking().SingleOrDefaultAsync(x =>
                    x.OrganisationId == organisationId && x.Date == date && x.SourceRevision == cmd.Revision, ct);
                if (existing is not null)
                    return Conflict("report_already_published", "A report for this date and source revision is already available.");
                var report = new DailyMovementReport
                {
                    OrganisationId = organisationId, Date = date, SourceRevision = cmd.Revision,
                    SourceRecordedAt = prepared.SourceRecordedAt, PublishedAt = cmd.RecordedAt,
                    TimeZone = cmd.Organisation.TimeZone, BaseCurrency = cmd.Organisation.BaseCurrency
                };
                db.DailyMovementReports.Add(report);
                db.DailyMovementRows.AddRange(prepared.Rows.Select(x => new DailyMovementRow
                {
                    OrganisationId = organisationId, ReportId = report.Id, AccountId = x.AccountId, Currency = x.Currency,
                    NativeDebit = x.NativeDebit, NativeCredit = x.NativeCredit, BookDebit = x.BookDebit, BookCredit = x.BookCredit
                }));
                return cmd.Accept(report.Id, new DailyMovementPublication(report.Id, date, report.SourceRevision,
                    report.SourceRecordedAt, report.PublishedAt), 201,
                    location: FormattableString.Invariant(
                        $"/v1/organisations/{organisationId}/reports/daily-movements?date={date:yyyy-MM-dd}&revision={cmd.Revision}"));
            }, ct);
    }

    private static async Task<PreparedDay?> PrepareAsync(AlizepDbContext db, Organisation org, DateOnly date,
        long revision, DateTimeOffset now, CancellationToken ct)
    {
        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(org.TimeZone));
        if (date >= DateOnly.FromDateTime(local.DateTime))
            return null;
        var recordedAt = revision == 0 ? (DateTimeOffset?)null : await db.LedgerRevisions
            .Where(x => x.OrganisationId == org.Id && x.Number == revision).Select(x => x.RecordedAt).SingleAsync(ct);
        return new PreparedDay(recordedAt, await DailyMovementSource.ReadAsync(db, org.Id, org.TimeZone, date, revision, ct));
    }

    private static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static DailyMovementItem Item(DailyMovementRow x) => new(x.AccountId, x.Currency,
        Money(x.NativeDebit), Money(x.NativeCredit), Money(x.NativeDebit - x.NativeCredit),
        Money(x.BookDebit), Money(x.BookCredit), Money(x.BookDebit - x.BookCredit));

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);

    private sealed record PreparedDay(DateTimeOffset? SourceRecordedAt, DailyMovementTotal[] Rows);
}
