using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using TFG.Application.Integrity;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

public sealed partial class PostgresRlsIntegrationTests
{
    private static readonly DateTimeOffset CanonicalInstant =
        new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero).AddTicks(1234560);

    [RequiresPostgresRlsFact]
    [Trait("Category", "CanonicalPersistence")]
    public async Task PG_CAN_01_JsonbPreservesCanonicalBytesAndHash()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var jsons = new[]
        {
            "{\"z\":null,\"a\":{\"z\":false,\"A\":true},\"rows\":[3,2,1]}",
            "{\"text\":\"España é e\\u0301 😀\\n\\\"\\\\\",\"empty\":[],\"nullable\":null}",
            "{\"large\":9223372036854775807,\"small\":-9223372036854775808}",
            "{\"objects\":[{\"b\":2,\"a\":1},{\"x\":null}],\"empty\":{}}"
        };
        var events = jsons.Select(json => CanonicalAudit(tenants, CanonicalInstant, json)).ToArray();
        var expected = events.ToDictionary(x => x.Id, x => IntegrityProjections.Audit(x));
        await using (var write = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(write, tenants))
        {
            write.AuditEvents.AddRange(events);
            await write.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await using var read = await OpenCanonicalRuntimeContextAsync();
        await using var readTx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true);
        var ids = events.Select(x => x.Id).ToArray();
        var recovered = await read.AuditEvents.AsNoTracking()
            .Where(x => x.OrganizationId == tenants.OrganizationAId && ids.Contains(x.Id)).ToListAsync();
        Assert.Equal(events.Length, recovered.Count);
        foreach (var value in recovered)
        {
            Assert.NotSame(events.Single(x => x.Id == value.Id), value);
            AssertCanonicalRoundTrip("PGCAN01", expected[value.Id], IntegrityProjections.Audit(value));
        }
        Assert.Empty(read.ChangeTracker.Entries());
        await readTx.CommitAsync();
    }

    [RequiresPostgresRlsFact]
    [Trait("Category", "CanonicalPersistence")]
    public async Task PG_CAN_02_UtcMicrosecondsSurvivePersistenceExactly()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var times = new[]
        {
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), CanonicalInstant,
            new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9999990),
            new DateTimeOffset(2026, 3, 29, 0, 59, 59, TimeSpan.Zero).AddTicks(9999990)
        };
        var events = times.Select(time => CanonicalAudit(tenants, time, "{\"test\":\"UTC\"}")).ToArray();
        var expected = events.ToDictionary(x => x.Id, x => IntegrityProjections.Audit(x));
        var unaligned = CanonicalAudit(tenants, CanonicalInstant.AddTicks(1), "{}");
        Assert.Throws<ArgumentException>(() => IntegrityProjections.Audit(unaligned));
        await using (var write = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(write, tenants))
        {
            write.AuditEvents.AddRange(events);
            await write.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await using var read = await OpenCanonicalRuntimeContextAsync();
        await using var readTx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true);
        var ids = events.Select(x => x.Id).ToArray();
        var recovered = await read.AuditEvents.AsNoTracking()
            .Where(x => x.OrganizationId == tenants.OrganizationAId && ids.Contains(x.Id)).ToListAsync();
        Assert.Equal(events.Length, recovered.Count);
        foreach (var value in recovered)
        {
            var original = events.Single(x => x.Id == value.Id);
            Assert.Equal(original.OccurredAt.Ticks, value.OccurredAt.Ticks);
            Assert.Equal(TimeSpan.Zero, value.OccurredAt.Offset);
            AssertCanonicalRoundTrip("PGCAN02", expected[value.Id], IntegrityProjections.Audit(value));
        }
        Assert.Empty(read.ChangeTracker.Entries());
        await readTx.CommitAsync();
    }

    [RequiresPostgresRlsFact]
    [Trait("Category", "CanonicalPersistence")]
    public async Task PG_CAN_03_NumericValuesPreserveExactCanonicalDecimals()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var amounts = new[] { 0m, 1.00m, 544.50m, 0.0000000000000000000000000001m, decimal.MaxValue };
        var expected = new Dictionary<Guid, IntegrityProjection>();
        var sent = new Dictionary<Guid, Invoice>();
        await using (var write = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(write, tenants))
        {
            for (var i = 0; i < amounts.Length; i++)
            {
                var invoice = CanonicalDraft(tenants, customers.CustomerAId, fiscal, amounts[i]);
                write.Invoices.Add(invoice);
                // Los detalles se insertan mientras la cabecera es borrador, como exige su trigger.
                await write.SaveChangesAsync();
                CompleteCanonicalIssuance(invoice, fiscal.SeriesAId, i + 1);
                expected[invoice.Id] = IntegrityProjections.Invoice(invoice);
                sent[invoice.Id] = invoice;
                await write.SaveChangesAsync();
            }
            await tx.CommitAsync();
        }
        await using var read = await OpenCanonicalRuntimeContextAsync();
        await using var readTx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true);
        var ids = expected.Keys.ToArray();
        var recovered = await read.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns)
            .Include(x => x.WithholdingBreakdowns)
            .Where(x => x.OrganizationId == tenants.OrganizationAId && ids.Contains(x.Id)).ToListAsync();
        Assert.Equal(amounts.Length, recovered.Count);
        foreach (var value in recovered)
        {
            Assert.NotSame(sent[value.Id], value);
            Assert.Equal(sent[value.Id].GrossAmount, value.GrossAmount);
            Assert.Equal(sent[value.Id].Lines.Single().UnitPrice, value.Lines.Single().UnitPrice);
            AssertCanonicalRoundTrip("PGCAN03", expected[value.Id], IntegrityProjections.Invoice(value));
        }
        Assert.Empty(read.ChangeTracker.Entries());
        await readTx.CommitAsync();
    }

    [RequiresPostgresRlsFact]
    [Trait("Category", "CanonicalPersistence")]
    public async Task PG_CAN_04_CompleteInvoiceImportAndRelationsRoundTrip()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var invoice = CanonicalDraft(tenants, customers.CustomerAId, fiscal, 100m, multiline: true);
        var corrective = CanonicalDraft(tenants, customers.CustomerAId, fiscal, 100m);
        corrective.DocumentType = InvoiceDocumentType.Rectifying;
        corrective.RelatedInvoiceId = invoice.Id;
        var rectification = new InvoiceRelation
        {
            Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, OriginalInvoiceId = invoice.Id,
            CorrectiveInvoiceId = corrective.Id, RelationType = InvoiceRelationType.Rectification,
            IdempotencyKey = Guid.NewGuid().ToString("D"), CreatedAt = CanonicalInstant, CreatedByUserId = tenants.UserAId
        };
        var cancellation = new InvoiceRelation
        {
            Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, OriginalInvoiceId = invoice.Id,
            RelationType = InvoiceRelationType.Cancellation, IdempotencyKey = Guid.NewGuid().ToString("D"),
            CreatedAt = CanonicalInstant.AddSeconds(1), CreatedByUserId = tenants.UserAId
        };
        var batch = new ImportBatch
        {
            Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, InitiatedByMembershipId = tenants.MembershipAId,
            InitiatedByUserId = tenants.UserAId, ReceivedAt = CanonicalInstant, CompletedAt = CanonicalInstant.AddSeconds(2),
            FileName = "rf09-1b.csv", FileFormat = "CSV", Status = ImportBatchStatus.CompletedWithErrors,
            DetectedCount = 2, ProcessedCount = 1, DraftCreatedCount = 1, RejectedCount = 1
        };
        const string errors = "[{\"rowNumber\":null,\"message\":\"Incidencia ficticia é 😀\",\"field\":null,\"code\":\"fixture_error\"}]";
        var processed = new ImportResult
        {
            Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, ImportBatchId = batch.Id,
            InvoiceId = invoice.Id, OperationId = "processed", SourceRowsJson = "[2,1]",
            Status = ImportResultStatus.Processed, CreatedAt = CanonicalInstant, UpdatedAt = CanonicalInstant
        };
        var rejected = new ImportResult
        {
            Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, ImportBatchId = batch.Id,
            OperationId = "rejected", SourceRowsJson = "[3]", Status = ImportResultStatus.Rejected,
            ErrorCode = "fixture_error", ErrorMessage = "Incidencia ficticia é 😀",
            ErrorDetails = [new ImportErrorDetail("fixture_error", "Incidencia ficticia é 😀", null, null)],
            CreatedAt = CanonicalInstant, UpdatedAt = CanonicalInstant.AddSeconds(1)
        };
        var expectedStart = IntegrityProjections.ImportStart(batch);
        var expectedFinal = IntegrityProjections.ImportFinal(batch, [new(processed, null), new(rejected, errors)]);
        var expectedRectification = IntegrityProjections.RectificationRelation(rectification);
        var expectedCancellation = IntegrityProjections.Cancellation(cancellation);
        InvoiceIntegritySealer.SealRelation(rectification);
        InvoiceIntegritySealer.SealRelation(cancellation);
        IntegrityProjection expectedInvoice;
        await using (var write = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(write, tenants))
        {
            write.Invoices.Add(invoice);
            await write.SaveChangesAsync();
            CompleteCanonicalIssuance(invoice, fiscal.SeriesAId, 1);
            expectedInvoice = IntegrityProjections.Invoice(invoice);
            await write.SaveChangesAsync();
            write.Invoices.Add(corrective);
            await write.SaveChangesAsync();
            write.InvoiceRelations.Add(rectification);
            await write.SaveChangesAsync();
            write.InvoiceRelations.Add(cancellation);
            write.ImportBatches.Add(batch);
            write.ImportResults.AddRange(processed, rejected);
            await write.SaveChangesAsync();
            await tx.CommitAsync();
        }

        await using var read = await OpenCanonicalRuntimeContextAsync();
        await using var readTx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true);
        var recoveredInvoice = await read.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns)
            .Include(x => x.WithholdingBreakdowns)
            .SingleAsync(x => x.Id == invoice.Id && x.OrganizationId == tenants.OrganizationAId);
        Assert.NotSame(invoice, recoveredInvoice);
        Assert.Equal(2, recoveredInvoice.Lines.Count);
        Assert.NotEmpty(recoveredInvoice.TaxBreakdowns);
        Assert.NotEmpty(recoveredInvoice.WithholdingBreakdowns);
        AssertCanonicalRoundTrip("PGCAN04", expectedInvoice, IntegrityProjections.Invoice(recoveredInvoice));
        Assert.Equal((short)1, recoveredInvoice.IntegrityVersion);
        Assert.Equal(IntegrityCanonicalizer.Compute(expectedInvoice).Sha256, recoveredInvoice.IntegrityHash);
        var relations = await read.InvoiceRelations.AsNoTracking()
            .Where(x => x.OrganizationId == tenants.OrganizationAId && x.OriginalInvoiceId == invoice.Id).ToListAsync();
        Assert.Equal(2, relations.Count);
        Assert.All(relations, x => Assert.Equal((short)1, x.IntegrityVersion));
        Assert.Equal(rectification.IntegrityHash, relations.Single(x => x.Id == rectification.Id).IntegrityHash);
        Assert.Equal(cancellation.IntegrityHash, relations.Single(x => x.Id == cancellation.Id).IntegrityHash);
        AssertCanonicalRoundTrip("PGCAN04", expectedRectification,
            IntegrityProjections.RectificationRelation(relations.Single(x => x.Id == rectification.Id)));
        AssertCanonicalRoundTrip("PGCAN04", expectedCancellation,
            IntegrityProjections.Cancellation(relations.Single(x => x.Id == cancellation.Id)));
        var recoveredBatch = await read.ImportBatches.AsNoTracking()
            .SingleAsync(x => x.Id == batch.Id && x.OrganizationId == tenants.OrganizationAId);
        var results = await read.ImportResults.AsNoTracking()
            .Where(x => x.ImportBatchId == batch.Id && x.OrganizationId == tenants.OrganizationAId).ToListAsync();
        var rawErrors = new Dictionary<Guid, string?>();
        // La columna original y los valores EF se leen dentro de la misma instantánea.
        await using (var command = new NpgsqlCommand("""
            SELECT "Id", "ErrorDetails"::text FROM public."ImportResult"
            WHERE "OrganizationId"=@org AND "ImportBatchId"=@batch
            """, (NpgsqlConnection)read.Database.GetDbConnection(), (NpgsqlTransaction)readTx.GetDbTransaction()))
        {
            command.Parameters.AddWithValue("org", tenants.OrganizationAId);
            command.Parameters.AddWithValue("batch", batch.Id);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) rawErrors[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
        }
        Assert.Equal(2, results.Count);
        Assert.NotSame(batch, recoveredBatch);
        AssertCanonicalRoundTrip("PGCAN04", expectedStart, IntegrityProjections.ImportStart(recoveredBatch));
        AssertCanonicalRoundTrip("PGCAN04", expectedFinal, IntegrityProjections.ImportFinal(recoveredBatch,
            results.Select(x => new ImportResultIntegritySource(x, rawErrors[x.Id]))));
        Assert.Empty(read.ChangeTracker.Entries());
        await readTx.CommitAsync();
    }

    private static async Task<ApplicationDbContext> OpenCanonicalRuntimeContextAsync()
    {
        var db = CreateRuntimeDbContext();
        try
        {
            await db.Database.OpenConnectionAsync();
            var builder = new NpgsqlConnectionStringBuilder(RuntimeConnectionString);
            await VerifyTemporaryConnectionAsync((NpgsqlConnection)db.Database.GetDbConnection(), builder.Port,
                Environment.GetEnvironmentVariable("TFG_RLS_TEST_CLUSTER_NAME")!, RuntimeRole, RuntimeRole);
            return db;
        }
        catch { await db.DisposeAsync(); throw; }
    }

    private static async Task<IDbContextTransaction> BeginCanonicalTransactionAsync(
        ApplicationDbContext db, Tenants tenants, bool readOnly = false)
    {
        var tx = await db.Database.BeginTransactionAsync(readOnly ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted);
        try
        {
            if (readOnly) await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
            await SetTenantContextAsync((NpgsqlConnection)db.Database.GetDbConnection(), tx.GetDbTransaction(),
                tenants.UserAId, tenants.OrganizationAId);
            return tx;
        }
        catch { await tx.DisposeAsync(); throw; }
    }

    private void AssertCanonicalRoundTrip(string test, IntegrityProjection expected, IntegrityProjection recovered)
    {
        var before = IntegrityCanonicalizer.Serialize(expected);
        var after = IntegrityCanonicalizer.Serialize(recovered);
        Assert.Equal(before, after);
        Assert.Equal(IntegrityCanonicalizer.Compute(expected), IntegrityCanonicalizer.Compute(recovered));
        output.WriteLine($"HISTORY-RLS|{test}|ROUNDTRIP|Contract={expected.Contract};Bytes={before.Length};BytesMatch=True;Sha256Match=True");
    }

    private static AuditEvent CanonicalAudit(Tenants tenants, DateTimeOffset time, string json) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, ActorUserId = tenants.UserAId,
        EntityId = Guid.NewGuid(), EventType = "RF09.PersistenceFixture", OccurredAt = time, DataJson = json
    };

    private static Invoice CanonicalDraft(Tenants tenants, Guid customerId, FiscalIds fiscal, decimal amount, bool multiline = false)
    {
        var invoice = CreateInvoice(tenants.OrganizationAId, customerId, fiscal.VersionAId, "Empresa ficticia RF09");
        invoice.InvoiceDate = new DateOnly(2026, 11, 24);
        invoice.CreatedAt = CanonicalInstant;
        invoice.UpdatedAt = CanonicalInstant;
        invoice.GrossAmount = amount;
        invoice.NetBeforeGlobalDiscount = amount;
        invoice.TaxableBase = amount;
        invoice.TotalAmount = amount;
        invoice.AmountPayable = amount;
        var line = invoice.Lines.Single();
        line.UnitPrice = amount / (multiline ? 2 : 1);
        line.GrossAmount = line.UnitPrice;
        line.NetAmount = line.UnitPrice;
        if (multiline)
        {
            invoice.Lines.Add(new InvoiceLine
            {
                Id = Guid.NewGuid(), OrganizationId = invoice.OrganizationId, InvoiceId = invoice.Id,
                LineOrder = 1, DescriptionSnapshot = "Segunda línea ficticia é 😀", Quantity = 1,
                UnitPrice = line.UnitPrice, GrossAmount = line.UnitPrice, NetAmount = line.UnitPrice,
                VatRuleCodeSnapshot = "VAT", VatRuleDescriptionSnapshot = "IVA prueba", VatRatePercentSnapshot = 0,
                BillingRuleVersionNumberSnapshot = 1
            });
            invoice.WithholdingAmount = 15m;
            invoice.AmountPayable = amount - 15m;
            invoice.WithholdingBreakdowns.Add(new InvoiceWithholdingBreakdown
            {
                Id = Guid.NewGuid(), OrganizationId = invoice.OrganizationId, InvoiceId = invoice.Id,
                RuleCodeSnapshot = "RET", RuleDescriptionSnapshot = "Retención ficticia", RuleVersionNumberSnapshot = 1,
                ApplicationBaseCodeSnapshot = "PROFESSIONAL_IRPF_EXCLUDING_VAT", BaseAmount = amount,
                RatePercent = 15m, WithholdingAmount = 15m
            });
        }
        var tax = invoice.TaxBreakdowns.Single();
        tax.BaseBeforeGlobalDiscount = amount;
        tax.TaxableBase = amount;
        return invoice;
    }

    private static void CompleteCanonicalIssuance(Invoice invoice, Guid seriesId, long number)
    {
        invoice.Status = InvoiceStatus.Issued;
        invoice.IssuedAt = CanonicalInstant;
        invoice.InvoiceSeriesId = seriesId;
        invoice.SeriesFiscalYear = 2026;
        invoice.SeriesCodeSnapshot = "SERIES-SHARED";
        invoice.DocumentTypeSnapshot = "Ordinary";
        invoice.Number = number;
        invoice.IdempotencyKey = Guid.NewGuid().ToString("D");
        InvoiceIntegritySealer.SealIssuedInvoice(invoice);
    }
}
