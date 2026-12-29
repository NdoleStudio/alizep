namespace Api.Reporting;

public sealed class ReportJob
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid OrganisationId { get; init; }
    public required DateOnly Date { get; init; }
    public required long SourceRevision { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string Actor { get; init; }
    public string State { get; set; } = "queued";
    public int Chunk { get; set; }
    public int Attempts { get; set; }
    public long Dispatch { get; set; }
    public required DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? LastInstant { get; set; }
    public Guid? LastJournal { get; set; }
    public Guid? PublicationId { get; set; }
    public bool CleanupPending { get; set; }
    public string? Failure { get; set; }
}

public sealed class ReportSubtotal
{
    public required Guid OrganisationId { get; init; }
    public required Guid JobId { get; init; }
    public required Guid AccountId { get; init; }
    public required string Currency { get; init; }
    public decimal NativeDebit { get; set; }
    public decimal NativeCredit { get; set; }
    public decimal BookDebit { get; set; }
    public decimal BookCredit { get; set; }
}

public sealed record ReportDelivery(Guid OrganisationId, Guid JobId, int Chunk, long Dispatch, bool Correction = false);
public sealed record ReportBatch(DailyMovementTotal[] Rows, DateTimeOffset? LastInstant, Guid? LastJournal);

public interface IReportQueue
{
    bool Enabled { get; }
    Task EnqueueAsync(ReportDelivery task, CancellationToken ct);
}

public interface IReportJobRepository
{
    void Add(ReportJob job);
    Task<ReportJob?> FindAsync(Guid org, Guid id, CancellationToken ct);
    Task<ReportJob?> LatestAsync(Guid org, DateOnly date, long revision, CancellationToken ct);
    Task<MonthCoverage> MonthAsync(Guid org, DateOnly first, DateOnly last, long revision, CancellationToken ct);
    Task<bool> ExistsAsync(Guid org, DateOnly date, long revision, CancellationToken ct);
    Task<ReportDelivery?> ReserveAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct);
    Task RecordDispatchFailureAsync(ReportDelivery delivery, CancellationToken ct);
    Task<ReportJob?> ClaimAsync(ReportDelivery delivery, DateTimeOffset now, CancellationToken ct);
    Task<ReportDelivery[]> DueAsync(DateTimeOffset now, CancellationToken ct);
    Task PruneSupersededAsync(CancellationToken ct);
    Task<ReportBatch> ComputeAsync(ReportJob job, TimeZoneInfo zone, CancellationToken ct);
    Task<bool> ApplyAsync(ReportDelivery delivery, ReportBatch batch, DateTimeOffset now, CancellationToken ct);
    Task<bool> ResumeAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct);
}

public sealed record MonthCoverage(DateOnly[] Published, ReportJob[] Jobs);
