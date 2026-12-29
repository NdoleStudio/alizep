using Api.ApiKeys;

namespace Api.Data;

public interface IApiKeyRepository
{
    Task<ApiKeySummary[]> ListAsync(Guid organisationId, CancellationToken ct);
    Task<ApiKey?> FindAsync(Guid id, CancellationToken ct);
    Task<bool> IsActiveAsync(Guid id, CancellationToken ct);
    Task CreateAsync(ApiKey key, AuditEvent audit, CancellationToken ct);
    Task<bool> RevokeAsync(Guid organisationId, Guid keyId, AuditEvent audit, CancellationToken ct);
}
