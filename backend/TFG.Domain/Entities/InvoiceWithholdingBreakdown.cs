namespace TFG.Domain.Entities;

public sealed class InvoiceWithholdingBreakdown
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public string RuleCodeSnapshot { get; set; } = null!;
    public string RuleDescriptionSnapshot { get; set; } = null!;
    public int RuleVersionNumberSnapshot { get; set; }
    public string ApplicationBaseCodeSnapshot { get; set; } = null!;
    public decimal BaseAmount { get; set; }
    public decimal RatePercent { get; set; }
    public decimal WithholdingAmount { get; set; }
}
