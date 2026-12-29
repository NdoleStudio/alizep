namespace Api.Ledger;

public sealed class LedgerAccount
{
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Code { get; init; }
    public required string Name { get; init; }
    public Guid? ParentId { get; init; }
    public required string Classification { get; init; }
    public required string Kind { get; init; }
    public string? Role { get; init; }
    public string? Currency { get; init; }
    public bool Archived { get; set; }
    public decimal? Native { get; private set; }
    public decimal? Book { get; private set; }
    public DateTimeOffset? LastEffectiveAt { get; private set; }

    public void RestorePosition(WalletPosition position, DateTimeOffset? effectiveAt)
    {
        SetPosition(position);
        LastEffectiveAt = effectiveAt;
    }

    public void SetPosition(WalletPosition position, DateTimeOffset? effectiveAt = null)
    {
        if (Kind != "wallet")
            throw new InvalidOperationException("Only a wallet has a monetary position.");
        Native = position.Native;
        Book = position.Book;
        if (effectiveAt is not null)
            LastEffectiveAt = effectiveAt;
    }
}

public sealed class LedgerRevision
{
    public required Guid OrganisationId { get; init; }
    public required long Number { get; init; }
    public required DateTimeOffset RecordedAt { get; init; }
    public required string ActorId { get; init; }
    public required string Operation { get; init; }
    public required Guid[] ChangedIds { get; init; }
    public DateTimeOffset? EffectiveFrom { get; init; }
}

public sealed class LedgerReceipt
{
    public required Guid OrganisationId { get; init; }
    public required string Caller { get; init; }
    public required Guid Key { get; init; }
    public required string Operation { get; init; }
    public required byte[] Fingerprint { get; init; }
    public required int Status { get; init; }
    public required string Response { get; init; }
    public string? Location { get; init; }
}

// Versions form a chain at one effective instant. A null quote retires the previous version.
public sealed class RatePoint
{
    public required Guid OrganisationId { get; init; }
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Currency { get; init; }
    public required DateTimeOffset EffectiveFrom { get; init; }
    public required long Revision { get; init; }
    public Guid? PreviousId { get; init; }
    public required decimal? Rate { get; init; }
}
