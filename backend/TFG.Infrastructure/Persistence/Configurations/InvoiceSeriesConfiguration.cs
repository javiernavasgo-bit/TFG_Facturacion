using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using InvoiceSeriesEntity = TFG.Domain.Entities.InvoiceSeries;

namespace TFG.Infrastructure.Persistence.Configurations;

public sealed class InvoiceSeriesConfiguration : IEntityTypeConfiguration<InvoiceSeriesEntity>
{
    public void Configure(EntityTypeBuilder<InvoiceSeriesEntity> builder)
    {
        builder.ToTable("InvoiceSeries", table => table.HasCheckConstraint(
            "CK_InvoiceSeries_NextNumber_NotBeforeInitial", "\"NextNumber\" >= \"InitialNumber\""));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasAlternateKey(x => new { x.Id, x.OrganizationId });
        builder.Property(x => x.OrganizationId).IsRequired();
        builder.Property(x => x.Code).HasMaxLength(40).IsRequired();
        builder.Property(x => x.InitialNumber).IsRequired();
        builder.Property(x => x.NextNumber).IsRequired();
        builder.Property(x => x.DocumentType).HasConversion<int?>();
        builder.HasIndex(x => new { x.OrganizationId, x.FiscalYear, x.DocumentType, x.Code })
            .IsUnique().HasDatabaseName("UX_InvoiceSeries_Organization_Year_Type_Code");
        builder.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
