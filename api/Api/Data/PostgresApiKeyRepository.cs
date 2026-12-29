using Api.ApiKeys;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresApiKeyRepository(AlizepDbContext db) : IApiKeyRepository
{
    public Task<ApiKeySummary[]> ListAsync(Guid organisationId, CancellationToken ct) =>
        db.ApiKeys.AsNoTracking().Where(x => x.OrganisationId == organisationId)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => new ApiKeySummary(x.Id, x.Name, x.Scopes, x.CreatedAt, x.RevokedAt)).ToArrayAsync(ct);

    public Task<ApiKey?> FindAsync(Guid id, CancellationToken ct) =>
        db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);

    public Task<bool> IsActiveAsync(Guid id, CancellationToken ct) =>
        db.ApiKeys.AnyAsync(x => x.Id == id && x.RevokedAt == null, ct);

    public async Task CreateAsync(ApiKey key, AuditEvent audit, CancellationToken ct)
    {
        db.ApiKeys.Add(key);
        db.AuditEvents.Add(audit);
        await db.SaveStandaloneAsync(ct);
    }

    public async Task<bool> RevokeAsync(Guid organisationId, Guid keyId, AuditEvent audit, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var matching = db.ApiKeys.Where(x => x.Id == keyId && x.OrganisationId == organisationId);
        var changed = await matching.Where(x => x.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RevokedAt, audit.RecordedAt), ct);
        if (changed == 0)
            return await matching.AnyAsync(ct);
        db.AuditEvents.Add(audit);
        await db.SaveStandaloneAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
