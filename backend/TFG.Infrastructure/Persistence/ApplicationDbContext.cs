using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using TFG.Domain.Entities;
using TFG.Infrastructure.Identity;
using TFG.Infrastructure.Persistence.Configurations;
using TFG.Infrastructure.Customers;
using TFG.Infrastructure.Products;

namespace TFG.Infrastructure.Persistence;

public class ApplicationDbContext
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public ApplicationDbContext(
        DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<OrganizationMembership> OrganizationMemberships
        => Set<OrganizationMembership>();

    public DbSet<OrganizationPermissionGrant> OrganizationPermissionGrants
        => Set<OrganizationPermissionGrant>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<BillingRuleVersion> BillingRuleVersions => Set<BillingRuleVersion>();

    public DbSet<VatRule> VatRules => Set<VatRule>();

    public DbSet<ExemptionReason> ExemptionReasons => Set<ExemptionReason>();

    public DbSet<WithholdingRule> WithholdingRules => Set<WithholdingRule>();

    public DbSet<TFG.Domain.Entities.InvoiceSeries> InvoiceSeries => Set<TFG.Domain.Entities.InvoiceSeries>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<InvoiceTaxBreakdown> InvoiceTaxBreakdowns => Set<InvoiceTaxBreakdown>();
    public DbSet<InvoiceWithholdingBreakdown> InvoiceWithholdingBreakdowns => Set<InvoiceWithholdingBreakdown>();
    public DbSet<OrganizationSubscription> OrganizationSubscriptions => Set<OrganizationSubscription>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<InvoiceRelation> InvoiceRelations => Set<InvoiceRelation>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ImportResult> ImportResults => Set<ImportResult>();
    public DbSet<ImportedInvoiceFingerprint> ImportedInvoiceFingerprints => Set<ImportedInvoiceFingerprint>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        // Se añade después de los interceptores recibidos para sellar sus valores definitivos.
        optionsBuilder.AddInterceptors(AuditIntegritySaveChangesInterceptor.Instance);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.ApplyConfiguration(new OrganizationConfiguration());

        builder.ApplyConfiguration(
            new OrganizationMembershipConfiguration());

        builder.ApplyConfiguration(
            new OrganizationPermissionGrantConfiguration());

        builder.ApplyConfiguration(new CustomerConfiguration());

        builder.ApplyConfiguration(new ProductConfiguration());

        builder.ApplyConfiguration(new BillingRuleVersionConfiguration());
        builder.ApplyConfiguration(new VatRuleConfiguration());
        builder.ApplyConfiguration(new ExemptionReasonConfiguration());
        builder.ApplyConfiguration(new WithholdingRuleConfiguration());
        builder.ApplyConfiguration(new InvoiceSeriesConfiguration());
        builder.ApplyConfiguration(new InvoiceConfiguration());
        builder.ApplyConfiguration(new InvoiceLineConfiguration());
        builder.ApplyConfiguration(new InvoiceTaxBreakdownConfiguration());
        builder.ApplyConfiguration(new InvoiceWithholdingBreakdownConfiguration());
        builder.ApplyConfiguration(new OrganizationSubscriptionConfiguration());
        builder.ApplyConfiguration(new AuditEventConfiguration());
        builder.ApplyConfiguration(new InvoiceRelationConfiguration());
        builder.ApplyConfiguration(new ImportBatchConfiguration());
        builder.ApplyConfiguration(new ImportResultConfiguration());
        builder.ApplyConfiguration(new ImportedInvoiceFingerprintConfiguration());

        // Relación uno a uno entre usuario y pertenencia empresarial.
        builder.Entity<ApplicationUser>()
            .HasOne(x => x.OrganizationMembership)
            .WithOne()
            .HasForeignKey<OrganizationMembership>(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<OrganizationMembership>()
            .HasAlternateKey(x => new { x.Id, x.OrganizationId });
    }
}
