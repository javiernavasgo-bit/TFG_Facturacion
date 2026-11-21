namespace TFG.Infrastructure.Persistence;

public interface IRlsContextInitializer
{
    Task SetUserIdAsync(Guid userId, CancellationToken cancellationToken);

    Task SetOrganizationIdAsync(Guid organizationId, CancellationToken cancellationToken);
}
