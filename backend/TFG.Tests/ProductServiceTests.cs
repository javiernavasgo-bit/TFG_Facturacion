using TFG.Application.Products;

namespace TFG.Tests;

public sealed class ProductServiceTests
{
    [Fact]
    public async Task CreateNormalizesCodeAndPreservesEnabledState()
    {
        var repository = new InMemoryProductRepository();
        var service = new ProductService(repository);

        var created = await service.CreateAsync(Guid.NewGuid(), new ProductData(" p-01 ", " Servicio ", true), CancellationToken.None);

        Assert.Equal("P-01", created.Code);
        Assert.Equal("Servicio", created.Description);
        Assert.True(created.IsEnabled);
    }

    [Theory]
    [InlineData("", "Descripción", "Code")]
    [InlineData("P-1", " ", "Description")]
    public async Task CreateRejectsMissingRequiredFields(string code, string description, string expectedField)
    {
        var service = new ProductService(new InMemoryProductRepository());

        var exception = await Assert.ThrowsAsync<ProductValidationException>(() =>
            service.CreateAsync(Guid.NewGuid(), new ProductData(code, description, true), CancellationToken.None));

        Assert.Contains(expectedField, exception.Errors.Keys);
    }

    [Fact]
    public async Task ProductCodeUniquenessIsScopedToOrganization()
    {
        var repository = new InMemoryProductRepository();
        var service = new ProductService(repository);
        var organizationA = Guid.NewGuid();
        var organizationB = Guid.NewGuid();

        await service.CreateAsync(organizationA, new ProductData("P-1", "A", true), CancellationToken.None);
        var secondTenantProduct = await service.CreateAsync(organizationB, new ProductData("P-1", "B", true), CancellationToken.None);

        Assert.Equal("P-1", secondTenantProduct.Code);
        await Assert.ThrowsAsync<ProductConflictException>(() =>
            service.CreateAsync(organizationA, new ProductData("p-1", "Duplicate", true), CancellationToken.None));
    }

    private sealed class InMemoryProductRepository : IProductRepository
    {
        private readonly List<StoredProduct> _products = [];

        public Task<IReadOnlyList<ProductView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ProductView>>(_products.Where(p => p.OrganizationId == organizationId)
                .Select(p => p.View).ToArray());

        public Task<ProductView?> GetAsync(Guid organizationId, Guid productId, CancellationToken cancellationToken)
            => Task.FromResult(_products.SingleOrDefault(p => p.OrganizationId == organizationId && p.Id == productId)?.View);

        public Task<ProductView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken)
            => Task.FromResult(_products.SingleOrDefault(p => p.OrganizationId == organizationId && p.Code == code)?.View);

        public Task<bool> CodeExistsAsync(Guid organizationId, string code, Guid? exceptProductId, CancellationToken cancellationToken)
            => Task.FromResult(_products.Any(p => p.OrganizationId == organizationId && p.Code == code && p.Id != exceptProductId));

        public Task<ProductView> AddAsync(Guid organizationId, ProductData data, CancellationToken cancellationToken)
        {
            var stored = new StoredProduct(Guid.NewGuid(), organizationId, data.Code, data.Description, data.IsEnabled);
            _products.Add(stored);
            return Task.FromResult(stored.View);
        }

        public Task<ProductView?> UpdateAsync(Guid organizationId, Guid productId, ProductData data, CancellationToken cancellationToken)
        {
            var index = _products.FindIndex(p => p.OrganizationId == organizationId && p.Id == productId);
            if (index < 0) return Task.FromResult<ProductView?>(null);
            var updated = new StoredProduct(productId, organizationId, data.Code, data.Description, data.IsEnabled);
            _products[index] = updated;
            return Task.FromResult<ProductView?>(updated.View);
        }

        private sealed record StoredProduct(Guid Id, Guid OrganizationId, string Code, string Description, bool IsEnabled)
        {
            public ProductView View => new(Id, Code, Description, IsEnabled);
        }
    }
}
