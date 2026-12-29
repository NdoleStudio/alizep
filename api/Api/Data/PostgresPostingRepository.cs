using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresPostingRepository(AlizepDbContext db, IRateRepository rates) : IPostingRepository
{
    public Task<Dictionary<Guid, LedgerAccount>> AccountsAsync(Guid org, Guid[] ids, CancellationToken ct) =>
        db.LedgerAccounts.Where(x => x.OrganisationId == org && ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);

    public Task<Dictionary<string, Guid>> SystemAccountsAsync(Guid org, CancellationToken ct) =>
        db.LedgerAccounts.Where(x => x.OrganisationId == org && x.Code.StartsWith("SYS-"))
            .ToDictionaryAsync(x => x.Role!, x => x.Id, ct);

    public Task<RatePoint?> QuoteAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct) =>
        rates.QuoteAsync(org, revision, currency, at, ct);

    public void SavePosition(LedgerAccount wallet)
    {
        if (db.Entry(wallet).State == EntityState.Detached)
            throw new InvalidOperationException("The wallet must belong to the current transaction.");
    }
}
