namespace TFG.Domain.Entities;

public sealed class InvoiceTaxBreakdown
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public string VatRuleCodeSnapshot { get; set; } = null!;
    public string VatRuleDescriptionSnapshot { get; set; } = null!;
    public decimal VatRatePercentSnapshot { get; set; }
    public bool IsExempt { get; set; }
    public string? ExemptionReasonCodeSnapshot { get; set; }
    public string? ExemptionReasonDescriptionSnapshot { get; set; }
    public int BillingRuleVersionNumberSnapshot { get; set; }
    public decimal BaseBeforeGlobalDiscount { get; set; }
    public decimal GlobalDiscountAllocated { get; set; }
    public decimal TaxableBase { get; set; }
    public decimal VatAmount { get; set; }
}
