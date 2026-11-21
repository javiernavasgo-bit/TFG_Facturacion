using Microsoft.EntityFrameworkCore;
using Npgsql;
using TFG.Application.Customers;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Infrastructure.Customers;

public sealed class EfCustomerRepository(ApplicationDbContext dbContext) : ICustomerRepository
{
    public async Task<IReadOnlyList<CustomerView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
        => await dbContext.Customers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .OrderBy(x => x.Name).ThenBy(x => x.Code)
            .Select(x => ToView(x))
            .ToListAsync(cancellationToken);

    public Task<CustomerView?> GetAsync(Guid organizationId, Guid customerId, CancellationToken cancellationToken)
        => dbContext.Customers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == customerId)
            .Select(x => ToView(x))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<CustomerView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken)
        => dbContext.Customers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Code == code)
            .Select(x => ToView(x))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<bool> CodeExistsAsync(Guid organizationId, string code, Guid? exceptCustomerId, CancellationToken cancellationToken)
        => dbContext.Customers.AnyAsync(x => x.OrganizationId == organizationId
            && x.Code == code && (!exceptCustomerId.HasValue || x.Id != exceptCustomerId.Value), cancellationToken);

    public Task<bool> TaxIdExistsAsync(Guid organizationId, string taxId, Guid? exceptCustomerId, CancellationToken cancellationToken)
        => dbContext.Customers.AnyAsync(x => x.OrganizationId == organizationId
            && x.TaxId == taxId && (!exceptCustomerId.HasValue || x.Id != exceptCustomerId.Value), cancellationToken);

    public async Task<CustomerView> AddAsync(Guid organizationId, CustomerData data, CancellationToken cancellationToken)
    {
        var customer = new Customer { Id = Guid.NewGuid(), OrganizationId = organizationId };
        Apply(customer, data);
        dbContext.Customers.Add(customer);
        await SaveAsync(cancellationToken);
        return ToView(customer);
    }

    public async Task<CustomerView?> UpdateAsync(Guid organizationId, Guid customerId, CustomerData data, CancellationToken cancellationToken)
    {
        var customer = await dbContext.Customers.SingleOrDefaultAsync(
            x => x.OrganizationId == organizationId && x.Id == customerId, cancellationToken);
        if (customer is null) return null;
        Apply(customer, data);
        await SaveAsync(cancellationToken);
        return ToView(customer);
    }

    public async Task<CustomerView?> UpdateStatusAsync(Guid organizationId, Guid customerId, bool isActive, CancellationToken cancellationToken)
    {
        var customer = await dbContext.Customers.SingleOrDefaultAsync(
            x => x.OrganizationId == organizationId && x.Id == customerId, cancellationToken);
        if (customer is null) return null;
        customer.IsActive = isActive;
        await SaveAsync(cancellationToken);
        return ToView(customer);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres
            && postgres.ConstraintName is "UX_Customer_Organization_Code" or "UX_Customer_Organization_TaxId")
        {
            var field = postgres.ConstraintName.EndsWith("Code", StringComparison.Ordinal) ? "código" : "NIF";
            throw new CustomerConflictException(field);
        }
    }

    private static void Apply(Customer customer, CustomerData data)
    {
        customer.Code = data.Code;
        customer.Name = data.Name;
        customer.TaxId = data.TaxId;
        customer.FiscalAddress = data.FiscalAddress;
        customer.PostalCode = data.PostalCode;
        customer.City = data.City;
        customer.Province = data.Province;
        customer.CountryCode = data.CountryCode;
        customer.Email = data.Email;
        customer.Phone = data.Phone;
    }

    private static CustomerView ToView(Customer customer)
        => new(customer.Id, customer.Code, customer.Name, customer.TaxId,
            customer.FiscalAddress, customer.PostalCode, customer.City,
            customer.Province, customer.CountryCode, customer.Email, customer.Phone, customer.IsActive);
}
