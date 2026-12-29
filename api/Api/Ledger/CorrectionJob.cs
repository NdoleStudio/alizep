using Api.Reporting;

namespace Api.Ledger;

public sealed class CorrectionJob
{
    public required Guid OrganisationId { get; init; }
    public required Guid Id { get; init; }
    public required string Actor { get; init; }
    public bool RatePreview { get; init; }
    public required long SourceRevision { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset DueAt { get; set; }
    public required string Progress { get; set; }
    public string State { get; set; } = "queued";
    public int Chunk { get; set; }
    public int Attempts { get; set; }
    public long Dispatch { get; set; }
    public int Evaluated { get; set; }
    public string? Failure { get; set; }
}

internal sealed record ReplayProgress(DateTimeOffset Start, Dictionary<Guid, JournalVersion> Versions,
    Dictionary<Guid, HashSet<Guid>> Allowed, Dictionary<Guid, long> Sequences, HashSet<Guid> Wallets,
    HashSet<Guid> Changed)
{
    public DateTimeOffset? Last { get; set; }
    public long LastSequence { get; set; }
    public Dictionary<Guid, ReplayBalance> Balances { get; init; } = [];
    public List<ReplayPrice> Initial { get; init; } = [];
    public JournalGroup? NewGroup { get; set; }
    public LedgerJournal[] Insertions { get; init; } = [];
    public CorrectionReplay.ScheduleChange? Schedule { get; init; }
    public RatePreviewResponse? Preview { get; set; }
    public decimal ProfitDelta { get; set; }
    public decimal FxDelta { get; set; }
}

internal sealed record ReplayBalance(decimal Native, decimal Book, DateTimeOffset? Last);
internal sealed record ReplayPrice(JournalValuation Valuation, JournalEntry[] Entries);
internal sealed record ReplayChunk(ReplayProgress Progress, List<ReplayPrice> Staged, int Count, bool Complete);

internal interface ICorrectionJobRepository
{
    void Add(CorrectionJob job);
    Task<CorrectionJob?> FindAsync(Guid org, Guid id, CancellationToken ct);
    Task<ReportDelivery[]> DueAsync(DateTimeOffset now, CancellationToken ct);
    Task PruneAsync(CancellationToken ct);
    Task<ReportDelivery?> ReserveAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct);
    Task RecordFailureAsync(ReportDelivery delivery, CancellationToken ct);
    Task<CorrectionJob?> ClaimAsync(ReportDelivery delivery, DateTimeOffset now, CancellationToken ct);
    Task<ReplayEvent[]> NextAsync(CorrectionJob job, ReplayProgress progress, int take, CancellationToken ct);
    Task<WalletPosition> BeforeAsync(Guid org, Guid wallet, long revision, DateTimeOffset at, long sequence, CancellationToken ct);
    Task<bool> ApplyAsync(CorrectionJob job, ReplayChunk? chunk, string? failure, CancellationToken ct);
    Task<bool> ResumeAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct);
    Task<RatePoint?> ConfirmRateAsync(Guid org, Guid id, string actor, long revision, DateTimeOffset now, CancellationToken ct);
}
