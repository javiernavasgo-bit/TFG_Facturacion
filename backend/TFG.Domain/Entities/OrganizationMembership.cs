namespace TFG.Domain.Entities;

public class OrganizationMembership
{
    public Guid Id { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid UserId { get; set; }

    public string Role { get; set; } = "Standard";

    public DateTime CreatedAt { get; set; }

    public bool IsActive { get; set; } = true;

    public Organization Organization { get; set; } = null!;

    public ICollection<OrganizationPermissionGrant> PermissionGrants { get; set; }
        = new List<OrganizationPermissionGrant>();
}
