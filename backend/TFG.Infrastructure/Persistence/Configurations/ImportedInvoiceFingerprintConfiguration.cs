using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Configurations;

public sealed class ImportedInvoiceFingerprintConfiguration : IEntityTypeConfiguration<ImportedInvoiceFingerprint>
{
    public void Configure(EntityTypeBuilder<ImportedInvoiceFingerprint> b)
    {
        b.ToTable("ImportedInvoiceFingerprint", t =>
        {
            t.HasCheckConstraint("CK_ImportedInvoiceFingerprint_Version", "\"CanonicalizationVersion\" > 0");
            t.HasCheckConstraint("CK_ImportedInvoiceFingerprint_Sha256", "\"Sha256\" ~ '^[0-9a-f]{64}$'");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasAlternateKey(x => new { x.Id, x.OrganizationId });
        b.Property(x => x.CanonicalizationVersion).IsRequired();
        b.Property(x => x.Sha256).HasMaxLength(64).IsFixedLength().IsRequired();
        b.HasIndex(x => new { x.OrganizationId, x.CanonicalizationVersion, x.Sha256 })
            .IsUnique().HasDatabaseName("UX_ImportedInvoiceFingerprint_Organization_Version_Hash");
        b.HasIndex(x => new { x.OrganizationId, x.OriginalImportResultId }).IsUnique()
            .HasDatabaseName("UX_ImportedInvoiceFingerprint_Organization_OriginalResult");
        b.HasOne(x => x.OriginalImportResult).WithMany()
            .HasForeignKey(x => new { x.OriginalImportResultId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Invoice).WithMany()
            .HasForeignKey(x => new { x.InvoiceId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
