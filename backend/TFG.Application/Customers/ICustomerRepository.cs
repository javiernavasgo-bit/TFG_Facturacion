namespace TFG.Application.Customers;

public interface ICustomerRepository
{
    Task<IReadOnlyList<CustomerView>> ListAsync(Guid organizationId, CancellationToken cancellationToken);
    Task<CustomerView?> GetAsync(Guid organizationId, Guid customerId, CancellationToken cancellationToken);
    Task<CustomerView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken);
    Task<bool> CodeExistsAsync(Guid organizationId, string code, Guid? exceptCustomerId, CancellationToken cancellationToken);
    Task<bool> TaxIdExistsAsync(Guid organizationId, string taxId, Guid? exceptCustomerId, CancellationToken cancellationToken);
    Task<CustomerView> AddAsync(Guid organizationId, CustomerData data, CancellationToken cancellationToken);
    Task<CustomerView?> UpdateAsync(Guid organizationId, Guid customerId, CustomerData data, CancellationToken cancellationToken);
    Task<CustomerView?> UpdateStatusAsync(Guid organizationId, Guid customerId, bool isActive, CancellationToken cancellationToken);
}
