using Api.Data;

namespace Api.Ledger;

public interface ILedgerTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct);
}

// All repositories in the request share this snapshot or atomic write boundary.
public interface ILedgerStore
{
    Task<ILedgerTransaction> BeginSnapshotAsync(CancellationToken ct);
    Task<ILedgerTransaction> BeginWriteAsync(string clerkOrganisationId, CancellationToken ct);
    Task<bool> IsActiveAsync(Guid organisationId, string clerkOrganisationId, CancellationToken ct);
    Task<bool> CanWriteAsync(Guid organisationId, Guid keyId, CancellationToken ct);
    Task<long> RevisionAsync(Guid organisationId, CancellationToken ct);
    Task<LedgerReceipt?> ReceiptAsync(Guid organisationId, string caller, Guid key, CancellationToken ct);
    void Record(LedgerRevision? revision, LedgerReceipt receipt, AuditEvent audit);
}
