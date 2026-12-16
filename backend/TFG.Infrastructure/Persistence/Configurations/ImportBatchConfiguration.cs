using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Configurations;

public sealed class ImportBatchConfiguration : IEntityTypeConfiguration<ImportBatch>
{
    public void Configure(EntityTypeBuilder<ImportBatch> b)
    {
        b.ToTable("ImportBatch", t =>
        {
            t.HasCheckConstraint("CK_ImportBatch_Counts_NonNegative",
                "\"DetectedCount\" >= 0 AND \"ProcessedCount\" >= 0 AND \"DraftCreatedCount\" >= 0 AND \"RejectedCount\" >= 0 AND \"DuplicateCount\" >= 0 AND \"FailedCount\" >= 0");
            t.HasCheckConstraint("CK_ImportBatch_Status", "\"Status\" BETWEEN 0 AND 5");
            t.HasCheckConstraint("CK_ImportBatch_Format", "\"FileFormat\" IN ('CSV', 'XLSX', 'OTHER')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasAlternateKey(x => new { x.Id, x.OrganizationId });
        b.Property(x => x.FileName).HasMaxLength(255).IsRequired();
        b.Property(x => x.FileFormat).HasMaxLength(8).IsRequired();
        b.Property(x => x.Status).HasConversion<int>().IsRequired();
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.ErrorMessage).HasMaxLength(500);
        b.HasIndex(x => new { x.OrganizationId, x.ReceivedAt })
            .IsDescending(false, true).HasDatabaseName("IX_ImportBatch_Organization_ReceivedAt");
        b.HasOne<OrganizationMembership>().WithMany()
            .HasForeignKey(x => new { x.InitiatedByMembershipId, x.OrganizationId, x.InitiatedByUserId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId, x.UserId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ImportBatch_Initiator");
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
