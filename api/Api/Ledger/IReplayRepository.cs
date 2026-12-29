namespace Api.Ledger;

internal sealed record ReplayEvent(Guid JournalId, Guid VersionId, long Version, long Sequence,
    DateTimeOffset EffectiveAt, string Kind, string Facts);
internal sealed record ReplayMovement(Guid AccountId, decimal Native, decimal Book);

internal interface IReplayRepository
{
    Task<ReplayEvent[]> AffectedAsync(Guid org, long revision, DateTimeOffset start, Guid[] wallets, int limit, CancellationToken ct);
    Task<Dictionary<Guid, DateTimeOffset?>> LastBeforeAsync(Guid org, long revision, Guid[] wallets, DateTimeOffset start, CancellationToken ct);
    Task<ReplayEvent[]> RefundsAsync(Guid org, long revision, Guid original, CancellationToken ct);
    Task<ReplayMovement[]> PreviousMovementsAsync(Guid org, long revision, Guid[] journals, CancellationToken ct);
    void AddVersion(JournalVersion version);
    void AddValuation(JournalValuation valuation, JournalEntry[] entries);
}
