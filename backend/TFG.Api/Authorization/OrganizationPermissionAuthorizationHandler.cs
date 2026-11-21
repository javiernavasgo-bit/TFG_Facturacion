using Microsoft.AspNetCore.Authorization;
using TFG.Application.Authorization;

namespace TFG.Api.Authorization;

public sealed class OrganizationPermissionAuthorizationHandler
    : AuthorizationHandler<OrganizationPermissionRequirement>
{
    private readonly ICurrentOrganizationAccess _currentAccess;

    public OrganizationPermissionAuthorizationHandler(
        ICurrentOrganizationAccess currentAccess)
    {
        _currentAccess = currentAccess;
    }

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        OrganizationPermissionRequirement requirement)
    {
        if (_currentAccess.OrganizationId is not null
            && _currentAccess.Role is { } role
            && OrganizationPermissionPolicy.Allows(
                role,
                membershipIsActive: true,
                requirement.Permission,
                _currentAccess.IndividuallyGrantedPermissions))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
