namespace TFG.Domain.Entities;

public sealed class WithholdingRule
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BillingRuleVersionId { get; set; }
    public BillingRuleVersion BillingRuleVersion { get; set; } = null!;
    public string Code { get; set; } = null!;
    public string Description { get; set; } = null!;
    public decimal RatePercent { get; set; }
    public string ApplicationBaseCode { get; set; } = null!;
    public bool IsEnabled { get; set; }
}
