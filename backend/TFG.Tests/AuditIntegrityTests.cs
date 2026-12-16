using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TFG.Api.Subscriptions;
using TFG.Application.Integrity;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

public sealed class AuditIntegrityTests
{
    private static readonly DateTimeOffset At =
        new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero).AddTicks(1234560);
    private const string GoldenHash = "d157c5ac1ecbe24cc3a6fc44e7266387337fc953e9b476b2b644d9c2eade5564";
    private const string GoldenJson = """
        {"contract":"FacturaFlow.RF09.Audit","data":{"ActorUserId":"11111111-1111-1111-1111-111111111111","DataJson":{"ChangedFields":["City"]},"EntityId":"44444444-4444-4444-4444-444444444444","EventType":"Organization.ContactUpdated","Id":"33333333-3333-3333-3333-333333333333","IntegrityVersion":1,"OccurredAt":"2026-11-23T10:00:00.123456Z","OrganizationId":"44444444-4444-4444-4444-444444444444"},"version":1}
        """;

    [Theory]
    [InlineData("sync")]
    [InlineData("sync-true")]
    [InlineData("sync-false")]
    [InlineData("async")]
    [InlineData("async-true")]
    [InlineData("async-false")]
    public async Task AllSaveOverloadsSealManualContextsAndMatchTheIndependentVector(string mode)
    {
        using var db = Context();
        var audit = Event();
        audit.OccurredAt = At.AddTicks(9);
        audit.IntegrityVersion = 9;
        audit.IntegrityHash = new string('0', 64);
        db.AuditEvents.Add(audit);

        Assert.Equal(1, await Save(db, mode));
        Assert.Equal(At, audit.OccurredAt);
        Assert.Equal((short)1, audit.IntegrityVersion);
        Assert.Equal(GoldenHash, audit.IntegrityHash);
        Assert.Equal(GoldenJson, Encoding.UTF8.GetString(
            IntegrityCanonicalizer.Serialize(IntegrityProjections.Audit(audit, 1))));
        AssertHash(audit);
        db.ChangeTracker.AcceptAllChanges();
        var recovered = Assert.Single(await db.AuditEvents.AsNoTracking().ToListAsync());
        Assert.NotSame(audit, recovered);
        Assert.Equal(GoldenHash, recovered.IntegrityHash);
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("async")]
    public async Task DependencyInjectionAndConfiguredProviderKeepTheSealerEnabled(string mode)
    {
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var audit = Event();
        db.AuditEvents.Add(audit);
        await Save(db, mode);
        AssertHash(audit);
        Assert.Equal(GoldenHash, audit.IntegrityHash);
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("async")]
    public async Task EarlierInterceptorMutatesValidJsonBeforeSealing(string mode)
    {
        var mutator = new PayloadMutator("{\"ChangedFields\":[\"Phone\"]}");
        using var db = Context(mutator);
        var audit = Event();
        db.AuditEvents.Add(audit);
        await Save(db, mode);
        Assert.Equal(1, mutator.Calls);
        Assert.Equal("{\"ChangedFields\":[\"Phone\"]}", audit.DataJson);
        Assert.NotEqual(GoldenHash, audit.IntegrityHash);
        AssertHash(audit);
        Assert.Equal(audit.IntegrityHash, (await db.AuditEvents.AsNoTracking().SingleAsync()).IntegrityHash);
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("async")]
    public async Task InvalidJsonFromEarlierInterceptorFailsBeforeInMemoryPersistence(string mode)
    {
        var mutator = new PayloadMutator("{");
        using var db = Context(mutator);
        var audit = Event();
        db.AuditEvents.Add(audit);
        await Assert.ThrowsAnyAsync<JsonException>(() => Save(db, mode));
        Assert.Equal(1, mutator.Calls);
        Assert.Null(audit.IntegrityHash);
        Assert.Equal(EntityState.Added, db.Entry(audit).State);
        Assert.Empty(await db.AuditEvents.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData(120)]
    [InlineData(-330)]
    public async Task OffsetAndSubmicrosecondTicksAreNormalizedBeforeHashing(int offsetMinutes)
    {
        using var db = Context();
        var audit = Event();
        audit.OccurredAt = At.ToOffset(TimeSpan.FromMinutes(offsetMinutes)).AddTicks(7);
        db.AuditEvents.Add(audit);
        await db.SaveChangesAsync();
        Assert.Equal(TimeSpan.Zero, audit.OccurredAt.Offset);
        Assert.Equal(At.Ticks, audit.OccurredAt.Ticks);
        Assert.Equal(0, audit.OccurredAt.Ticks % 10);
        Assert.Equal(GoldenHash, audit.IntegrityHash);
    }

    [Theory]
    [InlineData(nameof(AuditEvent.Id))]
    [InlineData(nameof(AuditEvent.OrganizationId))]
    [InlineData(nameof(AuditEvent.ActorUserId))]
    [InlineData(nameof(AuditEvent.EntityId))]
    public async Task TemporaryIdentifiersPreventSealing(string property)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var db = new TemporaryIdentifiersContext(options);
        var audit = Event();
        db.AuditEvents.Add(audit);
        db.Entry(audit).Property(property).IsTemporary = true;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("identificadores temporales", error.Message);
        Assert.Null(audit.IntegrityVersion);
        Assert.Null(audit.IntegrityHash);
        Assert.Empty(await db.AuditEvents.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task DetectChangesResolvesOrganizationNavigationEvenWhenAutomaticDetectionIsDisabled()
    {
        using var db = Context();
        var first = Organization(Guid.NewGuid());
        var final = Organization(Guid.NewGuid());
        db.Organizations.AddRange(first, final);
        var audit = Event();
        audit.Organization = first;
        audit.OrganizationId = first.Id;
        db.AuditEvents.Add(audit);
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        audit.Organization = final;
        await db.SaveChangesAsync();
        Assert.Equal(final.Id, audit.OrganizationId);
        AssertHash(audit);
        Assert.Equal(final.Id, (await db.AuditEvents.AsNoTracking().SingleAsync()).OrganizationId);
    }

    [Fact]
    public async Task SecondSaveDoesNotResealAnExistingEvent()
    {
        using var db = Context();
        var audit = Event();
        db.AuditEvents.Add(audit);
        await db.SaveChangesAsync();
        var hash = audit.IntegrityHash;
        var occurredAt = audit.OccurredAt;
        Assert.Equal(0, await db.SaveChangesAsync());
        Assert.Equal(hash, audit.IntegrityHash);
        Assert.Equal(occurredAt, audit.OccurredAt);
        Assert.Equal(EntityState.Unchanged, db.Entry(audit).State);
        Assert.Single(await db.AuditEvents.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task RetryAfterCanonicalizationFailurePreservesIdentityAndDoesNotDuplicateEvents()
    {
        using var db = Context();
        var audit = Event();
        var id = audit.Id;
        audit.DataJson = "{";
        db.AuditEvents.Add(audit);
        await Assert.ThrowsAnyAsync<JsonException>(() => db.SaveChangesAsync());
        audit.DataJson = "{\"ChangedFields\":[\"City\"]}";
        Assert.Equal(1, await db.SaveChangesAsync());
        Assert.Equal(0, await db.SaveChangesAsync());
        Assert.Equal(id, audit.Id);
        Assert.Equal(GoldenHash, audit.IntegrityHash);
        Assert.Single(await db.AuditEvents.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task UnchangedHistoricalEventIsNotSealedWhenOtherEntitiesAreSaved()
    {
        using var db = Context();
        var audit = Event();
        audit.OccurredAt = At.AddTicks(7);
        db.Attach(audit);
        db.Organizations.Add(Organization(Guid.NewGuid()));
        Assert.Equal(1, await db.SaveChangesAsync());
        Assert.Equal(EntityState.Unchanged, db.Entry(audit).State);
        Assert.Null(audit.IntegrityVersion);
        Assert.Null(audit.IntegrityHash);
        Assert.Equal(At.AddTicks(7), audit.OccurredAt);
    }

    [Theory]
    [InlineData(true, "Subscription.BasicAssigned")]
    [InlineData(false, "Subscription.PlanChanged")]
    public async Task ExistingPlanProducerKeepsEventAndSubscriptionIdentity(bool initial, string eventType)
    {
        using var db = Context();
        var org = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var plan = new BillingPlanOptions { Code = "BASIC", Name = "Básico", MonthlyInvoiceLimit = 50 };
        var subscription = SubscriptionQuota.StartPlan(db, org, actor, plan, At.AddTicks(7), initial);
        var audit = Assert.Single(db.ChangeTracker.Entries<AuditEvent>()).Entity;
        var id = audit.Id;
        await db.SaveChangesAsync();
        var recovered = Assert.Single(await db.AuditEvents.AsNoTracking().ToListAsync());
        Assert.Equal(id, recovered.Id);
        Assert.Equal(subscription.Id, recovered.EntityId);
        Assert.Equal(actor, recovered.ActorUserId);
        Assert.Equal(eventType, recovered.EventType);
        Assert.Single(await db.OrganizationSubscriptions.ToListAsync());
        AssertHash(recovered);
    }

    [Theory]
    [InlineData("Invoice.Issued")]
    [InlineData("Invoice.RectificationDraftCreated")]
    [InlineData("Invoice.Cancelled")]
    [InlineData("Subscription.BasicAssigned")]
    [InlineData("Subscription.PlanChanged")]
    [InlineData("Subscription.QuotaExtended")]
    [InlineData("Organization.ContactUpdated")]
    public async Task ExistingEventTypesKeepTheirIdentityAndCount(string eventType)
    {
        using var db = Context();
        var audit = Event();
        audit.EventType = eventType;
        audit.Id = SubscriptionQuota.ExtensionId(audit.OrganizationId, Guid.NewGuid());
        var id = audit.Id;
        db.AuditEvents.Add(audit);
        await db.SaveChangesAsync();
        await db.SaveChangesAsync();
        var recovered = Assert.Single(await db.AuditEvents.AsNoTracking().ToListAsync());
        Assert.Equal(id, recovered.Id);
        Assert.Equal(eventType, recovered.EventType);
        AssertHash(recovered);
    }

    [Fact]
    public void IntegrityPropertiesAreOptionalAndHaveTheExpectedColumnTypes()
    {
        using var db = Context();
        var entity = db.Model.FindEntityType(typeof(AuditEvent))!;
        var version = entity.FindProperty(nameof(AuditEvent.IntegrityVersion))!;
        var hash = entity.FindProperty(nameof(AuditEvent.IntegrityHash))!;
        Assert.True(version.IsNullable);
        Assert.True(hash.IsNullable);
        Assert.Equal("smallint", version.FindAnnotation(RelationalAnnotationNames.ColumnType)?.Value);
        Assert.Equal("varchar(64)", hash.FindAnnotation(RelationalAnnotationNames.ColumnType)?.Value);
        Assert.Equal(64, hash.GetMaxLength());
    }

    private static ApplicationDbContext Context(params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(interceptors).Options;
        return new ApplicationDbContext(options);
    }

    private static Task<int> Save(ApplicationDbContext db, string mode) => mode switch
    {
        "sync" => Task.FromResult(db.SaveChanges()),
        "sync-true" => Task.FromResult(db.SaveChanges(true)),
        "sync-false" => Task.FromResult(db.SaveChanges(false)),
        "async" => db.SaveChangesAsync(),
        "async-true" => db.SaveChangesAsync(true),
        "async-false" => db.SaveChangesAsync(false),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static void AssertHash(AuditEvent value)
    {
        Assert.Equal((short)1, value.IntegrityVersion);
        var bytes = IntegrityCanonicalizer.Serialize(IntegrityProjections.Audit(value, value.IntegrityVersion!.Value));
        // Se contrasta con SHA256 directamente, sin llamar al cálculo de huellas probado.
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), value.IntegrityHash);
    }

    private static AuditEvent Event() => new()
    {
        Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        OrganizationId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        ActorUserId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        EntityId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        EventType = "Organization.ContactUpdated", OccurredAt = At,
        DataJson = "{ \"ChangedFields\" : [\"City\"] }"
    };

    private static Organization Organization(Guid id) => new()
    {
        Id = id, BusinessName = "Empresa ficticia", TaxId = "TEST", FiscalAddress = "Calle ficticia",
        PostalCode = "28000", City = "Madrid", CountryCode = "ES", CreatedAt = At.UtcDateTime
    };

    private sealed class PayloadMutator(string json) : SaveChangesInterceptor
    {
        public int Calls { get; private set; }
        private void Mutate(DbContext? context)
        {
            Calls++;
            foreach (var entry in context!.ChangeTracker.Entries<AuditEvent>().Where(x => x.State == EntityState.Added))
                entry.Entity.DataJson = json;
        }
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Mutate(eventData.Context);
            return result;
        }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Mutate(eventData.Context);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class TemporaryIdentifiersContext(DbContextOptions<ApplicationDbContext> options) : ApplicationDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            // Solo este modelo de prueba permite marcar cualquiera de los cuatro GUID como temporal.
            foreach (var name in new[] { nameof(AuditEvent.Id), nameof(AuditEvent.OrganizationId),
                         nameof(AuditEvent.ActorUserId), nameof(AuditEvent.EntityId) })
                builder.Entity<AuditEvent>().Property<Guid>(name).ValueGeneratedOnAdd();
        }
    }
}
