using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Authorization;

public sealed class OrganizationRequestContextMiddleware
{
    private readonly RequestDelegate _next;

    public OrganizationRequestContextMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        ApplicationDbContext dbContext,
        IRlsContextInitializer rlsContext,
        CurrentOrganizationAccess currentAccess)
    {
        // Las rutas anónimas de cuenta gestionan su propia autenticación y pueden abrir su propia transacción.
        // Una cookie antigua no debe darles un contexto de empresa.
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await _next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            await _next(context);
            return;
        }

        var userIdValue = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdValue, out var userId))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var independentUnits = context.GetEndpoint()?.Metadata
            .GetMetadata<IndependentOrganizationTransactionsAttribute>() is not null;
        await using var transaction = await dbContext.Database
            .BeginTransactionAsync(context.RequestAborted);

        // Fijamos primero el usuario para que RLS permita leer su membresía.
        // El contexto de empresa se establece después de validarla.
        await rlsContext.SetUserIdAsync(userId, context.RequestAborted);
        var membership = await dbContext.OrganizationMemberships
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == userId
                && x.IsActive
                && dbContext.Users.Any(user => user.Id == userId && user.IsActive),
                context.RequestAborted);

        if (membership is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        await rlsContext.SetOrganizationIdAsync(
            membership.OrganizationId,
            context.RequestAborted);

        var permissionNames = await dbContext.OrganizationPermissionGrants
            .AsNoTracking()
            .Where(x => x.OrganizationMembershipId == membership.Id
                && x.OrganizationId == membership.OrganizationId)
            .Select(x => x.Permission)
            .ToListAsync(context.RequestAborted);

        var role = Enum.TryParse<OrganizationRole>(membership.Role, out var parsedRole)
            && Enum.IsDefined(parsedRole)
                ? parsedRole
                : (OrganizationRole?)null;

        var grants = permissionNames
            .Select(permissionName => Enum.TryParse<OrganizationPermission>(permissionName, out var permission)
                && Enum.IsDefined(permission)
                    ? permission
                    : (OrganizationPermission?)null)
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .ToHashSet();

        currentAccess.SetMembership(
            userId,
            membership.OrganizationId,
            membership.Id,
            role,
            grants);

        if (independentUnits)
        {
            // El middleware ya ha validado la identidad y la membresía.
            // Libera la conexión para que el endpoint abra una transacción por unidad de trabajo.
            await transaction.CommitAsync(context.RequestAborted);
            if (dbContext.Database.IsRelational())
            {
                await dbContext.Database.CloseConnectionAsync();
            }
            await _next(context);
            return;
        }

        await _next(context);

        // La API responde con 401 o 403 en lugar de redirigir al fallar el acceso.
        // Solo se confirman las escrituras si la petición termina con una respuesta 2xx.
        if (context.Response.StatusCode is >= StatusCodes.Status200OK
            and < StatusCodes.Status300MultipleChoices)
        {
            await transaction.CommitAsync(context.RequestAborted);
        }
    }
}
