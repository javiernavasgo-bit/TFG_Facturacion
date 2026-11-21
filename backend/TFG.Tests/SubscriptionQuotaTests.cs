using TFG.Api.Subscriptions;
using Microsoft.EntityFrameworkCore;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

public sealed class SubscriptionQuotaTests
{
    [Theory]
    [InlineData(10, 2026, 11, 1, 10)]
    [InlineData(10, 2026, 11, 16, 5)]
    [InlineData(10, 2026, 11, 30, 0)]
    [InlineData(7, 2026, 2, 15, 3)]
    public void FirstMonthLimitUsesRemainingInclusiveCalendarDaysAndRoundsDown(
        int limit, int year, int month, int day, int expected)
        => Assert.Equal(expected, SubscriptionQuota.ProratedLimit(limit, new DateOnly(year, month, day)));

    [Fact]
    public async Task MadridMonthResetsConsumptionAndExtensionsAndKeepsExistingPlanLimits()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var other = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 10, 31, 22, 59, 59, TimeSpan.Zero);
        var subscription = new OrganizationSubscription { OrganizationId = org, MonthlyInvoiceLimit = 50,
            FirstMonthInvoiceLimit = 50, StartedAt = now };
        void AddInvoice(Guid owner, InvoiceStatus status, InvoiceDocumentType type, DateTimeOffset? issuedAt)
            => db.Invoices.Add(new Invoice { Id = Guid.NewGuid(), OrganizationId = owner, Status = status,
                DocumentType = type, IssuedAt = issuedAt, IssuerBusinessName = "Emisor", IssuerTaxId = "TEST",
                IssuerFiscalAddress = "Calle", IssuerPostalCode = "28000", IssuerCity = "Madrid", IssuerCountryCode = "ES",
                CustomerCodeSnapshot = "CLIENTE", CustomerNameSnapshot = "Cliente", CustomerTaxIdSnapshot = "TEST" });

        for (var i = 0; i < 49; i++)
            AddInvoice(org, InvoiceStatus.Issued, InvoiceDocumentType.Ordinary, now);
        AddInvoice(org, InvoiceStatus.Draft, InvoiceDocumentType.Ordinary, null);
        AddInvoice(other, InvoiceStatus.Issued, InvoiceDocumentType.Ordinary, now);
        await db.SaveChangesAsync();
        Assert.Equal(new MonthlyQuota(new DateOnly(2026, 10, 1), 49, 50),
            await SubscriptionQuota.ReadAsync(db, subscription, now, default));

        AddInvoice(org, InvoiceStatus.Issued, InvoiceDocumentType.Rectifying, now);
        db.InvoiceRelations.Add(new InvoiceRelation { Id = Guid.NewGuid(), OrganizationId = org,
            RelationType = InvoiceRelationType.Cancellation, CreatedAt = now, IdempotencyKey = "test-cancel" });
        await db.SaveChangesAsync();
        Assert.Equal(new MonthlyQuota(new DateOnly(2026, 10, 1), 50, 50),
            await SubscriptionQuota.ReadAsync(db, subscription, now, default));

        db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org,
            EventType = SubscriptionQuota.ExtensionEvent, OccurredAt = now });
        await db.SaveChangesAsync();
        Assert.Equal(new MonthlyQuota(new DateOnly(2026, 10, 1), 50, 100),
            await SubscriptionQuota.ReadAsync(db, subscription, now, default));
        Assert.Equal(new MonthlyQuota(new DateOnly(2026, 11, 1), 0, 50),
            await SubscriptionQuota.ReadAsync(db, subscription, now.AddSeconds(1), default));

        subscription.MonthlyInvoiceLimit = 20;
        subscription.FirstMonthInvoiceLimit = 7;
        Assert.Equal(20, (await SubscriptionQuota.ReadAsync(db, subscription, now.AddSeconds(1), default)).Limit);
    }

    [Fact]
    public void ExtensionIdentityIsStableAndScopedToTheOrganization()
    {
        var org = Guid.NewGuid();
        var request = Guid.NewGuid();
        var id = SubscriptionQuota.ExtensionId(org, request);
        Assert.Equal(id, SubscriptionQuota.ExtensionId(org, request));
        Assert.NotEqual(id, SubscriptionQuota.ExtensionId(Guid.NewGuid(), request));
        Assert.NotEqual(id, SubscriptionQuota.ExtensionId(org, Guid.NewGuid()));
    }

    [Fact]
    public void CatalogRequiresOneValidBasicWithTheApprovedLimit()
    {
        var basic = new BillingPlanOptions { Code = "BASIC", Name = "Básico", MonthlyInvoiceLimit = 50 };
        var catalog = new BillingPlanCatalogOptions();
        Assert.False(catalog.IsValid());
        catalog.Plans.Add(basic);
        Assert.True(catalog.IsValid());
        basic.MonthlyInvoiceLimit = 49;
        Assert.False(catalog.IsValid());
        basic.MonthlyInvoiceLimit = 50;
        catalog.Plans.Add(new BillingPlanOptions { Code = " basic ", Name = "Duplicado", MonthlyInvoiceLimit = 50 });
        Assert.False(catalog.IsValid());
    }
}
