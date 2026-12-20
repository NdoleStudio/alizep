using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Reporting;

internal sealed record DailyMovementTotal(Guid AccountId, string Currency, decimal NativeDebit, decimal NativeCredit,
    decimal BookDebit, decimal BookCredit);

internal static class DailyMovementSource
{
    public static Task<DailyMovementTotal[]> ReadAsync(AlizepDbContext db, Guid organisationId, string timeZone,
        DateOnly date, long revision, CancellationToken ct) =>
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
            WHERE v."OrganisationId" = {organisationId} AND v."Revision" <= {revision}
                -- Keep an indexed UTC candidate range; the local-date predicate handles skipped and repeated times.
                AND v."EffectiveAt" >= (({date}::date - 1)::timestamp AT TIME ZONE 'UTC')
                AND v."EffectiveAt" < (({date}::date + 2)::timestamp AT TIME ZONE 'UTC')
                AND (v."EffectiveAt" AT TIME ZONE {timeZone})::date = {date}
                AND v."Kind" <> 'void'
                AND NOT EXISTS (
                    SELECT 1 FROM "JournalVersions" AS newer
                    WHERE newer."OrganisationId" = v."OrganisationId" AND newer."JournalId" = v."JournalId"
                        AND newer."Revision" > v."Revision" AND newer."Revision" <= {revision}
                )
            GROUP BY e."AccountId", e."Currency"
            """).ToArrayAsync(ct);
}
