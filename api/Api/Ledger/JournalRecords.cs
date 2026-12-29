namespace Api.Ledger;

public sealed class JournalGroup
{
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required long Revision { get; init; }
    public required string Reference { get; init; }
    public string? Description { get; init; }
    public string? Source { get; init; }
    public string? ExternalId { get; init; }
}

public sealed class LedgerJournal
{
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid GroupId { get; init; }
    public required long Sequence { get; init; }
    public string? Source { get; init; }
    public string? ExternalId { get; init; }
}

public sealed class JournalVersion
{
    public Guid? SupersedesId { get; init; }
    public string? Reason { get; init; }
    public Guid? RefundOf { get; init; }
    public int? FeeIndex { get; init; }
    public decimal? RefundAmount { get; init; }
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid JournalId { get; init; }
    public required long Revision { get; init; }
    public required DateTimeOffset EffectiveAt { get; init; }
    public required string Kind { get; init; }
    public required string Facts { get; init; }
}

public sealed class ValuationBatch
{
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required long SourceRevision { get; init; }
    public long? PublishedRevision { get; set; }
}

public sealed class JournalValuation
{
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid VersionId { get; init; }
    public required long? Revision { get; init; }
    public Guid? BatchId { get; init; }
    public int PolicyVersion { get; init; } = 1;
}

public sealed class JournalEntry
{
    public required Guid OrganisationId { get; init; }
    public required Guid ValuationId { get; init; }
    public required int Ordinal { get; init; }
    public required Guid AccountId { get; init; }
    public required string Currency { get; init; }
    public required decimal Native { get; init; }
    public required decimal Book { get; init; }
    public required decimal Economic { get; init; }
    public Guid? RatePointId { get; init; }
    public Guid? ProposedRateId { get; init; }
    public string? StatementReference { get; init; }
}
