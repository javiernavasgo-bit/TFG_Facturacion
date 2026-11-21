using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Configurations;

public sealed class BillingRuleVersionConfiguration : IEntityTypeConfiguration<BillingRuleVersion>
{
    public void Configure(EntityTypeBuilder<BillingRuleVersion> builder)
    {
        builder.ToTable("BillingRuleVersion");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.OrganizationId).IsRequired();
        builder.Property(x => x.VersionNumber).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.IsLocked).IsRequired().HasDefaultValue(false);
        builder.HasAlternateKey(x => new { x.Id, x.OrganizationId });
        builder.HasIndex(x => new { x.OrganizationId, x.VersionNumber })
            .IsUnique().HasDatabaseName("UX_BillingRuleVersion_Organization_Version");
        builder.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
