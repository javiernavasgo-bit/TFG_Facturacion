using Microsoft.AspNetCore.Authorization;
using TFG.Application.Authorization;

namespace TFG.Api.Authorization;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequireOrganizationPermissionAttribute : AuthorizeAttribute
{
    public RequireOrganizationPermissionAttribute(OrganizationPermission permission)
    {
        Policy = OrganizationPermissionPolicyNames.For(permission);
    }
}

public static class OrganizationPermissionPolicyNames
{
    public static string For(OrganizationPermission permission)
        => $"OrganizationPermission:{permission}";
}
