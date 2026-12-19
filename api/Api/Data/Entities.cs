namespace Api.Data;

public sealed class Organisation
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string ClerkOrganisationId { get; set; }
    public required string BaseCurrency { get; set; }
    public required string TimeZone { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DisabledAt { get; set; }
}

public sealed class ApiKey
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OrganisationId { get; set; }
    public required string Name { get; set; }
    public required byte[] SecretHash { get; set; }
    public required string[] Scopes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class AuditEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OrganisationId { get; set; }
    public required string ActorId { get; set; }
    public required string Action { get; set; }
    public required string TargetId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

public sealed class ClerkDeletion
{
    public required string ClerkOrganisationId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

public sealed class WebhookReceipt
{
    public required string Id { get; set; }
    public required string EventType { get; set; }
    public DateTimeOffset ProcessedAt { get; set; }
}
