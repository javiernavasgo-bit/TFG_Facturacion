using TFG.Application.Imports;

namespace TFG.Tests;

public sealed class InvoiceCanonicalizerTests
{
    private static CanonicalInvoice Sample() => new(
        "  cli-01 ",
        new DateOnly(2026, 11, 5),
        [new CanonicalInvoiceLine(
            " prod-1 ", "  Servicio  ", 2.00m, 10.50m, null, null,
            " vat21 ", "IVA 21%", 21m, false, null, null, 3,
            null, null, null, null, null)]);

    [Fact]
    public void CanonicalSerializationUsesV1NormalizationAndInvariantDecimals()
    {
        var serialized = System.Text.Encoding.UTF8.GetString(InvoiceCanonicalizer.SerializeV1(Sample()));

        Assert.Equal(
            "{\"canonicalizationVersion\":1,\"customerCode\":\"CLI-01\",\"invoiceDate\":\"2026-11-05\",\"lines\":[{\"productCode\":\"PROD-1\",\"concept\":\"Servicio\",\"quantity\":\"2\",\"unitPrice\":\"10.5\",\"discountType\":null,\"discountValue\":null,\"vatCode\":\"VAT21\",\"vatDescription\":\"IVA 21%\",\"vatRatePercent\":\"21\",\"isExempt\":false,\"exemptionReasonCode\":null,\"exemptionReasonDescription\":null,\"billingRuleVersionNumber\":3,\"withholdingCode\":null,\"withholdingDescription\":null,\"withholdingRatePercent\":null,\"withholdingApplicationBaseCode\":null,\"withholdingRuleVersionNumber\":null}]}",
            serialized);
    }

    [Fact]
    public void FingerprintIsDeterministicAndNormalizesExistingCodeSemantics()
    {
        var first = InvoiceCanonicalizer.Compute(Sample());
        var second = InvoiceCanonicalizer.Compute(Sample() with
        {
            CustomerCode = "CLI-01",
            Lines = [Sample().Lines[0] with { ProductCode = "PROD-1", Concept = "Servicio", VatCode = "VAT21" }]
        });

        Assert.Equal((short)1, first.CanonicalizationVersion);
        Assert.Equal(first.Sha256, second.Sha256);
        Assert.Equal("7db0f689399ede1c315c86f02aed0efb22514b5c358295fdf304721d09f55007", first.Sha256);
        Assert.Equal(64, first.Sha256.Length);
        Assert.Equal(first.Sha256, first.Sha256.ToLowerInvariant());
    }

    [Fact]
    public void FingerprintIncludesLineOrderAndRelevantValuesButHasNoOperationOrAssignedIds()
    {
        var invoice = Sample();
        var initial = InvoiceCanonicalizer.Compute(invoice);
        var changedLine = invoice.Lines[0] with { Quantity = 3m };
        Assert.NotEqual(initial.Sha256,
            InvoiceCanonicalizer.Compute(invoice with { Lines = [changedLine] }).Sha256);

        var secondLine = invoice.Lines[0] with { Concept = "Otro servicio" };
        var forward = InvoiceCanonicalizer.Compute(invoice with { Lines = [invoice.Lines[0], secondLine] });
        var reverse = InvoiceCanonicalizer.Compute(invoice with { Lines = [secondLine, invoice.Lines[0]] });
        Assert.NotEqual(forward.Sha256, reverse.Sha256);
    }

    [Fact]
    public void OptionalWhitespaceIsNullAndDecimalOutputDoesNotDependOnCurrentCulture()
    {
        var sample = Sample();
        var baseline = sample with { Lines = [sample.Lines[0] with { ProductCode = null }] };
        var blankOptionals = baseline.Lines[0] with
        {
            ProductCode = "   ", DiscountType = " ", ExemptionReasonCode = "\t",
            ExemptionReasonDescription = " ", WithholdingCode = " ",
            WithholdingDescription = "\t", WithholdingApplicationBaseCode = " "
        };
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR");
            var normalized = InvoiceCanonicalizer.Compute(baseline);
            var blanksNormalized = InvoiceCanonicalizer.Compute(baseline with { Lines = [blankOptionals] });
            Assert.Equal(normalized.Sha256, blanksNormalized.Sha256);
            Assert.Contains("\"unitPrice\":\"10.5\"", System.Text.Encoding.UTF8.GetString(
                InvoiceCanonicalizer.SerializeV1(baseline)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = originalCulture;
        }
    }
}
