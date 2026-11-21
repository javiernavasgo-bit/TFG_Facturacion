using TFG.Domain.Entities;

namespace TFG.Api.Invoices.Pdf;

public sealed record InvoicePdfData(
    InvoiceDocumentType DocumentType,
    string DocumentNumber,
    string? OriginalDocumentNumber,
    DateOnly InvoiceDate,
    string IssuerBusinessName,
    string IssuerTaxId,
    string IssuerFiscalAddress,
    string IssuerPostalCode,
    string IssuerCity,
    string? IssuerProvince,
    string IssuerCountryCode,
    string? IssuerEmail,
    string? IssuerPhone,
    string CustomerCode,
    string CustomerName,
    string CustomerTaxId,
    string? CustomerFiscalAddress,
    string? CustomerPostalCode,
    string? CustomerCity,
    string? CustomerProvince,
    string? CustomerCountryCode,
    IReadOnlyList<InvoicePdfLine> Lines,
    IReadOnlyList<InvoicePdfTax> Taxes,
    IReadOnlyList<InvoicePdfWithholding> Withholdings,
    decimal GrossAmount,
    decimal LineDiscountAmount,
    decimal NetBeforeGlobalDiscount,
    decimal GlobalDiscountAmount,
    decimal TaxableBase,
    decimal VatAmount,
    decimal WithholdingAmount,
    decimal TotalAmount,
    decimal AmountPayable);

public sealed record InvoicePdfLine(
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    InvoiceLineDiscountType? DiscountType,
    decimal? DiscountValue,
    decimal GrossAmount,
    decimal LineDiscountAmount,
    decimal NetAmount);

public sealed record InvoicePdfTax(
    string Code,
    string Description,
    decimal RatePercent,
    bool IsExempt,
    string? ExemptionReasonCode,
    string? ExemptionReasonDescription,
    decimal TaxableBase,
    decimal VatAmount);

public sealed record InvoicePdfWithholding(
    string Code,
    string Description,
    decimal RatePercent,
    decimal BaseAmount,
    decimal Amount);
