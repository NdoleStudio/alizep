namespace Api.Ledger;

public sealed record PublishedJournal(LedgerJournal Journal, JournalVersion Version, JournalValuation Valuation,
    JournalEntry[] Entries);

public interface IJournalRepository
{
    Task<JournalGroupItem[]?> ListGroupsAsync(Guid org, long revision, string? reference, string? search,
        string? order, Guid? after, int take, CancellationToken ct);
    Task<JournalGroup?> FindGroupAsync(Guid org, Guid id, CancellationToken ct);
    Task<Guid[]> GroupJournalIdsAsync(Guid org, Guid groupId, long revision, CancellationToken ct);
    Task<PublishedJournal?> ReadAsync(Guid org, Guid id, long revision, CancellationToken ct);
    Task<JournalVersion?> OriginalAsync(Guid org, Guid groupId, Guid journalId, long revision, CancellationToken ct);
    Task<decimal> RefundedAsync(Guid org, Guid original, int? feeIndex, long revision, CancellationToken ct);
    Task<bool> GroupExistsAsync(Guid org, string source, string externalId, CancellationToken ct);
    Task<HashSet<(string? Source, string? ExternalId)>> ExistingAsync(Guid org, string?[] sources, string?[] externalIds, CancellationToken ct);
    Task<long> LastSequenceAsync(Guid org, CancellationToken ct);
    void AddGroup(JournalGroup group);
    void AddJournal(LedgerJournal journal);
    void Append(LedgerJournal journal, JournalVersion version, JournalValuation valuation, JournalEntry[] entries);
}

public interface IPostingRepository
{
    Task<Dictionary<Guid, LedgerAccount>> AccountsAsync(Guid org, Guid[] ids, CancellationToken ct);
    Task<Dictionary<string, Guid>> SystemAccountsAsync(Guid org, CancellationToken ct);
    Task<RatePoint?> QuoteAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct);
    void SavePosition(LedgerAccount wallet);
}
