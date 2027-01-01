using Api.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresDailyMovementRepository(AlizepDbContext db) : IDailyMovementRepository
{
    private const int BatchSize = 512;

    public Task<MovementClassification[]> AllTimeAsync(Guid org, long revision, CancellationToken ct)
    {
        var versions = db.JournalVersions.Where(x => x.OrganisationId == org && x.Revision <= revision);
        var valuations = db.PublishedValuations.Where(x => x.OrganisationId == org && x.Revision <= revision);
        return (from entry in db.JournalEntries
                join account in db.LedgerAccounts on entry.AccountId equals account.Id
                join price in valuations on entry.ValuationId equals price.Id
                join version in versions on price.VersionId equals version.Id
                where entry.OrganisationId == org && account.OrganisationId == org
                    && (account.Classification == "income" || account.Classification == "expense")
                    && version.Kind != "void"
                    && !versions.Any(n => n.JournalId == version.JournalId && n.Revision > version.Revision)
                    && !valuations.Any(n => n.VersionId == version.Id && n.Revision > price.Revision)
                group entry by new
                {
                    account.Classification,
                    IsFx = account.Role == "realisedFxGain" || account.Role == "realisedFxLoss"
                } into bucket
                select new MovementClassification(bucket.Key.Classification, bucket.Key.IsFx, bucket.Sum(x => x.Book)))
            .ToArrayAsync(ct);
    }

    public Task<DailyMovementReport?> FindAsync(Guid org, DateOnly date, long revision, Guid? publicationId, CancellationToken ct)
    {
        var snapshots = db.DailyMovementReports.AsNoTracking()
            .Where(x => x.OrganisationId == org && x.Date == date && x.SourceRevision <= revision);
        if (publicationId is { } exact)
            snapshots = snapshots.Where(x => x.Id == exact);
        return snapshots.OrderByDescending(x => x.SourceRevision).FirstOrDefaultAsync(ct);
    }

    private async Task<IQueryable<DailyMovementRow>> RowsAsync(Guid org, Guid reportId, CancellationToken ct)
    {
        // Job rows are invisible until publication. Switching the marker never copies a full day's accounts.
        var asynchronous = await db.ReportJobs.AnyAsync(x => x.OrganisationId == org && x.Id == reportId
            && x.PublicationId == reportId && x.State == "completed", ct);
        return asynchronous
            ? db.ReportSubtotals.AsNoTracking().Where(x => x.OrganisationId == org && x.JobId == reportId)
                .Select(x => new DailyMovementRow
                {
                    OrganisationId = x.OrganisationId, ReportId = x.JobId, AccountId = x.AccountId,
                    Currency = x.Currency, NativeDebit = x.NativeDebit, NativeCredit = x.NativeCredit,
                    BookDebit = x.BookDebit, BookCredit = x.BookCredit
                })
            : db.DailyMovementRows.AsNoTracking().Where(x => x.OrganisationId == org && x.ReportId == reportId);
    }

    public async Task<ClassifiedDay[]?> CompleteMonthAsync(Guid org, DateOnly first, long current, long? revision, CancellationToken ct)
    {
        var count = DateTime.DaysInMonth(first.Year, first.Month);
        var last = first.AddDays(count - 1);
        var publications = db.DailyMovementReports.AsNoTracking().Where(x => x.OrganisationId == org
            && x.Date >= first && x.Date <= last && x.SourceRevision <= current);
        if (revision.HasValue) publications = publications.Where(x => x.SourceRevision == revision.Value);
        // The unique organisation/date/revision index makes a full count proof of coverage.
        var complete = await publications.GroupBy(x => x.SourceRevision).Where(g => g.Count() == count)
            .OrderByDescending(g => g.Key).Select(g => (long?)g.Key).FirstOrDefaultAsync(ct);
        if (complete is null) return null;
        var days = await publications.Where(x => x.SourceRevision == complete.Value).OrderBy(x => x.Date).ToArrayAsync(ct);
        var totals = await ClassificationsAsync(org, days.Select(x => x.Id).ToArray(), ct);
        return days.Select(day => new ClassifiedDay(day, totals[day.Id].ToArray())).ToArray();
    }

    public async Task<MovementClassification[]> ClassifyAsync(Guid org, Guid reportId, CancellationToken ct) =>
        (await ClassificationsAsync(org, [reportId], ct))[reportId].ToArray();

    private async Task<ILookup<Guid, MovementClassification>> ClassificationsAsync(Guid org, Guid[] ids, CancellationToken ct)
    {
        var direct = db.DailyMovementRows.Where(x => x.OrganisationId == org && ids.Contains(x.ReportId))
            .Select(x => new { x.OrganisationId, x.ReportId, x.AccountId, x.BookDebit, x.BookCredit });
        var background = from row in db.ReportSubtotals
            join job in db.ReportJobs on new { row.OrganisationId, Id = row.JobId } equals new { job.OrganisationId, job.Id }
            where row.OrganisationId == org && ids.Contains(row.JobId) && job.State == "completed" && job.PublicationId == row.JobId
            select new { row.OrganisationId, ReportId = row.JobId, row.AccountId, row.BookDebit, row.BookCredit };
        var buckets = await (from row in direct.Concat(background)
            join account in db.LedgerAccounts on new { row.OrganisationId, Id = row.AccountId }
                equals new { account.OrganisationId, account.Id }
            where account.Classification == "income" || account.Classification == "expense"
            group row by new
            {
                row.ReportId,
                account.Classification,
                IsFx = account.Role == "realisedFxGain" || account.Role == "realisedFxLoss"
            } into bucket
            select new { bucket.Key.ReportId, bucket.Key.Classification, bucket.Key.IsFx,
                Net = bucket.Sum(x => x.BookDebit - x.BookCredit) }).ToArrayAsync(ct);
        return buckets.ToLookup(x => x.ReportId, x => new MovementClassification(x.Classification, x.IsFx, x.Net));
    }

    public async Task<DailyMovementRow[]?> PageAsync(Guid org, Guid reportId, Guid? after, int take, CancellationToken ct)
    {
        var query = await RowsAsync(org, reportId, ct);
        if (after is { } cursor)
        {
            if (!await query.AnyAsync(x => x.AccountId == cursor, ct))
                return null;
            query = query.Where(x => x.AccountId.CompareTo(cursor) > 0);
        }
        return await query.OrderBy(x => x.AccountId).Take(take).ToArrayAsync(ct);
    }

    public async Task<DateTimeOffset?> RecordedAtAsync(Guid org, long revision, CancellationToken ct) =>
        revision == 0 ? null : await db.LedgerRevisions.Where(x => x.OrganisationId == org && x.Number == revision)
            .Select(x => x.RecordedAt).SingleAsync(ct);

    public void Publish(DailyMovementReport report, DailyMovementRow[] rows)
    {
        db.DailyMovementReports.Add(report);
        db.DailyMovementRows.AddRange(rows);
    }

    public async Task<DailyMovementTotal[]> ReadAsync(Guid organisationId, TimeZoneInfo timeZone,
        DateOnly date, long revision, CancellationToken ct)
    {
        var totals = new Dictionary<(Guid, string), DailyMovementTotal>();
        DateTimeOffset? instant = null;
        Guid? journal = null;
        while (true)
        {
            var batch = await BatchAsync(db, organisationId, timeZone, date, revision, instant, journal, ct);
            foreach (var total in batch.Rows)
            {
                var key = (total.AccountId, total.Currency);
                totals[key] = totals.TryGetValue(key, out var prior) ? total with
                {
                    NativeDebit = prior.NativeDebit + total.NativeDebit,
                    NativeCredit = prior.NativeCredit + total.NativeCredit,
                    BookDebit = prior.BookDebit + total.BookDebit,
                    BookCredit = prior.BookCredit + total.BookCredit
                } : total;
            }
            if (batch.LastJournal is null)
                return totals.Values.ToArray();
            instant = batch.LastInstant;
            journal = batch.LastJournal;
        }
    }

    internal static async Task<ReportBatch> BatchAsync(AlizepDbContext db, Guid organisationId, TimeZoneInfo timeZone,
        DateOnly date, long revision, DateTimeOffset? instant, Guid? journal, CancellationToken ct)
    {
        var candidates = await db.Database.SqlQuery<Candidate>($"""
                SELECT v."Id", v."EffectiveAt", v."JournalId" FROM "JournalVersions" AS v
                WHERE v."OrganisationId" = {organisationId} AND v."Revision" <= {revision}
                    AND v."EffectiveAt" >= (({date}::date - 1)::timestamp AT TIME ZONE 'UTC')
                    AND v."EffectiveAt" < (({date}::date + 2)::timestamp AT TIME ZONE 'UTC')
                    AND ({instant}::timestamptz IS NULL
                        OR (v."EffectiveAt", v."JournalId") > ({instant}::timestamptz, {journal}::uuid))
                    AND v."Kind" <> 'void'
                    AND NOT EXISTS (
                        SELECT 1 FROM "JournalVersions" AS newer
                        WHERE newer."OrganisationId" = v."OrganisationId" AND newer."JournalId" = v."JournalId"
                            AND newer."Revision" > v."Revision" AND newer."Revision" <= {revision}
                    )
                ORDER BY v."EffectiveAt", v."JournalId"
                LIMIT {BatchSize}
                """).ToArrayAsync(ct);
            // Use one set of time-zone rules for both completed days and bucketing around offset transitions.
            var versions = candidates.Where(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.EffectiveAt, timeZone).DateTime) == date)
                .Select(x => x.Id).ToArray();
        var rows = versions.Length == 0 ? [] : await AggregateAsync(db, organisationId, revision, versions, ct);
        var next = candidates.Length == BatchSize ? candidates[^1] : null;
        return new(rows, next?.EffectiveAt, next?.JournalId);
    }

    private static Task<DailyMovementTotal[]> AggregateAsync(AlizepDbContext db, Guid organisationId, long revision,
        Guid[] versions, CancellationToken ct) =>
        db.Database.SqlQuery<DailyMovementTotal>($"""
            SELECT e."AccountId", e."Currency",
                sum(greatest(e."Native", 0)) AS "NativeDebit", sum(greatest(-e."Native", 0)) AS "NativeCredit",
                sum(greatest(e."Book", 0)) AS "BookDebit", sum(greatest(-e."Book", 0)) AS "BookCredit"
            FROM "JournalVersions" AS v
            JOIN LATERAL (
                SELECT a."Id" FROM "PublishedValuations" AS a
                WHERE a."OrganisationId" = v."OrganisationId" AND a."VersionId" = v."Id" AND a."Revision" <= {revision}
                ORDER BY a."Revision" DESC
                LIMIT 1
            ) AS valuation ON true
            JOIN "JournalEntries" AS e
                ON e."OrganisationId" = v."OrganisationId" AND e."ValuationId" = valuation."Id"
            WHERE v."OrganisationId" = {organisationId} AND v."Id" = ANY({versions})
            GROUP BY e."AccountId", e."Currency"
            """).ToArrayAsync(ct);

    private sealed record Candidate(Guid Id, DateTimeOffset EffectiveAt, Guid JournalId);
}
