using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.Data;

internal sealed class PostgresOrganisationRepository(AlizepDbContext db) : IOrganisationRepository
{
    public Task<Organisation?> FindAsync(Guid id, CancellationToken ct) =>
        db.Organisations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);

    public async Task<AuditEvent[]?> AuditAsync(Guid organisationId, Guid? after, int take, CancellationToken ct)
    {
        var rows = db.AuditEvents.AsNoTracking().Where(x => x.OrganisationId == organisationId);
        if (after is { } cursor)
        {
            var boundary = await rows.SingleOrDefaultAsync(x => x.Id == cursor, ct);
            if (boundary is null) return null;
            rows = rows.Where(x => x.RecordedAt < boundary.RecordedAt ||
                x.RecordedAt == boundary.RecordedAt && x.Id.CompareTo(cursor) < 0);
        }
        return await rows.OrderByDescending(x => x.RecordedAt).ThenByDescending(x => x.Id).Take(take).ToArrayAsync(ct);
    }

    public Task<Organisation?> FindByClerkIdAsync(string clerkId, CancellationToken ct) =>
        db.Organisations.AsNoTracking().SingleOrDefaultAsync(x => x.ClerkOrganisationId == clerkId, ct);

    public Task<bool> DeletedAsync(string clerkId, CancellationToken ct) =>
        db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == clerkId, ct);

    public async Task<T> WithLifecycleLockAsync<T>(string clerkId, Func<Task<T>> action, CancellationToken ct)
    {
        // The session lock spans SaveChanges and recovery from a concurrent insert.
        await db.Database.OpenConnectionAsync(ct);
        var lockKey = "organisation:" + clerkId;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_lock(hashtextextended({lockKey}, 0))", ct);
            return await action();
        }
        finally
        {
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_unlock(hashtextextended({lockKey}, 0))", CancellationToken.None);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
    }

    public async Task<Organisation?> CreateOrGetExistingAsync(Organisation organisation, AuditEvent audit, CancellationToken ct)
    {
        var clerkId = organisation.ClerkOrganisationId;
        var existing = await FindByClerkIdAsync(clerkId, ct);
        if (existing is not null)
            return existing;
        db.Organisations.Add(organisation);
        db.AuditEvents.Add(audit);
        try
        {
            await db.SaveStandaloneAsync(ct);
            return null;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "UX_Organisations_ClerkOrganisationId"
        })
        {
            return await db.Organisations.SingleAsync(x => x.ClerkOrganisationId == clerkId, ct);
        }
    }

    public async Task RecordWebhookAsync(string messageId, string eventType, string? deletedClerkId, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync("receipt:" + messageId, ct);
        if (await db.WebhookReceipts.AnyAsync(x => x.Id == messageId, ct))
            return;
        if (deletedClerkId is { } clerkId)
        {
            await LockAsync("organisation:" + clerkId, ct);
            var organisation = await db.Organisations.SingleOrDefaultAsync(x => x.ClerkOrganisationId == clerkId, ct);
            if (!await DeletedAsync(clerkId, ct))
                db.ClerkDeletions.Add(new ClerkDeletion { ClerkOrganisationId = clerkId, RecordedAt = now });
            if (organisation is not null)
                organisation.DisabledAt ??= now;
        }
        db.WebhookReceipts.Add(new WebhookReceipt { Id = messageId, EventType = eventType, ProcessedAt = now });
        await db.SaveStandaloneAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private Task<int> LockAsync(string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
}
