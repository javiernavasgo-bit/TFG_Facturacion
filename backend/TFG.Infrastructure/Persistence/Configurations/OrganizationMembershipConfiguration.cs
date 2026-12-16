using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Configurations;

public class OrganizationMembershipConfiguration
    : IEntityTypeConfiguration<OrganizationMembership>
{
    public void Configure(EntityTypeBuilder<OrganizationMembership> builder)
    {
        builder.ToTable("OrganizationMembership", table =>
        {
            table.HasCheckConstraint(
                "CK_OrganizationMembership_Role",
                "\"Role\" IN ('Admin', 'Standard')");
        });

        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.Id, x.OrganizationId, x.UserId })
            .HasName("AK_OrganizationMembership_Initiator");

        builder.Property(x => x.Id)
            .ValueGeneratedNever();

        builder.Property(x => x.OrganizationId)
            .IsRequired();

        builder.Property(x => x.UserId)
            .IsRequired();

        builder.Property(x => x.Role)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.CreatedAt)
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        builder.Property(x => x.IsActive)
            .IsRequired();

        // Un usuario solo puede pertenecer a una empresa.
        builder.HasIndex(x => x.UserId)
            .IsUnique();

        // Como máximo un administrador activo por empresa.
        builder.HasIndex(x => x.OrganizationId)
            .IsUnique()
            .HasFilter("\"IsActive\" = TRUE AND \"Role\" = 'Admin'");
    }
}
