using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresReplayRepository(AlizepDbContext db) : IReplayRepository
{
    public Task<ReplayEvent[]> AffectedAsync(Guid org, long revision, DateTimeOffset start, Guid[] wallets,
        int limit, CancellationToken ct)
    {
        var ids = wallets.Select(x => x.ToString()).ToArray();
        // A fully deducted collection has no wallet entry, but still affects opening eligibility.
        return db.Database.SqlQuery<ReplayEvent>($"""
            SELECT v."JournalId", v."Id" AS "VersionId", v."Revision" AS "Version", j."Sequence",
                   v."EffectiveAt", v."Kind", v."Facts"::text AS "Facts"
            FROM "JournalVersions" v JOIN "Journals" j
              ON j."OrganisationId" = v."OrganisationId" AND j."Id" = v."JournalId"
            WHERE v."OrganisationId" = {org} AND v."Revision" <= {revision} AND v."EffectiveAt" >= {start}
              AND v."Kind" <> 'void'
              AND (v."Facts"->>'walletId' = ANY({ids}) OR v."Facts"->>'destinationWalletId' = ANY({ids}))
              AND NOT EXISTS (SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = {org}
                  AND n."JournalId" = v."JournalId" AND n."Revision" > v."Revision" AND n."Revision" <= {revision})
            ORDER BY v."EffectiveAt", j."Sequence" LIMIT {limit}
            """).ToArrayAsync(ct);
    }

    public Task<DateTimeOffset?> LastBeforeAsync(Guid org, long revision, Guid wallet, DateTimeOffset start, CancellationToken ct) =>
        db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT max(v."EffectiveAt") AS "Value" FROM "JournalVersions" v
            WHERE v."OrganisationId" = {org} AND v."Revision" <= {revision} AND v."EffectiveAt" < {start}
              AND v."Kind" <> 'void'
              AND (v."Facts"->>'walletId' = {wallet.ToString()} OR v."Facts"->>'destinationWalletId' = {wallet.ToString()})
              AND NOT EXISTS (SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = {org}
                  AND n."JournalId" = v."JournalId" AND n."Revision" > v."Revision" AND n."Revision" <= {revision})
            """).SingleAsync(ct);

    public Task<ReplayEvent[]> RefundsAsync(Guid org, long revision, Guid original, CancellationToken ct)
    {
        var history = db.JournalVersions.Where(x => x.OrganisationId == org && x.Revision <= revision);
        return (from x in history
                join journal in db.Journals on x.JournalId equals journal.Id
                where journal.OrganisationId == org && x.RefundOf == original
                    && !history.Any(n => n.JournalId == x.JournalId && n.Revision > x.Revision)
                select new ReplayEvent(x.JournalId, x.Id, x.Revision, journal.Sequence, x.EffectiveAt, x.Kind, x.Facts))
            .Take(1001).ToArrayAsync(ct);
    }

    public Task<Guid[]> PreviousAccountsAsync(Guid org, long revision, Guid[] journals, CancellationToken ct)
    {
        var versions = db.JournalVersions.Where(x => x.OrganisationId == org && x.Revision <= revision);
        var valuations = db.JournalValuations.Where(x => x.OrganisationId == org && x.Revision <= revision);
        return (from entry in db.JournalEntries
                join valuation in valuations on entry.ValuationId equals valuation.Id
                join version in versions on valuation.VersionId equals version.Id
                where entry.OrganisationId == org && journals.Contains(version.JournalId)
                    && !versions.Any(n => n.JournalId == version.JournalId && n.Revision > version.Revision)
                    && !valuations.Any(n => n.VersionId == version.Id && n.Revision > valuation.Revision)
                select entry.AccountId).Distinct().ToArrayAsync(ct);
    }

    public void AddVersion(JournalVersion version) => db.JournalVersions.Add(version);

    public void AddValuation(JournalValuation valuation, JournalEntry[] entries)
    {
        db.JournalValuations.Add(valuation);
        db.JournalEntries.AddRange(entries);
    }
}
