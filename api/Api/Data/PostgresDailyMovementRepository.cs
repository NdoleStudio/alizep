using Api.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresDailyMovementRepository(AlizepDbContext db) : IDailyMovementRepository
{
    private const int BatchSize = 512;

    public Task<DailyMovementReport?> FindAsync(Guid org, DateOnly date, long revision, Guid? publicationId, CancellationToken ct)
    {
        var snapshots = db.DailyMovementReports.AsNoTracking()
            .Where(x => x.OrganisationId == org && x.Date == date && x.SourceRevision <= revision);
        if (publicationId is { } exact)
            snapshots = snapshots.Where(x => x.Id == exact);
        return snapshots.OrderByDescending(x => x.SourceRevision).FirstOrDefaultAsync(ct);
    }

    public async Task<DailyMovementRow[]?> PageAsync(Guid org, Guid reportId, Guid? after, int take, CancellationToken ct)
    {
        var query = db.DailyMovementRows.AsNoTracking().Where(x => x.OrganisationId == org && x.ReportId == reportId);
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
        Candidate? last = null;
        while (true)
        {
            var candidates = await db.Database.SqlQuery<Candidate>($"""
                SELECT v."Id", v."EffectiveAt", v."JournalId" FROM "JournalVersions" AS v
                WHERE v."OrganisationId" = {organisationId} AND v."Revision" <= {revision}
                    AND v."EffectiveAt" >= (({date}::date - 1)::timestamp AT TIME ZONE 'UTC')
                    AND v."EffectiveAt" < (({date}::date + 2)::timestamp AT TIME ZONE 'UTC')
                    AND ({last?.EffectiveAt}::timestamptz IS NULL
                        OR (v."EffectiveAt", v."JournalId") > ({last?.EffectiveAt}::timestamptz, {last?.JournalId}::uuid))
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
            if (versions.Length > 0)
            {
                foreach (var total in await AggregateAsync(db, organisationId, revision, versions, ct))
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
            }
            if (candidates.Length < BatchSize)
                return totals.Values.ToArray();
            last = candidates[^1];
        }
    }

    private static Task<DailyMovementTotal[]> AggregateAsync(AlizepDbContext db, Guid organisationId, long revision,
        Guid[] versions, CancellationToken ct) =>
        db.Database.SqlQuery<DailyMovementTotal>($"""
            SELECT e."AccountId", e."Currency",
                sum(greatest(e."Native", 0)) AS "NativeDebit", sum(greatest(-e."Native", 0)) AS "NativeCredit",
                sum(greatest(e."Book", 0)) AS "BookDebit", sum(greatest(-e."Book", 0)) AS "BookCredit"
            FROM "JournalVersions" AS v
            JOIN LATERAL (
                SELECT a."Id" FROM "JournalValuations" AS a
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
