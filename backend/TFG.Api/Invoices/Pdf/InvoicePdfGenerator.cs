using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using TFG.Domain.Entities;

namespace TFG.Api.Invoices.Pdf;

public sealed class InvoicePdfGenerator : IInvoicePdfGenerator
{
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    public byte[] Generate(InvoicePdfData invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (invoice.Lines.Count == 0)
            throw new ArgumentException("Una factura emitida debe contener al menos una línea.", nameof(invoice));

        return Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(style => style.FontSize(9));
            page.Header().Element(container => ComposeHeader(container, invoice));
            page.Content().Element(container => ComposeContent(container, invoice));
            page.Footer().AlignCenter().Text(text =>
            {
                text.Span("Página ");
                text.CurrentPageNumber();
                text.Span(" de ");
                text.TotalPages();
            });
        })).GeneratePdf();
    }

    private static void ComposeHeader(IContainer container, InvoicePdfData invoice)
    {
        container.Column(column =>
        {
            column.Item().Text(invoice.DocumentType == InvoiceDocumentType.Rectifying
                ? "FACTURA RECTIFICATIVA SUSTITUTIVA"
                : "FACTURA ORDINARIA").FontSize(17).Bold();
            column.Item().AlignRight().Text(invoice.DocumentNumber).FontSize(12).Bold();
            column.Item().PaddingTop(5).Text($"Fecha: {invoice.InvoiceDate.ToString("dd/MM/yyyy", Spanish)}");
            column.Item().PaddingTop(10).LineHorizontal(1).LineColor(Colors.Grey.Lighten1);
        });
    }

    private static void ComposeContent(IContainer container, InvoicePdfData invoice)
    {
        container.Column(column =>
        {
            column.Spacing(10);
            column.Item().Row(row =>
            {
                row.RelativeItem().Column(issuer =>
                {
                    issuer.Item().Text("EMISOR").Bold();
                    issuer.Item().Text(invoice.IssuerBusinessName).Bold();
                    issuer.Item().Text($"NIF: {invoice.IssuerTaxId}");
                    issuer.Item().Text(invoice.IssuerFiscalAddress);
                    issuer.Item().Text(JoinLocation(invoice.IssuerPostalCode, invoice.IssuerCity,
                        invoice.IssuerProvince, invoice.IssuerCountryCode));
                    AddOptional(issuer, invoice.IssuerEmail);
                    AddOptional(issuer, invoice.IssuerPhone);
                });
                row.RelativeItem().Column(customer =>
                {
                    customer.Item().Text("CLIENTE").Bold();
                    customer.Item().Text(invoice.CustomerName).Bold();
                    customer.Item().Text($"Código: {invoice.CustomerCode}");
                    customer.Item().Text($"NIF: {invoice.CustomerTaxId}");
                    AddOptional(customer, invoice.CustomerFiscalAddress);
                    var location = JoinLocation(invoice.CustomerPostalCode, invoice.CustomerCity,
                        invoice.CustomerProvince, invoice.CustomerCountryCode);
                    AddOptional(customer, location);
                });
            });

            if (invoice.DocumentType == InvoiceDocumentType.Rectifying)
                column.Item().Background(Colors.Grey.Lighten3).Padding(7).Text(
                    $"Documento rectificativo sustitutivo de la factura {invoice.OriginalDocumentNumber ?? "referencia no disponible"}.").Bold();

            column.Item().Text("CONCEPTOS").Bold();
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(3);
                    columns.RelativeColumn(0.8f);
                    columns.RelativeColumn(1.1f);
                    columns.RelativeColumn(1.2f);
                    columns.RelativeColumn(1.2f);
                });

                table.Header(header =>
                {
                    HeaderCell(header.Cell(), "Descripción");
                    HeaderCell(header.Cell(), "Cantidad");
                    HeaderCell(header.Cell(), "Precio unit.");
                    HeaderCell(header.Cell(), "Descuento");
                    HeaderCell(header.Cell(), "Neto");
                });

                foreach (var line in invoice.Lines)
                {
                    BodyCell(table.Cell()).Text(line.Description);
                    BodyCell(table.Cell()).AlignRight().Text(FormatNumber(line.Quantity));
                    BodyCell(table.Cell()).AlignRight().Text(FormatMoney(line.UnitPrice));
                    BodyCell(table.Cell()).AlignRight().Text(FormatMoney(line.LineDiscountAmount));
                    BodyCell(table.Cell()).AlignRight().Text(FormatMoney(line.NetAmount));
                }
            });

            column.Item().AlignRight().Width(300).Column(totals =>
            {
                AmountRow(totals, "Importe bruto", invoice.GrossAmount);
                AmountRow(totals, "Descuentos por línea", invoice.LineDiscountAmount);
                AmountRow(totals, "Neto antes del descuento global", invoice.NetBeforeGlobalDiscount);
                AmountRow(totals, "Descuento global", invoice.GlobalDiscountAmount);
                AmountRow(totals, "Base imponible total", invoice.TaxableBase);
            });

            column.Item().Text("DESGLOSE DE IVA Y EXENCIONES").Bold();
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(2.1f);
                    columns.RelativeColumn(1.4f);
                    columns.RelativeColumn(1.1f);
                    columns.RelativeColumn(1.1f);
                });
                table.Header(header =>
                {
                    HeaderCell(header.Cell(), "Tratamiento");
                    HeaderCell(header.Cell(), "Tipo / motivo");
                    HeaderCell(header.Cell(), "Base");
                    HeaderCell(header.Cell(), "IVA");
                });
                foreach (var tax in invoice.Taxes)
                {
                    var treatment = $"{tax.Code} · {tax.Description}";
                    var rate = tax.IsExempt
                        ? string.Join(" · ", new[] { tax.ExemptionReasonCode, tax.ExemptionReasonDescription }.Where(x => !string.IsNullOrWhiteSpace(x)))
                        : $"{FormatNumber(tax.RatePercent)} %";
                    BodyCell(table.Cell()).Text(treatment);
                    BodyCell(table.Cell()).Text(tax.IsExempt ? $"Exento · {rate}" : rate);
                    BodyCell(table.Cell()).AlignRight().Text(FormatMoney(tax.TaxableBase));
                    BodyCell(table.Cell()).AlignRight().Text(FormatMoney(tax.VatAmount));
                }
            });

            if (invoice.Withholdings.Count > 0)
            {
                column.Item().Text("RETENCIONES").Bold();
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(2);
                        columns.RelativeColumn(1.3f);
                        columns.RelativeColumn(1.1f);
                        columns.RelativeColumn(1.1f);
                    });
                    table.Header(header =>
                    {
                        HeaderCell(header.Cell(), "Concepto");
                        HeaderCell(header.Cell(), "Tipo");
                        HeaderCell(header.Cell(), "Base");
                        HeaderCell(header.Cell(), "Importe");
                    });
                    foreach (var withholding in invoice.Withholdings)
                    {
                        BodyCell(table.Cell()).Text($"{withholding.Code} · {withholding.Description}");
                        BodyCell(table.Cell()).AlignRight().Text($"{FormatNumber(withholding.RatePercent)} %");
                        BodyCell(table.Cell()).AlignRight().Text(FormatMoney(withholding.BaseAmount));
                        BodyCell(table.Cell()).AlignRight().Text(FormatMoney(withholding.Amount));
                    }
                });
            }

            column.Item().AlignRight().Width(300).Column(totals =>
            {
                AmountRow(totals, "IVA", invoice.VatAmount);
                AmountRow(totals, "Retenciones", invoice.WithholdingAmount);
                AmountRow(totals, "Total de la factura", invoice.TotalAmount, bold: true);
                AmountRow(totals, "Importe final a pagar", invoice.AmountPayable, bold: true);
            });
        });
    }

    private static void AmountRow(ColumnDescriptor column, string label, decimal amount, bool bold = false)
    {
        column.Item().Row(row =>
        {
            var labelCell = row.RelativeItem().Text(label);
            var amountCell = row.ConstantItem(110).AlignRight().Text(FormatMoney(amount));
            if (bold)
            {
                labelCell.Bold();
                amountCell.Bold();
            }
        });
    }

    private static void HeaderCell(IContainer container, string text)
        => container.Background(Colors.Grey.Lighten2).Padding(5).DefaultTextStyle(style => style.SemiBold()).Text(text);

    private static IContainer BodyCell(IContainer container)
        => container.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(5).AlignMiddle();

    private static void AddOptional(ColumnDescriptor column, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            column.Item().Text(value);
    }

    private static string JoinLocation(params string?[] values)
        => string.Join(", ", values.Where(x => !string.IsNullOrWhiteSpace(x)));

    private static string FormatNumber(decimal value) => value.ToString("N2", Spanish);
    private static string FormatMoney(decimal value) => $"{FormatNumber(value)} €";
}
