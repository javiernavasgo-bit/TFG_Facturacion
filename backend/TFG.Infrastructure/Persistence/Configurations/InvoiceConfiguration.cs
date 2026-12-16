using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Configurations;

public sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    internal const string IntegrityPairCheck = "(\"IntegrityVersion\" IS NULL AND \"IntegrityHash\" IS NULL) OR (\"IntegrityVersion\" IS NOT NULL AND \"IntegrityVersion\" = 1 AND \"IntegrityHash\" IS NOT NULL AND \"IntegrityHash\" ~ '^[0-9a-f]{64}$')";
    public void Configure(EntityTypeBuilder<Invoice> b)
    {
        b.ToTable("Invoice", t =>
        {
            t.HasCheckConstraint("CK_Invoice_DocumentTypeAndRelatedInvoice",
                "(\"DocumentType\" = 0 AND \"RelatedInvoiceId\" IS NULL) OR (\"DocumentType\" = 1 AND \"RelatedInvoiceId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_Invoice_IssuedTypeSnapshot",
                "(\"Status\" = 0 AND \"DocumentTypeSnapshot\" IS NULL) OR (\"Status\" = 1 AND \"DocumentTypeSnapshot\" = CASE \"DocumentType\" WHEN 0 THEN 'Ordinary' WHEN 1 THEN 'Rectifying' END)");
            t.HasCheckConstraint("CK_Invoice_Integrity", IntegrityPairCheck);
            t.HasCheckConstraint("CK_Invoice_DraftWithoutIntegrity",
                "\"Status\" <> 0 OR (\"IntegrityVersion\" IS NULL AND \"IntegrityHash\" IS NULL)");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.HasAlternateKey(x => new { x.Id, x.OrganizationId });
        b.Property(x => x.Status).HasConversion<int>().IsRequired();
        b.Property(x => x.DocumentType).HasConversion<int>().IsRequired();
        b.Property(x => x.InvoiceDate).IsRequired();
        b.Property(x => x.IntegrityVersion).HasColumnType("smallint");
        b.Property(x => x.IntegrityHash).HasColumnType("varchar(64)").HasMaxLength(64);
        foreach (var p in new[] { nameof(Invoice.GrossAmount), nameof(Invoice.LineDiscountAmount), nameof(Invoice.NetBeforeGlobalDiscount), nameof(Invoice.GlobalDiscountAmount), nameof(Invoice.TaxableBase), nameof(Invoice.VatAmount), nameof(Invoice.WithholdingAmount), nameof(Invoice.TotalAmount), nameof(Invoice.AmountPayable) }) b.Property<decimal>(p).HasColumnType("numeric");
        b.Property(x => x.RequestedGlobalDiscountAmount).HasColumnType("numeric");
        b.Property(x => x.SeriesCodeSnapshot).HasMaxLength(40);
        b.Property(x => x.IdempotencyKey).HasMaxLength(100);
        b.HasIndex(x => new { x.OrganizationId, x.InvoiceSeriesId, x.Number }).IsUnique().HasDatabaseName("UX_Invoice_Organization_Series_Number");
        b.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique().HasDatabaseName("UX_Invoice_Organization_IdempotencyKey");
        b.HasIndex(x => new { x.OrganizationId, x.IssuedAt });
        b.HasIndex(x => new { x.RelatedInvoiceId, x.OrganizationId });
        b.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Customer).WithMany().HasForeignKey(x => new { x.CustomerId, x.OrganizationId }).HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.BillingRuleVersion).WithMany().HasForeignKey(x => new { x.BillingRuleVersionId, x.OrganizationId }).HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.InvoiceSeries).WithMany().HasForeignKey(x => new { x.InvoiceSeriesId, x.OrganizationId }).HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Invoice>().WithMany().HasForeignKey(x => new { x.RelatedInvoiceId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class InvoiceLineConfiguration : IEntityTypeConfiguration<InvoiceLine>
{
    public void Configure(EntityTypeBuilder<InvoiceLine> b)
    {
        b.ToTable("InvoiceLine"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.DescriptionSnapshot).HasMaxLength(250).IsRequired();
        b.Property(x => x.WithholdingApplicationBaseCodeSnapshot).HasMaxLength(80);
        foreach (var p in new[] { nameof(InvoiceLine.Quantity), nameof(InvoiceLine.UnitPrice), nameof(InvoiceLine.GrossAmount), nameof(InvoiceLine.LineDiscountAmount), nameof(InvoiceLine.NetAmount), nameof(InvoiceLine.VatRatePercentSnapshot) }) b.Property<decimal>(p).HasColumnType("numeric");
        b.Property(x => x.DiscountValue).HasColumnType("numeric");
        b.Property(x => x.WithholdingRatePercentSnapshot).HasColumnType("numeric");
        b.HasOne(x => x.Invoice).WithMany(x => x.Lines).HasForeignKey(x => new { x.InvoiceId, x.OrganizationId }).HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => new { x.ProductId, x.OrganizationId }).HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class InvoiceTaxBreakdownConfiguration : IEntityTypeConfiguration<InvoiceTaxBreakdown>
{
    public void Configure(EntityTypeBuilder<InvoiceTaxBreakdown> b)
    {
        b.ToTable("InvoiceTaxBreakdown"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        foreach (var p in new[] { nameof(InvoiceTaxBreakdown.VatRatePercentSnapshot), nameof(InvoiceTaxBreakdown.BaseBeforeGlobalDiscount), nameof(InvoiceTaxBreakdown.GlobalDiscountAllocated), nameof(InvoiceTaxBreakdown.TaxableBase), nameof(InvoiceTaxBreakdown.VatAmount) }) b.Property<decimal>(p).HasColumnType("numeric");
        b.HasOne(x => x.Invoice).WithMany(x => x.TaxBreakdowns).HasForeignKey(x => new { x.InvoiceId, x.OrganizationId }).HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class InvoiceWithholdingBreakdownConfiguration : IEntityTypeConfiguration<InvoiceWithholdingBreakdown>
{
    public void Configure(EntityTypeBuilder<InvoiceWithholdingBreakdown> b)
    {
        b.ToTable("InvoiceWithholdingBreakdown"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RuleCodeSnapshot).HasMaxLength(40).IsRequired();
        b.Property(x => x.RuleDescriptionSnapshot).HasMaxLength(200).IsRequired();
        b.Property(x => x.ApplicationBaseCodeSnapshot).HasMaxLength(80).IsRequired();
        b.Property(x => x.BaseAmount).HasColumnType("numeric");
        b.Property(x => x.RatePercent).HasColumnType("numeric");
        b.Property(x => x.WithholdingAmount).HasColumnType("numeric");
        b.HasIndex(x => new { x.OrganizationId, x.InvoiceId, x.RuleCodeSnapshot }).IsUnique();
        b.HasOne(x => x.Invoice).WithMany(x => x.WithholdingBreakdowns)
            .HasForeignKey(x => new { x.InvoiceId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OrganizationSubscriptionConfiguration : IEntityTypeConfiguration<OrganizationSubscription>
{
    public void Configure(EntityTypeBuilder<OrganizationSubscription> b)
    {
        b.ToTable("OrganizationSubscription", t => t.HasCheckConstraint("CK_OrganizationSubscription_MonthlyLimit_Positive", "\"MonthlyInvoiceLimit\" > 0"));
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.PlanCode).HasMaxLength(40).IsRequired();
        b.Property(x => x.PlanNameSnapshot).HasMaxLength(100).IsRequired();
        b.HasAlternateKey(x => new { x.Id, x.OrganizationId });
        b.HasIndex(x => new { x.OrganizationId, x.EndedAt });
        b.HasIndex(x => x.OrganizationId).IsUnique().HasFilter("\"EndedAt\" IS NULL").HasDatabaseName("UX_OrganizationSubscription_Active_Organization");
        b.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEvent>
{
    public void Configure(EntityTypeBuilder<AuditEvent> b)
    {
        b.ToTable("AuditEvent", t => t.HasCheckConstraint("CK_AuditEvent_Integrity", """
            ("IntegrityVersion" IS NULL AND "IntegrityHash" IS NULL)
            OR ("IntegrityVersion" IS NOT NULL AND "IntegrityVersion" = 1
                AND "IntegrityHash" IS NOT NULL AND "IntegrityHash" ~ '^[0-9a-f]{64}$')
            """));
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.EventType).HasMaxLength(80).IsRequired();
        b.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.IntegrityVersion).HasColumnType("smallint").IsRequired(false);
        b.Property(x => x.IntegrityHash).HasColumnType("varchar(64)").HasMaxLength(64).IsRequired(false);
        b.HasIndex(x => new { x.OrganizationId, x.OccurredAt });
        b.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class InvoiceRelationConfiguration : IEntityTypeConfiguration<InvoiceRelation>
{
    public void Configure(EntityTypeBuilder<InvoiceRelation> b)
    {
        b.ToTable("InvoiceRelation", t =>
        {
            t.HasCheckConstraint("CK_InvoiceRelation_TypeAndTarget",
                "(\"RelationType\" = 0 AND \"CorrectiveInvoiceId\" IS NULL) OR (\"RelationType\" = 1 AND \"CorrectiveInvoiceId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_InvoiceRelation_Integrity", InvoiceConfiguration.IntegrityPairCheck);
        });
        b.Property(x => x.IntegrityVersion).HasColumnType("smallint");
        b.Property(x => x.IntegrityHash).HasColumnType("varchar(64)").HasMaxLength(64);
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RelationType).HasConversion<int>().IsRequired();
        b.Property(x => x.IdempotencyKey).HasMaxLength(100).IsRequired();
        b.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique()
            .HasDatabaseName("UX_InvoiceRelation_Organization_IdempotencyKey");
        b.HasIndex(x => new { x.OrganizationId, x.OriginalInvoiceId })
            .IsUnique().HasFilter("\"RelationType\" = 0")
            .HasDatabaseName("UX_InvoiceRelation_Cancellation_Original");
        b.HasIndex(x => new { x.OrganizationId, x.CorrectiveInvoiceId })
            .IsUnique().HasFilter("\"CorrectiveInvoiceId\" IS NOT NULL")
            .HasDatabaseName("UX_InvoiceRelation_CorrectiveInvoice");
        b.HasOne<Invoice>().WithMany().HasForeignKey(x => new { x.OriginalInvoiceId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Invoice>().WithMany().HasForeignKey(x => new { x.CorrectiveInvoiceId, x.OrganizationId })
            .HasPrincipalKey(x => new { x.Id, x.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    }
}
