namespace Api.Ledger;

internal sealed record ReplayEvent(Guid JournalId, Guid VersionId, long Version, long Sequence,
    DateTimeOffset EffectiveAt, string Kind, string Facts);
internal sealed record ReplayMovement(Guid AccountId, decimal Native, decimal Book);
internal sealed record ReplayLine(Guid VersionId, int PolicyVersion, int Ordinal, Guid AccountId, string Currency,
    decimal Native, decimal Book, decimal Economic, Guid? RatePointId, string? StatementReference);

internal interface IReplayRepository
{
    Task<ReplayEvent[]> AffectedAsync(Guid org, long revision, DateTimeOffset start, Guid[] wallets, int limit, CancellationToken ct);
    Task<Dictionary<Guid, DateTimeOffset?>> LastBeforeAsync(Guid org, long revision, Guid[] wallets, DateTimeOffset start, CancellationToken ct);
    Task<ReplayEvent[]> RefundsAsync(Guid org, long revision, Guid original, CancellationToken ct);
    Task<ReplayLine[]> PreviousLinesAsync(Guid org, long revision, Guid[] versions, CancellationToken ct);
    void AddVersion(JournalVersion version);
    void AddValuation(JournalValuation valuation, JournalEntry[] entries);
}
