using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Configurations;

public sealed class ExemptionReasonConfiguration : IEntityTypeConfiguration<ExemptionReason>
{
    public void Configure(EntityTypeBuilder<ExemptionReason> builder)
    {
        builder.ToTable("ExemptionReason");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.OrganizationId).IsRequired();
        builder.Property(x => x.BillingRuleVersionId).IsRequired();
        builder.Property(x => x.Code).HasMaxLength(40).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(200).IsRequired();
        builder.Property(x => x.IsEnabled).IsRequired();
        builder.HasIndex(x => new { x.OrganizationId, x.BillingRuleVersionId, x.Code })
            .IsUnique().HasDatabaseName("UX_ExemptionReason_Organization_Version_Code");
        builder.HasOne(x => x.BillingRuleVersion).WithMany(x => x.ExemptionReasons)
            .HasForeignKey(x => new { x.BillingRuleVersionId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
    }
}
