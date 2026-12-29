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

    private sealed record PriorActivity(Guid Wallet, DateTimeOffset? Last);

    public Task<Dictionary<Guid, DateTimeOffset?>> LastBeforeAsync(Guid org, long revision, Guid[] wallets,
        DateTimeOffset start, CancellationToken ct) =>
        db.Database.SqlQuery<PriorActivity>($"""
            SELECT wallet AS "Wallet", greatest(
                (SELECT v."EffectiveAt" FROM "JournalVersions" v
                 WHERE v."OrganisationId" = {org} AND v."Revision" <= {revision} AND v."EffectiveAt" < {start}
                   AND v."Kind" <> 'void' AND v."Facts"->>'walletId' = wallet::text
                   AND NOT EXISTS (SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = {org}
                       AND n."JournalId" = v."JournalId" AND n."Revision" > v."Revision" AND n."Revision" <= {revision})
                 ORDER BY v."EffectiveAt" DESC LIMIT 1),
                (SELECT v."EffectiveAt" FROM "JournalVersions" v
                 WHERE v."OrganisationId" = {org} AND v."Revision" <= {revision} AND v."EffectiveAt" < {start}
                   AND v."Kind" <> 'void' AND v."Facts"->>'destinationWalletId' = wallet::text
                   AND NOT EXISTS (SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = {org}
                       AND n."JournalId" = v."JournalId" AND n."Revision" > v."Revision" AND n."Revision" <= {revision})
                 ORDER BY v."EffectiveAt" DESC LIMIT 1)
            ) AS "Last" FROM unnest({wallets}::uuid[]) AS w(wallet)
            """).ToDictionaryAsync(x => x.Wallet, x => x.Last, ct);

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

    public Task<ReplayLine[]> PreviousLinesAsync(Guid org, long revision, Guid[] versions, CancellationToken ct)
    {
        var valuations = db.PublishedValuations.Where(x => x.OrganisationId == org && x.Revision <= revision);
        return (from entry in db.JournalEntries
                join valuation in valuations on entry.ValuationId equals valuation.Id
                where entry.OrganisationId == org && versions.Contains(valuation.VersionId)
                    && !valuations.Any(n => n.VersionId == valuation.VersionId && n.Revision > valuation.Revision)
                orderby valuation.VersionId, entry.Ordinal
                select new ReplayLine(valuation.VersionId, valuation.PolicyVersion, entry.Ordinal, entry.AccountId,
                    entry.Currency, entry.Native, entry.Book, entry.Economic, entry.RatePointId ?? entry.ProposedRateId, entry.StatementReference))
            .ToArrayAsync(ct);
    }

    public void AddVersion(JournalVersion version) => db.JournalVersions.Add(version);

    public void AddValuation(JournalValuation valuation, JournalEntry[] entries)
    {
        db.JournalValuations.Add(valuation);
        db.JournalEntries.AddRange(entries);
    }
}
