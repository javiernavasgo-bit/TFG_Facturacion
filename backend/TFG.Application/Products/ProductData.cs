namespace TFG.Application.Products;

public sealed record ProductData(string Code, string Description, bool IsEnabled);

public sealed record ProductView(Guid Id, string Code, string Description, bool IsEnabled);

public sealed class ProductValidationException(
    IReadOnlyDictionary<string, string[]> errors) : Exception("Los datos del producto no son válidos.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

public sealed class ProductConflictException()
    : Exception("Ya existe un producto con ese código en la empresa.");
