namespace TFG.Application.Customers;

public sealed record CustomerData(
    string Code,
    string Name,
    string TaxId,
    string? FiscalAddress,
    string? PostalCode,
    string? City,
    string? Province,
    string? CountryCode,
    string? Email,
    string? Phone);

public sealed record CustomerView(
    Guid Id,
    string Code,
    string Name,
    string TaxId,
    string? FiscalAddress,
    string? PostalCode,
    string? City,
    string? Province,
    string? CountryCode,
    string? Email,
    string? Phone,
    bool IsActive);

public sealed class CustomerValidationException(
    IReadOnlyDictionary<string, string[]> errors) : Exception("Los datos del cliente no son válidos.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

public sealed class CustomerConflictException(string field)
    : Exception($"Ya existe un cliente con ese {field} en la empresa.")
{
    public string Field { get; } = field;
}
