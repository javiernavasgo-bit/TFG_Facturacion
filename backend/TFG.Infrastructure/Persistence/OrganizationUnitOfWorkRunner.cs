using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TFG.Application.Authorization;

namespace TFG.Infrastructure.Persistence;

public interface IOrganizationUnitOfWorkRunner
{
    Task<TResult> ExecuteAsync<TResult>(
        OrganizationPermission? requiredPermission,
        Func<IServiceProvider, ApplicationDbContext, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken);
}

/// <summary>
/// Ejecuta una operación de una organización en un ámbito independiente de
/// inyección de dependencias, con su propio DbContext y una transacción de
/// PostgreSQL que se confirma de forma independiente.
/// La petición HTTP debe haber pasado previamente por
/// OrganizationRequestContextMiddleware. Cada nueva transacción vuelve a
/// comprobar la pertenencia del usuario a la organización y establece
/// nuevamente la configuración de RLS, limitada a esa transacción.
/// </summary>
public sealed class OrganizationUnitOfWorkRunner : IOrganizationUnitOfWorkRunner
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ICurrentOrganizationAccess _requestAccess;

    public OrganizationUnitOfWorkRunner(
        IServiceScopeFactory scopeFactory,
        ICurrentOrganizationAccess requestAccess)
    {
        _scopeFactory = scopeFactory;
        _requestAccess = requestAccess;
    }

    public async Task<TResult> ExecuteAsync<TResult>(
        OrganizationPermission? requiredPermission,
        Func<IServiceProvider, ApplicationDbContext, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (_requestAccess.UserId == Guid.Empty
            || _requestAccess.OrganizationId is not { } organizationId
            || _requestAccess.MembershipId is not { } membershipId)
            throw new InvalidOperationException("La operación requiere una membresía autorizada por el middleware.");

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rls = scope.ServiceProvider.GetRequiredService<IRlsContextInitializer>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await rls.SetUserIdAsync(_requestAccess.UserId, cancellationToken);
        var membership = await db.OrganizationMemberships.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == membershipId
                && x.OrganizationId == organizationId
                && x.UserId == _requestAccess.UserId
                && x.IsActive
                && db.Users.Any(user => user.Id == _requestAccess.UserId && user.IsActive),
                cancellationToken);
        if (membership is null)
            throw new UnauthorizedAccessException("La membresía de la solicitud ya no está activa.");

        await rls.SetOrganizationIdAsync(organizationId, cancellationToken);
        var role = Enum.TryParse<OrganizationRole>(membership.Role, out var parsedRole)
            && Enum.IsDefined(parsedRole) ? parsedRole : (OrganizationRole?)null;
        if (requiredPermission is { } permission)
        {
            var grants = await db.OrganizationPermissionGrants.AsNoTracking()
                .Where(x => x.OrganizationMembershipId == membershipId && x.OrganizationId == organizationId)
                .Select(x => x.Permission).ToListAsync(cancellationToken);
            var parsedGrants = grants.Select(value => Enum.TryParse<OrganizationPermission>(value, out var grant)
                    && Enum.IsDefined(grant) ? grant : (OrganizationPermission?)null)
                .Where(value => value.HasValue).Select(value => value!.Value).ToHashSet();
            if (role is null || !OrganizationPermissionPolicy.Allows(role.Value, true, permission, parsedGrants))
                throw new UnauthorizedAccessException("La membresía no conserva el permiso requerido.");
        }

        var result = await operation(scope.ServiceProvider, db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
