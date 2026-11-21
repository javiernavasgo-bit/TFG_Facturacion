using Microsoft.AspNetCore.Authorization;
using TFG.Application.Authorization;

namespace TFG.Api.Authorization;

public sealed record OrganizationPermissionRequirement(
    OrganizationPermission Permission) : IAuthorizationRequirement;
