using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TFG.Api.Authorization;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/organization/members/{membershipId:guid}/permissions")]
public sealed class OrganizationPermissionsController : ControllerBase
{
    private static readonly HashSet<OrganizationPermission> IndividuallyAssignable =
    [
        OrganizationPermission.ManageClients,
        OrganizationPermission.ManageProducts,
        OrganizationPermission.ImportInvoices
    ];

    private readonly ApplicationDbContext _dbContext;
    private readonly ICurrentOrganizationAccess _currentAccess;
    private readonly IOrganizationMembershipManagementReadService _membershipReadService;

    public OrganizationPermissionsController(
        ApplicationDbContext dbContext,
        ICurrentOrganizationAccess currentAccess,
        IOrganizationMembershipManagementReadService membershipReadService)
    {
        _dbContext = dbContext;
        _currentAccess = currentAccess;
        _membershipReadService = membershipReadService;
    }

    [HttpPut]
    [RequireOrganizationPermission(OrganizationPermission.ManagePermissions)]
    public async Task<IActionResult> Grant(
        Guid membershipId,
        PermissionGrantRequest request)
    {
        if (_currentAccess.OrganizationId is not { } organizationId
            || !Enum.TryParse<OrganizationPermission>(request.Permission, out var permission)
            || !IndividuallyAssignable.Contains(permission))
        {
            return BadRequest(new { error = "El permiso indicado no es asignable." });
        }

        if (!await _membershipReadService.TryEnableAsync(
                User,
                HttpContext.RequestAborted))
        {
            return Forbid();
        }

        var membershipExists = await _dbContext.OrganizationMemberships
            .AnyAsync(
                x => x.Id == membershipId
                    && x.OrganizationId == organizationId
                    && x.IsActive
                    && x.Role == "Standard",
                HttpContext.RequestAborted);

        if (!membershipExists)
        {
            return NotFound();
        }

        var exists = await _dbContext.OrganizationPermissionGrants
            .AnyAsync(
                x => x.OrganizationMembershipId == membershipId
                    && x.OrganizationId == organizationId
                    && x.Permission == permission.ToString(),
                HttpContext.RequestAborted);

        if (!exists)
        {
            _dbContext.OrganizationPermissionGrants.Add(
                new OrganizationPermissionGrant
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    OrganizationMembershipId = membershipId,
                    Permission = permission.ToString()
                });
            await _dbContext.SaveChangesAsync(HttpContext.RequestAborted);
        }

        return NoContent();
    }

    [HttpDelete]
    [RequireOrganizationPermission(OrganizationPermission.ManagePermissions)]
    public async Task<IActionResult> Revoke(
        Guid membershipId,
        [FromQuery] string permission)
    {
        if (_currentAccess.OrganizationId is not { } organizationId
            || !Enum.TryParse<OrganizationPermission>(permission, out var parsedPermission)
            || !IndividuallyAssignable.Contains(parsedPermission))
        {
            return BadRequest(new { error = "El permiso indicado no es asignable." });
        }

        var grant = await _dbContext.OrganizationPermissionGrants
            .SingleOrDefaultAsync(
                x => x.OrganizationMembershipId == membershipId
                    && x.OrganizationId == organizationId
                    && x.Permission == parsedPermission.ToString(),
                HttpContext.RequestAborted);

        if (grant is not null)
        {
            _dbContext.OrganizationPermissionGrants.Remove(grant);
            await _dbContext.SaveChangesAsync(HttpContext.RequestAborted);
        }

        return NoContent();
    }
}

public sealed record PermissionGrantRequest(string Permission);
