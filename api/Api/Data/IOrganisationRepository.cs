namespace Api.Data;

public interface IOrganisationRepository
{
    Task<Organisation?> FindAsync(Guid id, CancellationToken ct);
    Task<AuditEvent[]?> AuditAsync(Guid organisationId, Guid? after, int take, CancellationToken ct);
    Task<Organisation?> FindByClerkIdAsync(string clerkId, CancellationToken ct);
    Task<bool> DeletedAsync(string clerkId, CancellationToken ct);
    Task<T> WithLifecycleLockAsync<T>(string clerkId, Func<Task<T>> action, CancellationToken ct);
    Task<Organisation?> CreateOrGetExistingAsync(Organisation organisation, AuditEvent audit, CancellationToken ct);
    Task RecordWebhookAsync(string messageId, string eventType, string? deletedClerkId, DateTimeOffset now, CancellationToken ct);
}
