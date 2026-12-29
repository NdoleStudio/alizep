using System.Data;
using Api.Ledger;
using Api.Reporting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Api.Data;

internal sealed class PostgresLedgerStore(AlizepDbContext db) : ILedgerStore
{
    public async Task<ILedgerTransaction> BeginSnapshotAsync(CancellationToken ct) =>
        new Transaction(db, await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct), false);

    public async Task<ILedgerTransaction> BeginWriteAsync(string clerkOrganisationId, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var lockKey = "organisation:" + clerkOrganisationId;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
            return new Transaction(db, transaction, true);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public Task<bool> IsActiveAsync(Guid organisationId, string clerkOrganisationId, CancellationToken ct) =>
        db.Organisations.AnyAsync(x => x.Id == organisationId && x.ClerkOrganisationId == clerkOrganisationId
            && x.DisabledAt == null && !db.ClerkDeletions.Any(d => d.ClerkOrganisationId == clerkOrganisationId), ct);

    public Task<bool> CanWriteAsync(Guid organisationId, Guid keyId, CancellationToken ct) =>
        db.ApiKeys.AnyAsync(x => x.OrganisationId == organisationId && x.Id == keyId
            && x.RevokedAt == null && x.Scopes.Contains("financial:write"), ct);

    public async Task<long> RevisionAsync(Guid organisationId, CancellationToken ct) =>
        await db.LedgerRevisions.Where(x => x.OrganisationId == organisationId).MaxAsync(x => (long?)x.Number, ct) ?? 0;

    public Task<LedgerReceipt?> ReceiptAsync(Guid organisationId, string caller, Guid key, CancellationToken ct) =>
        db.LedgerReceipts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganisationId == organisationId && x.Caller == caller && x.Key == key, ct);

    public void Record(LedgerRevision? revision, LedgerReceipt receipt, AuditEvent audit)
    {
        RecordRevision(db, revision, audit);
        db.LedgerReceipts.Add(receipt);
    }

    internal static void RecordRevision(AlizepDbContext db, LedgerRevision? revision, AuditEvent audit)
    {
        if (revision is not null)
        {
            db.LedgerRevisions.Add(revision);
            // Capture only the final position per wallet after all journal legs have been applied.
            var wallets = db.ChangeTracker.Entries<LedgerAccount>()
                .Where(x => x.State == EntityState.Modified && x.Entity.OrganisationId == revision.OrganisationId
                    && x.Entity.Kind == "wallet" && x.Entity.LastEffectiveAt.HasValue && revision.EffectiveFrom.HasValue)
                .Select(x => x.Entity).ToArray();
            foreach (var wallet in wallets)
                db.WalletCheckpoints.Add(new WalletCheckpoint
                {
                    OrganisationId = wallet.OrganisationId, AccountId = wallet.Id, Revision = revision.Number,
                    Through = wallet.LastEffectiveAt!.Value, Native = wallet.Native!.Value, Book = wallet.Book!.Value
                });
        }
        db.AuditEvents.Add(audit);
    }

    private sealed class Transaction(AlizepDbContext db, IDbContextTransaction transaction, bool write) : ILedgerTransaction
    {
        public async Task CommitAsync(CancellationToken ct)
        {
            if (write)
                await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        public async ValueTask DisposeAsync()
        {
            db.ChangeTracker.Clear();
            await transaction.DisposeAsync();
        }
    }
}
