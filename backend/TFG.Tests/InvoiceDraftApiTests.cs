using Microsoft.EntityFrameworkCore;
using TFG.Api.Authorization;
using TFG.Api.Controllers;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

public sealed class InvoiceDraftApiTests
{
    [Fact]
    public async Task OrdinaryDraftRequiresActiveCustomerButCanKeepItsInactiveCustomerDuringEdit()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var organizationId = Guid.NewGuid();
        var original = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId, Code = "C1", Name = "Original", TaxId = "X1" };
        var inactiveAlternative = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId, Code = "C2", Name = "Inactivo", TaxId = "X2", IsActive = false };
        var activeAlternative = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId, Code = "C3", Name = "Activo", TaxId = "X3" };
        var version = new BillingRuleVersion { Id = Guid.NewGuid(), OrganizationId = organizationId, VersionNumber = 1, CreatedAt = DateTimeOffset.UtcNow };
        var vat = new VatRule { Id = Guid.NewGuid(), OrganizationId = organizationId, BillingRuleVersionId = version.Id, Code = "VAT21", Description = "IVA 21", RatePercent = 21, IsEnabled = true };
        db.Organizations.Add(new Organization { Id = organizationId, BusinessName = "Emisor", TaxId = "T1", FiscalAddress = "Dirección", PostalCode = "28000", City = "Madrid", CountryCode = "ES" });
        db.Customers.AddRange(original, inactiveAlternative, activeAlternative);
        db.BillingRuleVersions.Add(version); db.VatRules.Add(vat);
        await db.SaveChangesAsync();
        var access = new CurrentOrganizationAccess();
        access.SetMembership(Guid.NewGuid(), organizationId, Guid.NewGuid(), OrganizationRole.Standard, new HashSet<OrganizationPermission>());
        var controller = new InvoicesController(db, access);
        InvoiceDraftRequest RequestFor(Guid customerId) => new()
        {
            CustomerId = customerId, BillingRuleVersionId = version.Id, InvoiceDate = new DateOnly(2026, 11, 11),
            Lines = [new InvoiceDraftLineRequest { Description = "Servicio", Quantity = 1, UnitPrice = 10, VatRuleId = vat.Id }]
        };

        var createdResult = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(
            await controller.Create(RequestFor(original.Id), CancellationToken.None));
        var created = Assert.IsType<InvoiceDetail>(createdResult.Value);
        original.IsActive = false;

        var keepInactive = await controller.Update(created.Id, RequestFor(original.Id), CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(keepInactive);
        var changeToInactive = await controller.Update(created.Id, RequestFor(inactiveAlternative.Id), CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(changeToInactive);
        var changeToActive = await controller.Update(created.Id, RequestFor(activeAlternative.Id), CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(changeToActive);

        var inactiveCreate = await controller.Create(RequestFor(original.Id), CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(inactiveCreate);
    }

    [Fact]
    public async Task RectifyingDraftKeepsIssuerSnapshotAndInactiveOriginalCustomerWhenEdited()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var organizationId = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId, Code = "C1", Name = "Nombre actual", TaxId = "NIF actual", IsActive = false };
        var otherCustomer = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId, Code = "C2", Name = "Otro", TaxId = "NIF-2" };
        var version = new BillingRuleVersion { Id = Guid.NewGuid(), OrganizationId = organizationId, VersionNumber = 1, CreatedAt = DateTimeOffset.UtcNow };
        var vat = new VatRule { Id = Guid.NewGuid(), OrganizationId = organizationId, BillingRuleVersionId = version.Id, Code = "VAT21", Description = "IVA 21", RatePercent = 21, IsEnabled = true };
        var originalId = Guid.NewGuid();
        var rectification = new Invoice
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, CustomerId = customer.Id,
            BillingRuleVersionId = version.Id, InvoiceDate = new DateOnly(2026, 11, 11), Status = InvoiceStatus.Draft,
            DocumentType = InvoiceDocumentType.Rectifying, RelatedInvoiceId = originalId,
            CustomerCodeSnapshot = "C-HIST", CustomerNameSnapshot = "Nombre histórico", CustomerTaxIdSnapshot = "NIF histórico",
            IssuerBusinessName = "Emisor histórico", IssuerTaxId = "T1", IssuerFiscalAddress = "Dirección", IssuerPostalCode = "28000",
            IssuerCity = "tORREJÓN DE aRDOZ", IssuerCountryCode = "ES",
            IssuerEmail = "historico@example.test", IssuerPhone = "000"
        };
        var organization = new Organization { Id = organizationId, BusinessName = "Emisor", TaxId = "T1",
            FiscalAddress = "Dirección", PostalCode = "28000", City = "tORREJÓN DE aRDOZ", CountryCode = "ES" };
        db.Organizations.Add(organization);
        db.Customers.AddRange(customer, otherCustomer); db.BillingRuleVersions.Add(version); db.VatRules.Add(vat); db.Invoices.Add(rectification);
        await db.SaveChangesAsync();
        organization.City = "Torrejón de Ardoz";
        organization.FiscalAddress = "Dirección actual";
        organization.Email = "actual@example.test";
        organization.Phone = "111";
        await db.SaveChangesAsync();
        var access = new CurrentOrganizationAccess();
        access.SetMembership(Guid.NewGuid(), organizationId, Guid.NewGuid(), OrganizationRole.Standard, new HashSet<OrganizationPermission>());
        var controller = new InvoicesController(db, access);
        InvoiceDraftRequest RequestFor(Guid customerId) => new()
        {
            CustomerId = customerId, BillingRuleVersionId = version.Id, InvoiceDate = rectification.InvoiceDate,
            Lines = [new InvoiceDraftLineRequest { Description = "Corrección", Quantity = 1, UnitPrice = 10, VatRuleId = vat.Id }]
        };

        var edit = await controller.Update(rectification.Id, RequestFor(customer.Id), CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(edit);
        var stored = await db.Invoices.AsNoTracking().Include(x => x.Lines).SingleAsync(x => x.Id == rectification.Id);
        Assert.Equal(originalId, stored.RelatedInvoiceId);
        Assert.Equal("Emisor histórico", stored.IssuerBusinessName);
        Assert.Equal("tORREJÓN DE aRDOZ", stored.IssuerCity);
        Assert.Equal("Dirección", stored.IssuerFiscalAddress);
        Assert.Equal("historico@example.test", stored.IssuerEmail);
        Assert.Equal("000", stored.IssuerPhone);
        Assert.Equal("Corrección", Assert.Single(stored.Lines).DescriptionSnapshot);
        Assert.Equal(12.10m, stored.TotalAmount);
        Assert.Equal(customer.Id, rectification.CustomerId);
        Assert.Equal("C-HIST", rectification.CustomerCodeSnapshot);
        Assert.Equal("Nombre histórico", rectification.CustomerNameSnapshot);
        Assert.Equal("NIF histórico", rectification.CustomerTaxIdSnapshot);

        var changeCustomer = await controller.Update(rectification.Id, RequestFor(otherCustomer.Id), CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.ConflictObjectResult>(changeCustomer);
        Assert.Equal("Nombre histórico", rectification.CustomerNameSnapshot);
    }

    [Fact]
    public async Task CreateDraftUsesAuthenticatedOrganizationAndPersistsSnapshots()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var organizationId = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId,
            Code = "C1", Name = "Cliente", TaxId = "X1" };
        var version = new BillingRuleVersion { Id = Guid.NewGuid(), OrganizationId = organizationId,
            VersionNumber = 1, CreatedAt = DateTimeOffset.UtcNow };
        var vat = new VatRule { Id = Guid.NewGuid(), OrganizationId = organizationId,
            BillingRuleVersionId = version.Id, Code = "VAT21", Description = "IVA 21", RatePercent = 21, IsEnabled = true };
        db.Organizations.Add(new Organization { Id = organizationId, BusinessName = "Emisor",
            TaxId = "T1", FiscalAddress = "Dirección", PostalCode = "28000", City = "Madrid", CountryCode = "ES" });
        db.Customers.Add(customer); db.BillingRuleVersions.Add(version); db.VatRules.Add(vat);
        await db.SaveChangesAsync();

        var access = new CurrentOrganizationAccess();
        access.SetMembership(Guid.NewGuid(), organizationId, Guid.NewGuid(), OrganizationRole.Standard,
            new HashSet<OrganizationPermission>());
        var controller = new InvoicesController(db, access);
        var request = new InvoiceDraftRequest
        {
            CustomerId = customer.Id, BillingRuleVersionId = version.Id,
            InvoiceDate = new DateOnly(2026, 11, 3),
            Lines = [new InvoiceDraftLineRequest { Description = "Servicio", Quantity = 2,
                UnitPrice = 10, VatRuleId = vat.Id }]
        };

        var response = await controller.Create(request, CancellationToken.None);

        Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(response);
        var invoice = await db.Invoices.Include(x => x.Lines).Include(x => x.TaxBreakdowns).SingleAsync();
        Assert.Equal(organizationId, invoice.OrganizationId);
        Assert.Equal("Emisor", invoice.IssuerBusinessName);
        Assert.Equal("Cliente", invoice.CustomerNameSnapshot);
        Assert.Equal(24.20m, invoice.TotalAmount);
        Assert.Single(invoice.Lines); Assert.Single(invoice.TaxBreakdowns);
        Assert.True(version.IsLocked);
        var percentDiscountResponse = await controller.Create(new InvoiceDraftRequest
        {
            CustomerId = customer.Id, BillingRuleVersionId = version.Id, InvoiceDate = request.InvoiceDate,
            Lines = [new InvoiceDraftLineRequest { Description = "Servicio con porcentaje", Quantity = 2,
                UnitPrice = 10, VatRuleId = vat.Id, DiscountPercent = 10 }]
        }, CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(percentDiscountResponse);
        var percentageInvoice = await db.Invoices.Include(x => x.Lines).SingleAsync(x => x.Lines.Any(l => l.DiscountType == InvoiceLineDiscountType.Percentage));
        Assert.Equal(2m, percentageInvoice.Lines.Single().LineDiscountAmount);
        Assert.Equal(18m, percentageInvoice.Lines.Single().NetAmount);
        Assert.Equal(21.78m, percentageInvoice.TotalAmount);

        var amountDiscountResponse = await controller.Create(new InvoiceDraftRequest
        {
            CustomerId = customer.Id, BillingRuleVersionId = version.Id, InvoiceDate = request.InvoiceDate,
            Lines = [new InvoiceDraftLineRequest { Description = "Servicio con importe", Quantity = 1,
                UnitPrice = 10, VatRuleId = vat.Id, DiscountAmount = 1 }]
        }, CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(amountDiscountResponse);
        var amountInvoice = await db.Invoices.Include(x => x.Lines).SingleAsync(x => x.Lines.Any(l => l.DiscountType == InvoiceLineDiscountType.Amount));
        Assert.Equal(1m, amountInvoice.Lines.Single().LineDiscountAmount);
        Assert.Equal(9m, amountInvoice.Lines.Single().NetAmount);
        Assert.Equal(10.89m, amountInvoice.TotalAmount);

        var nextVersion = new BillingRuleVersion { Id = Guid.NewGuid(), OrganizationId = organizationId,
            VersionNumber = 2, CreatedAt = DateTimeOffset.UtcNow };
        db.BillingRuleVersions.Add(nextVersion);
        db.VatRules.Add(new VatRule { Id = Guid.NewGuid(), OrganizationId = organizationId,
            BillingRuleVersionId = nextVersion.Id, Code = "VAT10", Description = "IVA 10", RatePercent = 10, IsEnabled = true });
        await db.SaveChangesAsync();
        var updateResponse = await controller.Update(invoice.Id, new InvoiceDraftRequest
        {
            CustomerId = customer.Id, BillingRuleVersionId = version.Id, InvoiceDate = request.InvoiceDate,
            Lines = [new InvoiceDraftLineRequest { Description = "Servicio actualizado", Quantity = 2,
                UnitPrice = 10, VatRuleId = vat.Id, DiscountAmount = 2 }]
        }, CancellationToken.None);
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(updateResponse);
        await db.Entry(invoice).Collection(x => x.Lines).LoadAsync();
        Assert.Equal(2m, invoice.Lines.Single().LineDiscountAmount);
        Assert.Equal(18m, invoice.Lines.Single().NetAmount);
        Assert.Equal(21.78m, invoice.TotalAmount);
        var detailResponse = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(
            await controller.Get(invoice.Id, CancellationToken.None));
        var snapshot = Assert.IsType<InvoiceDetail>(detailResponse.Value);
        Assert.Equal(version.Id, snapshot.BillingRuleVersionId);
        Assert.Equal(21m, snapshot.TaxBreakdowns.Single().VatRatePercentSnapshot);
    }

    [Fact]
    public async Task DraftPersistsSupportedProfessionalWithholdingSnapshot()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var organizationId = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId, Code = "C1", Name = "Cliente", TaxId = "X1" };
        var version = new BillingRuleVersion { Id = Guid.NewGuid(), OrganizationId = organizationId, VersionNumber = 1, CreatedAt = DateTimeOffset.UtcNow };
        var vat = new VatRule { Id = Guid.NewGuid(), OrganizationId = organizationId, BillingRuleVersionId = version.Id, Code = "V", Description = "IVA", RatePercent = 21, IsEnabled = true };
        var withholding = new WithholdingRule { Id = Guid.NewGuid(), OrganizationId = organizationId, BillingRuleVersionId = version.Id, Code = "W", Description = "Retención", RatePercent = 10, ApplicationBaseCode = "PROFESSIONAL_IRPF_EXCLUDING_VAT", IsEnabled = true };
        db.Organizations.Add(new Organization { Id = organizationId, BusinessName = "Emisor", TaxId = "T1", FiscalAddress = "D", PostalCode = "28000", City = "Madrid", CountryCode = "ES" });
        db.Customers.Add(customer); db.BillingRuleVersions.Add(version); db.VatRules.Add(vat); db.WithholdingRules.Add(withholding);
        await db.SaveChangesAsync();
        var access = new CurrentOrganizationAccess();
        access.SetMembership(Guid.NewGuid(), organizationId, Guid.NewGuid(), OrganizationRole.Standard, new HashSet<OrganizationPermission>());
        var controller = new InvoicesController(db, access);
        var response = await controller.Create(new InvoiceDraftRequest { CustomerId = customer.Id, BillingRuleVersionId = version.Id,
            InvoiceDate = new DateOnly(2026, 11, 3), Lines = [new InvoiceDraftLineRequest { Description = "Servicio", Quantity = 1, UnitPrice = 10,
                VatRuleId = vat.Id, WithholdingRuleId = withholding.Id }] }, CancellationToken.None);
        var created = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(response);
        var detail = Assert.IsType<InvoiceDetail>(created.Value);
        Assert.Equal(1m, detail.WithholdingAmount);
        Assert.Equal(12.10m, detail.TotalAmount);
        Assert.Equal(11.10m, detail.AmountPayable);
        Assert.Equal("PROFESSIONAL_IRPF_EXCLUDING_VAT", detail.WithholdingBreakdowns.Single().ApplicationBaseCodeSnapshot);
    }
}
