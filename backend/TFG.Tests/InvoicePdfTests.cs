using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TFG.Api.Authorization;
using TFG.Api.Controllers;
using TFG.Api.Invoices.Pdf;
using TFG.Application.Authorization;
using TFG.Application.BillingRules;
using TFG.Domain.Entities;
using TFG.Infrastructure.BillingRules;
using TFG.Infrastructure.Persistence;
using UglyToad.PdfPig;

namespace TFG.Tests;

public sealed class InvoicePdfTests
{
    public InvoicePdfTests()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
    }

    [Fact]
    public void GeneratedPdfContainsHistoricalInvoiceContentAndPaginatesEveryLine()
    {
        var invoice = CreateData(InvoiceDocumentType.Ordinary, lineCount: 70);
        var pdf = new InvoicePdfGenerator().Generate(invoice);
        using var document = PdfDocument.Open(pdf);

        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
        Assert.True(document.NumberOfPages > 1);
        Assert.All(document.GetPages(), page =>
        {
            Assert.InRange((double)page.Width, 594, 597);
            Assert.InRange((double)page.Height, 841, 844);
        });

        var text = string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        var compactText = Regex.Replace(text, "\\s+", "");
        Assert.Contains("FACTURA ORDINARIA", text);
        Assert.Contains("2026-ORD-SERIE-000042", compactText);
        Assert.Contains("EMISOR-SNAPSHOT", text);
        Assert.Contains("CLIENTE-SNAPSHOT", text);
        var searchableText = Regex.Replace(compactText, "[^A-Za-z0-9]", "").ToUpperInvariant();
        Assert.Contains("IVAHISTORICO", searchableText);
        Assert.Contains("EXENCION", searchableText);
        Assert.Contains("HISTORICA", searchableText);
        Assert.Contains("RETENCIONHISTORICA", searchableText);
        Assert.Contains("Descuentos por línea", text);
        Assert.Contains("10,00", compactText);
        Assert.Contains("Descuento global", text);
        Assert.Contains("4,56", compactText);
        Assert.Contains("Total de la factura", text);
        Assert.Contains("1.476,20", compactText);
        Assert.Contains("Importe final a pagar", text);
        Assert.Contains("1.234,56", compactText);
        for (var i = 0; i < invoice.Lines.Count; i++)
            Assert.Contains($"LINEA-{i:000}", text);
    }

    [Fact]
    public void RectifyingPdfShowsItsNumberAndOriginalDocumentNumber()
    {
        var invoice = CreateData(InvoiceDocumentType.Rectifying, lineCount: 1) with
        {
            OriginalDocumentNumber = "2026-ORD-ORIGINAL-000007"
        };

        using var document = PdfDocument.Open(new InvoicePdfGenerator().Generate(invoice));
        var text = string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        var compactText = Regex.Replace(text, "\\s+", "");

        Assert.Contains("FACTURA RECTIFICATIVA SUSTITUTIVA", text);
        Assert.Contains("2026-REC-SERIE-000042", compactText);
        Assert.Contains("2026-ORD-ORIGINAL-000007", compactText);
    }

    [Fact]
    public async Task DownloadAllowsIssuedCancelledInvoiceAndRejectsDraftOrForeignInvoice()
    {
        var organizationId = Guid.NewGuid();
        var otherOrganizationId = Guid.NewGuid();
        var issued = CreateInvoice(organizationId, InvoiceStatus.Issued, 1);
        var draft = CreateInvoice(organizationId, InvoiceStatus.Draft, 2);
        var foreign = CreateInvoice(otherOrganizationId, InvoiceStatus.Issued, 3);
        var rectifying = CreateInvoice(organizationId, InvoiceStatus.Issued, 4);
        rectifying.DocumentType = InvoiceDocumentType.Rectifying;
        rectifying.DocumentTypeSnapshot = "Rectifying";
        rectifying.SeriesCodeSnapshot = "REC";
        rectifying.RelatedInvoiceId = issued.Id;
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(dbOptions);
        db.Invoices.AddRange(issued, draft, foreign, rectifying);
        db.InvoiceRelations.Add(new InvoiceRelation
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, OriginalInvoiceId = issued.Id,
            CorrectiveInvoiceId = null, RelationType = InvoiceRelationType.Cancellation,
            IdempotencyKey = "cancelled-after-issue", CreatedAt = DateTimeOffset.UtcNow,
            CreatedByUserId = Guid.NewGuid()
        });
        await db.SaveChangesAsync();
        var access = new CurrentOrganizationAccess();
        access.SetMembership(Guid.NewGuid(), organizationId, Guid.NewGuid(), OrganizationRole.Standard,
            new HashSet<OrganizationPermission>());
        var controller = new InvoicePdfController(db, access, new InvoicePdfGenerator());

        var download = Assert.IsType<FileContentResult>(await controller.Download(issued.Id, CancellationToken.None));
        Assert.Equal("application/pdf", download.ContentType);
        Assert.EndsWith(".pdf", download.FileDownloadName, StringComparison.OrdinalIgnoreCase);
        using var parsed = PdfDocument.Open(download.FileContents);
        Assert.True(parsed.NumberOfPages > 0);
        var rectification = Assert.IsType<FileContentResult>(await controller.Download(rectifying.Id, CancellationToken.None));
        using var parsedRectification = PdfDocument.Open(rectification.FileContents);
        var rectificationText = string.Join(" ", parsedRectification.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        var compactRectificationText = Regex.Replace(rectificationText, "\\s+", "");
        Assert.Contains("2026-ORD-TEST-000001", compactRectificationText);
        Assert.Contains("2026-REC-REC-000004", compactRectificationText);
        Assert.IsType<ConflictObjectResult>(await controller.Download(draft.Id, CancellationToken.None));
        Assert.IsType<NotFoundResult>(await controller.Download(Guid.NewGuid(), CancellationToken.None));
        Assert.IsType<NotFoundResult>(await controller.Download(foreign.Id, CancellationToken.None));
    }

    [Fact]
    public async Task ChangingOrganizationContactKeepsIssuedValuesAndPdfHistorical()
    {
        var org = new Organization
        {
            Id = Guid.NewGuid(), BusinessName = "Emisor", TaxId = "TEST", FiscalAddress = "Calle histórica 1",
            PostalCode = "28000", City = "Madrid", CountryCode = "ES", IsActive = true
        };
        var invoice = CreateInvoice(org.Id, InvoiceStatus.Issued, 42);
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.AddRange(org, invoice);
        await db.SaveChangesAsync();

        var access = new CurrentOrganizationAccess();
        access.SetMembership(Guid.NewGuid(), org.Id, Guid.NewGuid(), OrganizationRole.Admin, new HashSet<OrganizationPermission>());
        var profile = new OrganizationProfileController(db, access, TimeProvider.System);
        Assert.IsType<OkObjectResult>((await profile.Update(new OrganizationContactUpdate(
            "Domicilio actualizado 99", "28850", "Torrejón de Ardoz", "Madrid", "ES", "000", "new@example.test"), default)).Result);
        db.ChangeTracker.Clear();

        var persisted = await db.Invoices.SingleAsync(x => x.Id == invoice.Id);
        Assert.Equal("Calle histórica 1", persisted.IssuerFiscalAddress);
        Assert.Equal("Madrid", persisted.IssuerCity);
        Assert.Equal(42L, persisted.Number);
        Assert.Equal(invoice.TotalAmount, persisted.TotalAmount);
        Assert.Equal("Domicilio actualizado 99", (await db.Organizations.SingleAsync()).FiscalAddress);
        var pdf = new InvoicePdfController(db, access, new InvoicePdfGenerator());
        var download = Assert.IsType<FileContentResult>(await pdf.Download(invoice.Id, default));
        using var document = PdfDocument.Open(download.FileContents);
        var text = string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        Assert.Contains("Calle histórica 1", text);
        Assert.DoesNotContain("Domicilio actualizado", text);
    }

    [Fact]
    public async Task SavingFiscalCopyPreservesIssuedOrdinaryAndRectifyingSnapshotsAndPdf()
    {
        var organizationId = Guid.NewGuid();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var fiscal = new BillingRuleVersionService(new EfBillingRuleVersionRepository(db));
        var vat = new VatRuleData(null, "IVA-HISTORICO", "IVA general 21 €", 21m, true);
        var input = new BillingRuleVersionData(null, null, [vat], [], []);
        var source = await fiscal.CreateAsync(organizationId, input, default);
        (await db.BillingRuleVersions.SingleAsync()).IsLocked = true;
        var ordinary = CreateInvoice(organizationId, InvoiceStatus.Issued, 1);
        var rectifying = CreateInvoice(organizationId, InvoiceStatus.Issued, 2);
        rectifying.DocumentType = InvoiceDocumentType.Rectifying;
        rectifying.DocumentTypeSnapshot = "Rectifying";
        rectifying.RelatedInvoiceId = ordinary.Id;
        var issued = new[] { ordinary, rectifying };
        foreach (var invoice in issued)
        {
            invoice.BillingRuleVersionId = source.Id;
            invoice.Lines.Single().VatRuleDescriptionSnapshot = vat.Description;
            invoice.TaxBreakdowns.Single().VatRuleDescriptionSnapshot = vat.Description;
        }
        db.Invoices.AddRange(issued);
        await db.SaveChangesAsync();

        var access = new CurrentOrganizationAccess();
        access.SetMembership(Guid.NewGuid(), organizationId, Guid.NewGuid(), OrganizationRole.Admin,
            new HashSet<OrganizationPermission>());
        var pdf = new InvoicePdfController(db, access, new InvoicePdfGenerator());

        async Task<string[]> ReadPdfPages(Guid invoiceId)
        {
            var response = Assert.IsType<FileContentResult>(await pdf.Download(invoiceId, default));
            using var document = PdfDocument.Open(response.FileContents);
            return document.GetPages().Select(page => page.Text).ToArray();
        }

        var before = new[] { await ReadPdfPages(ordinary.Id), await ReadPdfPages(rectifying.Id) };
        await fiscal.CreateAsync(organizationId, input with { VatRules = [vat with { Description = "IVA general 21 %" }] }, default);
        db.ChangeTracker.Clear();

        for (var index = 0; index < issued.Length; index++)
        {
            var historical = issued[index];
            var stored = await db.Invoices.Include(invoice => invoice.Lines).Include(invoice => invoice.TaxBreakdowns)
                .SingleAsync(invoice => invoice.Id == historical.Id);
            Assert.Equal(source.Id, stored.BillingRuleVersionId);
            Assert.Equal(historical.TaxableBase, stored.TaxableBase);
            Assert.Equal(historical.VatAmount, stored.VatAmount);
            Assert.Equal(historical.TotalAmount, stored.TotalAmount);
            var line = Assert.Single(stored.Lines);
            Assert.Equal(source.VersionNumber, line.BillingRuleVersionNumberSnapshot);
            Assert.Equal(vat.RatePercent, line.VatRatePercentSnapshot);
            Assert.Equal(vat.Description, line.VatRuleDescriptionSnapshot);
            Assert.Equal(vat.Description, Assert.Single(stored.TaxBreakdowns).VatRuleDescriptionSnapshot);
            Assert.Equal(before[index], await ReadPdfPages(stored.Id));
        }
    }

    [Fact]
    public void DownloadEndpointRequiresViewInvoicesAndUsesTheExpectedRoute()
    {
        var method = typeof(InvoicePdfController).GetMethod(nameof(InvoicePdfController.Download))!;
        var permission = method.GetCustomAttribute<RequireOrganizationPermissionAttribute>();

        Assert.Equal(OrganizationPermissionPolicyNames.For(OrganizationPermission.ViewInvoices), permission?.Policy);
        Assert.Equal("api/invoices", typeof(InvoicePdfController).GetCustomAttribute<RouteAttribute>()?.Template);
        Assert.Equal("{id:guid}/pdf", method.GetCustomAttribute<HttpGetAttribute>()?.Template);
    }

    private static InvoicePdfData CreateData(InvoiceDocumentType type, int lineCount)
        => new(type, type == InvoiceDocumentType.Rectifying
                ? "2026-REC-SERIE-000042" : "2026-ORD-SERIE-000042",
            null, new DateOnly(2026, 11, 15), "EMISOR-SNAPSHOT", "TAX-EMISOR",
            "Calle histórica 1", "28000", "Madrid", "Madrid", "ES", "emisor@example.test", "+34000000000",
            "CLI-HISTORICO", "CLIENTE-SNAPSHOT", "TAX-CLIENTE", "Dirección del cliente", "28001",
            "Madrid", null, "ES",
            Enumerable.Range(0, lineCount).Select(i => new InvoicePdfLine(
                $"LINEA-{i:000} descripción larga del concepto conservado en la factura emitida",
                2m, 617.28m, InvoiceLineDiscountType.Amount, 10m, 1_234.56m, 10m, 1_224.56m)).ToArray(),
            [new InvoicePdfTax("IVA-HISTORICO", "Impuesto histórico", 21m, false, null, null, 1_220m, 256.20m),
             new InvoicePdfTax("EXENTO-HISTORICO", "Operación exenta", 0m, true, "EX-01", "EXENCION-HISTORICA", 50m, 0m)],
            [new InvoicePdfWithholding("RET-HISTORICA", "RETENCION-HISTORICA", 15m, 100m, 15m)],
            1_234.56m, 10m, 1_224.56m, 4.56m, 1_220m, 256.20m, 15m, 1_476.20m, 1_461.20m);

    private static Invoice CreateInvoice(Guid organizationId, InvoiceStatus status, long number)
    {
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, CustomerId = Guid.NewGuid(),
            BillingRuleVersionId = Guid.NewGuid(), InvoiceDate = new DateOnly(2026, 11, 15),
            Status = status, DocumentType = InvoiceDocumentType.Ordinary,
            DocumentTypeSnapshot = status == InvoiceStatus.Issued ? "Ordinary" : null,
            SeriesCodeSnapshot = status == InvoiceStatus.Issued ? "TEST" : null,
            SeriesFiscalYear = status == InvoiceStatus.Issued ? 2026 : null,
            Number = status == InvoiceStatus.Issued ? number : null,
            IssuedAt = status == InvoiceStatus.Issued ? DateTimeOffset.UtcNow : null,
            IssuerBusinessName = "EMISOR-SNAPSHOT", IssuerTaxId = "TAX-EMISOR",
            IssuerFiscalAddress = "Calle histórica 1", IssuerPostalCode = "28000", IssuerCity = "Madrid",
            IssuerCountryCode = "ES", CustomerCodeSnapshot = "CLI-HISTORICO",
            CustomerNameSnapshot = "CLIENTE-SNAPSHOT", CustomerTaxIdSnapshot = "TAX-CLIENTE",
            GrossAmount = 1_234.56m, NetBeforeGlobalDiscount = 1_234.56m,
            TaxableBase = 1_234.56m, VatAmount = 259.26m, TotalAmount = 1_493.82m,
            AmountPayable = 1_478.82m, WithholdingAmount = 15m,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        invoice.Lines.Add(new InvoiceLine
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, InvoiceId = invoice.Id, LineOrder = 0,
            DescriptionSnapshot = "SERVICIO HISTORICO", Quantity = 2, UnitPrice = 617.28m,
            GrossAmount = 1_234.56m, NetAmount = 1_234.56m,
            VatRuleCodeSnapshot = "IVA-HISTORICO", VatRuleDescriptionSnapshot = "Impuesto histórico",
            VatRatePercentSnapshot = 21m, BillingRuleVersionNumberSnapshot = 1
        });
        invoice.TaxBreakdowns.Add(new InvoiceTaxBreakdown
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, InvoiceId = invoice.Id,
            VatRuleCodeSnapshot = "IVA-HISTORICO", VatRuleDescriptionSnapshot = "Impuesto histórico",
            VatRatePercentSnapshot = 21m, BillingRuleVersionNumberSnapshot = 1,
            BaseBeforeGlobalDiscount = 1_234.56m, TaxableBase = 1_234.56m, VatAmount = 259.26m
        });
        return invoice;
    }
}
