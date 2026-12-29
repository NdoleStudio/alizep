namespace Api.Ledger;

public interface IRateRepository
{
    Task<RatePoint[]?> PageAsync(Guid org, long revision, string? currency, Guid? after, int take, CancellationToken ct);
    Task<RatePoint?> QuoteAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct);
    Task<RatePoint?> VersionAtAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct);
    Task<DateTimeOffset?> NextAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct);
    Task<decimal?> BeforeAsync(Guid org, long revision, string currency, DateTimeOffset at, CancellationToken ct);
    Task<JournalVersion[]> DependenciesAsync(Guid org, long revision, string currency, DateTimeOffset start,
        DateTimeOffset? until, int limit, CancellationToken ct);
    Task<Guid[]> WalletsAsync(Guid org, string currency, CancellationToken ct);
    void Add(RatePoint point);
}
