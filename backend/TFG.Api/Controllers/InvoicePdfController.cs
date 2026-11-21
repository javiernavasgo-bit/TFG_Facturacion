using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TFG.Api.Authorization;
using TFG.Api.Invoices.Pdf;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/invoices")]
public sealed class InvoicePdfController(
    ApplicationDbContext db,
    ICurrentOrganizationAccess access,
    IInvoicePdfGenerator generator) : ControllerBase
{
    [HttpGet("{id:guid}/pdf"), RequireOrganizationPermission(OrganizationPermission.ViewInvoices)]
    public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken)
    {
        if (access.OrganizationId is not { } organizationId)
            return Unauthorized();

        var invoice = await db.Invoices.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == id)
            .Include(x => x.Lines)
            .Include(x => x.TaxBreakdowns)
            .Include(x => x.WithholdingBreakdowns)
            .SingleOrDefaultAsync(cancellationToken);

        if (invoice is null)
            return NotFound();
        if (invoice.Status != InvoiceStatus.Issued || invoice.Number is null
            || invoice.SeriesFiscalYear is null || invoice.SeriesCodeSnapshot is null)
            return Conflict(new { error = "invoice_not_issued" });

        string? originalNumber = null;
        if (invoice.DocumentType == InvoiceDocumentType.Rectifying
            && invoice.RelatedInvoiceId is { } originalId)
        {
            var original = await db.Invoices.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && x.Id == originalId)
                .Select(x => new { x.SeriesFiscalYear, x.DocumentTypeSnapshot, x.SeriesCodeSnapshot, x.Number })
                .SingleOrDefaultAsync(cancellationToken);

            if (original is null || original.Number is null || original.SeriesFiscalYear is null
                || original.SeriesCodeSnapshot is null)
                return Conflict(new { error = "invoice_original_reference_unavailable" });

            originalNumber = FormatDocumentNumber(original.SeriesFiscalYear.Value,
                original.DocumentTypeSnapshot, original.SeriesCodeSnapshot, original.Number.Value);
        }

        var entity = invoice;
        var data = new InvoicePdfData(
            entity.DocumentType,
            FormatDocumentNumber(entity.SeriesFiscalYear.Value, entity.DocumentTypeSnapshot,
                entity.SeriesCodeSnapshot, entity.Number.Value),
            originalNumber,
            entity.InvoiceDate,
            entity.IssuerBusinessName,
            entity.IssuerTaxId,
            entity.IssuerFiscalAddress,
            entity.IssuerPostalCode,
            entity.IssuerCity,
            entity.IssuerProvince,
            entity.IssuerCountryCode,
            entity.IssuerEmail,
            entity.IssuerPhone,
            entity.CustomerCodeSnapshot,
            entity.CustomerNameSnapshot,
            entity.CustomerTaxIdSnapshot,
            entity.CustomerFiscalAddressSnapshot,
            entity.CustomerPostalCodeSnapshot,
            entity.CustomerCitySnapshot,
            entity.CustomerProvinceSnapshot,
            entity.CustomerCountryCodeSnapshot,
            invoice.Lines.OrderBy(line => line.LineOrder).Select(line => new InvoicePdfLine(line.DescriptionSnapshot, line.Quantity,
                line.UnitPrice, line.DiscountType, line.DiscountValue, line.GrossAmount,
                line.LineDiscountAmount, line.NetAmount)).ToArray(),
            invoice.TaxBreakdowns.Select(tax => new InvoicePdfTax(tax.VatRuleCodeSnapshot,
                tax.VatRuleDescriptionSnapshot, tax.VatRatePercentSnapshot, tax.IsExempt,
                tax.ExemptionReasonCodeSnapshot, tax.ExemptionReasonDescriptionSnapshot,
                tax.TaxableBase, tax.VatAmount)).ToArray(),
            invoice.WithholdingBreakdowns.Select(item => new InvoicePdfWithholding(item.RuleCodeSnapshot,
                item.RuleDescriptionSnapshot, item.RatePercent, item.BaseAmount, item.WithholdingAmount)).ToArray(),
            entity.GrossAmount,
            entity.LineDiscountAmount,
            entity.NetBeforeGlobalDiscount,
            entity.GlobalDiscountAmount,
            entity.TaxableBase,
            entity.VatAmount,
            entity.WithholdingAmount,
            entity.TotalAmount,
            entity.AmountPayable);

        var fileName = $"{SafeFileName(data.DocumentNumber)}.pdf";
        return File(generator.Generate(data), "application/pdf", fileName);
    }

    private static string FormatDocumentNumber(int fiscalYear, string? documentType, string seriesCode, long number)
        => $"{fiscalYear}-{(documentType == "Rectifying" ? "REC" : "ORD")}-{seriesCode}-{number:D6}";

    private static string SafeFileName(string value)
        => Regex.Replace(value, "[^A-Za-z0-9_-]", "_");
}
