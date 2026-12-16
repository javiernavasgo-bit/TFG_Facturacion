using TFG.Application.Integrity;
using TFG.Domain.Entities;

namespace TFG.Tests;

public sealed class InvoiceIntegritySealerTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(150)]
    public void IssuedInvoiceUsesUnchangedContractForEveryLine(int lines)
    {
        var invoice = Fixture(lines);
        var expected = IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(invoice));
        InvoiceIntegritySealer.SealIssuedInvoice(invoice);
        Assert.Equal((short)1, invoice.IntegrityVersion);
        Assert.Equal(IntegrityCanonicalizer.Sha256Hex(expected), invoice.IntegrityHash);
        Assert.Equal(expected, IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(invoice)));
        Assert.Equal(lines, invoice.Lines.Count);
        Assert.Throws<InvalidOperationException>(() => InvoiceIntegritySealer.SealIssuedInvoice(invoice));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RelationsUseTheirOwnContractAndCannotBeResealed(bool rectification)
    {
        var relation = Relation(rectification);
        var projection = rectification ? IntegrityProjections.RectificationRelation(relation)
            : IntegrityProjections.Cancellation(relation);
        var expected = IntegrityCanonicalizer.Compute(projection);
        InvoiceIntegritySealer.SealRelation(relation);
        Assert.Equal(expected.Version, relation.IntegrityVersion);
        Assert.Equal(expected.Sha256, relation.IntegrityHash);
        Assert.Throws<InvalidOperationException>(() => InvoiceIntegritySealer.SealRelation(relation));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartialExistingSealIsNeverOverwritten(bool versionOnly)
    {
        var invoice = Fixture(1);
        var relation = Relation(false);
        invoice.IntegrityVersion = relation.IntegrityVersion = versionOnly ? (short)1 : null;
        invoice.IntegrityHash = relation.IntegrityHash = versionOnly ? null : new string('a', 64);
        Assert.Throws<InvalidOperationException>(() => InvoiceIntegritySealer.SealIssuedInvoice(invoice));
        Assert.Throws<InvalidOperationException>(() => InvoiceIntegritySealer.SealRelation(relation));
    }

    [Fact]
    public void DraftAndUnalignedHistoricalDateFailWithoutAssigningSeal()
    {
        var invoice = Fixture(1);
        invoice.Status = InvoiceStatus.Draft;
        Assert.Throws<ArgumentException>(() => InvoiceIntegritySealer.SealIssuedInvoice(invoice));
        invoice.Status = InvoiceStatus.Issued;
        invoice.CreatedAt = At.AddTicks(1);
        Assert.Throws<ArgumentException>(() => InvoiceIntegritySealer.SealIssuedInvoice(invoice));
        Assert.Equal(At.AddTicks(1), invoice.CreatedAt);
        Assert.Null(invoice.IntegrityVersion);
        Assert.Null(invoice.IntegrityHash);
    }

    [Fact]
    public void InvalidRelationDoesNotAcquireSeal()
    {
        var relation = Relation(false);
        relation.RelationType = (InvoiceRelationType)99;
        Assert.Throws<ArgumentException>(() => InvoiceIntegritySealer.SealRelation(relation));
        relation.RelationType = InvoiceRelationType.Rectification;
        Assert.Throws<ArgumentException>(() => InvoiceIntegritySealer.SealRelation(relation));
        Assert.Null(relation.IntegrityVersion);
        Assert.Null(relation.IntegrityHash);
    }

    [Fact]
    public void TemporalNormalizationChangesOnlyOffsetAndSubMicrosecondTicks()
    {
        var original = At.ToOffset(TimeSpan.FromHours(2)).AddTicks(9);
        var normalized = InvoiceIntegritySealer.ToUtcMicroseconds(original);
        Assert.Equal(TimeSpan.Zero, normalized.Offset);
        Assert.Equal(At, normalized);
        Assert.Equal(normalized, InvoiceIntegritySealer.ToUtcMicroseconds(normalized));
    }

    [Fact]
    public void SnapshotsTaxesWithholdingsAndLinesAreProtected()
    {
        var invoice = Fixture(2);
        var initial = IntegrityCanonicalizer.Compute(IntegrityProjections.Invoice(invoice)).Sha256;
        invoice.CustomerNameSnapshot += " cambiado";
        Assert.NotEqual(initial, IntegrityCanonicalizer.Compute(IntegrityProjections.Invoice(invoice)).Sha256);
        invoice.CustomerNameSnapshot = "Cliente ficticio";
        invoice.TaxBreakdowns.Single().VatAmount += 1m;
        Assert.NotEqual(initial, IntegrityCanonicalizer.Compute(IntegrityProjections.Invoice(invoice)).Sha256);
        invoice.TaxBreakdowns.Single().VatAmount -= 1m;
        invoice.WithholdingBreakdowns.Single().WithholdingAmount += 1m;
        Assert.NotEqual(initial, IntegrityCanonicalizer.Compute(IntegrityProjections.Invoice(invoice)).Sha256);
        invoice.WithholdingBreakdowns.Single().WithholdingAmount -= 1m;
        invoice.Lines.Last().DescriptionSnapshot += " cambiado";
        Assert.NotEqual(initial, IntegrityCanonicalizer.Compute(IntegrityProjections.Invoice(invoice)).Sha256);
    }

    private static InvoiceRelation Relation(bool rectification) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), OriginalInvoiceId = Guid.NewGuid(),
        CorrectiveInvoiceId = rectification ? Guid.NewGuid() : null,
        RelationType = rectification ? InvoiceRelationType.Rectification : InvoiceRelationType.Cancellation,
        IdempotencyKey = "rf09-relation-test", CreatedAt = At, CreatedByUserId = Guid.NewGuid()
    };

    private static Invoice Fixture(int lines)
    {
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), CustomerId = Guid.NewGuid(),
            BillingRuleVersionId = Guid.NewGuid(), InvoiceDate = new(2026, 11, 24), IssuedAt = At,
            CreatedAt = At, UpdatedAt = At, Status = InvoiceStatus.Issued, InvoiceSeriesId = Guid.NewGuid(),
            SeriesFiscalYear = 2026, SeriesCodeSnapshot = "FAC", DocumentTypeSnapshot = "Ordinary", Number = 1,
            IdempotencyKey = "rf09-invoice-test", IssuerBusinessName = "Emisor ficticio", IssuerTaxId = "TEST",
            IssuerFiscalAddress = "Calle ficticia", IssuerPostalCode = "00000", IssuerCity = "Madrid",
            IssuerCountryCode = "ES", CustomerCodeSnapshot = "TEST", CustomerNameSnapshot = "Cliente ficticio",
            CustomerTaxIdSnapshot = "TEST"
        };
        for (var i = 0; i < lines; i++)
            invoice.Lines.Add(new InvoiceLine { Id = Guid.NewGuid(), OrganizationId = invoice.OrganizationId,
                InvoiceId = invoice.Id, LineOrder = i, DescriptionSnapshot = "Servicio ficticio", Quantity = 1,
                UnitPrice = 100, GrossAmount = 100, NetAmount = 100, VatRuleCodeSnapshot = "IVA21",
                VatRuleDescriptionSnapshot = "General", VatRatePercentSnapshot = 21, BillingRuleVersionNumberSnapshot = 1 });
        invoice.TaxBreakdowns.Add(new InvoiceTaxBreakdown { Id = Guid.NewGuid(), OrganizationId = invoice.OrganizationId,
            InvoiceId = invoice.Id, VatRuleCodeSnapshot = "IVA21", VatRuleDescriptionSnapshot = "General",
            VatRatePercentSnapshot = 21, BillingRuleVersionNumberSnapshot = 1, TaxableBase = 100 * lines, VatAmount = 21 * lines });
        invoice.WithholdingBreakdowns.Add(new InvoiceWithholdingBreakdown { Id = Guid.NewGuid(), OrganizationId = invoice.OrganizationId,
            InvoiceId = invoice.Id, RuleCodeSnapshot = "IRPF", RuleDescriptionSnapshot = "Profesional", RuleVersionNumberSnapshot = 1,
            ApplicationBaseCodeSnapshot = "PROFESSIONAL_IRPF_EXCLUDING_VAT", BaseAmount = 100 * lines, RatePercent = 15,
            WithholdingAmount = 15 * lines });
        return invoice;
    }
}
