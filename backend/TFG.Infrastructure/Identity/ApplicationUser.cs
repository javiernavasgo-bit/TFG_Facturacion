using Microsoft.AspNetCore.Identity;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Identity;

public class ApplicationUser : IdentityUser<Guid>
{
    public DateTime CreatedAt { get; set; }

    public bool IsActive { get; set; } = true;

    public OrganizationMembership? OrganizationMembership { get; set; }
}