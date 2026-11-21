namespace TFG.Application.Products;

public interface IProductRepository
{
    Task<IReadOnlyList<ProductView>> ListAsync(Guid organizationId, CancellationToken cancellationToken);
    Task<ProductView?> GetAsync(Guid organizationId, Guid productId, CancellationToken cancellationToken);
    Task<ProductView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken);
    Task<bool> CodeExistsAsync(Guid organizationId, string code, Guid? exceptProductId, CancellationToken cancellationToken);
    Task<ProductView> AddAsync(Guid organizationId, ProductData data, CancellationToken cancellationToken);
    Task<ProductView?> UpdateAsync(Guid organizationId, Guid productId, ProductData data, CancellationToken cancellationToken);
}
