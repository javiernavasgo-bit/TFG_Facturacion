using System.Globalization;
using System.Text;
using System.Text.Json;
using TFG.Application.Integrity;
using TFG.Domain.Entities;

namespace TFG.Tests;

public sealed class IntegrityCanonicalizerTests
{
    // Vector literal del contrato; hash obtenido aparte con Python hashlib, no con el código probado.
    private const string AuditVector = """
        {"contract":"FacturaFlow.RF09.Audit","data":{"ActorUserId":"11111111-1111-1111-1111-111111111111","DataJson":{"ChangedFields":["City"]},"EntityId":"44444444-4444-4444-4444-444444444444","EventType":"Organization.ContactUpdated","Id":"33333333-3333-3333-3333-333333333333","IntegrityVersion":1,"OccurredAt":"2026-11-23T10:00:00.123456Z","OrganizationId":"44444444-4444-4444-4444-444444444444"},"version":1}
        """;
    private static readonly DateTimeOffset At = new(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);
    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
    private static string Text(IntegrityProjection value) => Encoding.UTF8.GetString(IntegrityCanonicalizer.Serialize(value));
    private static string Hash(IntegrityProjection value) => IntegrityCanonicalizer.Compute(value).Sha256;

    [Theory]
    [InlineData("es-ES")]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void AuditMatchesIndependentGoldenVectorInEveryCulture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var projection = IntegrityProjections.Audit(AuditFixture());
            var bytes = IntegrityCanonicalizer.Serialize(projection);
            Assert.Equal(Encoding.UTF8.GetBytes(AuditVector), bytes);
            Assert.Equal(405, bytes.Length);
            Assert.Equal("d157c5ac1ecbe24cc3a6fc44e7266387337fc953e9b476b2b644d9c2eade5564", Hash(projection));
            Assert.Equal(bytes, IntegrityCanonicalizer.Serialize(projection));
            Assert.Equal((byte)'{', bytes[0]);
            Assert.Equal((byte)'}', bytes[^1]);
        }
        finally { CultureInfo.CurrentCulture = previous; CultureInfo.CurrentUICulture = previousUi; }
    }

    [Theory]
    [InlineData("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    public void Sha256MatchesKnownVectors(string input, string expected)
        => Assert.Equal(expected, IntegrityCanonicalizer.Sha256Hex(Encoding.ASCII.GetBytes(input)));

    [Theory]
    [InlineData("1.00", "1")]
    [InlineData("-0.000", "0")]
    [InlineData("0.0000000000000000000000000001", "0.0000000000000000000000000001")]
    [InlineData("79228162514264337593543950335", "79228162514264337593543950335")]
    [InlineData("-12.3400", "-12.34")]
    public void DecimalsAreExactInvariantStrings(string input, string expected)
    {
        var invoice = InvoiceFixture();
        invoice.GrossAmount = decimal.Parse(input, CultureInfo.InvariantCulture);
        using var document = JsonDocument.Parse(Text(IntegrityProjections.Invoice(invoice)));
        Assert.Equal(expected, document.RootElement.GetProperty("data").GetProperty("GrossAmount").GetString());
    }

    [Fact]
    public void EquivalentDecimalScalesProduceEqualBytes()
    {
        var invoice = InvoiceFixture();
        invoice.GrossAmount = 1.00m;
        var first = IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(invoice));
        invoice.GrossAmount = 1m;
        Assert.Equal(first, IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(invoice)));
    }

    [Fact]
    public void NullEmptyStringAndEmptyArrayAreDifferent()
    {
        var value = AuditFixture();
        var hashes = new[] { "null", "\"\"", "[]" }.Select(json =>
        {
            value.DataJson = "{\"value\":" + json + "}";
            return Hash(IntegrityProjections.Audit(value));
        }).ToArray();
        Assert.Equal(3, hashes.Distinct().Count());
    }

    [Fact]
    public void TextPreservesUnicodeContentAndUsesTheSpecifiedEscapes()
    {
        var value = AuditFixture();
        value.EventType = "\"\\\b\t\n\f\r\u0001/<>é😀";
        var text = Text(IntegrityProjections.Audit(value));
        Assert.Contains("\"EventType\":\"\\\"\\\\\\b\\t\\n\\f\\r\\u0001/<>é😀\"", text);
        using var document = JsonDocument.Parse(text);
        Assert.Equal(value.EventType, document.RootElement.GetProperty("data").GetProperty("EventType").GetString());
        value.EventType = "é";
        var composed = Hash(IntegrityProjections.Audit(value));
        value.EventType = "e\u0301";
        Assert.NotEqual(composed, Hash(IntegrityProjections.Audit(value)));
        value.EventType = " x ";
        Assert.Contains("\"EventType\":\" x \"", Text(IntegrityProjections.Audit(value)));
    }

    [Theory]
    [InlineData('\ud800')]
    [InlineData('\udfff')]
    [InlineData('\0')]
    public void InvalidUtf16AndNulAreRejected(char invalid)
    {
        var value = AuditFixture();
        value.EventType = invalid.ToString();
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Audit(value));
    }

    [Theory]
    [InlineData("{\"x\":\"\\ud800\"}")]
    [InlineData("{\"x\":\"\\udc00\"}")]
    [InlineData("{\"x\":\"\\ud800\\u0041\"}")]
    [InlineData("{\"\\ud800\":1}")]
    [InlineData("{\"x\":\"\\u0000\"}")]
    public void EscapedInvalidUnicodeIsNotSilentlyReplaced(string json)
    {
        var value = AuditFixture(); value.DataJson = json;
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Audit(value));
    }

    [Fact]
    public void EscapedUnicodeAndLiteralUnicodeHaveTheSameMeaning()
    {
        var value = AuditFixture(); value.DataJson = "{\"x\":\"\\u00e9\\ud83d\\ude00\"}";
        var escaped = Text(IntegrityProjections.Audit(value));
        value.DataJson = "{\"x\":\"é😀\"}";
        Assert.Equal(escaped, Text(IntegrityProjections.Audit(value)));
        value.DataJson = "{\"x\":\"\\\\ud800\"}";
        Assert.Contains("\\\\ud800", Text(IntegrityProjections.Audit(value)));
    }

    [Fact]
    public void JsonPropertiesAreSortedRecursivelyAndArraysKeepTheirOrder()
    {
        var value = AuditFixture(); value.DataJson = "{\"z\":[{\"z\":true,\"a\":null},2,1],\"a\":{\"b\":0,\"A\":-1}}";
        var first = Text(IntegrityProjections.Audit(value));
        value.DataJson = "{\"a\":{\"A\":-1,\"b\":0},\"z\":[{\"a\":null,\"z\":true},2,1]}";
        Assert.Equal(first, Text(IntegrityProjections.Audit(value)));
        using var document = JsonDocument.Parse(first);
        AssertSorted(document.RootElement);
        value.DataJson = "{\"a\":{\"A\":-1,\"b\":0},\"z\":[{\"a\":null,\"z\":true},1,2]}";
        Assert.NotEqual(first, Text(IntegrityProjections.Audit(value)));
    }

    [Theory]
    [InlineData("{\"x\":1,\"x\":2}")]
    [InlineData("{\"a\":{\"x\":1,\"\\u0078\":2}}")]
    [InlineData("{\"x\":1.0}")]
    [InlineData("{\"x\":1e2}")]
    [InlineData("{\"x\":9223372036854775808}")]
    [InlineData("[]")]
    [InlineData("null")]
    public void AuditRejectsDuplicateKeysAndUnsupportedJsonTypes(string json)
    {
        var value = AuditFixture(); value.DataJson = json;
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Audit(value));
    }

    [Fact]
    public void JsonIntegersRetainTheirInt64PrecisionAndType()
    {
        var value = AuditFixture(); value.DataJson = "{\"n\":9223372036854775807,\"m\":-9223372036854775808}";
        Assert.Contains("9223372036854775807", Text(IntegrityProjections.Audit(value)));
        value.DataJson = "{\"n\":1}";
        var integer = Hash(IntegrityProjections.Audit(value));
        value.DataJson = "{\"n\":\"1\"}";
        Assert.NotEqual(integer, Hash(IntegrityProjections.Audit(value)));
    }

    [Fact]
    public void InvalidJsonSyntaxAndExcessiveDepthAreRejected()
    {
        var value = AuditFixture(); value.DataJson = "{\"x\":}";
        Assert.ThrowsAny<JsonException>(() => IntegrityProjections.Audit(value));
        value.DataJson = "{\"x\":" + new string('[', 65) + "0" + new string(']', 65) + "}";
        Assert.ThrowsAny<JsonException>(() => IntegrityProjections.Audit(value));
    }

    [Fact]
    public void InstantsUseUtcAndRejectSubMicrosecondValuesWithoutChangingTheSource()
    {
        var value = AuditFixture();
        var original = value.OccurredAt;
        var expected = Text(IntegrityProjections.Audit(value));
        value.OccurredAt = original.ToOffset(TimeSpan.FromHours(2));
        Assert.Equal(expected, Text(IntegrityProjections.Audit(value)));
        Assert.Equal(TimeSpan.FromHours(2), value.OccurredAt.Offset);
        value.OccurredAt = original.AddTicks(1);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Audit(value));
        Assert.Equal(original.AddTicks(1), value.OccurredAt);
        var invoice = InvoiceFixture(); invoice.Lines.First().Quantity = 0.005m;
        Assert.Contains("\"Quantity\":\"0.005\"", Text(IntegrityProjections.Invoice(invoice)));
        invoice.UpdatedAt = At.AddTicks(1);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Invoice(invoice));
    }

    [Fact]
    public void AllSixContractsAreVersionedAndSeparated()
    {
        var batch = BatchFixture();
        var projections = new[]
        {
            IntegrityProjections.Audit(AuditFixture()), IntegrityProjections.Invoice(InvoiceFixture()),
            IntegrityProjections.RectificationRelation(RelationFixture(true)), IntegrityProjections.Cancellation(RelationFixture(false)),
            IntegrityProjections.ImportStart(batch), IntegrityProjections.ImportFinal(batch, [])
        };
        Assert.Equal(new[] { "Audit", "Invoice", "RectificationRelation", "Cancellation", "ImportStart", "ImportFinal" },
            projections.Select(x => x.Contract.Replace("FacturaFlow.RF09.", "")));
        Assert.Equal(6, projections.Select(Hash).Distinct().Count());
        foreach (var projection in projections)
        {
            Assert.Contains("\"version\":1", Text(projection));
            Assert.Matches("^[0-9a-f]{64}$", Hash(projection));
            Assert.Equal((short)1, IntegrityCanonicalizer.Compute(projection).Version);
            Assert.Throws<NotSupportedException>(() => IntegrityCanonicalizer.Serialize(projection, 2));
        }
        Assert.Throws<NotSupportedException>(() => IntegrityProjections.Audit(AuditFixture(), 2));
    }

    [Fact]
    public void InvoiceMultilineAndBreakdownOrderingIsStable()
    {
        var invoice = InvoiceFixture();
        var before = Text(IntegrityProjections.Invoice(invoice));
        invoice.Lines = invoice.Lines.Reverse().ToList();
        invoice.TaxBreakdowns = invoice.TaxBreakdowns.Reverse().ToList();
        invoice.WithholdingBreakdowns = invoice.WithholdingBreakdowns.Reverse().ToList();
        Assert.Equal(before, Text(IntegrityProjections.Invoice(invoice)));
        using var document = JsonDocument.Parse(before);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal("Línea 0", data.GetProperty("Lines")[0].GetProperty("DescriptionSnapshot").GetString());
        Assert.Equal("2026-11-23", data.GetProperty("InvoiceDate").GetString());
        invoice.Lines.First().LineOrder += 2;
        Assert.NotEqual(before, Text(IntegrityProjections.Invoice(invoice)));
    }

    [Fact]
    public void InvoiceContainsExactlyTheApprovedScalarFieldsAndNulls()
    {
        using var document = JsonDocument.Parse(Text(IntegrityProjections.Invoice(InvoiceFixture())));
        var data = document.RootElement.GetProperty("data");
        AssertFields(data, "Id OrganizationId CustomerId BillingRuleVersionId InvoiceDate IssuedAt Status DocumentType RelatedInvoiceId InvoiceSeriesId SeriesFiscalYear SeriesCodeSnapshot DocumentTypeSnapshot Number IdempotencyKey IssuerBusinessName IssuerTaxId IssuerFiscalAddress IssuerPostalCode IssuerCity IssuerProvince IssuerCountryCode IssuerEmail IssuerPhone CustomerCodeSnapshot CustomerNameSnapshot CustomerTaxIdSnapshot CustomerFiscalAddressSnapshot CustomerPostalCodeSnapshot CustomerCitySnapshot CustomerProvinceSnapshot CustomerCountryCodeSnapshot CustomerEmailSnapshot CustomerPhoneSnapshot RequestedGlobalDiscountAmount GrossAmount LineDiscountAmount NetBeforeGlobalDiscount GlobalDiscountAmount TaxableBase VatAmount WithholdingAmount TotalAmount AmountPayable CreatedAt UpdatedAt Lines TaxBreakdowns WithholdingBreakdowns");
        AssertFields(data.GetProperty("Lines")[0], "Id OrganizationId InvoiceId ProductId LineOrder DescriptionSnapshot Quantity UnitPrice DiscountType DiscountValue GrossAmount LineDiscountAmount NetAmount VatRuleCodeSnapshot VatRuleDescriptionSnapshot VatRatePercentSnapshot IsExempt ExemptionReasonCodeSnapshot ExemptionReasonDescriptionSnapshot BillingRuleVersionNumberSnapshot WithholdingRuleCodeSnapshot WithholdingRuleDescriptionSnapshot WithholdingRatePercentSnapshot WithholdingApplicationBaseCodeSnapshot WithholdingRuleVersionNumberSnapshot");
        AssertFields(data.GetProperty("TaxBreakdowns")[0], "Id OrganizationId InvoiceId VatRuleCodeSnapshot VatRuleDescriptionSnapshot VatRatePercentSnapshot IsExempt ExemptionReasonCodeSnapshot ExemptionReasonDescriptionSnapshot BillingRuleVersionNumberSnapshot BaseBeforeGlobalDiscount GlobalDiscountAllocated TaxableBase VatAmount");
        AssertFields(data.GetProperty("WithholdingBreakdowns")[0], "Id OrganizationId InvoiceId RuleCodeSnapshot RuleDescriptionSnapshot RuleVersionNumberSnapshot ApplicationBaseCodeSnapshot BaseAmount RatePercent WithholdingAmount");
        Assert.Equal(JsonValueKind.Null, data.GetProperty("RelatedInvoiceId").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("Lines")[0].GetProperty("DiscountValue").ValueKind);
    }

    [Fact]
    public void InvoiceReferencesAreValidatedAndDraftsCannotBeSealed()
    {
        var value = InvoiceFixture(); value.Status = InvoiceStatus.Draft;
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Invoice(value));
        value = InvoiceFixture(); value.Lines.First().OrganizationId = Id(999);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Invoice(value));
        value = InvoiceFixture(); value.TaxBreakdowns.First().InvoiceId = Id(999);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Invoice(value));
        value = InvoiceFixture(); value.WithholdingBreakdowns.First().OrganizationId = Id(999);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Invoice(value));
    }

    [Fact]
    public void DuplicateChildIdentitiesAndNullElementsAreRejected()
    {
        var invoice = InvoiceFixture();
        invoice.TaxBreakdowns.Add(invoice.TaxBreakdowns.First());
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Invoice(invoice));
        invoice = InvoiceFixture(); invoice.Lines.Add(null!);
        Assert.Throws<ArgumentNullException>(() => IntegrityProjections.Invoice(invoice));
    }

    [Fact]
    public void EqualLineOrdersUseTheGuidAsOrdinalTieBreaker()
    {
        var invoice = InvoiceFixture();
        foreach (var line in invoice.Lines) line.LineOrder = 0;
        var first = Text(IntegrityProjections.Invoice(invoice));
        invoice.Lines = invoice.Lines.Reverse().ToList();
        Assert.Equal(first, Text(IntegrityProjections.Invoice(invoice)));
    }

    [Fact]
    public void PropertyOrderingIsOrdinalUtf16AndGuidTextIsLowercase()
    {
        var value = AuditFixture(); value.DataJson = "{\"\\ue000\":1,\"😀\":2,\"z\":3,\"A\":4}";
        value.Id = Guid.Parse("ABCDEFAB-CDEF-ABCD-EFAB-CDEFABCDEFAB");
        var text = Text(IntegrityProjections.Audit(value));
        using var document = JsonDocument.Parse(text);
        Assert.Equal(new[] { "A", "z", "😀", "\ue000" }, document.RootElement.GetProperty("data").GetProperty("DataJson")
            .EnumerateObject().Select(x => x.Name));
        Assert.Contains("abcdefab-cdef-abcd-efab-cdefabcdefab", text);
    }

    [Fact]
    public void ProjectionsAreSnapshotsAndDoNotModifyOrRetainMutableSources()
    {
        var invoice = InvoiceFixture(); var sourceLine = invoice.Lines.First();
        var projection = IntegrityProjections.Invoice(invoice);
        var before = Text(projection);
        Assert.Equal("Línea 1", sourceLine.DescriptionSnapshot);
        Assert.Equal(2, invoice.Lines.Count);
        sourceLine.DescriptionSnapshot = "Modificada";
        invoice.TaxBreakdowns.Clear();
        Assert.Equal(before, Text(projection));
        Assert.NotEqual(before, Text(IntegrityProjections.Invoice(invoice)));
        var audit = AuditFixture(); var auditProjection = IntegrityProjections.Audit(audit);
        audit.DataJson = "{}";
        Assert.Equal(AuditVector, Text(auditProjection));
    }

    [Fact]
    public void RelationsContainOnlyTheirImmutableRecordAndRejectWrongKinds()
    {
        var relation = RelationFixture(true);
        using var document = JsonDocument.Parse(Text(IntegrityProjections.RectificationRelation(relation)));
        AssertFields(document.RootElement.GetProperty("data"), "Id OrganizationId OriginalInvoiceId CorrectiveInvoiceId RelationType IdempotencyKey CreatedAt CreatedByUserId");
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Cancellation(relation));
        relation = RelationFixture(false);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.RectificationRelation(relation));
        Assert.Contains("\"CorrectiveInvoiceId\":null", Text(IntegrityProjections.Cancellation(relation)));
    }

    [Fact]
    public void ImportStartExcludesMutableStateAndCounters()
    {
        var batch = BatchFixture();
        var before = Text(IntegrityProjections.ImportStart(batch));
        using var document = JsonDocument.Parse(before);
        AssertFields(document.RootElement.GetProperty("data"), "Id OrganizationId InitiatedByMembershipId InitiatedByUserId ReceivedAt FileName FileFormat");
        batch.ProcessedCount = 100; batch.Status = ImportBatchStatus.Processing; batch.CompletedAt = null;
        Assert.Equal(before, Text(IntegrityProjections.ImportStart(batch)));
        batch.FileName = "otro.csv";
        Assert.NotEqual(before, Text(IntegrityProjections.ImportStart(batch)));
    }

    [Fact]
    public void ImportFinalIncludesExactFieldsAndPreservesErrorAndRowOrder()
    {
        var batch = BatchFixture(); var source = ResultFixture(batch);
        var projection = IntegrityProjections.ImportFinal(batch, [source]);
        var text = Text(projection);
        using var document = JsonDocument.Parse(text);
        var data = document.RootElement.GetProperty("data");
        AssertFields(data, "Batch ResultCount Results");
        AssertFields(data.GetProperty("Batch"), "Id OrganizationId InitiatedByMembershipId InitiatedByUserId ReceivedAt FileName FileFormat CompletedAt Status DetectedCount ProcessedCount DraftCreatedCount RejectedCount DuplicateCount FailedCount ErrorCode ErrorMessage");
        var result = data.GetProperty("Results")[0];
        AssertFields(result, "Id OrganizationId ImportBatchId InvoiceId DuplicateOfFingerprintId OperationId SourceRowsJson Status ErrorCode ErrorMessage ErrorDetails CreatedAt UpdatedAt");
        Assert.Equal(1, data.GetProperty("ResultCount").GetInt32());
        Assert.Equal(new[] { 3, 2 }, result.GetProperty("SourceRowsJson").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal("error", result.GetProperty("ErrorDetails")[0].GetProperty("code").GetString());
        AssertSorted(document.RootElement);
        source.Values.ErrorMessage = "Modificado";
        Assert.Equal(text, Text(projection));
        Assert.NotEqual(text, Text(IntegrityProjections.ImportFinal(batch, [source])));
    }

    [Fact]
    public void ImportResultsAreSortedByIdAndTheirContentsAreCovered()
    {
        var batch = BatchFixture(); var one = ResultFixture(batch); var two = ResultFixture(batch);
        two.Values.Id = Id(9);
        var before = Text(IntegrityProjections.ImportFinal(batch, [one, two]));
        Assert.Equal(before, Text(IntegrityProjections.ImportFinal(batch, [two, one])));
        Assert.NotEqual(before, Text(IntegrityProjections.ImportFinal(batch, [one])));
        two.Values.SourceRowsJson = "[2,3]";
        Assert.NotEqual(before, Text(IntegrityProjections.ImportFinal(batch, [one, two])));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("[{\"code\":\"x\",\"message\":\"m\",\"rowNumber\":null,\"field\":null,\"extra\":1}]")]
    [InlineData("[{\"code\":\"x\",\"message\":\"m\",\"rowNumber\":1.5,\"field\":null}]")]
    [InlineData("[{\"code\":\"x\",\"message\":\"m\",\"field\":null}]")]
    public void OriginalErrorJsonMustMatchTheClosedSchema(string json)
    {
        var batch = BatchFixture(); var source = ResultFixture(batch) with { ErrorDetailsJson = json };
        Assert.Throws<ArgumentException>(() => IntegrityProjections.ImportFinal(batch, [source]));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[1.0]")]
    [InlineData("[2147483648]")]
    public void SourceRowsMustBeAnInt32Array(string json)
    {
        var batch = BatchFixture(); var source = ResultFixture(batch); source.Values.SourceRowsJson = json;
        Assert.Throws<ArgumentException>(() => IntegrityProjections.ImportFinal(batch, [source]));
    }

    [Fact]
    public void NullAndEmptyErrorListsAreDistinctAndJsonNullMatchesSqlNull()
    {
        var batch = BatchFixture(); var source = ResultFixture(batch) with { ErrorDetailsJson = null };
        var noErrors = Text(IntegrityProjections.ImportFinal(batch, [source]));
        Assert.Equal(noErrors, Text(IntegrityProjections.ImportFinal(batch, [source with { ErrorDetailsJson = "null" }])));
        Assert.NotEqual(noErrors, Text(IntegrityProjections.ImportFinal(batch, [source with { ErrorDetailsJson = "[]" }])));
    }

    [Fact]
    public void ImportFinalRejectsIncompleteForeignAndDuplicatedResults()
    {
        var batch = BatchFixture(); var source = ResultFixture(batch);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.ImportFinal(batch, [source, source]));
        source.Values.Status = ImportResultStatus.Processing;
        Assert.Throws<ArgumentException>(() => IntegrityProjections.ImportFinal(batch, [source]));
        source.Values.Status = ImportResultStatus.Rejected; source.Values.OrganizationId = Id(999);
        Assert.Throws<ArgumentException>(() => IntegrityProjections.ImportFinal(batch, [source]));
        batch.CompletedAt = null;
        Assert.Throws<ArgumentException>(() => IntegrityProjections.ImportFinal(batch, []));
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => IntegrityProjections.Audit(null!));
        Assert.Throws<ArgumentNullException>(() => IntegrityProjections.Invoice(null!));
        Assert.Throws<ArgumentNullException>(() => IntegrityProjections.ImportStart(null!));
        Assert.Throws<ArgumentNullException>(() => IntegrityCanonicalizer.Serialize(null!));
        Assert.Throws<ArgumentNullException>(() => IntegrityCanonicalizer.Compute(null!));
    }

    private static AuditEvent AuditFixture() => new()
    {
        Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        ActorUserId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        EntityId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        OrganizationId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        EventType = "Organization.ContactUpdated", OccurredAt = At.AddTicks(1234560),
        DataJson = "{ \"ChangedFields\" : [\"City\"] }"
    };

    private static Invoice InvoiceFixture()
    {
        var invoice = new Invoice
        {
            Id = Id(1), OrganizationId = Id(2), CustomerId = Id(3), BillingRuleVersionId = Id(4),
            InvoiceDate = new DateOnly(2026, 11, 23), IssuedAt = At, Status = InvoiceStatus.Issued,
            InvoiceSeriesId = Id(5), SeriesFiscalYear = 2026, SeriesCodeSnapshot = "FAC", DocumentTypeSnapshot = "Ordinary",
            Number = 1, IdempotencyKey = "request-1", IssuerBusinessName = "Emisor", IssuerTaxId = "X",
            IssuerFiscalAddress = "Calle 1", IssuerPostalCode = "28000", IssuerCity = "Madrid", IssuerCountryCode = "ES",
            CustomerCodeSnapshot = "CLI", CustomerNameSnapshot = "Cliente", CustomerTaxIdSnapshot = "Y",
            CreatedAt = At, UpdatedAt = At, GrossAmount = 20m, TaxableBase = 20m, VatAmount = 4.2m,
            TotalAmount = 24.2m, AmountPayable = 24.2m
        };
        foreach (var order in new[] { 1, 0 })
        {
            invoice.Lines.Add(new InvoiceLine
            {
                Id = Id(10 + order), OrganizationId = invoice.OrganizationId, InvoiceId = invoice.Id,
                LineOrder = order, DescriptionSnapshot = "Línea " + order, Quantity = 1m, UnitPrice = 10m,
                GrossAmount = 10m, NetAmount = 10m, VatRuleCodeSnapshot = "IVA21", VatRuleDescriptionSnapshot = "General",
                VatRatePercentSnapshot = 21m, BillingRuleVersionNumberSnapshot = 1
            });
            invoice.TaxBreakdowns.Add(new InvoiceTaxBreakdown
            {
                Id = Id(20 + order), OrganizationId = invoice.OrganizationId, InvoiceId = invoice.Id,
                VatRuleCodeSnapshot = "IVA21", VatRuleDescriptionSnapshot = "General", VatRatePercentSnapshot = 21m,
                BillingRuleVersionNumberSnapshot = 1, BaseBeforeGlobalDiscount = 10m, TaxableBase = 10m, VatAmount = 2.1m
            });
            invoice.WithholdingBreakdowns.Add(new InvoiceWithholdingBreakdown
            {
                Id = Id(30 + order), OrganizationId = invoice.OrganizationId, InvoiceId = invoice.Id,
                RuleCodeSnapshot = "RET", RuleDescriptionSnapshot = "Profesional", RuleVersionNumberSnapshot = 1,
                ApplicationBaseCodeSnapshot = "PROFESSIONAL_IRPF_EXCLUDING_VAT", BaseAmount = 10m, RatePercent = 15m, WithholdingAmount = 1.5m
            });
        }
        return invoice;
    }

    private static InvoiceRelation RelationFixture(bool rectifying) => new()
    {
        Id = Id(1), OrganizationId = Id(2), OriginalInvoiceId = Id(3), CorrectiveInvoiceId = rectifying ? Id(4) : null,
        RelationType = rectifying ? InvoiceRelationType.Rectification : InvoiceRelationType.Cancellation,
        IdempotencyKey = "request", CreatedAt = At, CreatedByUserId = Id(5)
    };

    private static ImportBatch BatchFixture() => new()
    {
        Id = Id(1), OrganizationId = Id(2), InitiatedByMembershipId = Id(3), InitiatedByUserId = Id(4),
        ReceivedAt = At, FileName = "prueba.csv", FileFormat = "CSV", CompletedAt = At.AddSeconds(1), Status = ImportBatchStatus.Completed
    };

    private static ImportResultIntegritySource ResultFixture(ImportBatch batch) => new(new ImportResult
    {
        Id = Id(10), OrganizationId = batch.OrganizationId, ImportBatchId = batch.Id, OperationId = "op-1",
        SourceRowsJson = "[3,2]", Status = ImportResultStatus.Rejected, ErrorCode = "error", ErrorMessage = "Incidencia ficticia",
        CreatedAt = At, UpdatedAt = At
    }, "[{\"rowNumber\":null,\"message\":\"Incidencia ficticia\",\"field\":null,\"code\":\"error\"}]");

    private static void AssertFields(JsonElement element, string expected)
        => Assert.Equal(expected.Split(' ').Order(StringComparer.Ordinal), element.EnumerateObject().Select(x => x.Name));

    private static void AssertSorted(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var properties = element.EnumerateObject().ToArray();
            Assert.Equal(properties.Select(x => x.Name).Order(StringComparer.Ordinal), properties.Select(x => x.Name));
            foreach (var property in properties) AssertSorted(property.Value);
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) AssertSorted(item);
    }
}
