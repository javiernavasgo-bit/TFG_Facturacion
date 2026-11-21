namespace TFG.Domain.Entities;

public sealed class BillingRuleVersion
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;
    public int VersionNumber { get; set; }
    public DateOnly? EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool IsLocked { get; set; }
    public ICollection<VatRule> VatRules { get; set; } = new List<VatRule>();
    public ICollection<ExemptionReason> ExemptionReasons { get; set; } = new List<ExemptionReason>();
    public ICollection<WithholdingRule> WithholdingRules { get; set; } = new List<WithholdingRule>();
}
