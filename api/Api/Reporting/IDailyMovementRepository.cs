namespace Api.Reporting;

public sealed record DailyMovementTotal(Guid AccountId, string Currency, decimal NativeDebit, decimal NativeCredit,
    decimal BookDebit, decimal BookCredit);

public sealed record MovementClassification(string Classification, bool IsFx, decimal BookNet);
public sealed record ClassifiedDay(DailyMovementReport Report, MovementClassification[] Movements);

public interface IDailyMovementRepository
{
    Task<MovementClassification[]> AllTimeAsync(Guid org, long revision, CancellationToken ct);
    Task<MovementClassification[]> ClassifyAsync(Guid org, Guid reportId, CancellationToken ct);
    Task<ClassifiedDay[]?> CompleteMonthAsync(Guid org, DateOnly first, long current, long? revision, CancellationToken ct);
    Task<DailyMovementReport?> FindAsync(Guid org, DateOnly date, long revision, Guid? publicationId, CancellationToken ct);
    Task<DailyMovementRow[]?> PageAsync(Guid org, Guid reportId, Guid? after, int take, CancellationToken ct);
    Task<DateTimeOffset?> RecordedAtAsync(Guid org, long revision, CancellationToken ct);
    Task<DailyMovementTotal[]> ReadAsync(Guid organisationId, TimeZoneInfo timeZone, DateOnly date, long revision, CancellationToken ct);
    void Publish(DailyMovementReport report, DailyMovementRow[] rows);
}
