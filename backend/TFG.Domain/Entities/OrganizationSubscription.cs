namespace TFG.Domain.Entities;

public sealed class OrganizationSubscription
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;
    public string PlanCode { get; set; } = null!;
    public string PlanNameSnapshot { get; set; } = null!;
    public int MonthlyInvoiceLimit { get; set; }
    public int? FirstMonthInvoiceLimit { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public Guid ChangedByUserId { get; set; }
}
