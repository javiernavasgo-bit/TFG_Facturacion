using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Configurations;

public class OrganizationPermissionGrantConfiguration
    : IEntityTypeConfiguration<OrganizationPermissionGrant>
{
    public void Configure(EntityTypeBuilder<OrganizationPermissionGrant> builder)
    {
        builder.ToTable("OrganizationPermissionGrant", table =>
        {
            table.HasCheckConstraint(
                "CK_OrganizationPermissionGrant_Permission",
                "\"Permission\" IN ('ManageClients', 'ManageProducts', 'ImportInvoices')");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .ValueGeneratedNever();

        builder.Property(x => x.OrganizationId)
            .IsRequired();

        builder.Property(x => x.OrganizationMembershipId)
            .IsRequired();

        builder.Property(x => x.Permission)
            .HasMaxLength(40)
            .IsRequired();

        builder.HasIndex(x => new
        {
            x.OrganizationId,
            x.OrganizationMembershipId,
            x.Permission
        }).IsUnique();

        builder.HasOne(x => x.OrganizationMembership)
            .WithMany(x => x.PermissionGrants)
            .HasForeignKey(x => new
            {
                x.OrganizationMembershipId,
                x.OrganizationId
            })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
