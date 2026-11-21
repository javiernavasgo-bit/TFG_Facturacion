namespace TFG.Domain.Entities;

public class OrganizationPermissionGrant
{
    public Guid Id { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid OrganizationMembershipId { get; set; }

    public string Permission { get; set; } = null!;

    public OrganizationMembership OrganizationMembership { get; set; } = null!;
}
