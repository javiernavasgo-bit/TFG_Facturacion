namespace TFG.Domain.Entities;

public sealed class VatRule
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BillingRuleVersionId { get; set; }
    public BillingRuleVersion BillingRuleVersion { get; set; } = null!;
    public string Code { get; set; } = null!;
    public string Description { get; set; } = null!;
    public decimal RatePercent { get; set; }
    public bool IsEnabled { get; set; }
}
