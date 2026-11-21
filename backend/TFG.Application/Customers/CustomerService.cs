using System.Net.Mail;

namespace TFG.Application.Customers;

public sealed class CustomerService(ICustomerRepository repository)
{
    public Task<IReadOnlyList<CustomerView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
        => repository.ListAsync(organizationId, cancellationToken);

    public Task<CustomerView?> GetAsync(Guid organizationId, Guid customerId, CancellationToken cancellationToken)
        => repository.GetAsync(organizationId, customerId, cancellationToken);

    public Task<CustomerView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken)
        => repository.FindByCodeAsync(organizationId, code?.Trim().ToUpperInvariant() ?? string.Empty, cancellationToken);

    public async Task<CustomerView> CreateAsync(Guid organizationId, CustomerData input, CancellationToken cancellationToken)
    {
        var data = ValidateAndNormalize(input);
        await EnsureUniqueAsync(organizationId, data, null, cancellationToken);
        return await repository.AddAsync(organizationId, data, cancellationToken);
    }

    public async Task<CustomerView?> UpdateAsync(Guid organizationId, Guid customerId, CustomerData input, CancellationToken cancellationToken)
    {
        var data = ValidateAndNormalize(input);
        if (await repository.GetAsync(organizationId, customerId, cancellationToken) is null)
        {
            return null;
        }

        await EnsureUniqueAsync(organizationId, data, customerId, cancellationToken);
        return await repository.UpdateAsync(organizationId, customerId, data, cancellationToken);
    }

    public Task<CustomerView?> UpdateStatusAsync(Guid organizationId, Guid customerId, bool isActive, CancellationToken cancellationToken)
        => repository.UpdateStatusAsync(organizationId, customerId, isActive, cancellationToken);

    private async Task EnsureUniqueAsync(Guid organizationId, CustomerData data, Guid? exceptId, CancellationToken cancellationToken)
    {
        if (await repository.CodeExistsAsync(organizationId, data.Code, exceptId, cancellationToken))
        {
            throw new CustomerConflictException("código");
        }

        if (await repository.TaxIdExistsAsync(organizationId, data.TaxId, exceptId, cancellationToken))
        {
            throw new CustomerConflictException("NIF");
        }
    }

    private static CustomerData ValidateAndNormalize(CustomerData input)
    {
        var data = input with
        {
            Code = input.Code?.Trim().ToUpperInvariant() ?? string.Empty,
            Name = input.Name?.Trim() ?? string.Empty,
            TaxId = input.TaxId?.Trim().ToUpperInvariant() ?? string.Empty,
            FiscalAddress = NormalizeOptional(input.FiscalAddress),
            PostalCode = NormalizeOptional(input.PostalCode),
            City = NormalizeOptional(input.City),
            Province = NormalizeOptional(input.Province),
            CountryCode = NormalizeOptional(input.CountryCode)?.ToUpperInvariant(),
            Email = NormalizeOptional(input.Email),
            Phone = NormalizeOptional(input.Phone)
        };
        var errors = new Dictionary<string, string[]>();
        AddRequired(errors, nameof(data.Code), data.Code, 40);
        AddRequired(errors, nameof(data.Name), data.Name, 200);
        AddRequired(errors, nameof(data.TaxId), data.TaxId, 50);
        AddMax(errors, nameof(data.FiscalAddress), data.FiscalAddress, 250);
        AddMax(errors, nameof(data.PostalCode), data.PostalCode, 20);
        AddMax(errors, nameof(data.City), data.City, 100);
        AddMax(errors, nameof(data.Province), data.Province, 100);
        AddMax(errors, nameof(data.CountryCode), data.CountryCode, 2);
        AddMax(errors, nameof(data.Email), data.Email, 254);
        AddMax(errors, nameof(data.Phone), data.Phone, 30);
        if (data.CountryCode is { Length: > 0 and not 2 })
        {
            errors[nameof(data.CountryCode)] = ["Debe contener dos caracteres ISO 3166-1 alpha-2."];
        }
        if (data.Email is { Length: > 0 } email && !MailAddress.TryCreate(email, out _))
        {
            errors[nameof(data.Email)] = ["El correo electrónico no tiene un formato válido."];
        }

        if (errors.Count != 0)
        {
            throw new CustomerValidationException(errors);
        }

        return data;
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void AddRequired(Dictionary<string, string[]> errors, string field, string value, int maxLength)
    {
        if (value.Length == 0)
        {
            errors[field] = ["Este campo es obligatorio."];
        }
        else
        {
            AddMax(errors, field, value, maxLength);
        }
    }

    private static void AddMax(Dictionary<string, string[]> errors, string field, string? value, int maxLength)
    {
        if (value?.Length > maxLength)
        {
            errors[field] = [$"No puede superar {maxLength} caracteres."];
        }
    }
}
