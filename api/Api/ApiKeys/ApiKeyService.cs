using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Api.Data;
using Api.Identity;
using Api.Organisations;
using Microsoft.EntityFrameworkCore;

namespace Api.ApiKeys;

public sealed class ApiKeyService(AlizepDbContext db, OrganisationAccess access, TimeProvider clock)
{
    public async Task<CreatedApiKeyResponse> CreateAsync(Guid organisationId, CreateApiKeyRequest request,
        string actorId, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        var material = ApiKeyMaterial.Create(id);
        var key = new ApiKey
        {
            Id = id, OrganisationId = organisationId, Name = request.Name.Trim(),
            Scopes = request.Scopes.ToArray(), SecretHash = material.Hash,
            CreatedAt = clock.GetUtcNow(), CreatedBy = actorId
        };
        db.ApiKeys.Add(key);
        db.AuditEvents.Add(new AuditEvent
        {
            OrganisationId = organisationId, ActorId = actorId, Action = "key.created",
            TargetId = id.ToString(), RecordedAt = key.CreatedAt
        });
        await db.SaveChangesAsync(ct);
        return new CreatedApiKeyResponse(
            new ApiKeySummary(key.Id, key.Name, key.Scopes, key.CreatedAt, key.RevokedAt), material.Token);
    }

    public async Task<ClaimsPrincipal?> AuthenticateAsync(string token, CancellationToken ct)
    {
        if (!ApiKeyMaterial.TryReadId(token, out var id))
            return null;
        var key = await db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (key is null || key.RevokedAt is not null
            || !CryptographicOperations.FixedTimeEquals(key.SecretHash, SHA256.HashData(Encoding.UTF8.GetBytes(token))))
            return null;
        var claims = new List<Claim>
        {
            new("sub", $"api-key:{key.Id}"),
            new(AuthConstants.OrganisationClaim, key.OrganisationId.ToString()),
            new(AuthConstants.KeyIdClaim, key.Id.ToString())
        };
        claims.AddRange(key.Scopes.Select(scope => new Claim(AuthConstants.ScopeClaim, scope)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, AuthConstants.ApiKeyScheme));
        if (await access.FindAsync(key.OrganisationId, principal, ct) is null)
            return null;
        // A slow directory lookup must not retain a credential revoked during that lookup.
        return await db.ApiKeys.AnyAsync(x => x.Id == id && x.RevokedAt == null, ct) ? principal : null;
    }

    public async Task<bool> RevokeAsync(Guid organisationId, Guid keyId, string actorId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var matching = db.ApiKeys.Where(x => x.Id == keyId && x.OrganisationId == organisationId);
        var now = clock.GetUtcNow();
        var changed = await matching.Where(x => x.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RevokedAt, now), ct);
        if (changed == 0)
            return await matching.AnyAsync(ct);
        db.AuditEvents.Add(new AuditEvent
        {
            OrganisationId = organisationId, ActorId = actorId, Action = "key.revoked",
            TargetId = keyId.ToString(), RecordedAt = now
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
