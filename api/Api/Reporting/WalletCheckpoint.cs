namespace Api.Reporting;

public sealed class WalletCheckpoint
{
    public required Guid OrganisationId { get; init; }
    public required Guid AccountId { get; init; }
    public required long Revision { get; init; }
    public required DateTimeOffset Through { get; init; }
    public required decimal Native { get; init; }
    public required decimal Book { get; init; }
}
