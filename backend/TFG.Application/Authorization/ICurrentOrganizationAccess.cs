namespace TFG.Application.Authorization;

public interface ICurrentOrganizationAccess
{
    Guid UserId { get; }

    Guid? OrganizationId { get; }

    Guid? MembershipId { get; }

    OrganizationRole? Role { get; }

    IReadOnlySet<OrganizationPermission> IndividuallyGrantedPermissions { get; }
}
