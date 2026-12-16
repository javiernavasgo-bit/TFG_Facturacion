using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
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
    private const string ImportInitiatorMigrationId = "20261123083747_AddImportBatchInitiatedByUserId";
    private const string AuditIntegrityMigrationId = "20261124083217_AddAuditEventIntegrity";
    // El inventario histórico no depende del catálogo de la última versión del migrador.
    private static readonly string[] MigrationIdsThrough15 =
    [
        "20261102103234_InitialIdentityAndOrganization", "20261102123832_EnableOrganizationRls",
        "20261102142620_AddOrganizationPermissionGrants", "20261103120000_RestrictOrganizationMembershipRead",
        "20261103155133_AddCustomer", "20261103161726_AddProduct",
        "20261103163720_AddBillingRulesAndInvoiceSeries", "20261103183201_AddInvoiceDrafts",
        "20261105172729_TransactionalInvoiceIssuance", "20261105182639_InvoiceRectificationAndCancellation",
        "20261105200545_AddInvoiceImportPersistence", "20261107175927_AddImportResultFailures",
        "20261108121921_AddImportResultErrorDetails", "20261111094651_AddCustomerActivation",
        ImportInitiatorMigrationId
    ];

    [RequiresPostgresRlsFact]
    [Trait("Category", "AuditIntegrity")]
    public async Task AuditIntegrityMigrationAndRuntimeContracts()
    {
        // La transición necesita una base nueva; nunca se rebaja un esquema ya preparado.
        var historical = await VerifyAuditMigrationAsync();
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin", roleB: "Admin");
        var audit = CanonicalAudit(tenants, CanonicalInstant.AddTicks(7),
            "{\"z\":null,\"a\":{\"text\":\"España é 😀\",\"rows\":[3,2,1]}}");
        await using (var write = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(write, tenants))
        {
            write.AuditEvents.Add(audit);
            await write.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await using (var read = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true))
        {
            var recovered = await read.AuditEvents.AsNoTracking().SingleAsync(x => x.Id == audit.Id);
            Assert.NotSame(audit, recovered);
            Assert.Equal(CanonicalInstant, recovered.OccurredAt);
            Assert.Equal(TimeSpan.Zero, recovered.OccurredAt.Offset);
            Assert.Equal((short)1, recovered.IntegrityVersion);
            Assert.Equal(audit.IntegrityHash, recovered.IntegrityHash);
            AssertAuditFingerprint(recovered);
            AssertCanonicalRoundTrip("PGRF0904", IntegrityProjections.Audit(audit), IntegrityProjections.Audit(recovered));
            await tx.CommitAsync();
        }
        AuditEvidence("03", "EF", "Version=1;Persisted=True");
        AuditEvidence("04", "RECOVERY", "FreshContext=True;HashMatch=True;Microseconds=True");

        await AssertRawAuditRejectedAsync(tenants, null, null);
        AuditEvidence("05", "REJECT", "SQLSTATE=23514;MissingEvidence=True");
        await AssertRawAuditRejectedAsync(tenants, 1, null);
        await AssertRawAuditRejectedAsync(tenants, null, new string('0', 64));
        AuditEvidence("06", "REJECT", "SQLSTATE=23514;PartialEvidence=True");
        foreach (short version in new short[] { 0, -1, 2 })
            await AssertRawAuditRejectedAsync(tenants, version, new string('0', 64));
        AuditEvidence("07", "REJECT", "SQLSTATE=23514;InvalidVersions=3");
        foreach (var hash in new[] { "", new string('a', 63), new string('A', 64), new string('g', 64), new string(' ', 64) })
            await AssertRawAuditRejectedAsync(tenants, 1, hash);
        AuditEvidence("08", "REJECT", "SQLSTATE=23514;MalformedHashes=5");

        var forged = Guid.NewGuid();
        await using (var db = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(db, tenants))
        {
            await RawAuditInsertAsync((NpgsqlConnection)db.Database.GetDbConnection(),
                (NpgsqlTransaction)tx.GetDbTransaction(), forged, tenants.OrganizationAId, tenants.UserAId, 1, new string('0', 64));
            await tx.CommitAsync();
        }
        await using (var read = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true))
        {
            var recovered = await read.AuditEvents.AsNoTracking().SingleAsync(x => x.Id == forged);
            Assert.NotEqual(AuditFingerprint(recovered), recovered.IntegrityHash);
            await tx.CommitAsync();
        }
        AuditEvidence("09", "LIMIT", "FormalAcceptance=True;CryptographicMismatch=True");

        await VerifyAuditAppendOnlyAsync(audit.Id);
        await VerifyAuditRollbackAsync(tenants, postgresFailure: true);
        await VerifyAuditRollbackAsync(tenants, postgresFailure: false);
        await VerifyAuditPoolIsolationAsync(tenants, audit.Id);
        await using var owner = await OpenVerifiedMigratorConnectionAsync();
        await using var check = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(owner).Options);
        var legacy = await check.AuditEvents.AsNoTracking().SingleAsync(x => x.Id == historical);
        Assert.Null(legacy.IntegrityVersion);
        Assert.Null(legacy.IntegrityHash);
    }

    private async Task<Guid> VerifyAuditMigrationAsync()
    {
        await using var owner = await OpenVerifiedMigratorConnectionAsync();
        await using (var empty = new NpgsqlCommand("SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NULL", owner))
            Assert.True((bool)(await empty.ExecuteScalarAsync())!);
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(owner).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(ImportInitiatorMigrationId);
        Assert.Equal(MigrationIdsThrough15, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        var policiesBefore = await AuditPolicySnapshotAsync(owner);
        Assert.Equal(50, policiesBefore.Count);
        var org = CreateOrganization("Histórico ficticio RF09");
        db.Organizations.Add(org);
        await db.SaveChangesAsync();
        var id = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO public."AuditEvent" ("Id","OrganizationId","ActorUserId","EventType","EntityId","OccurredAt","DataJson")
            VALUES (@id,@org,@actor,'RF09.LegacyFixture',@org,@at,'{"legacy":true}'::jsonb)
            """, owner))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("org", org.Id);
            insert.Parameters.AddWithValue("actor", Guid.NewGuid());
            insert.Parameters.AddWithValue("at", CanonicalInstant);
            await insert.ExecuteNonQueryAsync();
        }
        await migrator.MigrateAsync(AuditIntegrityMigrationId);
        Assert.Equal(policiesBefore, await AuditPolicySnapshotAsync(owner));
        Assert.Equal(MigrationIdsThrough15.Append(AuditIntegrityMigrationId), await db.Database.GetAppliedMigrationsAsync());
        var historical = await db.AuditEvents.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Null(historical.IntegrityVersion);
        Assert.Null(historical.IntegrityHash);
        Assert.Equal(CanonicalInstant, historical.OccurredAt);
        Assert.Equal(org.Id, historical.OrganizationId);
        Assert.Equal("RF09.LegacyFixture", historical.EventType);
        Assert.True(JsonDocument.Parse(historical.DataJson).RootElement.GetProperty("legacy").GetBoolean());

        await using (var metadata = new NpgsqlCommand("""
            SELECT
                (SELECT count(*) FROM pg_trigger WHERE tgrelid='public."AuditEvent"'::regclass
                 AND NOT tgisinternal AND tgenabled='O' AND tgname IN ('TR_AuditEvent_AppendOnly','TR_AuditEvent_RequireIntegrity'))=2,
                (SELECT NOT prosecdef FROM pg_proc WHERE oid='public.tfg_guard_audit_event_integrity()'::regprocedure),
                (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='public."AuditEvent"'::regclass),
                (SELECT count(*)=0 FROM pg_attribute WHERE attrelid='public."AuditEvent"'::regclass
                 AND attname IN ('IntegrityVersion','IntegrityHash') AND (attnotnull OR atthasdef))
            """, owner))
        await using (var reader = await metadata.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            for (var i = 0; i < 4; i++) Assert.True(reader.GetBoolean(i));
        }
        await VerifyAuditCheckAsync(owner);
        AuditEvidence("01", "MIGRATION", "From=15;To=16;RLS=True;Invoker=True;Triggers=2;Policies=50;PolicyDefinitionsUnchanged=True");
        AuditEvidence("02", "HISTORY", "NullEvidence=True;Backfill=False;ContentPreserved=True");
        return id;
    }

    private static async Task<(long Count, string Definitions)> AuditPolicySnapshotAsync(NpgsqlConnection owner)
    {
        await using var command = new NpgsqlCommand("""
            SELECT count(*), COALESCE(string_agg(row_to_json(p)::text, E'\n' ORDER BY tablename,policyname),'')
            FROM pg_policies p WHERE schemaname='public'
            """, owner);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt64(0), reader.GetString(1));
    }

    private static async Task VerifyAuditCheckAsync(NpgsqlConnection owner)
    {
        await using var definition = new NpgsqlCommand("""
            SELECT pg_get_expr(conbin,conrelid) FROM pg_constraint
            WHERE conrelid='public."AuditEvent"'::regclass AND conname='CK_AuditEvent_Integrity' AND convalidated
            """, owner);
        var expression = Assert.IsType<string>(await definition.ExecuteScalarAsync());
        // Se evalúa la restricción real sin desactivar ninguno de los triggers.
        expression = expression.Replace("\"IntegrityVersion\"", "@version").Replace("\"IntegrityHash\"", "@hash");
        foreach (var item in new (short? Version, string? Hash, bool Expected)[]
        {
            (null,null,true), (1,new string('a',64),true), (null,new string('a',64),false), (1,null,false),
            (2,new string('a',64),false), (1,new string('A',64),false), (1,new string('a',63),false)
        })
        {
            await using var command = new NpgsqlCommand($"SELECT ({expression})", owner);
            command.Parameters.Add("version", NpgsqlDbType.Smallint).Value = (object?)item.Version ?? DBNull.Value;
            command.Parameters.Add("hash", NpgsqlDbType.Varchar).Value = (object?)item.Hash ?? DBNull.Value;
            Assert.Equal(item.Expected, Assert.IsType<bool>(await command.ExecuteScalarAsync()));
        }
    }

    private static async Task RawAuditInsertAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        Guid id, Guid org, Guid actor, short? version, string? hash)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO public."AuditEvent"
            ("Id","OrganizationId","ActorUserId","EventType","EntityId","OccurredAt","DataJson","IntegrityVersion","IntegrityHash")
            VALUES (@id,@org,@actor,'RF09.RawFixture',@org,@at,'{}'::jsonb,@version,@hash)
            """, connection, tx);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("at", CanonicalInstant);
        command.Parameters.Add("version", NpgsqlDbType.Smallint).Value = (object?)version ?? DBNull.Value;
        command.Parameters.Add("hash", NpgsqlDbType.Varchar).Value = (object?)hash ?? DBNull.Value;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertRawAuditRejectedAsync(Tenants tenants, short? version, string? hash)
    {
        var id = Guid.NewGuid();
        await using (var db = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(db, tenants))
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => RawAuditInsertAsync(
                (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(),
                id, tenants.OrganizationAId, tenants.UserAId, version, hash));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            Assert.Equal("CK_AuditEvent_Integrity", error.ConstraintName);
            await tx.RollbackAsync();
        }
        await using var read = await OpenCanonicalRuntimeContextAsync();
        await using var readTx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true);
        Assert.False(await read.AuditEvents.AsNoTracking().AnyAsync(x => x.Id == id));
        await readTx.CommitAsync();
    }

    private async Task VerifyAuditAppendOnlyAsync(Guid id)
    {
        foreach (var operation in new[] { "UPDATE", "DELETE" })
        {
            await using var owner = await OpenVerifiedMigratorConnectionAsync();
            await using var tx = await owner.BeginTransactionAsync();
            var sql = operation == "UPDATE" ? "UPDATE public.\"AuditEvent\" SET \"DataJson\"=\"DataJson\" WHERE \"Id\"=@id"
                : "DELETE FROM public.\"AuditEvent\" WHERE \"Id\"=@id";
            await using var command = new NpgsqlCommand(sql, owner, tx);
            command.Parameters.AddWithValue("id", id);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
            await tx.RollbackAsync();
            AuditEvidence(operation == "UPDATE" ? "10" : "11", "APPENDONLY", "SQLSTATE=42501;OwnerTrigger=True");
        }
    }

    private async Task VerifyAuditRollbackAsync(Tenants tenants, bool postgresFailure)
    {
        string before;
        await using (var owner = await OpenVerifiedMigratorConnectionAsync())
        await using (var read = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(owner).Options))
            before = (await read.Organizations.AsNoTracking().SingleAsync(x => x.Id == tenants.OrganizationAId)).City;
        var eventId = Guid.NewGuid();
        await using (var db = await OpenCanonicalRuntimeContextAsync())
        {
            async Task Operation() => await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, default, async (http, _) =>
            {
                var org = await db.Organizations.SingleAsync(x => x.Id == tenants.OrganizationAId);
                org.City = "Cambio ficticio pendiente de rollback";
                await db.SaveChangesAsync();
                if (postgresFailure)
                    await RawAuditInsertAsync((NpgsqlConnection)db.Database.GetDbConnection(),
                        (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction(), eventId, org.Id, tenants.UserAId, null, null);
                else
                {
                    var audit = CanonicalAudit(tenants, CanonicalInstant, "{");
                    audit.Id = eventId;
                    db.AuditEvents.Add(audit);
                    await db.SaveChangesAsync();
                }
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
            if (postgresFailure)
            {
                var error = await Assert.ThrowsAsync<PostgresException>(Operation);
                Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            }
            else await Assert.ThrowsAnyAsync<JsonException>(Operation);
        }
        await using (var owner = await OpenVerifiedMigratorConnectionAsync())
        await using (var check = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(owner).Options))
        {
            Assert.Equal(before, (await check.Organizations.AsNoTracking().SingleAsync(x => x.Id == tenants.OrganizationAId)).City);
            Assert.False(await check.AuditEvents.AsNoTracking().AnyAsync(x => x.Id == eventId));
        }
        AuditEvidence(postgresFailure ? "12" : "13", "ROLLBACK", postgresFailure
            ? "SQLSTATE=23514;IndependentRead=True;BusinessRollback=True"
            : "Canonicalization=True;BeforeAuditSQL=True;IndependentRead=True;BusinessRollback=True");
    }

    private async Task VerifyAuditPoolIsolationAsync(Tenants tenants, Guid id)
    {
        int backend;
        await using (var a = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(a, tenants))
        {
            Assert.True(await a.AuditEvents.AsNoTracking().AnyAsync(x => x.Id == id));
            backend = await BackendPidAsync(a);
            await tx.CommitAsync();
        }
        await using (var b = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await b.Database.BeginTransactionAsync())
        {
            Assert.Equal(backend, await BackendPidAsync(b));
            Assert.Empty(await b.AuditEvents.AsNoTracking().ToListAsync());
            await SetTenantContextAsync((NpgsqlConnection)b.Database.GetDbConnection(), tx.GetDbTransaction(),
                tenants.UserBId, tenants.OrganizationBId);
            Assert.False(await b.AuditEvents.AsNoTracking().AnyAsync(x => x.Id == id));
            var error = await Assert.ThrowsAsync<PostgresException>(() => RawAuditInsertAsync(
                (NpgsqlConnection)b.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(),
                Guid.NewGuid(), tenants.OrganizationAId, tenants.UserBId, 1, new string('0', 64)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
            await tx.RollbackAsync();
        }
        AuditEvidence("14", "RLS", "OtherTenantRead=False;OtherTenantInsert=False;SQLSTATE=42501");
        AuditEvidence("15", "POOL", "SamePhysicalConnection=True;MissingContextRead=False;Leak=False");
    }

    private static async Task<int> BackendPidAsync(ApplicationDbContext db)
    {
        await using var command = new NpgsqlCommand("SELECT pg_backend_pid()", (NpgsqlConnection)db.Database.GetDbConnection(),
            (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction());
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static string AuditFingerprint(AuditEvent audit) => Convert.ToHexString(SHA256.HashData(
        IntegrityCanonicalizer.Serialize(IntegrityProjections.Audit(audit, audit.IntegrityVersion!.Value)))).ToLowerInvariant();

    private static void AssertAuditFingerprint(AuditEvent audit)
    {
        Assert.Equal((short)1, audit.IntegrityVersion);
        Assert.Equal(0, audit.OccurredAt.Ticks % 10);
        Assert.Equal(AuditFingerprint(audit), audit.IntegrityHash);
    }

    private async Task AssertStoredAuditIntegrityAsync(Guid organizationId)
    {
        await using var owner = await OpenVerifiedMigratorConnectionAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(owner).Options);
        var events = await db.AuditEvents.AsNoTracking().Where(x => x.OrganizationId == organizationId).ToListAsync();
        Assert.NotEmpty(events);
        Assert.All(events, AssertAuditFingerprint);
        foreach (var type in events.Select(x => x.EventType).Distinct().Order())
            AuditEvidence("16", "PRODUCER", $"Type={type};HashMatch=True");
    }

    private static async Task SetContactAuditFailureAsync(bool enabled)
    {
        await using var owner = await OpenVerifiedMigratorConnectionAsync();
        var sql = enabled ? """
            CREATE FUNCTION public.tfg_test_reject_contact_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Injected audit persistence failure.' USING ERRCODE='23514'; END; $$;
            CREATE TRIGGER "TR_TestRejectContactAudit" BEFORE INSERT ON public."AuditEvent" FOR EACH ROW
                WHEN (NEW."EventType"='Organization.ContactUpdated') EXECUTE FUNCTION public.tfg_test_reject_contact_audit();
            """ : """
            DROP TRIGGER "TR_TestRejectContactAudit" ON public."AuditEvent";
            DROP FUNCTION public.tfg_test_reject_contact_audit();
            """;
        await using var command = new NpgsqlCommand(sql, owner);
        await command.ExecuteNonQueryAsync();
    }

    private void AuditEvidence(string scenario, string phase, string detail)
        => output.WriteLine($"HISTORY-RLS|PGRF09{scenario}|{phase}|{detail}");
}
