using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Reporting;

internal sealed record DailyMovementTotal(Guid AccountId, string Currency, decimal NativeDebit, decimal NativeCredit,
    decimal BookDebit, decimal BookCredit);

internal static class DailyMovementSource
{
    public static async Task<DailyMovementTotal[]> ReadAsync(AlizepDbContext db, Guid organisationId, TimeZoneInfo timeZone,
        DateOnly date, long revision, CancellationToken ct)
    {
        var candidates = await db.Database.SqlQuery<Candidate>($"""
            SELECT v."Id", v."EffectiveAt" FROM "JournalVersions" AS v
            WHERE v."OrganisationId" = {organisationId} AND v."Revision" <= {revision}
                AND v."EffectiveAt" >= (({date}::date - 1)::timestamp AT TIME ZONE 'UTC')
                AND v."EffectiveAt" < (({date}::date + 2)::timestamp AT TIME ZONE 'UTC')
                AND v."Kind" <> 'void'
                AND NOT EXISTS (
                    SELECT 1 FROM "JournalVersions" AS newer
                    WHERE newer."OrganisationId" = v."OrganisationId" AND newer."JournalId" = v."JournalId"
                        AND newer."Revision" > v."Revision" AND newer."Revision" <= {revision}
                )
            """).ToArrayAsync(ct);
        // Use the workspace's .NET time-zone rules for both accepted aliases and local dates around offset transitions.
        var versions = candidates.Where(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.EffectiveAt, timeZone).DateTime) == date)
            .Select(x => x.Id).ToArray();
        if (versions.Length == 0)
            return [];

        return await db.Database.SqlQuery<DailyMovementTotal>($"""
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
    }

    private sealed record Candidate(Guid Id, DateTimeOffset EffectiveAt);
}
