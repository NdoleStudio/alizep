using System.Globalization;
using System.Security.Claims;
using Api.Data;
using Api.Http;
using Api.Identity;
using Api.Ledger;
using Microsoft.AspNetCore.Mvc;
using static Api.Ledger.LedgerAdministration;

namespace Api.Reporting;

public sealed record PublishDailyMovementsRequest(string Date);
public sealed record DailyMovementPublication(Guid Id, DateOnly Date, long SourceRevision, DateTimeOffset? SourceRecordedAt,
    DateTimeOffset PublicationRecordedAt);
public sealed record DailyMovementItem(Guid AccountId, string Currency, string NativeDebit, string NativeCredit, string NativeNet,
    string BookDebit, string BookCredit, string BookNet);
public sealed record OperatingTotals(string Income, string Expenses, string Profit, string RealisedFx);
public sealed record AllTimeOperatingReport(long Revision, string BaseCurrency, OperatingTotals Operating);
public sealed record OperatingDay(DateOnly Date, Guid PublicationId, OperatingTotals Operating);
public sealed record MonthlyOperatingReport(string Month, string BaseCurrency, string TimeZone, long SourceRevision,
    long LedgerRevision, DateTimeOffset? SourceRecordedAt, DateTimeOffset PublicationRecordedAt, OperatingTotals Operating,
    OperatingDay[] Days);
public sealed record DailyMovementPage(Guid Id, DateOnly Date, string TimeZone, string BaseCurrency, long SourceRevision,
    DateTimeOffset? SourceRecordedAt, DateTimeOffset PublicationRecordedAt, long LedgerRevision, DailyMovementItem[] Items,
    Guid? Next, OperatingTotals? Operating);

internal static class DailyMovementEndpoints
{
    public static void MapDailyMovementEndpoints(this IEndpointRouteBuilder routes)
    {
        Describe<AllTimeOperatingReport>(routes.MapGet("/v1/organisations/{organisationId:guid}/reports/all-time-operating",
            AllTimeAsync).WithTags("Reports"), "GetAllTimeOperating", AuthConstants.FinancialRead);
        Describe<MonthlyOperatingReport>(routes.MapGet("/v1/organisations/{organisationId:guid}/reports/monthly-operating",
            MonthAsync).WithTags("Reports"), "GetMonthlyOperating", AuthConstants.FinancialRead);
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/reports/daily-movements").WithTags("Reports");
        Describe<DailyMovementPage>(group.MapGet("", GetAsync), "GetDailyMovements", AuthConstants.FinancialRead);
        Describe<DailyMovementPublication>(group.MapPost("", PublishAsync), "PublishDailyMovements", AuthConstants.ClerkAdmin, 201);
    }

    private static Task<IResult> AllTimeAsync(Guid organisationId, ClaimsPrincipal user, LedgerAdministration ledger,
        IDailyMovementRepository db, CancellationToken ct, long? revision = null) =>
        ledger.ReadAsync(organisationId, user, async (org, current) =>
        {
            var pin = revision ?? current;
            if (pin < 0 || pin > current)
                return Invalid("revision", "Select an existing ledger revision.");
            try
            {
                var totals = Totals(await db.AllTimeAsync(organisationId, pin, ct));
                return Results.Ok(new AllTimeOperatingReport(pin, org.BaseCurrency, totals));
            }
            catch (OverflowException)
            {
                return Conflict("report_overflow", "Operating totals exceed the supported range.");
            }
        }, ct);

    private static Task<IResult> MonthAsync(Guid organisationId, string month, ClaimsPrincipal user, LedgerAdministration ledger,
        IDailyMovementRepository db, CancellationToken ct, long? revision = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (!TryDate(month + "-01", out var first))
                return Invalid("month", "Use a calendar month (YYYY-MM).");
            if (revision < 0 || revision > current)
                return Invalid("revision", "Select an existing ledger revision.");
            var days = await db.CompleteMonthAsync(organisationId, first, current, revision, ct);
            if (days is null) return Results.NotFound();
            var report = days[0].Report;
            if (days.Any(x => x.Report.TimeZone != report.TimeZone || x.Report.BaseCurrency != report.BaseCurrency))
                return Conflict("inconsistent_month", "The daily reports use different organisation settings.");
            return Results.Ok(new MonthlyOperatingReport(month, report.BaseCurrency, report.TimeZone, report.SourceRevision,
                current, report.SourceRecordedAt, days.Max(x => x.Report.PublishedAt), Totals(days.SelectMany(x => x.Movements).ToArray()),
                days.Select(x => new OperatingDay(x.Report.Date, x.Report.Id, Totals(x.Movements))).ToArray()));
        }, ct);

    private static Task<IResult> GetAsync(Guid organisationId, string date, ClaimsPrincipal user, LedgerAdministration ledger,
        IDailyMovementRepository db, CancellationToken ct, long? revision = null, Guid? after = null, int limit = 50,
        Guid? publicationId = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (!TryDate(date, out var day))
                return Invalid("date", "Use an ISO date (YYYY-MM-DD).");
            if (limit is < 1 or > 100)
                return Invalid("limit", "Use a page size from 1 to 100.");
            if (publicationId == Guid.Empty)
                return Invalid("publicationId", "Use a publication identifier returned by the report.");
            if (after.HasValue && !revision.HasValue && !publicationId.HasValue)
                return Invalid("publicationId", "Supply the report identifier or sourceRevision returned by the first page.");
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            var report = await db.FindAsync(organisationId, day, selected, publicationId, ct);
            if (report is null)
                return Results.NotFound();
            var rows = await db.PageAsync(organisationId, report.Id, after, limit + 1, ct);
            if (rows is null || after.HasValue && !publicationId.HasValue && selected != report.SourceRevision)
                return Invalid("after", "Use a cursor and publicationId or sourceRevision from this report.");
            return Results.Ok(new DailyMovementPage(report.Id, report.Date, report.TimeZone, report.BaseCurrency,
                report.SourceRevision, report.SourceRecordedAt, report.PublishedAt, current,
                rows.Take(limit).Select(Item).ToArray(), rows.Length > limit ? rows[limit - 1].AccountId : null,
                after.HasValue ? null : Totals(await db.ClassifyAsync(organisationId, report.Id, ct))));
        }, ct);

    private static Task<IResult> PublishAsync(Guid organisationId, PublishDailyMovementsRequest request, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, IDailyMovementRepository db,
        TimeProvider clock, CancellationToken ct)
    {
        if (!TryDate(request.Date, out var date))
            return Task.FromResult(Invalid("date", "Use an ISO date (YYYY-MM-DD)."));
        return ledger.WriteAsync(organisationId, user, key, "dailyMovements.published", date,
            (org, revision, _) => PrepareAsync(db, org, date, revision, clock.GetUtcNow(), ct),
            async (cmd, prepared) =>
            {
                if (prepared is null)
                    return Invalid("date", "Select a completed day in the organisation's time zone.");
                var existing = await db.FindAsync(organisationId, date, cmd.Revision, null, ct);
                if (existing?.SourceRevision == cmd.Revision)
                    return Conflict("report_already_published", "A report for this date and source revision is already available.");
                var report = new DailyMovementReport
                {
                    OrganisationId = organisationId, Date = date, SourceRevision = cmd.Revision,
                    SourceRecordedAt = prepared.SourceRecordedAt, PublishedAt = cmd.RecordedAt,
                    TimeZone = cmd.Organisation.TimeZone, BaseCurrency = cmd.Organisation.BaseCurrency
                };
                db.Publish(report, prepared.Rows.Select(x => new DailyMovementRow
                {
                    OrganisationId = organisationId, ReportId = report.Id, AccountId = x.AccountId, Currency = x.Currency,
                    NativeDebit = x.NativeDebit, NativeCredit = x.NativeCredit, BookDebit = x.BookDebit, BookCredit = x.BookCredit
                }).ToArray());
                return cmd.Accept(report.Id, new DailyMovementPublication(report.Id, date, report.SourceRevision,
                    report.SourceRecordedAt, report.PublishedAt), 201,
                    location: FormattableString.Invariant(
                        $"/v1/organisations/{organisationId}/reports/daily-movements?date={date:yyyy-MM-dd}&publicationId={report.Id}"));
            }, ct);
    }

    private static async Task<PreparedDay?> PrepareAsync(IDailyMovementRepository db, Organisation org, DateOnly date,
        long revision, DateTimeOffset now, CancellationToken ct)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(org.TimeZone, out var timeZone))
            throw new DependencyUnavailableException("Organisation time-zone data is unavailable.");
        var local = TimeZoneInfo.ConvertTime(now, timeZone);
        if (date >= DateOnly.FromDateTime(local.DateTime))
            return null;
        var recordedAt = await db.RecordedAtAsync(org.Id, revision, ct);
        return new PreparedDay(recordedAt, await db.ReadAsync(org.Id, timeZone, date, revision, ct));
    }

    private static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static DailyMovementItem Item(DailyMovementRow x) => new(x.AccountId, x.Currency,
        Money(x.NativeDebit), Money(x.NativeCredit), Money(x.NativeDebit - x.NativeCredit),
        Money(x.BookDebit), Money(x.BookCredit), Money(x.BookDebit - x.BookCredit));

    private static OperatingTotals Totals(MovementClassification[] buckets)
    {
        var income = -buckets.Where(x => !x.IsFx && x.Classification == "income").Sum(x => x.BookNet);
        var expenses = buckets.Where(x => !x.IsFx && x.Classification == "expense").Sum(x => x.BookNet);
        var fx = -buckets.Where(x => x.IsFx).Sum(x => x.BookNet);
        return new(Money(income), Money(expenses), Money(income - expenses), Money(fx));
    }

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);

    private sealed record PreparedDay(DateTimeOffset? SourceRecordedAt, DailyMovementTotal[] Rows);
}
