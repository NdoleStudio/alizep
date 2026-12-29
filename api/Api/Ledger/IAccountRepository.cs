namespace Api.Ledger;

public sealed record CurrentWallet(Guid Id, string Currency, decimal Native, decimal Book);

public interface IAccountRepository
{
    Task<CurrentWallet[]> WalletsAsync(Guid org, Guid? after, int take, CancellationToken ct);
    Task<LedgerAccount[]?> PageAsync(Guid org, Guid? after, int take, CancellationToken ct);
    Task<LedgerAccount?> FindAsync(Guid org, Guid id, CancellationToken ct);
    Task<bool> HasAccountsAsync(Guid org, CancellationToken ct);
    Task<bool> HasCodeAsync(Guid org, string code, CancellationToken ct);
    Task<bool> HasActiveChildrenAsync(Guid org, Guid parent, CancellationToken ct);
    void AddAccounts(IEnumerable<LedgerAccount> accounts);
    void SetArchived(LedgerAccount account, bool archived);
}
