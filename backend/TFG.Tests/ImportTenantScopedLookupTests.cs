using Microsoft.EntityFrameworkCore;
using TFG.Domain.Entities;
using TFG.Infrastructure.Customers;
using TFG.Infrastructure.Persistence;
using TFG.Infrastructure.Products;

namespace TFG.Tests;

public sealed class ImportTenantScopedLookupTests
{
    [Fact]
    public async Task CustomerAndProductCodeLookupsFilterByExplicitOrganization()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var organizationA = CreateOrganization();
        var organizationB = CreateOrganization();
        var customerA = CreateCustomer(organizationA, "CLI-A");
        var customerB = CreateCustomer(organizationB, "CLI-B");
        var productA = CreateProduct(organizationA, "PROD-A", true);
        var productB = CreateProduct(organizationB, "PROD-B", true);

        await using var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.Organizations.AddRange(organizationA, organizationB);
        db.Customers.AddRange(customerA, customerB);
        db.Products.AddRange(productA, productB);
        await db.SaveChangesAsync();

        var customers = new EfCustomerRepository(db);
        var products = new EfProductRepository(db);
        Assert.NotNull(await customers.FindByCodeAsync(organizationA.Id, "CLI-A", CancellationToken.None));
        Assert.Null(await customers.FindByCodeAsync(organizationA.Id, "CLI-B", CancellationToken.None));
        Assert.NotNull(await products.FindByCodeAsync(organizationA.Id, "PROD-A", CancellationToken.None));
        Assert.Null(await products.FindByCodeAsync(organizationA.Id, "PROD-B", CancellationToken.None));
    }

    private static Organization CreateOrganization() => new()
    {
        Id = Guid.NewGuid(), BusinessName = "Empresa de prueba", TaxId = Guid.NewGuid().ToString("N")[..12],
        FiscalAddress = "Calle de prueba", PostalCode = "28000", City = "Madrid", CreatedAt = DateTime.UtcNow
    };

    private static Customer CreateCustomer(Organization organization, string code) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = organization.Id, Organization = organization,
        Code = code, Name = "Cliente de prueba", TaxId = Guid.NewGuid().ToString("N")[..12]
    };

    private static Product CreateProduct(Organization organization, string code, bool enabled) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = organization.Id, Organization = organization,
        Code = code, Description = "Producto de prueba", IsEnabled = enabled
    };
}
