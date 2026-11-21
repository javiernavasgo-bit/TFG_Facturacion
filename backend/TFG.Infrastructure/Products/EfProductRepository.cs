using Microsoft.EntityFrameworkCore;
using Npgsql;
using TFG.Application.Products;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Infrastructure.Products;

public sealed class EfProductRepository(ApplicationDbContext dbContext) : IProductRepository
{
    public async Task<IReadOnlyList<ProductView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
        => await dbContext.Products.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .OrderByDescending(x => x.IsEnabled).ThenBy(x => x.Description).ThenBy(x => x.Code)
            .Select(x => ToView(x))
            .ToListAsync(cancellationToken);

    public Task<ProductView?> GetAsync(Guid organizationId, Guid productId, CancellationToken cancellationToken)
        => dbContext.Products.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == productId)
            .Select(x => ToView(x))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<ProductView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken)
        => dbContext.Products.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Code == code)
            .Select(x => ToView(x))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<bool> CodeExistsAsync(Guid organizationId, string code, Guid? exceptProductId, CancellationToken cancellationToken)
        => dbContext.Products.AnyAsync(x => x.OrganizationId == organizationId
            && x.Code == code && (!exceptProductId.HasValue || x.Id != exceptProductId.Value), cancellationToken);

    public async Task<ProductView> AddAsync(Guid organizationId, ProductData data, CancellationToken cancellationToken)
    {
        var product = new Product { Id = Guid.NewGuid(), OrganizationId = organizationId };
        Apply(product, data);
        dbContext.Products.Add(product);
        await SaveAsync(cancellationToken);
        return ToView(product);
    }

    public async Task<ProductView?> UpdateAsync(Guid organizationId, Guid productId, ProductData data, CancellationToken cancellationToken)
    {
        var product = await dbContext.Products.SingleOrDefaultAsync(
            x => x.OrganizationId == organizationId && x.Id == productId, cancellationToken);
        if (product is null) return null;
        Apply(product, data);
        await SaveAsync(cancellationToken);
        return ToView(product);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres
            && postgres.ConstraintName == "UX_Product_Organization_Code")
        {
            throw new ProductConflictException();
        }
    }

    private static void Apply(Product product, ProductData data)
    {
        product.Code = data.Code;
        product.Description = data.Description;
        product.IsEnabled = data.IsEnabled;
    }

    private static ProductView ToView(Product product)
        => new(product.Id, product.Code, product.Description, product.IsEnabled);
}
