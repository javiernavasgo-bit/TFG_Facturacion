namespace TFG.Domain.Entities;

public enum InvoiceStatus
{
    Draft = 0,
    Issued = 1
}

public sealed class Invoice
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public Guid BillingRuleVersionId { get; set; }
    public BillingRuleVersion BillingRuleVersion { get; set; } = null!;
    public DateOnly InvoiceDate { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public InvoiceStatus Status { get; set; } = InvoiceStatus.Draft;
    public InvoiceDocumentType DocumentType { get; set; } = InvoiceDocumentType.Ordinary;
    public Guid? RelatedInvoiceId { get; set; }
    public Guid? InvoiceSeriesId { get; set; }
    public InvoiceSeries? InvoiceSeries { get; set; }
    public int? SeriesFiscalYear { get; set; }
    public string? SeriesCodeSnapshot { get; set; }
    public string? DocumentTypeSnapshot { get; set; }
    public long? Number { get; set; }
    public string? IdempotencyKey { get; set; }
    public short? IntegrityVersion { get; set; }
    public string? IntegrityHash { get; set; }

    public string IssuerBusinessName { get; set; } = null!;
    public string IssuerTaxId { get; set; } = null!;
    public string IssuerFiscalAddress { get; set; } = null!;
    public string IssuerPostalCode { get; set; } = null!;
    public string IssuerCity { get; set; } = null!;
    public string? IssuerProvince { get; set; }
    public string IssuerCountryCode { get; set; } = null!;
    public string? IssuerEmail { get; set; }
    public string? IssuerPhone { get; set; }

    public string CustomerCodeSnapshot { get; set; } = null!;
    public string CustomerNameSnapshot { get; set; } = null!;
    public string CustomerTaxIdSnapshot { get; set; } = null!;
    public string? CustomerFiscalAddressSnapshot { get; set; }
    public string? CustomerPostalCodeSnapshot { get; set; }
    public string? CustomerCitySnapshot { get; set; }
    public string? CustomerProvinceSnapshot { get; set; }
    public string? CustomerCountryCodeSnapshot { get; set; }
    public string? CustomerEmailSnapshot { get; set; }
    public string? CustomerPhoneSnapshot { get; set; }

    public decimal? RequestedGlobalDiscountAmount { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal NetBeforeGlobalDiscount { get; set; }
    public decimal GlobalDiscountAmount { get; set; }
    public decimal TaxableBase { get; set; }
    public decimal VatAmount { get; set; }
    public decimal WithholdingAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal AmountPayable { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<InvoiceLine> Lines { get; set; } = new List<InvoiceLine>();
    public ICollection<InvoiceTaxBreakdown> TaxBreakdowns { get; set; } = new List<InvoiceTaxBreakdown>();
    public ICollection<InvoiceWithholdingBreakdown> WithholdingBreakdowns { get; set; } = new List<InvoiceWithholdingBreakdown>();
}
