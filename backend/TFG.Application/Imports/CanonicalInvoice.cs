using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TFG.Application.Imports;

public sealed record CanonicalInvoice(
    string CustomerCode,
    DateOnly InvoiceDate,
    IReadOnlyList<CanonicalInvoiceLine> Lines);

public sealed record CanonicalInvoiceLine(
    string? ProductCode,
    string Concept,
    decimal Quantity,
    decimal UnitPrice,
    string? DiscountType,
    decimal? DiscountValue,
    string VatCode,
    string VatDescription,
    decimal VatRatePercent,
    bool IsExempt,
    string? ExemptionReasonCode,
    string? ExemptionReasonDescription,
    int BillingRuleVersionNumber,
    string? WithholdingCode,
    string? WithholdingDescription,
    decimal? WithholdingRatePercent,
    string? WithholdingApplicationBaseCode,
    int? WithholdingRuleVersionNumber);

public sealed record InvoiceFingerprint(short CanonicalizationVersion, string Sha256);

/// <summary>
/// Versión 1 de la representación canónica utilizada para calcular la huella
/// digital de las facturas importadas. Los códigos se procesan mediante
/// Trim() y ToUpperInvariant(), siguiendo el mismo criterio que los servicios
/// de clientes, productos y reglas de facturación.
/// No se aplica normalización Unicode ni se introduce un comportamiento
/// de búsqueda que ignore las diferencias entre mayúsculas y minúsculas.
/// </summary>
public static class InvoiceCanonicalizer
{
    public const short CurrentVersion = 1;

    public static byte[] SerializeV1(CanonicalInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (invoice.Lines is null) throw new ArgumentException("Las líneas son obligatorias.", nameof(invoice));

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("canonicalizationVersion", CurrentVersion);
            writer.WriteString("customerCode", NormalizeCode(invoice.CustomerCode));
            writer.WriteString("invoiceDate", invoice.InvoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            writer.WriteStartArray("lines");
            foreach (var line in invoice.Lines)
            {
                writer.WriteStartObject();
                WriteNullableString(writer, "productCode", NormalizeOptionalCode(line.ProductCode));
                writer.WriteString("concept", NormalizeText(line.Concept));
                WriteDecimal(writer, "quantity", line.Quantity);
                WriteDecimal(writer, "unitPrice", line.UnitPrice);
                WriteNullableString(writer, "discountType", NormalizeOptionalCode(line.DiscountType));
                WriteNullableDecimal(writer, "discountValue", line.DiscountValue);
                writer.WriteString("vatCode", NormalizeCode(line.VatCode));
                writer.WriteString("vatDescription", NormalizeText(line.VatDescription));
                WriteDecimal(writer, "vatRatePercent", line.VatRatePercent);
                writer.WriteBoolean("isExempt", line.IsExempt);
                WriteNullableString(writer, "exemptionReasonCode", NormalizeOptionalCode(line.ExemptionReasonCode));
                WriteNullableString(writer, "exemptionReasonDescription", NormalizeOptionalText(line.ExemptionReasonDescription));
                writer.WriteNumber("billingRuleVersionNumber", line.BillingRuleVersionNumber);
                WriteNullableString(writer, "withholdingCode", NormalizeOptionalCode(line.WithholdingCode));
                WriteNullableString(writer, "withholdingDescription", NormalizeOptionalText(line.WithholdingDescription));
                WriteNullableDecimal(writer, "withholdingRatePercent", line.WithholdingRatePercent);
                WriteNullableString(writer, "withholdingApplicationBaseCode", NormalizeOptionalCode(line.WithholdingApplicationBaseCode));
                if (line.WithholdingRuleVersionNumber is { } version)
                    writer.WriteNumber("withholdingRuleVersionNumber", version);
                else
                    writer.WriteNull("withholdingRuleVersionNumber");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static InvoiceFingerprint Compute(CanonicalInvoice invoice)
    {
        var hash = SHA256.HashData(SerializeV1(invoice));
        return new(CurrentVersion, Convert.ToHexString(hash).ToLowerInvariant());
    }

    private static string NormalizeCode(string value)
        => (value ?? throw new ArgumentNullException(nameof(value))).Trim().ToUpperInvariant();

    private static string? NormalizeOptionalCode(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    private static string NormalizeText(string value)
        => (value ?? throw new ArgumentNullException(nameof(value))).Trim();

    private static string? NormalizeOptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string DecimalText(decimal value)
        => value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static void WriteDecimal(Utf8JsonWriter writer, string name, decimal value)
        => writer.WriteString(name, DecimalText(value));

    private static void WriteNullableDecimal(Utf8JsonWriter writer, string name, decimal? value)
    {
        if (value is { } number) writer.WriteString(name, DecimalText(number));
        else writer.WriteNull(name);
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteString(name, value);
    }
}
