namespace TFG.Application.Products;

public sealed class ProductService(IProductRepository repository)
{
    public Task<IReadOnlyList<ProductView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
        => repository.ListAsync(organizationId, cancellationToken);

    public Task<ProductView?> GetAsync(Guid organizationId, Guid productId, CancellationToken cancellationToken)
        => repository.GetAsync(organizationId, productId, cancellationToken);

    public Task<ProductView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken)
        => repository.FindByCodeAsync(organizationId, code?.Trim().ToUpperInvariant() ?? string.Empty, cancellationToken);

    public async Task<ProductView> CreateAsync(Guid organizationId, ProductData input, CancellationToken cancellationToken)
    {
        var data = ValidateAndNormalize(input);
        await EnsureUniqueAsync(organizationId, data, null, cancellationToken);
        return await repository.AddAsync(organizationId, data, cancellationToken);
    }

    public async Task<ProductView?> UpdateAsync(Guid organizationId, Guid productId, ProductData input, CancellationToken cancellationToken)
    {
        var data = ValidateAndNormalize(input);
        if (await repository.GetAsync(organizationId, productId, cancellationToken) is null)
        {
            return null;
        }

        await EnsureUniqueAsync(organizationId, data, productId, cancellationToken);
        return await repository.UpdateAsync(organizationId, productId, data, cancellationToken);
    }

    private async Task EnsureUniqueAsync(Guid organizationId, ProductData data, Guid? exceptId, CancellationToken cancellationToken)
    {
        if (await repository.CodeExistsAsync(organizationId, data.Code, exceptId, cancellationToken))
        {
            throw new ProductConflictException();
        }
    }

    private static ProductData ValidateAndNormalize(ProductData input)
    {
        var data = input with
        {
            Code = input.Code?.Trim().ToUpperInvariant() ?? string.Empty,
            Description = input.Description?.Trim() ?? string.Empty
        };
        var errors = new Dictionary<string, string[]>();
        AddRequired(errors, nameof(data.Code), data.Code, 40);
        AddRequired(errors, nameof(data.Description), data.Description, 250);
        if (errors.Count != 0)
        {
            throw new ProductValidationException(errors);
        }

        return data;
    }

    private static void AddRequired(Dictionary<string, string[]> errors, string field, string value, int maxLength)
    {
        if (value.Length == 0)
        {
            errors[field] = ["Este campo es obligatorio."];
        }
        else if (value.Length > maxLength)
        {
            errors[field] = [$"No puede superar {maxLength} caracteres."];
        }
    }
}
