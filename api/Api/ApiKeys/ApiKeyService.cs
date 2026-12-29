using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Api.Data;
using Api.Identity;
using Api.Organisations;

namespace Api.ApiKeys;

public sealed class ApiKeyService(IApiKeyRepository db, OrganisationAccess access, TimeProvider clock)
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
        await db.CreateAsync(key, new AuditEvent
        {
            OrganisationId = organisationId, ActorId = actorId, Action = "key.created",
            TargetId = id.ToString(), RecordedAt = key.CreatedAt
        }, ct);
        return new CreatedApiKeyResponse(
            new ApiKeySummary(key.Id, key.Name, key.Scopes, key.CreatedAt, key.RevokedAt), material.Token);
    }

    public async Task<ClaimsPrincipal?> AuthenticateAsync(string token, CancellationToken ct)
    {
        if (!ApiKeyMaterial.TryReadId(token, out var id))
            return null;
        var key = await db.FindAsync(id, ct);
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
        return await db.IsActiveAsync(id, ct) ? principal : null;
    }

    public Task<bool> RevokeAsync(Guid organisationId, Guid keyId, string actorId, CancellationToken ct) =>
        db.RevokeAsync(organisationId, keyId, new AuditEvent
        {
            OrganisationId = organisationId, ActorId = actorId, Action = "key.revoked",
            TargetId = keyId.ToString(), RecordedAt = clock.GetUtcNow()
        }, ct);
}
