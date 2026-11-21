using TFG.Application.Authorization;

namespace TFG.Api.Authorization;

public sealed class CurrentOrganizationAccess : ICurrentOrganizationAccess
{
    private IReadOnlySet<OrganizationPermission> _grants
        = new HashSet<OrganizationPermission>();

    public Guid UserId { get; private set; }

    public Guid? OrganizationId { get; private set; }

    public Guid? MembershipId { get; private set; }

    public OrganizationRole? Role { get; private set; }

    public IReadOnlySet<OrganizationPermission> IndividuallyGrantedPermissions
        => _grants;

    public void SetMembership(
        Guid userId,
        Guid organizationId,
        Guid membershipId,
        OrganizationRole? role,
        IReadOnlySet<OrganizationPermission> grants)
    {
        UserId = userId;
        OrganizationId = organizationId;
        MembershipId = membershipId;
        Role = role;
        _grants = grants;
    }
}
