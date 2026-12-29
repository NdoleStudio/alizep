using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresRateRepository(AlizepDbContext db) : IRateRepository
{
    private IQueryable<RatePoint> Versions(Guid org, long revision) =>
        db.RatePoints.AsNoTracking().Where(x => x.OrganisationId == org && x.Revision <= revision
            && !db.RatePoints.Any(next => next.OrganisationId == org
                && next.PreviousId == x.Id && next.Revision <= revision));

    private IQueryable<RatePoint> Active(Guid org, long revision, string currency) =>
        Versions(org, revision).Where(x => x.Currency == currency && x.Rate != null);

    public async Task<RatePoint[]?> PageAsync(Guid org, long revision, string? currency, Guid? after, int take, CancellationToken ct)
    {
        var rates = Versions(org, revision).Where(x => x.Rate != null);
        if (currency is not null)
            rates = rates.Where(x => x.Currency == currency);
        if (after is { } cursor)
        {
            var last = await rates.SingleOrDefaultAsync(x => x.Id == cursor, ct);
            if (last is null)
                return null;
            rates = rates.Where(x => x.EffectiveFrom > last.EffectiveFrom ||
                x.EffectiveFrom == last.EffectiveFrom && x.Id.CompareTo(cursor) > 0);
        }
        return await rates.OrderBy(x => x.EffectiveFrom).ThenBy(x => x.Id).Take(take).ToArrayAsync(ct);
    }

    public Task<RatePoint?> QuoteAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct) =>
        Active(org, revision, currency).Where(x => x.EffectiveFrom <= at)
            .OrderByDescending(x => x.EffectiveFrom).FirstOrDefaultAsync(ct);

    public Task<RatePoint?> VersionAtAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct) =>
        Versions(org, revision).SingleOrDefaultAsync(x => x.Currency == currency && x.EffectiveFrom == at, ct);

    public Task<DateTimeOffset?> NextAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct) =>
        Active(org, revision, currency).Where(x => x.EffectiveFrom > at).MinAsync(x => (DateTimeOffset?)x.EffectiveFrom, ct);

    public Task<decimal?> BeforeAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct) =>
        Active(org, revision, currency).Where(x => x.EffectiveFrom < at)
            .OrderByDescending(x => x.EffectiveFrom).Select(x => x.Rate).FirstOrDefaultAsync(ct);

    public Task<JournalVersion[]> DependenciesAsync(Guid org, long revision, string currency, DateTimeOffset start,
        DateTimeOffset? until, int limit, CancellationToken ct) =>
        (from entry in db.JournalEntries
         join rate in db.RatePoints on new { entry.OrganisationId, Id = entry.RatePointId ?? entry.ProposedRateId }
             equals new { rate.OrganisationId, Id = (Guid?)rate.Id }
         join valuation in db.PublishedValuations on new { entry.OrganisationId, Id = entry.ValuationId }
             equals new { valuation.OrganisationId, valuation.Id }
         join version in db.JournalVersions on new { valuation.OrganisationId, Id = valuation.VersionId }
             equals new { version.OrganisationId, version.Id }
         where entry.OrganisationId == org && rate.Currency == currency && version.EffectiveAt >= start
             && (until == null || version.EffectiveAt < until)
             && version.Kind != "void" && version.Revision <= revision && valuation.Revision <= revision
             && !db.JournalVersions.Any(n => n.OrganisationId == org && n.JournalId == version.JournalId
                 && n.Revision > version.Revision && n.Revision <= revision)
             && !db.PublishedValuations.Any(n => n.OrganisationId == org && n.VersionId == valuation.VersionId
                 && n.Revision > valuation.Revision && n.Revision <= revision)
         select version).AsNoTracking().Distinct().Take(limit).ToArrayAsync(ct);

    public void Add(RatePoint point) => db.RatePoints.Add(point);

    public Task<Guid[]> WalletsAsync(Guid org, string currency, CancellationToken ct) =>
        db.LedgerAccounts.Where(x => x.OrganisationId == org && x.Kind == "wallet" && x.Currency == currency)
            .Select(x => x.Id).ToArrayAsync(ct);
}
