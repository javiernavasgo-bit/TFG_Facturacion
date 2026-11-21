using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence.Converters;

namespace TFG.Infrastructure.Persistence.Configurations;

public sealed class ImportResultConfiguration : IEntityTypeConfiguration<ImportResult>
{
    public void Configure(EntityTypeBuilder<ImportResult> b)
    {
        b.ToTable("ImportResult", t =>
        {
            t.HasCheckConstraint("CK_ImportResult_Status", "\"Status\" BETWEEN 0 AND 5");
            t.HasCheckConstraint("CK_ImportResult_InvoiceStatus",
                "(\"Status\" = 2 AND \"InvoiceId\" IS NOT NULL AND \"DuplicateOfFingerprintId\" IS NULL) OR (\"Status\" = 4 AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NOT NULL) OR (\"Status\" IN (0, 1, 3, 5) AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasAlternateKey(x => new { x.Id, x.OrganizationId });
        b.Property(x => x.OperationId).HasColumnType("text").IsRequired();
        b.Property(x => x.SourceRowsJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Status).HasConversion<int>().IsRequired();
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.ErrorMessage).HasMaxLength(500);
        var errorDetails = b.Property(x => x.ErrorDetails)
            .HasColumnType("jsonb")
            .HasConversion<ImportErrorDetailsConverter>();
        errorDetails.Metadata.SetValueComparer(new ValueComparer<List<ImportErrorDetail>?>(
            (left, right) => ImportErrorDetailsJson.AreEqual(left, right),
            value => ImportErrorDetailsJson.GetValueHashCode(value),
            value => ImportErrorDetailsJson.Snapshot(value)));
        b.HasIndex(x => new { x.OrganizationId, x.ImportBatchId, x.OperationId })
            .IsUnique().HasDatabaseName("UX_ImportResult_Organization_Batch_Operation");
        b.HasIndex(x => new { x.OrganizationId, x.InvoiceId })
            .IsUnique().HasFilter("\"InvoiceId\" IS NOT NULL")
            .HasDatabaseName("UX_ImportResult_Organization_Invoice");
        b.HasIndex(x => new { x.OrganizationId, x.ImportBatchId, x.Status })
            .HasDatabaseName("IX_ImportResult_Organization_Batch_Status");
        b.HasOne(x => x.Batch).WithMany(x => x.Results)
            .HasForeignKey(x => new { x.ImportBatchId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Invoice).WithMany()
            .HasForeignKey(x => new { x.InvoiceId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ImportedInvoiceFingerprint>().WithMany()
            .HasForeignKey(x => new { x.DuplicateOfFingerprintId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
