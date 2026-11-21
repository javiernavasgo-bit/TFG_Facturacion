namespace TFG.Domain.Entities;

public enum InvoiceLineDiscountType
{
    Percentage = 0,
    Amount = 1
}

public sealed class InvoiceLine
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public Guid? ProductId { get; set; }
    public Product? Product { get; set; }
    public int LineOrder { get; set; }
    public string DescriptionSnapshot { get; set; } = null!;
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public InvoiceLineDiscountType? DiscountType { get; set; }
    public decimal? DiscountValue { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal NetAmount { get; set; }
    public string VatRuleCodeSnapshot { get; set; } = null!;
    public string VatRuleDescriptionSnapshot { get; set; } = null!;
    public decimal VatRatePercentSnapshot { get; set; }
    public bool IsExempt { get; set; }
    public string? ExemptionReasonCodeSnapshot { get; set; }
    public string? ExemptionReasonDescriptionSnapshot { get; set; }
    public int BillingRuleVersionNumberSnapshot { get; set; }
    public string? WithholdingRuleCodeSnapshot { get; set; }
    public string? WithholdingRuleDescriptionSnapshot { get; set; }
    public decimal? WithholdingRatePercentSnapshot { get; set; }
    public string? WithholdingApplicationBaseCodeSnapshot { get; set; }
    public int? WithholdingRuleVersionNumberSnapshot { get; set; }
}
