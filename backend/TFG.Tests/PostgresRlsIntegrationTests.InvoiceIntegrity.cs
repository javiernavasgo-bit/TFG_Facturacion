using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using TFG.Application.Integrity;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

public sealed partial class PostgresRlsIntegrationTests
{
    private const string InvoiceIntegrityMigrationId = "20261124125202_AddInvoiceIntegrity";

    [RequiresPostgresRlsFact]
    [Trait("Category", "InvoiceIntegrity")]
    public async Task InvoiceIntegrityMigrationPreservesHistoryAndEnforcesRuntimeSeals()
    {
        // Esta campaña requiere una base vacía del lanzador; nunca rebaja una base existente.
        (long Count, string Definitions) policies;
        await using (var owner = await OpenVerifiedMigratorConnectionAsync())
        {
            await using (var empty = new NpgsqlCommand("SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NULL", owner))
                Assert.True((bool)(await empty.ExecuteScalarAsync())!);
            await using var migrationDb = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(owner).Options);
            var migrator = migrationDb.GetService<IMigrator>();
            await migrator.MigrateAsync(AuditIntegrityMigrationId);
            policies = await AuditPolicySnapshotAsync(owner);
            Assert.Equal(50, policies.Count);
        }
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var legacy = CanonicalDraft(tenants, customers.CustomerAId, fiscal, 100m);
        CompleteCanonicalIssuance(legacy, fiscal.SeriesAId, 991);
        legacy.IntegrityVersion = null;
        legacy.IntegrityHash = null;
        var draft = CanonicalDraft(tenants, customers.CustomerAId, fiscal, 100m);
        var oldRelation = new InvoiceRelation { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
            OriginalInvoiceId = legacy.Id, RelationType = InvoiceRelationType.Cancellation,
            IdempotencyKey = "rf09-historical-relation", CreatedAt = CanonicalInstant, CreatedByUserId = tenants.UserAId };
        await using (var owner = await OpenVerifiedMigratorConnectionAsync())
        {
            await using var migrationDb = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(owner).Options);
            var migrator = migrationDb.GetService<IMigrator>();
            // jsonb_populate_record usa las columnas reales del esquema 16, sin consultar el modelo nuevo.
            await InsertIntegrityFixtureAsync(owner, "Invoice", legacy);
            await InsertIntegrityFixtureAsync(owner, "Invoice", draft);
            await InsertIntegrityFixtureAsync(owner, "InvoiceRelation", oldRelation);
            await migrator.MigrateAsync(InvoiceIntegrityMigrationId);
            Assert.Equal(MigrationIdsThrough15.Append(AuditIntegrityMigrationId).Append(InvoiceIntegrityMigrationId),
                await migrationDb.Database.GetAppliedMigrationsAsync());
            Assert.Equal(policies, await AuditPolicySnapshotAsync(owner));
        }
        await PrepareDatabaseAsync();

        await using (var read = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true))
        {
            var original = await read.Invoices.AsNoTracking().SingleAsync(x => x.Id == legacy.Id);
            var relation = await read.InvoiceRelations.AsNoTracking().SingleAsync(x => x.Id == oldRelation.Id);
            Assert.Null(original.IntegrityVersion); Assert.Null(original.IntegrityHash);
            Assert.Null(relation.IntegrityVersion); Assert.Null(relation.IntegrityHash);
            await tx.CommitAsync();
        }

        async Task Rejected(string sql, string state, string? message = null)
        {
            await using var runtime = await OpenCanonicalRuntimeContextAsync();
            await using var tx = await BeginCanonicalTransactionAsync(runtime, tenants);
            var error = await Assert.ThrowsAsync<PostgresException>(() => runtime.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal(state, error.SqlState);
            if (message is not null) Assert.Equal(message, error.MessageText);
            await tx.RollbackAsync();
        }
        await Rejected($"UPDATE public.\"Invoice\" SET \"IntegrityHash\" = NULL WHERE \"Id\" = '{legacy.Id}'",
            "23514", "Issued invoices are immutable.");
        await Rejected($"UPDATE public.\"Invoice\" SET \"Status\"=1, \"IssuedAt\"=now(), \"InvoiceSeriesId\"='{fiscal.SeriesAId}', \"Number\"=992, \"IdempotencyKey\"='missing-seal', \"DocumentTypeSnapshot\"='Ordinary' WHERE \"Id\"='{draft.Id}'", "23514");
        var direct = CanonicalDraft(tenants, customers.CustomerAId, fiscal, 100m);
        CompleteCanonicalIssuance(direct, fiscal.SeriesAId, 993);
        direct.IntegrityVersion = null; direct.IntegrityHash = null;
        await using (var runtime = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(runtime, tenants))
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => InsertIntegrityFixtureAsync(
                (NpgsqlConnection)runtime.Database.GetDbConnection(), "Invoice", direct, (NpgsqlTransaction)tx.GetDbTransaction()));
            Assert.Equal("23514", error.SqlState);
            await tx.RollbackAsync();
        }
        await Rejected($"UPDATE public.\"Invoice\" SET \"IntegrityVersion\"=1, \"IntegrityHash\"=repeat('a',64) WHERE \"Id\"='{draft.Id}'", "23514");

        byte[] expected;
        await using (var write = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(write, tenants))
        {
            var historicalDraft = await write.Invoices.SingleAsync(x => x.Id == draft.Id);
            Assert.Null(historicalDraft.IntegrityHash);
            CompleteCanonicalIssuance(historicalDraft, fiscal.SeriesAId, 994);
            expected = IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(historicalDraft));
            await write.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await using (var read = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true))
        {
            var recovered = await read.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns)
                .Include(x => x.WithholdingBreakdowns).SingleAsync(x => x.Id == draft.Id);
            Assert.Equal(expected, IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(recovered)));
            Assert.Equal(IntegrityCanonicalizer.Sha256Hex(expected), recovered.IntegrityHash);
            Assert.Equal((short)1, recovered.IntegrityVersion);
            await tx.CommitAsync();
        }
        await Rejected($"UPDATE public.\"Invoice\" SET \"IntegrityHash\"=repeat('b',64) WHERE \"Id\"='{draft.Id}'", "23514");
        await Rejected($"UPDATE public.\"InvoiceRelation\" SET \"IntegrityHash\"=repeat('b',64) WHERE \"Id\"='{oldRelation.Id}'", "42501");
        await Rejected($"INSERT INTO public.\"InvoiceRelation\" (\"Id\",\"OrganizationId\",\"OriginalInvoiceId\",\"RelationType\",\"IdempotencyKey\",\"CreatedAt\",\"CreatedByUserId\") VALUES ('{Guid.NewGuid()}','{tenants.OrganizationAId}','{draft.Id}',0,'no-relation-seal',now(),'{tenants.UserAId}')", "23514");
        foreach (var pair in new[] { "NULL,repeat('a',64)", "1,NULL", "2,repeat('a',64)", "1,repeat('A',64)", "1,'abc'" })
        {
            var parts = pair.Split(',', 2);
            await Rejected($"INSERT INTO public.\"InvoiceRelation\" (\"Id\",\"OrganizationId\",\"OriginalInvoiceId\",\"RelationType\",\"IdempotencyKey\",\"CreatedAt\",\"CreatedByUserId\",\"IntegrityVersion\",\"IntegrityHash\") VALUES ('{Guid.NewGuid()}','{tenants.OrganizationAId}','{draft.Id}',0,'bad-{Guid.NewGuid():N}',now(),'{tenants.UserAId}',{parts[0]},{parts[1]})", "23514");
        }
        var cancellation = new InvoiceRelation { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
            OriginalInvoiceId = draft.Id, RelationType = InvoiceRelationType.Cancellation,
            IdempotencyKey = "rf09-new-cancellation", CreatedAt = CanonicalInstant, CreatedByUserId = tenants.UserAId };
        InvoiceIntegritySealer.SealRelation(cancellation);
        await using (var write = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(write, tenants))
        {
            write.InvoiceRelations.Add(cancellation);
            await write.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await using (var read = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true))
        {
            var recovered = await read.InvoiceRelations.AsNoTracking().SingleAsync(x => x.Id == cancellation.Id);
            AssertCanonicalRoundTrip("RELATION-INTEGRITY", IntegrityProjections.Cancellation(cancellation), IntegrityProjections.Cancellation(recovered));
            Assert.Equal(cancellation.IntegrityHash, recovered.IntegrityHash);
            await tx.CommitAsync();
        }
        await using (var owner = await OpenVerifiedMigratorConnectionAsync())
        await using (var command = new NpgsqlCommand($"UPDATE public.\"InvoiceRelation\" SET \"IntegrityHash\"=repeat('b',64) WHERE \"Id\"='{cancellation.Id}'", owner))
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal("42501", error.SqlState);
        }
        await using (var other = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await other.Database.BeginTransactionAsync())
        {
            await SetTenantContextAsync((NpgsqlConnection)other.Database.GetDbConnection(), tx.GetDbTransaction(), tenants.UserBId, tenants.OrganizationBId);
            Assert.False(await other.Invoices.AnyAsync(x => x.Id == draft.Id));
            Assert.False(await other.InvoiceRelations.AnyAsync(x => x.Id == cancellation.Id));
            Assert.Equal(0, await other.Database.ExecuteSqlInterpolatedAsync($"UPDATE public.\"Invoice\" SET \"IntegrityHash\"=NULL WHERE \"Id\"={draft.Id}"));
            await tx.RollbackAsync();
        }
        output.WriteLine("HISTORY-RLS|INVOICE-INTEGRITY|MIGRATION|From=16;To=17;PoliciesUnchanged=True;LegacyUnsealed=True;RoundTrip=True");
    }

    private static async Task InsertIntegrityFixtureAsync<T>(NpgsqlConnection connection, string table, T value,
        NpgsqlTransaction? transaction = null)
    {
        if (table is not ("Invoice" or "InvoiceRelation")) throw new ArgumentException("Tabla de fixture no admitida.", nameof(table));
        await using var command = new NpgsqlCommand($"INSERT INTO public.\"{table}\" SELECT (jsonb_populate_record(NULL::public.\"{table}\", @data)).*", connection, transaction);
        command.Parameters.AddWithValue("data", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value));
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertStoredBusinessIntegrityAsync(Tenants tenants)
    {
        await using var read = await OpenCanonicalRuntimeContextAsync();
        await using var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true);
        var invoices = await read.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns)
            .Include(x => x.WithholdingBreakdowns).Where(x => x.OrganizationId == tenants.OrganizationAId).ToListAsync();
        Assert.Contains(invoices, x => x.Status == InvoiceStatus.Issued);
        foreach (var invoice in invoices)
        {
            if (invoice.Status == InvoiceStatus.Draft)
            {
                Assert.Null(invoice.IntegrityVersion); Assert.Null(invoice.IntegrityHash);
                continue;
            }
            var bytes = IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(invoice));
            Assert.Equal((short)1, invoice.IntegrityVersion);
            Assert.Equal(IntegrityCanonicalizer.Sha256Hex(bytes), invoice.IntegrityHash);
        }
        foreach (var relation in await read.InvoiceRelations.AsNoTracking().Where(x => x.OrganizationId == tenants.OrganizationAId).ToListAsync())
        {
            var projection = relation.RelationType == InvoiceRelationType.Rectification
                ? IntegrityProjections.RectificationRelation(relation) : IntegrityProjections.Cancellation(relation);
            Assert.Equal((short)1, relation.IntegrityVersion);
            Assert.Equal(IntegrityCanonicalizer.Compute(projection).Sha256, relation.IntegrityHash);
        }
        Assert.Empty(read.ChangeTracker.Entries());
        await tx.CommitAsync();
    }
}
