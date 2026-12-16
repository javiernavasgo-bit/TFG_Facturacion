namespace TFG.Domain.Entities;

public sealed class AuditEvent
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;
    public Guid ActorUserId { get; set; }
    public string EventType { get; set; } = null!;
    public Guid EntityId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string DataJson { get; set; } = "{}";
    public short? IntegrityVersion { get; set; }
    public string? IntegrityHash { get; set; }
}
