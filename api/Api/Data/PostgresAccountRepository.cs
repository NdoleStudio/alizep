using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresAccountRepository(AlizepDbContext db) : IAccountRepository
{
    public Task<CurrentWallet[]> WalletsAsync(Guid org, Guid? after, int take, CancellationToken ct)
    {
        var wallets = db.LedgerAccounts.Where(x => x.OrganisationId == org && x.Kind == "wallet" && !x.Archived);
        if (after is { } cursor) wallets = wallets.Where(x => x.Id.CompareTo(cursor) > 0);
        return wallets.OrderBy(x => x.Id).Take(take)
            .Select(x => new CurrentWallet(x.Id, x.Currency!, x.Native!.Value, x.Book!.Value)).ToArrayAsync(ct);
    }

    public async Task<LedgerAccount[]?> PageAsync(Guid org, Guid? after, int take, CancellationToken ct)
    {
        var query = db.LedgerAccounts.AsNoTracking().Where(x => x.OrganisationId == org);
        if (after is { } cursor)
        {
            if (!await query.AnyAsync(x => x.Id == cursor, ct))
                return null;
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }
        return await query.OrderBy(x => x.Id).Take(take).ToArrayAsync(ct);
    }

    public Task<LedgerAccount?> FindAsync(Guid org, Guid id, CancellationToken ct) =>
        db.LedgerAccounts.SingleOrDefaultAsync(x => x.OrganisationId == org && x.Id == id, ct);

    public Task<bool> HasAccountsAsync(Guid org, CancellationToken ct) =>
        db.LedgerAccounts.AnyAsync(x => x.OrganisationId == org, ct);

    public Task<bool> HasCodeAsync(Guid org, string code, CancellationToken ct) =>
        db.LedgerAccounts.AnyAsync(x => x.OrganisationId == org && x.Code == code, ct);

    public Task<bool> HasActiveChildrenAsync(Guid org, Guid parent, CancellationToken ct) =>
        db.LedgerAccounts.AnyAsync(x => x.OrganisationId == org && x.ParentId == parent && !x.Archived, ct);

    public void AddAccounts(IEnumerable<LedgerAccount> accounts) => db.LedgerAccounts.AddRange(accounts);

    public void SetArchived(LedgerAccount account, bool archived) => account.Archived = archived;
}
