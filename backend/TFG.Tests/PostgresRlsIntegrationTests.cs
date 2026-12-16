using System.Net;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Data.Common;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using TFG.Api.Authorization;
using TFG.Api.Controllers;
using TFG.Api.Invoices.Pdf;
using TFG.Api.Subscriptions;
using TFG.Application.Authorization;
using TFG.Application.Customers;
using TFG.Application.Products;
using TFG.Application.BillingRules;
using TFG.Application.BillingSeries;
using TFG.Application.Imports;
using TFG.Application.Integrity;
using TFG.Domain.Entities;
using TFG.Infrastructure.Identity;
using TFG.Infrastructure.Persistence;
using UglyToad.PdfPig;
using Xunit.Abstractions;

namespace TFG.Tests;

public sealed class RequiresPostgresRlsFactAttribute : FactAttribute
{
    public RequiresPostgresRlsFactAttribute()
    {
        var mode = Environment.GetEnvironmentVariable("TFG_RLS_TEST_MODE");
        if (mode is not ("docker" or "native")
            || string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("TFG_RLS_TEST_CONNECTION")))
        {
            Skip = "Ejecuta scripts/Test-RlsInDocker.ps1 o scripts/Test-RlsInNativePostgres.ps1 para usar PostgreSQL 17 desechable.";
        }
    }
}

[Collection("Account API integration")]
public sealed partial class PostgresRlsIntegrationTests(ITestOutputHelper output)
{
    private const string DatabaseName = "tfg_rls_isolation_test";
    private const string RuntimeRole = "tfg_runtime";
    private const string MigratorRole = "tfg_migrator";
    private const string OwnerRole = "tfg_owner";
    private const string TestPassword = "A-valid-Test-Only!123";

    [RequiresPostgresRlsFact]
    public async Task InvoicePdfUsesIssuedSnapshotsAndCannotReadAnotherOrganizationsInvoice()
    {
        await PrepareDatabaseAsync();
        await using var factory = new RlsApiFactory(RuntimeConnectionString);
        var userA = await CreateIdentityUserAsync(factory, "invoice-pdf-a@example.test");
        var userB = await CreateIdentityUserAsync(factory, "invoice-pdf-b@example.test");
        var tenants = await SeedTenantsAsync(userA.Id, userB.Id);
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var invoiceIds = await SeedInvoicesAsync(tenants, customers, fiscal);

        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var issued = await owner.Invoices.Include(x => x.Lines).Include(x => x.TaxBreakdowns)
                .Include(x => x.WithholdingBreakdowns).SingleAsync(x => x.Id == invoiceIds.InvoiceAId);
            issued.Status = InvoiceStatus.Issued;
            issued.DocumentTypeSnapshot = "Ordinary";
            issued.InvoiceSeriesId = fiscal.SeriesAId;
            issued.SeriesCodeSnapshot = "SERIES-SHARED";
            issued.SeriesFiscalYear = 2026;
            issued.Number = 42;
            issued.IdempotencyKey = "invoice-pdf-issued-a-0001";
            issued.IssuedAt = InvoiceIntegritySealer.ToUtcMicroseconds(DateTimeOffset.UtcNow);
            issued.AmountPayable = issued.TotalAmount;
            InvoiceIntegritySealer.SealIssuedInvoice(issued);
            await owner.SaveChangesAsync();

            (await owner.Organizations.SingleAsync(x => x.Id == tenants.OrganizationAId)).BusinessName = "EMISOR ACTUAL DISTINTO";
            (await owner.Customers.SingleAsync(x => x.Id == customers.CustomerAId)).Name = "CLIENTE ACTUAL DISTINTO";
            await owner.SaveChangesAsync();
        }

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false
        });

        async Task<Dictionary<string, string>> LoginAsync(string email)
        {
            var antiforgery = await GetAntiforgeryAsync(client);
            using var login = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
            {
                Content = JsonContent.Create(new { UserName = email, Password = TestPassword })
            };
            login.Headers.Add("X-CSRF-TOKEN", antiforgery.Token);
            AddCookies(login, antiforgery.Cookies);
            using var response = await client.SendAsync(login);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            return MergeCookies(antiforgery.Cookies, ReadCookies(response));
        }

        var cookiesA = await LoginAsync(userA.Email!);
        using var ownRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/invoices/{invoiceIds.InvoiceAId}/pdf");
        AddCookies(ownRequest, cookiesA);
        using var ownResponse = await client.SendAsync(ownRequest);
        Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
        Assert.Equal("application/pdf", ownResponse.Content.Headers.ContentType?.MediaType);
        using var pdf = PdfDocument.Open(await ownResponse.Content.ReadAsByteArrayAsync());
        var text = string.Join(" ", pdf.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
        Assert.Contains("2026-ORD-SERIES-SHARED-000042", text);
        Assert.Contains("Concepto de prueba", text);
        Assert.Contains("Empresa A", text);
        Assert.DoesNotContain("Empresa B", text);
        Assert.DoesNotContain("EMISOR ACTUAL DISTINTO", text);
        Assert.DoesNotContain("CLIENTE ACTUAL DISTINTO", text);

        using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/invoices/{invoiceIds.InvoiceBId}/pdf");
        AddCookies(foreignRequest, cookiesA);
        using var foreignResponse = await client.SendAsync(foreignRequest);
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        var cookiesB = await LoginAsync(userB.Email!);
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var membershipB = await owner.OrganizationMemberships.SingleAsync(x => x.Id == tenants.MembershipBId);
            membershipB.IsActive = false;
            await owner.SaveChangesAsync();
        }

        using var deniedRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/invoices/{invoiceIds.InvoiceBId}/pdf");
        AddCookies(deniedRequest, cookiesB);
        using var deniedResponse = await client.SendAsync(deniedRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);
    }

    [RequiresPostgresRlsFact]
    public async Task InvoiceDraftRoundTripsInPostgresWithDiscountsSnapshotsRlsAndRollback()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var existingInvoices = await SeedInvoicesAsync(tenants, customers, fiscal);
        var vat21Id = Guid.NewGuid();
        await using (var owner = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options))
        {
            owner.VatRules.Add(new VatRule
            {
                Id = vat21Id,
                OrganizationId = tenants.OrganizationAId,
                BillingRuleVersionId = fiscal.VersionAId,
                Code = "VAT21-DRAFT-ROUNDTRIP",
                Description = "IVA 21 % de prueba",
                RatePercent = 21m,
                IsEnabled = true
            });
            await owner.SaveChangesAsync();
        }

        var request = new InvoiceDraftRequest
        {
            CustomerId = customers.CustomerAId,
            BillingRuleVersionId = fiscal.VersionAId,
            InvoiceDate = new DateOnly(2026, 11, 3),
            GlobalDiscountAmount = 1m,
            Lines =
            [
                new InvoiceDraftLineRequest
                {
                    Description = "Servicio porcentual",
                    Quantity = 2m,
                    UnitPrice = 20m,
                    DiscountPercent = 10m,
                    VatRuleId = vat21Id
                },
                new InvoiceDraftLineRequest
                {
                    Description = "Servicio sin descuento",
                    Quantity = 1m,
                    UnitPrice = 5m,
                    VatRuleId = vat21Id
                },
                new InvoiceDraftLineRequest
                {
                    Description = "Concepto con descuento fijo",
                    Quantity = 1m,
                    UnitPrice = 32.50m,
                    DiscountAmount = 2.50m,
                    VatRuleId = fiscal.VatAId
                }
            ]
        };

        InvoiceDetail createdDraft;
        await using (var db = CreateRuntimeDbContext())
        {
            InvoiceDetail? responseDraft = null;
            var httpContext = await InvokeAuthenticatedMiddlewareAsync(
                db,
                tenants.UserAId,
                CancellationToken.None,
                async (http, access) =>
                {
                    var result = await new InvoicesController(db, access)
                        .Create(request, CancellationToken.None);
                    var created = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(result);
                    responseDraft = Assert.IsType<InvoiceDetail>(created.Value);
                    http.Response.StatusCode = StatusCodes.Status201Created;
                });

            Assert.Equal(StatusCodes.Status201Created, httpContext.Response.StatusCode);
            createdDraft = Assert.IsType<InvoiceDetail>(responseDraft);
        }

        // Una nueva versión fiscal se registra como una versión independiente e
        // inmutable; no modifica la versión que ya tiene asociada el borrador.
        var laterVersionId = Guid.NewGuid();
        await using (var owner = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options))
        {
            owner.BillingRuleVersions.Add(new BillingRuleVersion
            {
                Id = laterVersionId,
                OrganizationId = tenants.OrganizationAId,
                VersionNumber = 2,
                CreatedAt = DateTimeOffset.UtcNow
            });
            owner.VatRules.Add(new VatRule
            {
                Id = Guid.NewGuid(),
                OrganizationId = tenants.OrganizationAId,
                BillingRuleVersionId = laterVersionId,
                Code = "VAT10-LATER",
                Description = "Versión fiscal posterior",
                RatePercent = 10m,
                IsEnabled = true
            });
            await owner.SaveChangesAsync();
        }

        InvoiceDetail recoveredDraft;
        await using (var db = CreateRuntimeDbContext())
        {
            InvoiceDetail? recovered = null;
            var httpContext = await InvokeAuthenticatedMiddlewareAsync(
                db,
                tenants.UserAId,
                CancellationToken.None,
                async (http, access) =>
                {
                    var result = await new InvoicesController(db, access)
                        .Get(createdDraft.Id, CancellationToken.None);
                    var ok = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result);
                    recovered = Assert.IsType<InvoiceDetail>(ok.Value);
                    http.Response.StatusCode = StatusCodes.Status200OK;
                });

            Assert.Equal(StatusCodes.Status200OK, httpContext.Response.StatusCode);
            recoveredDraft = Assert.IsType<InvoiceDetail>(recovered);
        }

        Assert.Equal(createdDraft.Id, recoveredDraft.Id);
        await using (var owner = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options))
        {
            Assert.Equal(tenants.OrganizationAId, await owner.Invoices
                .Where(x => x.Id == createdDraft.Id)
                .Select(x => x.OrganizationId)
                .SingleAsync());
        }
        Assert.Equal(fiscal.VersionAId, recoveredDraft.BillingRuleVersionId);
        Assert.Equal(1m, recoveredDraft.RequestedGlobalDiscountAmount);
        Assert.Equal(1m, recoveredDraft.GlobalDiscountAmount);
        Assert.Equal(77.50m, recoveredDraft.GrossAmount);
        Assert.Equal(6.50m, recoveredDraft.LineDiscountAmount);
        Assert.Equal(71m, recoveredDraft.NetBeforeGlobalDiscount);
        Assert.Equal(70m, recoveredDraft.TaxableBase);
        Assert.Equal(8.49m, recoveredDraft.VatAmount);
        Assert.Equal(78.49m, recoveredDraft.TotalAmount);
        Assert.Equal(3, recoveredDraft.Lines.Count);

        var percentageLine = recoveredDraft.Lines[0];
        Assert.Equal(2m, percentageLine.Quantity);
        Assert.Equal(20m, percentageLine.UnitPrice);
        Assert.Equal(InvoiceLineDiscountType.Percentage, percentageLine.DiscountType);
        Assert.Equal(10m, percentageLine.DiscountValue);
        Assert.Equal(40m, percentageLine.GrossAmount);
        Assert.Equal(4m, percentageLine.LineDiscountAmount);
        Assert.Equal(36m, percentageLine.NetAmount);
        Assert.Equal(1, percentageLine.BillingRuleVersionNumberSnapshot);

        var noDiscountLine = recoveredDraft.Lines[1];
        Assert.Null(noDiscountLine.DiscountType);
        Assert.Null(noDiscountLine.DiscountValue);
        Assert.Equal(5m, noDiscountLine.GrossAmount);
        Assert.Equal(0m, noDiscountLine.LineDiscountAmount);
        Assert.Equal(5m, noDiscountLine.NetAmount);

        var fixedLine = recoveredDraft.Lines[2];
        Assert.Equal(1m, fixedLine.Quantity);
        Assert.Equal(32.50m, fixedLine.UnitPrice);
        Assert.Equal(InvoiceLineDiscountType.Amount, fixedLine.DiscountType);
        Assert.Equal(2.50m, fixedLine.DiscountValue);
        Assert.Equal(32.50m, fixedLine.GrossAmount);
        Assert.Equal(2.50m, fixedLine.LineDiscountAmount);
        Assert.Equal(30m, fixedLine.NetAmount);

        Assert.Equal(2, recoveredDraft.TaxBreakdowns.Count);
        var vat21 = Assert.Single(recoveredDraft.TaxBreakdowns,
            x => x.VatRuleCodeSnapshot == "VAT21-DRAFT-ROUNDTRIP");
        Assert.Equal(41m, vat21.BaseBeforeGlobalDiscount);
        Assert.Equal(0.58m, vat21.GlobalDiscountAllocated);
        Assert.Equal(40.42m, vat21.TaxableBase);
        Assert.Equal(8.49m, vat21.VatAmount);
        var zeroRate = Assert.Single(recoveredDraft.TaxBreakdowns,
            x => x.VatRuleCodeSnapshot == "VAT-SHARED");
        Assert.Equal(30m, zeroRate.BaseBeforeGlobalDiscount);
        Assert.Equal(0.42m, zeroRate.GlobalDiscountAllocated);
        Assert.Equal(29.58m, zeroRate.TaxableBase);
        Assert.Equal(0m, zeroRate.VatAmount);
        Assert.Equal(recoveredDraft.GlobalDiscountAmount,
            recoveredDraft.TaxBreakdowns.Sum(x => x.GlobalDiscountAllocated));

        await using (var db = CreateRuntimeDbContext())
        {
            Microsoft.AspNetCore.Mvc.IActionResult? foreignResult = null;
            await InvokeAuthenticatedMiddlewareAsync(
                db,
                tenants.UserAId,
                CancellationToken.None,
                async (http, access) =>
                {
                    foreignResult = await new InvoicesController(db, access)
                        .Get(existingInvoices.InvoiceBId, CancellationToken.None);
                    http.Response.StatusCode = foreignResult is Microsoft.AspNetCore.Mvc.NotFoundResult
                        ? StatusCodes.Status404NotFound
                        : StatusCodes.Status200OK;
                });
            Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(foreignResult);
        }

        Guid rolledBackInvoiceId = Guid.Empty;
        await using (var db = CreateRuntimeDbContext())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                InvokeAuthenticatedMiddlewareAsync(
                    db,
                    tenants.UserAId,
                    CancellationToken.None,
                    async (_, access) =>
                    {
                        var rollbackRequest = new InvoiceDraftRequest
                        {
                            CustomerId = request.CustomerId,
                            BillingRuleVersionId = request.BillingRuleVersionId,
                            InvoiceDate = request.InvoiceDate,
                            GlobalDiscountAmount = 0m,
                            Lines = request.Lines
                        };
                        var result = await new InvoicesController(db, access)
                            .Create(rollbackRequest, CancellationToken.None);
                        var created = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(result);
                        rolledBackInvoiceId = Assert.IsType<InvoiceDetail>(created.Value).Id;
                        throw new InvalidOperationException("Fallo inyectado tras guardar el borrador, antes del commit.");
                    }));
        }

        await using (var db = CreateRuntimeDbContext())
        {
            var httpContext = await InvokeAuthenticatedMiddlewareAsync(
                db,
                tenants.UserAId,
                CancellationToken.None,
                async (http, access) =>
                {
                    Assert.False(await db.Invoices.AnyAsync(x => x.Id == rolledBackInvoiceId));
                    http.Response.StatusCode = StatusCodes.Status200OK;
                });
            Assert.Equal(StatusCodes.Status200OK, httpContext.Response.StatusCode);
        }
    }

    [RequiresPostgresRlsFact]
    public async Task InvoiceIssuanceIsTransactionalIdempotentImmutableAndTenantScoped()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var invoiceIds = await SeedInvoicesAsync(tenants, customers, fiscal);
        var vat21Id = Guid.NewGuid();
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            owner.VatRules.Add(new VatRule { Id = vat21Id, OrganizationId = tenants.OrganizationAId,
                BillingRuleVersionId = fiscal.VersionAId, Code = "VAT21-ISSUE", Description = "IVA 21 %", RatePercent = 21m, IsEnabled = true });
            owner.WithholdingRules.Add(new WithholdingRule { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                BillingRuleVersionId = fiscal.VersionAId, Code = "IRPF-ISSUE", Description = "Retención profesional",
                RatePercent = 10m, ApplicationBaseCode = "PROFESSIONAL_IRPF_EXCLUDING_VAT", IsEnabled = true });
            owner.OrganizationSubscriptions.Add(new OrganizationSubscription { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                PlanCode = "TEST", PlanNameSnapshot = "Plan de prueba", MonthlyInvoiceLimit = 10, FirstMonthInvoiceLimit = 10,
                StartedAt = DateTimeOffset.UtcNow.AddDays(-1), ChangedByUserId = tenants.UserAId });
            await owner.SaveChangesAsync();
        }

        async Task<Guid> FindWithholdingId()
        {
            await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options);
            return await owner.WithholdingRules.Where(x => x.OrganizationId == tenants.OrganizationAId
                && x.BillingRuleVersionId == fiscal.VersionAId && x.Code == "IRPF-ISSUE").Select(x => x.Id).SingleAsync();
        }
        var request = new InvoiceDraftRequest { CustomerId = customers.CustomerAId, BillingRuleVersionId = fiscal.VersionAId,
            InvoiceDate = new DateOnly(2026, 11, 5), GlobalDiscountAmount = 10m,
            Lines = [new InvoiceDraftLineRequest { Description = "Servicio sujeto a retención", Quantity = 1, UnitPrice = 100,
                    VatRuleId = vat21Id, WithholdingRuleId = await FindWithholdingId() },
                new InvoiceDraftLineRequest { Description = "Servicio a tipo cero", Quantity = 1, UnitPrice = 33, VatRuleId = fiscal.VatAId }] };

        var draftId = Guid.Empty;
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var created = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(
                    await new InvoicesController(db, access).Create(request, CancellationToken.None));
                draftId = Assert.IsType<InvoiceDetail>(created.Value).Id;
                http.Response.StatusCode = StatusCodes.Status201Created;
            });
        }

        await using (var db = CreateRuntimeDbContext())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAuthenticatedMiddlewareAsync(db,
                tenants.UserAId, CancellationToken.None, async (http, access) =>
                {
                    var result = await new InvoicesController(db, access).Issue(draftId,
                        new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "rollback-key-0001", CancellationToken.None);
                    Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result);
                    http.Response.StatusCode = StatusCodes.Status200OK;
                    throw new InvalidOperationException("Fallo inyectado después de reservar el número y guardar, antes del commit.");
                }));
        }
        await AssertIssueRollbackStateAsync(draftId, fiscal.SeriesAId);

        var failureTriggers = new (string Create, string Drop)[]
        {
            ("""CREATE FUNCTION public.tfg_test_fail_invoice_issue() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'injected snapshot failure'; END; $$; CREATE TRIGGER "TR_TestFailInvoiceIssue" BEFORE UPDATE ON public."Invoice" FOR EACH ROW WHEN (NEW."Status" = 1) EXECUTE FUNCTION public.tfg_test_fail_invoice_issue();""",
             """DROP TRIGGER "TR_TestFailInvoiceIssue" ON public."Invoice"; DROP FUNCTION public.tfg_test_fail_invoice_issue();"""),
            ("""CREATE FUNCTION public.tfg_test_fail_audit_insert() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'injected audit failure'; END; $$; CREATE TRIGGER "TR_TestFailAuditInsert" BEFORE INSERT ON public."AuditEvent" FOR EACH ROW EXECUTE FUNCTION public.tfg_test_fail_audit_insert();""",
             """DROP TRIGGER "TR_TestFailAuditInsert" ON public."AuditEvent"; DROP FUNCTION public.tfg_test_fail_audit_insert();""")
        };
        foreach (var failure in failureTriggers)
        {
            await ExecuteOwnerSqlAsync(failure.Create);
            await using (var db = CreateRuntimeDbContext())
            {
                await Assert.ThrowsAsync<DbUpdateException>(() => InvokeAuthenticatedMiddlewareAsync(db,
                    tenants.UserAId, CancellationToken.None, async (http, access) =>
                    {
                        await new InvoicesController(db, access).Issue(draftId,
                            new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "failure-key-0001", CancellationToken.None);
                        http.Response.StatusCode = StatusCodes.Status200OK;
                    }));
            }
            await ExecuteOwnerSqlAsync(failure.Drop);
            await AssertIssueRollbackStateAsync(draftId, fiscal.SeriesAId);
        }

        InvoiceDetail issued = null!;
        byte[] issuedCanonicalBytes = null!;
        await using (var db = CreateRuntimeDbContext())
        {
            var http = await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (context, access) =>
            {
                var result = await new InvoicesController(db, access).Issue(draftId,
                    new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "issue-key-0001", CancellationToken.None);
                var ok = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result);
                issued = Assert.IsType<InvoiceDetail>(ok.Value);
                issuedCanonicalBytes = IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(
                    db.Invoices.Local.Single(x => x.Id == draftId)));
                context.Response.StatusCode = StatusCodes.Status200OK;
            });
            Assert.Equal(StatusCodes.Status200OK, http.Response.StatusCode);
        }
        Assert.Equal(InvoiceStatus.Issued, issued.Status);
        Assert.Equal(1L, issued.Number);
        Assert.Equal("2026-ORD-SERIES-SHARED-000001", issued.FormattedNumber);
        Assert.Equal(92.48m, issued.WithholdingBreakdowns.Single().BaseAmount);
        Assert.Equal(9.25m, issued.WithholdingAmount);
        Assert.Equal(142.42m, issued.TotalAmount);
        Assert.Equal(133.17m, issued.AmountPayable);

        await using (var connection = await OpenRuntimeConnectionAsync())
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await SetTenantContextAsync(connection, transaction, tenants.UserAId, tenants.OrganizationAId);
            await using var headerCommand = new NpgsqlCommand(
                "UPDATE public.\"Invoice\" SET \"Status\" = 0 WHERE \"Id\" = @id", connection, (NpgsqlTransaction)transaction);
            headerCommand.Parameters.AddWithValue("id", draftId);
            var immutableHeader = await Assert.ThrowsAsync<PostgresException>(() => headerCommand.ExecuteNonQueryAsync());
            Assert.Equal("23514", immutableHeader.SqlState);
            await transaction.RollbackAsync();
        }
        await using (var connection = await OpenRuntimeConnectionAsync())
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await SetTenantContextAsync(connection, transaction, tenants.UserAId, tenants.OrganizationAId);
            await using var lineCommand = new NpgsqlCommand(
                "UPDATE public.\"InvoiceLine\" SET \"DescriptionSnapshot\" = 'alterada' WHERE \"InvoiceId\" = @id", connection, (NpgsqlTransaction)transaction);
            lineCommand.Parameters.AddWithValue("id", draftId);
            var immutableLine = await Assert.ThrowsAsync<PostgresException>(() => lineCommand.ExecuteNonQueryAsync());
            Assert.Equal("23514", immutableLine.SqlState);
            await transaction.RollbackAsync();
        }

        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(MigratorConnectionString).Options))
        {
            var customer = await owner.Customers.SingleAsync(x => x.Id == customers.CustomerAId);
            customer.Name = "Nombre posterior";
            var organization = await owner.Organizations.SingleAsync(x => x.Id == tenants.OrganizationAId);
            organization.BusinessName = "Emisor posterior";
            var laterVersion = new BillingRuleVersion { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                VersionNumber = 2, CreatedAt = DateTimeOffset.UtcNow };
            owner.BillingRuleVersions.Add(laterVersion);
            owner.VatRules.Add(new VatRule { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                BillingRuleVersionId = laterVersion.Id, Code = "VAT21-ISSUE", Description = "Regla cambiada después",
                RatePercent = 10m, IsEnabled = true });
            owner.WithholdingRules.Add(new WithholdingRule { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                BillingRuleVersionId = laterVersion.Id, Code = "IRPF-ISSUE", Description = "Retención cambiada después",
                RatePercent = 20m, ApplicationBaseCode = "PROFESSIONAL_IRPF_EXCLUDING_VAT", IsEnabled = true });
            await owner.SaveChangesAsync();
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var repeated = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new InvoicesController(db, access)
                    .Issue(draftId, new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "issue-key-0001", CancellationToken.None));
                var same = Assert.IsType<InvoiceDetail>(repeated.Value);
                Assert.Equal(issued.Number, same.Number);
                Assert.Equal("Cliente A", same.CustomerName);
                Assert.Equal("Empresa A", same.IssuerBusinessName);
                Assert.Equal(fiscal.VersionAId, same.BillingRuleVersionId);
                Assert.Equal(21m, same.TaxBreakdowns.Single(x => x.VatRuleCodeSnapshot == "VAT21-ISSUE").VatRatePercentSnapshot);
                Assert.Equal(10m, same.WithholdingBreakdowns.Single().RatePercent);
                Assert.IsType<Microsoft.AspNetCore.Mvc.ConflictObjectResult>(await new InvoicesController(db, access)
                    .Update(draftId, request, CancellationToken.None));
                Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(await new InvoicesController(db, access)
                    .Issue(invoiceIds.InvoiceBId, new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "other-key-0001", CancellationToken.None));
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        await AssertStoredAuditIntegrityAsync(tenants.OrganizationAId);
        await AssertStoredBusinessIntegrityAsync(tenants);
        await using (var read = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true))
        {
            var recovered = await read.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns)
                .Include(x => x.WithholdingBreakdowns).SingleAsync(x => x.Id == draftId);
            Assert.Equal(issuedCanonicalBytes, IntegrityCanonicalizer.Serialize(IntegrityProjections.Invoice(recovered)));
            Assert.Equal(IntegrityCanonicalizer.Sha256Hex(issuedCanonicalBytes), recovered.IntegrityHash);
            await tx.CommitAsync();
        }
    }

    [RequiresPostgresRlsFact]
    public async Task RectificationDraftCopiesTheOriginalAndCancellationLeavesItUnchanged()
    {
        await PrepareDatabaseAsync();
        await using var factory = new RlsApiFactory(RuntimeConnectionString);
        var userA = await CreateIdentityUserAsync(factory, "issuer-snapshot-a@example.test");
        var userB = await CreateIdentityUserAsync(factory, "issuer-snapshot-b@example.test");
        var tenants = await SeedTenantsAsync(userA.Id, userB.Id, roleA: "Admin");
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            owner.OrganizationSubscriptions.Add(new OrganizationSubscription { Id = Guid.NewGuid(),
                OrganizationId = tenants.OrganizationAId, PlanCode = "TEST", PlanNameSnapshot = "Test",
                MonthlyInvoiceLimit = 3, FirstMonthInvoiceLimit = 3, StartedAt = DateTimeOffset.UtcNow.AddDays(-1),
                ChangedByUserId = tenants.UserAId });
            owner.InvoiceSeries.Add(new InvoiceSeries { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                Code = "RECT", InitialNumber = 1, NextNumber = 1, FiscalYear = 2026,
                DocumentType = InvoiceDocumentType.Rectifying });
            await owner.SaveChangesAsync();
        }
        Guid rectifyingSeriesId;
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
            rectifyingSeriesId = await owner.InvoiceSeries.Where(x => x.OrganizationId == tenants.OrganizationAId
                && x.DocumentType == InvoiceDocumentType.Rectifying).Select(x => x.Id).SingleAsync();

        InvoiceDraftRequest DraftRequest(string description, decimal quantity, decimal price) => new()
        {
            CustomerId = customers.CustomerAId, BillingRuleVersionId = fiscal.VersionAId,
            InvoiceDate = new DateOnly(2026, 11, 5),
            Lines = [new InvoiceDraftLineRequest { Description = description, Quantity = quantity,
                UnitPrice = price, VatRuleId = fiscal.VatAId }]
        };
        async Task ChangeIssuerAsync(string address, string city)
        {
            await using var db = CreateRuntimeDbContext();
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, default, async (http, access) =>
            {
                var result = await new OrganizationProfileController(db, access, TimeProvider.System)
                    .Update(new OrganizationContactUpdate(address, "28850", city, "Madrid", "ES", "111", "issuer@example.test"), default);
                Assert.IsType<OkObjectResult>(result.Result);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        var issuerAtOriginal = string.Empty;
        string? originalIntegrityHash = null;
        string? rectificationIntegrityHash = null;
        var request = DraftRequest("Servicio original", 2m, 50m);
        var originalId = Guid.Empty;
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(await new InvoicesController(db, access)
                    .Create(request, CancellationToken.None));
                originalId = Assert.IsType<InvoiceDetail>(result.Value).Id;
                http.Response.StatusCode = StatusCodes.Status201Created;
            });
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var issued = Assert.IsType<OkObjectResult>(await new InvoicesController(db, access)
                    .Issue(originalId, new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "rect-original-01", CancellationToken.None));
                originalIntegrityHash = db.Invoices.Local.Single(x => x.Id == originalId).IntegrityHash;
                issuerAtOriginal = Assert.IsType<InvoiceDetail>(issued.Value).IssuerCity;
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        await ChangeIssuerAsync("Domicilio del borrador", "LocalidadBorrador");
        var pendingOrdinaryId = Guid.Empty;
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(await new InvoicesController(db, access)
                    .Create(DraftRequest("Borrador pendiente", 1m, 25m), CancellationToken.None));
                pendingOrdinaryId = Assert.IsType<InvoiceDetail>(result.Value).Id;
                http.Response.StatusCode = StatusCodes.Status201Created;
            });
        }
        Guid alternateCustomerId;
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var originalCustomer = await owner.Customers.SingleAsync(x => x.Id == customers.CustomerAId);
            originalCustomer.IsActive = false;
            originalCustomer.Name = "Nombre actual del cliente";
            var alternateCustomer = new Customer
            {
                Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, Code = "RECT-ALT",
                Name = "Cliente alternativo", TaxId = "RECT-ALT-NIF", IsActive = true
            };
            owner.Customers.Add(alternateCustomer);
            alternateCustomerId = alternateCustomer.Id;
            await owner.SaveChangesAsync();
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = await new InvoicesController(db, access).Issue(pendingOrdinaryId,
                    new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "inactive-ordinary-001", CancellationToken.None);
                Assert.IsType<Microsoft.AspNetCore.Mvc.ConflictObjectResult>(result);
                http.Response.StatusCode = StatusCodes.Status409Conflict;
            });
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new InvoicesController(db, access)
                    .Update(pendingOrdinaryId, DraftRequest("Borrador editado con cliente inactivo", 1m, 25m), CancellationToken.None));
                Assert.Equal(customers.CustomerAId, Assert.IsType<InvoiceDetail>(result.Value).CustomerId);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = await new InvoicesController(db, access).Create(DraftRequest("No debe crearse", 1m, 10m), CancellationToken.None);
                Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(result);
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
            });
        }
        var correctiveId = Guid.Empty;
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(await new InvoicesController(db, access)
                    .CreateRectification(originalId, "rect-create-0001", CancellationToken.None));
                var corrective = Assert.IsType<InvoiceDetail>(result.Value);
                correctiveId = corrective.Id;
                rectificationIntegrityHash = db.InvoiceRelations.Local.Single(x => x.CorrectiveInvoiceId == correctiveId).IntegrityHash;
                Assert.Null(db.Invoices.Local.Single(x => x.Id == correctiveId).IntegrityHash);
                var repeated = Assert.IsType<OkObjectResult>(await new InvoicesController(db, access)
                    .CreateRectification(originalId, "rect-create-0001", CancellationToken.None));
                Assert.Equal(correctiveId, Assert.IsType<InvoiceDetail>(repeated.Value).Id);
                Assert.Equal(InvoiceDocumentType.Rectifying, corrective.DocumentType);
                Assert.Equal(originalId, corrective.RelatedInvoiceId);
                Assert.Equal(customers.CustomerAId, corrective.CustomerId);
                Assert.Equal("Cliente A", corrective.CustomerName);
                Assert.Equal(issuerAtOriginal, corrective.IssuerCity);
                Assert.Equal("Servicio original", Assert.Single(corrective.Lines).Description);
                http.Response.StatusCode = StatusCodes.Status201Created;
            });
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var editedRequest = DraftRequest("Servicio corregido", 1m, 75m);
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new InvoicesController(db, access)
                    .Update(correctiveId, editedRequest, CancellationToken.None));
                var corrective = Assert.IsType<InvoiceDetail>(result.Value);
                Assert.Equal(originalId, corrective.RelatedInvoiceId);
                Assert.Equal(customers.CustomerAId, corrective.CustomerId);
                Assert.Equal("Cliente A", corrective.CustomerName);
                Assert.Equal(issuerAtOriginal, corrective.IssuerCity);
                Assert.NotEqual("Domicilio del borrador", corrective.IssuerFiscalAddress);
                Assert.Equal("Servicio corregido", Assert.Single(corrective.Lines).Description);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var sameDetails = DraftRequest("Cliente no modificable", 1m, 75m);
                var changedCustomer = new InvoiceDraftRequest
                {
                    CustomerId = alternateCustomerId, BillingRuleVersionId = sameDetails.BillingRuleVersionId,
                    InvoiceDate = sameDetails.InvoiceDate, GlobalDiscountAmount = sameDetails.GlobalDiscountAmount,
                    Lines = sameDetails.Lines
                };
                var result = await new InvoicesController(db, access).Update(correctiveId, changedCustomer, CancellationToken.None);
                Assert.IsType<Microsoft.AspNetCore.Mvc.ConflictObjectResult>(result);
                http.Response.StatusCode = StatusCodes.Status409Conflict;
            });
        }
        await ChangeIssuerAsync("Domicilio de emisión", "LocalidadEmision");
        InvoiceDetail? issuedCorrective = null;
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new InvoicesController(db, access)
                    .Issue(correctiveId, new IssueInvoiceRequest { SeriesId = rectifyingSeriesId }, "rect-issued-001", CancellationToken.None));
                issuedCorrective = Assert.IsType<InvoiceDetail>(result.Value);
                Assert.Equal(75m, issuedCorrective.TotalAmount);
                Assert.Equal(originalId, issuedCorrective.RelatedInvoiceId);
                Assert.Equal("Cliente A", issuedCorrective.CustomerName);
                Assert.Equal("LocalidadEmision", issuedCorrective.IssuerCity);
                Assert.Equal("Domicilio de emisión", issuedCorrective.IssuerFiscalAddress);
                Assert.Equal("issuer@example.test", issuedCorrective.IssuerEmail);
                Assert.Equal("Servicio corregido", Assert.Single(issuedCorrective.Lines).Description);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        await ChangeIssuerAsync("Domicilio posterior", "LocalidadPosterior");
        using (var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), HandleCookies = false }))
        {
            var cookiesA = await SignInPostgresAsync(client, userA.Email!);
            var cookiesB = await SignInPostgresAsync(client, userB.Email!);
            async Task<HttpResponseMessage> ReplayAsync(IReadOnlyDictionary<string, string> cookies)
            {
                var token = await GetAntiforgeryAsync(client, cookies);
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/invoices/{correctiveId}/issue")
                { Content = JsonContent.Create(new IssueInvoiceRequest { SeriesId = rectifyingSeriesId }) };
                request.Headers.Add("X-CSRF-TOKEN", token.Token);
                request.Headers.Add("Idempotency-Key", "rect-issued-001");
                AddCookies(request, token.Cookies);
                return await client.SendAsync(request);
            }
            using var replay = await ReplayAsync(cookiesA);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var returned = (await replay.Content.ReadFromJsonAsync<InvoiceDetail>())!;
            Assert.Equal("LocalidadEmision", returned.IssuerCity);
            Assert.Equal(issuedCorrective!.Number, returned.Number);
            Assert.Equal(issuedCorrective.InvoiceDate, returned.InvoiceDate);
            Assert.Equal(issuedCorrective.TotalAmount, returned.TotalAmount);
            using var foreignIssue = await ReplayAsync(cookiesB);
            Assert.Equal(HttpStatusCode.NotFound, foreignIssue.StatusCode);
            using var foreignPdf = await SendPostgresGetAsync(client, cookiesB, $"/api/invoices/{correctiveId}/pdf");
            Assert.Equal(HttpStatusCode.NotFound, foreignPdf.StatusCode);

            async Task<string> PdfTextAsync(Guid invoiceId)
            {
                using var response = await SendPostgresGetAsync(client, cookiesA, $"/api/invoices/{invoiceId}/pdf");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var pdf = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
                return string.Join(" ", pdf.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
            }
            var originalPdf = await PdfTextAsync(originalId);
            var correctivePdf = await PdfTextAsync(correctiveId);
            Assert.Contains(issuerAtOriginal, originalPdf);
            Assert.DoesNotContain("LocalidadEmision", originalPdf);
            Assert.Contains("LocalidadEmision", correctivePdf);
            Assert.DoesNotContain("LocalidadPosterior", correctivePdf);
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new InvoicesController(db, access)
                    .Cancel(originalId, "cancel-original-01", CancellationToken.None));
                var cancellationHash = db.InvoiceRelations.Local.Single(x => x.OriginalInvoiceId == originalId
                    && x.RelationType == InvoiceRelationType.Cancellation).IntegrityHash;
                Assert.IsType<OkObjectResult>(await new InvoicesController(db, access)
                    .Cancel(originalId, "cancel-original-01", CancellationToken.None));
                Assert.Equal(cancellationHash, db.InvoiceRelations.Local.Single(x => x.OriginalInvoiceId == originalId
                    && x.RelationType == InvoiceRelationType.Cancellation).IntegrityHash);
                var details = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new InvoicesController(db, access)
                    .Get(originalId, CancellationToken.None));
                var cancelledView = Assert.IsType<InvoiceDetail>(details.Value);
                Assert.Equal(InvoiceStatus.Issued, cancelledView.Status);
                Assert.True(cancelledView.IsCancelled);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var customer = await owner.Customers.SingleAsync(x => x.Id == customers.CustomerAId);
            customer.IsActive = true;
            await owner.SaveChangesAsync();
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = await new InvoicesController(db, access).Issue(pendingOrdinaryId,
                    new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "reactivated-ordinary-01", CancellationToken.None);
                Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        var thirdDraftId = Guid.Empty;
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(await new InvoicesController(db, access)
                    .Create(DraftRequest("Tercer documento", 1m, 10m), CancellationToken.None));
                thirdDraftId = Assert.IsType<InvoiceDetail>(result.Value).Id;
                http.Response.StatusCode = StatusCodes.Status201Created;
            });
        }
        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                Assert.IsType<Microsoft.AspNetCore.Mvc.ConflictObjectResult>(await new InvoicesController(db, access)
                    .Issue(thirdDraftId, new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, "third-issue-001", CancellationToken.None));
                http.Response.StatusCode = StatusCodes.Status409Conflict;
            });
        }
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var original = await owner.Invoices.SingleAsync(x => x.Id == originalId);
            var corrective = await owner.Invoices.SingleAsync(x => x.Id == correctiveId);
            Assert.Equal(InvoiceStatus.Issued, original.Status);
            Assert.Equal(issuerAtOriginal, original.IssuerCity);
            Assert.Equal("LocalidadEmision", corrective.IssuerCity);
            Assert.Equal(originalId, corrective.RelatedInvoiceId);
            Assert.Equal(100m, original.TotalAmount);
            Assert.Equal(3, await owner.Invoices.CountAsync(x => x.OrganizationId == tenants.OrganizationAId && x.IssuedAt != null));
            Assert.Equal(1, await owner.InvoiceRelations.CountAsync(x => x.OriginalInvoiceId == originalId
                && x.RelationType == InvoiceRelationType.Cancellation));
        }
        await using (var ownerConnection = await OpenOwnerConnectionAsync())
        await using (var mutation = new NpgsqlCommand(
            "UPDATE public.\"InvoiceRelation\" SET \"CreatedAt\" = now() WHERE \"OriginalInvoiceId\" = @id AND \"RelationType\" = 0",
            ownerConnection))
        {
            mutation.Parameters.AddWithValue("id", originalId);
            var appendOnly = await Assert.ThrowsAsync<PostgresException>(() => mutation.ExecuteNonQueryAsync());
            Assert.Equal("42501", appendOnly.SqlState);
        }
        await AssertStoredAuditIntegrityAsync(tenants.OrganizationAId);
        await AssertStoredBusinessIntegrityAsync(tenants);
        await using (var read = await OpenCanonicalRuntimeContextAsync())
        await using (var tx = await BeginCanonicalTransactionAsync(read, tenants, readOnly: true))
        {
            Assert.NotNull(originalIntegrityHash);
            Assert.NotNull(rectificationIntegrityHash);
            Assert.Equal(originalIntegrityHash, await read.Invoices.Where(x => x.Id == originalId).Select(x => x.IntegrityHash).SingleAsync());
            Assert.Equal(rectificationIntegrityHash, await read.InvoiceRelations.Where(x => x.CorrectiveInvoiceId == correctiveId).Select(x => x.IntegrityHash).SingleAsync());
            await tx.CommitAsync();
        }
    }

    [RequiresPostgresRlsFact]
    public async Task ConcurrentIssueRequestsRespectTheLastQuotaAndSameDraftIdempotency()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin", roleB: "Admin");
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(MigratorConnectionString).Options))
        {
            owner.OrganizationSubscriptions.AddRange(
                new OrganizationSubscription { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId, PlanCode = "ONE",
                    PlanNameSnapshot = "Un cupo", MonthlyInvoiceLimit = 10, FirstMonthInvoiceLimit = 1,
                    StartedAt = DateTimeOffset.UtcNow.AddDays(-1), ChangedByUserId = tenants.UserAId },
                new OrganizationSubscription { Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationBId, PlanCode = "TEN",
                    PlanNameSnapshot = "Diez cupos", MonthlyInvoiceLimit = 10, FirstMonthInvoiceLimit = 10,
                    StartedAt = DateTimeOffset.UtcNow.AddDays(-1), ChangedByUserId = tenants.UserBId });
            await owner.SaveChangesAsync();
        }

        async Task<Guid> CreateDraft(Guid userId, Guid customerId, Guid versionId, Guid vatId)
        {
            await using var db = CreateRuntimeDbContext();
            Guid id = Guid.Empty;
            await InvokeAuthenticatedMiddlewareAsync(db, userId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(await new InvoicesController(db, access)
                    .Create(new InvoiceDraftRequest { CustomerId = customerId, BillingRuleVersionId = versionId,
                        InvoiceDate = new DateOnly(2026, 11, 5), Lines = [new InvoiceDraftLineRequest
                        { Description = "Servicio", Quantity = 1, UnitPrice = 20m, VatRuleId = vatId }] }, CancellationToken.None));
                id = Assert.IsType<InvoiceDetail>(result.Value).Id;
                http.Response.StatusCode = StatusCodes.Status201Created;
            });
            return id;
        }

        var draftA1 = await CreateDraft(tenants.UserAId, customers.CustomerAId, fiscal.VersionAId, fiscal.VatAId);
        var draftA2 = await CreateDraft(tenants.UserAId, customers.CustomerAId, fiscal.VersionAId, fiscal.VatAId);
        var draftB = await CreateDraft(tenants.UserBId, customers.CustomerBId, fiscal.VersionBId, fiscal.VatBId);

        async Task<Microsoft.AspNetCore.Mvc.IActionResult> Issue(Guid userId, Guid draftId, Guid seriesId, string key)
        {
            await using var db = CreateRuntimeDbContext();
            Microsoft.AspNetCore.Mvc.IActionResult? result = null;
            await InvokeAuthenticatedMiddlewareAsync(db, userId, CancellationToken.None, async (http, access) =>
            {
                result = await new InvoicesController(db, access).Issue(draftId,
                    new IssueInvoiceRequest { SeriesId = seriesId }, key, CancellationToken.None);
                http.Response.StatusCode = result is Microsoft.AspNetCore.Mvc.OkObjectResult
                    ? StatusCodes.Status200OK : StatusCodes.Status409Conflict;
            });
            return result!;
        }

        var quotaRace = await Task.WhenAll(
            Issue(tenants.UserAId, draftA1, fiscal.SeriesAId, "quota-race-001"),
            Issue(tenants.UserAId, draftA2, fiscal.SeriesAId, "quota-race-002"));
        Assert.Single(quotaRace.OfType<Microsoft.AspNetCore.Mvc.OkObjectResult>());
        Assert.Single(quotaRace.OfType<Microsoft.AspNetCore.Mvc.ConflictObjectResult>());

        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var catalog = Options.Create(new BillingPlanCatalogOptions { Plans =
                    [new BillingPlanOptions { Code = "ONE", Name = "Un cupo", MonthlyInvoiceLimit = 10 },
                     new BillingPlanOptions { Code = "MANY", Name = "Plan ampliado", MonthlyInvoiceLimit = 100 }] });
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new OrganizationSubscriptionController(
                    db, access, catalog, TimeProvider.System).ChangePlan(new ChangeOrganizationPlanRequest { PlanCode = "MANY" }, CancellationToken.None));
                Assert.Equal("MANY", Assert.IsType<SubscriptionView>(result.Value).PlanCode);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        var nextNumber = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(
            await Issue(tenants.UserAId, draftA2, fiscal.SeriesAId, "quota-retry-001"));
        Assert.Equal(2L, Assert.IsType<InvoiceDetail>(nextNumber.Value).Number);

        var retryRace = await Task.WhenAll(
            Issue(tenants.UserBId, draftB, fiscal.SeriesBId, "same-draft-key-001"),
            Issue(tenants.UserBId, draftB, fiscal.SeriesBId, "same-draft-key-001"));
        Assert.Equal(2, retryRace.OfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Count());
        var retryInvoices = retryRace.OfType<Microsoft.AspNetCore.Mvc.OkObjectResult>()
            .Select(x => Assert.IsType<InvoiceDetail>(x.Value)).ToArray();
        Assert.All(retryInvoices, x => Assert.Equal(draftB, x.Id));
        Assert.All(retryInvoices, x => Assert.Equal(1L, x.Number));

        await using var ownerCheck = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(MigratorConnectionString).Options);
        Assert.Equal(2, await ownerCheck.Invoices.CountAsync(x => x.OrganizationId == tenants.OrganizationAId && x.IssuedAt != null));
        Assert.Equal(1, await ownerCheck.Invoices.CountAsync(x => x.OrganizationId == tenants.OrganizationBId && x.IssuedAt != null));
        Assert.Equal(3L, await ownerCheck.InvoiceSeries.Where(x => x.Id == fiscal.SeriesAId).Select(x => x.NextNumber).SingleAsync());
        Assert.Equal(2L, await ownerCheck.InvoiceSeries.Where(x => x.Id == fiscal.SeriesBId).Select(x => x.NextNumber).SingleAsync());
        Assert.Equal(2, await ownerCheck.AuditEvents.CountAsync(x => x.OrganizationId == tenants.OrganizationAId && x.EventType == "Invoice.Issued"));
        Assert.Equal(1, await ownerCheck.AuditEvents.CountAsync(x => x.OrganizationId == tenants.OrganizationBId && x.EventType == "Invoice.Issued"));
        await AssertStoredAuditIntegrityAsync(tenants.OrganizationAId);
        await AssertStoredAuditIntegrityAsync(tenants.OrganizationBId);
        AuditEvidence("17", "CONCURRENCY", "IssuedA=2;IssuedB=1;DuplicateEvents=False;HashesMatch=True");
    }

    [RequiresPostgresRlsFact]
    public async Task BasicQuotaAllowsFiftyThenOneExtensionAcrossConcurrentRequests()
    {
        await PrepareDatabaseAsync();
        await using var factory = new RlsApiFactory(RuntimeConnectionString);
        const string standardEmail = "quota-standard@example.test";
        var standard = await CreateIdentityUserAsync(factory, standardEmail);
        var tenants = await SeedTenantsAsync(roleA: "Admin", roleB: "Standard", userBId: standard.Id);
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var now = new DateTimeOffset(2026, 11, 30, 22, 59, 59, TimeSpan.Zero);
        var catalog = Options.Create(new BillingPlanCatalogOptions { Plans =
            [new BillingPlanOptions { Code = "BASIC", Name = "Básico", MonthlyInvoiceLimit = 50 }] });

        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, default, async (http, access) =>
            {
                SubscriptionQuota.StartPlan(db, tenants.OrganizationAId, access.UserId,
                    catalog.Value.Plans[0], now, fullInitialQuota: true);
                await db.SaveChangesAsync();
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }

        async Task<IActionResult> Invoke(Guid user, Func<ApplicationDbContext, CurrentOrganizationAccess, Task<IActionResult>> action)
        {
            var concurrentConnection = new NpgsqlConnectionStringBuilder(RuntimeConnectionString) { MaxPoolSize = 2 };
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(concurrentConnection.ConnectionString).Options);
            IActionResult? result = null;
            await InvokeAuthenticatedMiddlewareAsync(db, user, default, async (http, access) =>
            {
                result = await action(db, access);
                http.Response.StatusCode = ((ObjectResult)result).StatusCode ?? StatusCodes.Status200OK;
            });
            return result!;
        }

        async Task<Guid> Draft()
        {
            var result = Assert.IsType<CreatedAtActionResult>(await Invoke(tenants.UserAId, (db, access) =>
                new InvoicesController(db, access).Create(new InvoiceDraftRequest
                {
                    CustomerId = customers.CustomerAId, BillingRuleVersionId = fiscal.VersionAId,
                    InvoiceDate = new DateOnly(2026, 11, 30),
                    Lines = [new InvoiceDraftLineRequest { Description = "Servicio", Quantity = 1, UnitPrice = 20m, VatRuleId = fiscal.VatAId }]
                }, default)));
            return Assert.IsType<InvoiceDetail>(result.Value).Id;
        }
        Task<IActionResult> Issue(Guid draft, DateTimeOffset instant) => Invoke(tenants.UserAId, (db, access) =>
            new InvoicesController(db, access, new FixedTimeProvider(instant)).Issue(draft,
                new IssueInvoiceRequest { SeriesId = fiscal.SeriesAId }, draft.ToString("D"), default));
        Task<IActionResult> Extend(Guid requestId, DateTimeOffset instant) => Invoke(tenants.UserAId, (db, access) =>
            new OrganizationSubscriptionController(db, access, catalog, new FixedTimeProvider(instant))
                .ExtendQuota(requestId.ToString("D"), default));

        Assert.IsType<ConflictObjectResult>(await Extend(Guid.NewGuid(), now));
        for (var number = 1; number <= 50; number++)
        {
            var result = Assert.IsType<OkObjectResult>(await Issue(await Draft(), now));
            Assert.Equal((long)number, Assert.IsType<InvoiceDetail>(result.Value).Number);
        }
        var next = await Draft();
        Assert.IsType<ConflictObjectResult>(await Issue(next, now));
        var requestId = Guid.NewGuid();
        var duplicates = await Task.WhenAll(Extend(requestId, now), Extend(requestId, now));
        var extension = Assert.IsType<QuotaExtensionView>(Assert.IsType<OkObjectResult>(duplicates[0]).Value);
        Assert.Equal(extension, Assert.IsType<QuotaExtensionView>(Assert.IsType<OkObjectResult>(duplicates[1]).Value));
        Assert.Equal(50, extension.Added);
        Assert.IsType<ConflictObjectResult>(await Extend(Guid.NewGuid(), now));
        Assert.Equal(51L, Assert.IsType<InvoiceDetail>(Assert.IsType<OkObjectResult>(await Issue(next, now)).Value).Number);

        var nextMonth = now.AddSeconds(1);
        Assert.Equal(extension, Assert.IsType<QuotaExtensionView>(Assert.IsType<OkObjectResult>(await Extend(requestId, nextMonth)).Value));
        var current = Assert.IsType<SubscriptionView>(Assert.IsType<OkObjectResult>(await Invoke(tenants.UserAId, (db, access) =>
            new OrganizationSubscriptionController(db, access, catalog, new FixedTimeProvider(nextMonth)).Current(default))).Value);
        Assert.Equal(new MonthlyQuota(new DateOnly(2026, 12, 1), 0, 50), current.Quota);

        await using (var db = CreateRuntimeDbContext())
        {
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserBId, default, async (http, _) =>
            {
                Assert.False(await db.AuditEvents.AnyAsync(x => x.Id == extension.Id));
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
        }
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var cookies = await SignInPostgresAsync(client, standardEmail);
        var token = await GetAntiforgeryAsync(client, cookies);
        using var denied = new HttpRequestMessage(HttpMethod.Post, "/api/subscription/quota-extensions");
        denied.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        denied.Headers.Add("X-CSRF-TOKEN", token.Token);
        AddCookies(denied, token.Cookies);
        using var response = await client.SendAsync(denied);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await AssertStoredAuditIntegrityAsync(tenants.OrganizationAId);
        AuditEvidence("17", "IDEMPOTENCY", "ConcurrentQuotaExtension=True;DuplicateEvents=False");
    }

    [RequiresPostgresRlsFact]
    public async Task RegistrationRollsBackIdentityAndOrganizationWhenBasicAssignmentFails()
    {
        await PrepareDatabaseAsync();
        await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options);
        var memberships = await owner.OrganizationMemberships.CountAsync();
        var subscriptions = await owner.OrganizationSubscriptions.CountAsync();
        var events = await owner.AuditEvents.CountAsync();
        var interceptor = new FailBasicAssignment();
        await using var factory = new RlsApiFactory(RuntimeConnectionString, interceptor);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var token = await GetAntiforgeryAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/register")
        {
            Content = JsonContent.Create(new { Email = "rollback-basic@example.test", Password = TestPassword,
                BusinessName = "Alta revertida", TaxId = "ROLLBACK-BASIC", FiscalAddress = "Calle",
                PostalCode = "28000", City = "Madrid", CountryCode = "ES" })
        };
        request.Headers.Add("X-CSRF-TOKEN", token.Token);
        AddCookies(request, token.Cookies);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(request));
        Assert.True(interceptor.Triggered);
        Assert.False(await owner.Users.AnyAsync(x => x.NormalizedUserName == "ROLLBACK-BASIC@EXAMPLE.TEST"));
        Assert.False(await owner.Organizations.AnyAsync(x => x.TaxId == "ROLLBACK-BASIC"));
        Assert.Equal(memberships, await owner.OrganizationMemberships.CountAsync());
        Assert.Equal(subscriptions, await owner.OrganizationSubscriptions.CountAsync());
        Assert.Equal(events, await owner.AuditEvents.CountAsync());
    }

    [RequiresPostgresRlsFact]
    public async Task OrganizationContactRollsBackWhenAuditInsertFailsAndKeepsOtherTenantIsolated()
    {
        await PrepareDatabaseAsync();
        await using var factory = new RlsApiFactory(RuntimeConnectionString);
        var admin = await CreateIdentityUserAsync(factory, "org-update-rollback@example.test");
        var tenants = await SeedTenantsAsync(userAId: admin.Id, roleA: "Admin", roleB: "Admin");
        await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options);
        var before = await owner.Organizations.AsNoTracking().SingleAsync(x => x.Id == tenants.OrganizationAId);
        var other = await owner.Organizations.AsNoTracking().SingleAsync(x => x.Id == tenants.OrganizationBId);

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var cookies = await SignInPostgresAsync(client, admin.Email!);
        const string route = "/api/organization/profile";
        using var current = await SendPostgresGetAsync(client, cookies, route);
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        Assert.Equal(before.BusinessName, (await current.Content.ReadFromJsonAsync<OrganizationProfileView>())!.BusinessName);
        using var foreign = await SendPostgresGetAsync(client, cookies, $"{route}/{other.Id}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var token = await GetAntiforgeryAsync(client, cookies);

        async Task<HttpResponseMessage> Update()
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, route)
            {
                Content = JsonContent.Create(new OrganizationContactUpdate(
                    "Calle corregida", "28850", "Torrejón de Ardoz", "Madrid", "ES", null, null))
            };
            request.Headers.Add("X-CSRF-TOKEN", token.Token);
            AddCookies(request, token.Cookies);
            return await client.SendAsync(request);
        }

        // Se provoca un rechazo real de PostgreSQL; el JSON inválido fallaría antes del SQL.
        await SetContactAuditFailureAsync(true);
        try
        {
            var failure = await Assert.ThrowsAsync<DbUpdateException>(Update);
            Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        }
        finally { await SetContactAuditFailureAsync(false); }
        Assert.Equal(before.FiscalAddress, (await owner.Organizations.AsNoTracking()
            .SingleAsync(x => x.Id == before.Id)).FiscalAddress);
        Assert.False(await owner.AuditEvents.AnyAsync(x => x.EntityId == before.Id && x.EventType == "Organization.ContactUpdated"));

        using var saved = await Update();
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("Torrejón de Ardoz", (await owner.Organizations.AsNoTracking()
            .SingleAsync(x => x.Id == before.Id)).City);
        Assert.Equal(other.City, (await owner.Organizations.AsNoTracking()
            .SingleAsync(x => x.Id == other.Id)).City);
        Assert.Single(await owner.AuditEvents.Where(x => x.EntityId == before.Id && x.EventType == "Organization.ContactUpdated").ToListAsync());
        await AssertStoredAuditIntegrityAsync(tenants.OrganizationAId);
    }

    [RequiresPostgresRlsFact]
    public async Task SubscriptionPlanChangesAreImmediateAndProrateTheRemainingCalendarMonth()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var fixedNow = new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);
        var catalog = Options.Create(new BillingPlanCatalogOptions
        {
            Plans = [new BillingPlanOptions { Code = "BASIC", Name = "Demostración básica", MonthlyInvoiceLimit = 10 },
                new BillingPlanOptions { Code = "PRO", Name = "Demostración Pro", MonthlyInvoiceLimit = 20 }]
        });

        async Task<SubscriptionView> ChangePlan(string code, DateTimeOffset now)
        {
            await using var db = CreateRuntimeDbContext();
            SubscriptionView? view = null;
            await InvokeAuthenticatedMiddlewareAsync(db, tenants.UserAId, CancellationToken.None, async (http, access) =>
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await new OrganizationSubscriptionController(
                    db, access, catalog, new FixedTimeProvider(now)).ChangePlan(new ChangeOrganizationPlanRequest { PlanCode = code }, CancellationToken.None));
                view = Assert.IsType<SubscriptionView>(result.Value);
                http.Response.StatusCode = StatusCodes.Status200OK;
            });
            return view!;
        }

        var first = await ChangePlan("basic", fixedNow);
        Assert.Equal("BASIC", first.PlanCode);
        Assert.Equal(5, first.FirstMonthInvoiceLimit);
        var changed = await ChangePlan("PRO", fixedNow.AddDays(5));
        Assert.Equal("PRO", changed.PlanCode);
        Assert.Equal(7, changed.FirstMonthInvoiceLimit);

        await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(MigratorConnectionString).Options);
        var history = await owner.OrganizationSubscriptions.Where(x => x.OrganizationId == tenants.OrganizationAId).OrderBy(x => x.StartedAt).ToListAsync();
        Assert.Equal(2, history.Count);
        Assert.NotNull(history[0].EndedAt);
        Assert.Null(history[1].EndedAt);
        Assert.Equal(2, await owner.AuditEvents.CountAsync(x => x.OrganizationId == tenants.OrganizationAId && x.EventType == "Subscription.PlanChanged"));
        await AssertStoredAuditIntegrityAsync(tenants.OrganizationAId);
    }

    [RequiresPostgresRlsFact]
    public async Task RuntimeRoleCannotReadUpdateOrDeleteAnotherOrganization()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var customerIds = await SeedCustomersAsync(tenants);
        var productIds = await SeedProductsAsync(tenants);
        var fiscalIds = await SeedFiscalSettingsAsync(tenants);
        var invoiceIds = await SeedInvoicesAsync(tenants, customerIds, fiscalIds);

        await using var connection = await OpenRuntimeConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await SetTenantContextAsync(
            connection,
            transaction,
            tenants.UserAId,
            tenants.OrganizationAId);

        Assert.Equal(1, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"Organization\" WHERE \"Id\" = @id",
            tenants.OrganizationAId));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"Organization\" WHERE \"Id\" = @id",
            tenants.OrganizationBId));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\" WHERE \"UserId\" = @id",
            tenants.UserBId));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationPermissionGrant\" WHERE \"OrganizationMembershipId\" = @id",
            tenants.MembershipBId));
        Assert.Equal(1, await CountAsync(
            connection, transaction,
            "SELECT count(*) FROM public.\"Customer\" WHERE \"Id\" = @id",
            customerIds.CustomerAId));
        Assert.Equal(0, await CountAsync(
            connection, transaction,
            "SELECT count(*) FROM public.\"Customer\" WHERE \"Id\" = @id",
            customerIds.CustomerBId));
        Assert.Equal(1, await CountAsync(
            connection, transaction,
            "SELECT count(*) FROM public.\"Product\" WHERE \"Id\" = @id",
            productIds.ProductAId));
        Assert.Equal(0, await CountAsync(
            connection, transaction,
            "SELECT count(*) FROM public.\"Product\" WHERE \"Id\" = @id",
            productIds.ProductBId));
        Assert.Equal(1, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"BillingRuleVersion\" WHERE \"Id\" = @id", fiscalIds.VersionAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"BillingRuleVersion\" WHERE \"Id\" = @id", fiscalIds.VersionBId));
        Assert.Equal(1, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"VatRule\" WHERE \"Id\" = @id", fiscalIds.VatAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"VatRule\" WHERE \"Id\" = @id", fiscalIds.VatBId));
        Assert.Equal(1, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"ExemptionReason\" WHERE \"Id\" = @id", fiscalIds.ExemptionAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"ExemptionReason\" WHERE \"Id\" = @id", fiscalIds.ExemptionBId));
        Assert.Equal(1, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"WithholdingRule\" WHERE \"Id\" = @id", fiscalIds.WithholdingAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"WithholdingRule\" WHERE \"Id\" = @id", fiscalIds.WithholdingBId));
        Assert.Equal(1, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"InvoiceSeries\" WHERE \"Id\" = @id", fiscalIds.SeriesAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"InvoiceSeries\" WHERE \"Id\" = @id", fiscalIds.SeriesBId));
        Assert.Equal(1, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"Invoice\" WHERE \"Id\" = @id", invoiceIds.InvoiceAId));
        Assert.Equal(0, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"Invoice\" WHERE \"Id\" = @id", invoiceIds.InvoiceBId));
        Assert.Equal(1, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"InvoiceLine\" WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceAId));
        Assert.Equal(0, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"InvoiceLine\" WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceBId));
        Assert.Equal(1, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"InvoiceTaxBreakdown\" WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceAId));
        Assert.Equal(0, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"InvoiceTaxBreakdown\" WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceBId));

        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection,
            transaction,
            "UPDATE public.\"Organization\" SET \"BusinessName\" = 'unauthorized' WHERE \"Id\" = @id",
            tenants.OrganizationBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection,
            transaction,
            "DELETE FROM public.\"Organization\" WHERE \"Id\" = @id",
            tenants.OrganizationBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection,
            transaction,
            "UPDATE public.\"OrganizationMembership\" SET \"Role\" = 'Admin' WHERE \"Id\" = @id",
            tenants.MembershipBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection,
            transaction,
            "DELETE FROM public.\"OrganizationMembership\" WHERE \"Id\" = @id",
            tenants.MembershipBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection,
            transaction,
            "UPDATE public.\"OrganizationPermissionGrant\" SET \"Permission\" = 'ManageClients' WHERE \"OrganizationMembershipId\" = @id",
            tenants.MembershipBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection,
            transaction,
            "DELETE FROM public.\"OrganizationPermissionGrant\" WHERE \"OrganizationMembershipId\" = @id",
            tenants.MembershipBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection, transaction,
            "UPDATE public.\"Customer\" SET \"Name\" = 'unauthorized' WHERE \"Id\" = @id",
            customerIds.CustomerBId));
        Assert.Equal(1, await ExecuteForOrganizationAsync(
            connection, transaction,
            "UPDATE public.\"Customer\" SET \"Name\" = 'Cliente A actualizado' WHERE \"Id\" = @id",
            customerIds.CustomerAId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection, transaction,
            "UPDATE public.\"Product\" SET \"Description\" = 'unauthorized' WHERE \"Id\" = @id",
            productIds.ProductBId));
        Assert.Equal(1, await ExecuteForOrganizationAsync(
            connection, transaction,
            "UPDATE public.\"Product\" SET \"Description\" = 'Servicio A actualizado' WHERE \"Id\" = @id",
            productIds.ProductAId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"VatRule\" SET \"Description\" = 'unauthorized' WHERE \"Id\" = @id", fiscalIds.VatBId));
        Assert.Equal(1, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"VatRule\" SET \"Description\" = 'IVA A actualizado' WHERE \"Id\" = @id", fiscalIds.VatAId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"InvoiceSeries\" SET \"Code\" = 'FOREIGN' WHERE \"Id\" = @id", fiscalIds.SeriesBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"Invoice\" SET \"CustomerNameSnapshot\" = 'intrusion' WHERE \"Id\" = @id", invoiceIds.InvoiceBId));
        Assert.Equal(1, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"Invoice\" SET \"CustomerNameSnapshot\" = 'Empresa A' WHERE \"Id\" = @id", invoiceIds.InvoiceAId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"InvoiceLine\" SET \"DescriptionSnapshot\" = 'intrusion' WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceBId));
        Assert.Equal(1, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"InvoiceLine\" SET \"DescriptionSnapshot\" = 'Concepto A actualizado' WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceAId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"InvoiceTaxBreakdown\" SET \"VatAmount\" = 99 WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceBId));
        Assert.Equal(1, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"InvoiceTaxBreakdown\" SET \"VatAmount\" = 1 WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceAId));

        await transaction.CommitAsync();
        await using var owner = await OpenOwnerConnectionAsync();
        Assert.Equal("Empresa B", await ReadOrganizationNameAsync(owner, tenants.OrganizationBId));
        Assert.Equal("Standard", await ReadMembershipRoleAsync(owner, tenants.MembershipBId));
        Assert.Equal("Servicio B", await ReadProductDescriptionAsync(owner, productIds.ProductBId));
        Assert.Equal("IVA B", await ReadVatRuleDescriptionAsync(owner, fiscalIds.VatBId));
        Assert.Equal("SERIES-SHARED", await ReadInvoiceSeriesCodeAsync(owner, fiscalIds.SeriesBId));
    }

    [RequiresPostgresRlsFact]
    public async Task CustomerRlsDeniesAccessWithoutOrganizationContext()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var customerIds = await SeedCustomersAsync(tenants);
        var productIds = await SeedProductsAsync(tenants);
        var fiscalIds = await SeedFiscalSettingsAsync(tenants);
        var invoiceIds = await SeedInvoicesAsync(tenants, customerIds, fiscalIds);

        await using var connection = await OpenRuntimeConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        Assert.Equal(0, await CountAsync(
            connection, transaction,
            "SELECT count(*) FROM public.\"Customer\" WHERE \"Id\" = @id",
            customerIds.CustomerAId));
        Assert.Equal(0, await CountAsync(
            connection, transaction,
            "SELECT count(*) FROM public.\"Product\" WHERE \"Id\" = @id",
            productIds.ProductAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"BillingRuleVersion\" WHERE \"Id\" = @id", fiscalIds.VersionAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"VatRule\" WHERE \"Id\" = @id", fiscalIds.VatAId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"InvoiceSeries\" WHERE \"Id\" = @id", fiscalIds.SeriesAId));
        Assert.Equal(0, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"Invoice\" WHERE \"Id\" = @id", invoiceIds.InvoiceAId));
        Assert.Equal(0, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"InvoiceLine\" WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceAId));
        Assert.Equal(0, await CountAsync(connection, transaction, "SELECT count(*) FROM public.\"InvoiceTaxBreakdown\" WHERE \"InvoiceId\" = @id", invoiceIds.InvoiceAId));

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteInsertCustomerAsync(
                connection, transaction,
                CreateUniqueTestCustomer(tenants.OrganizationAId, "MISSING-CONTEXT")));
        Assert.Equal("42501", exception.SqlState);
        await transaction.RollbackAsync();

        await using var productDeniedTransaction = await connection.BeginTransactionAsync();
        var productException = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteInsertProductAsync(connection, productDeniedTransaction,
                CreateUniqueTestProduct(tenants.OrganizationAId, "MISSING-CONTEXT")));
        Assert.Equal("42501", productException.SqlState);
        await productDeniedTransaction.RollbackAsync();

        await using var fiscalDeniedTransaction = await connection.BeginTransactionAsync();
        var fiscalException = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteInsertVatRuleAsync(connection, fiscalDeniedTransaction,
                CreateVatRule(tenants.OrganizationAId, fiscalIds.VersionAId, "NO-CONTEXT")));
        Assert.Equal("42501", fiscalException.SqlState);
        await fiscalDeniedTransaction.RollbackAsync();

        await using var authorizedTransaction = await connection.BeginTransactionAsync();
        await SetTenantContextAsync(
            connection, authorizedTransaction,
            tenants.UserAId, tenants.OrganizationAId);
        var customer = CreateUniqueTestCustomer(tenants.OrganizationAId, "RUNTIME-INSERT");
        await ExecuteInsertCustomerAsync(connection, authorizedTransaction, customer);
        Assert.Equal(1, await CountAsync(
            connection, authorizedTransaction,
            "SELECT count(*) FROM public.\"Customer\" WHERE \"Id\" = @id",
            customer.Id));
        Assert.Equal(1, await ExecuteForOrganizationAsync(
            connection, authorizedTransaction,
            "UPDATE public.\"Customer\" SET \"Name\" = 'Cliente actualizado' WHERE \"Id\" = @id",
            customer.Id));
        var product = CreateUniqueTestProduct(tenants.OrganizationAId, "RUNTIME-INSERT");
        await ExecuteInsertProductAsync(connection, authorizedTransaction, product);
        Assert.Equal(1, await CountAsync(connection, authorizedTransaction,
            "SELECT count(*) FROM public.\"Product\" WHERE \"Id\" = @id", product.Id));
        await authorizedTransaction.CommitAsync();
    }

    [RequiresPostgresRlsFact]
    public async Task CustomerUniqueIndexesAreScopedToOrganization()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var customerIds = await SeedCustomersAsync(tenants);
        var productIds = await SeedProductsAsync(tenants);

        // SeedCustomersAsync inserta el mismo código y NIF en ambas organizaciones.
        // Si la operación se completa correctamente, demuestra que la restricción
        // de unicidad se aplica por separado a cada organización.
        await using (var owner = await OpenOwnerConnectionAsync())
        {
            Assert.Equal(1, await CountAsync(
                owner, null,
                "SELECT count(*) FROM public.\"Customer\" WHERE \"OrganizationId\" = @id AND \"Code\" = 'CUSTOMER-SHARED'",
                tenants.OrganizationAId));
            Assert.Equal(1, await CountAsync(
                owner, null,
                "SELECT count(*) FROM public.\"Customer\" WHERE \"OrganizationId\" = @id AND \"Code\" = 'CUSTOMER-SHARED'",
                tenants.OrganizationBId));
            Assert.Equal(1, await CountAsync(owner, null,
                "SELECT count(*) FROM public.\"Product\" WHERE \"OrganizationId\" = @id AND \"Code\" = 'PRODUCT-SHARED'",
                tenants.OrganizationAId));
            Assert.Equal(1, await CountAsync(owner, null,
                "SELECT count(*) FROM public.\"Product\" WHERE \"OrganizationId\" = @id AND \"Code\" = 'PRODUCT-SHARED'",
                tenants.OrganizationBId));
        }

        await using var connection = await OpenRuntimeConnectionAsync();
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(
                connection, transaction,
                tenants.UserAId, tenants.OrganizationAId);
            var duplicateCode = CreateTestCustomer(tenants.OrganizationAId, "CODE-DUPLICATE");
            duplicateCode.Code = "CUSTOMER-SHARED";
            duplicateCode.TaxId = "NIF-DIFFERENT";
            var codeException = await Assert.ThrowsAsync<PostgresException>(() =>
                ExecuteInsertCustomerAsync(connection, transaction, duplicateCode));
            Assert.Equal("23505", codeException.SqlState);
            Assert.Equal("UX_Customer_Organization_Code", codeException.ConstraintName);
            await transaction.RollbackAsync();
        }

        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(
                connection, transaction,
                tenants.UserAId, tenants.OrganizationAId);
            var duplicateTaxId = CreateTestCustomer(tenants.OrganizationAId, "NIF-DUPLICATE");
            duplicateTaxId.Code = "CODE-DIFFERENT";
            duplicateTaxId.TaxId = "NIF-SHARED";
            var taxIdException = await Assert.ThrowsAsync<PostgresException>(() =>
                ExecuteInsertCustomerAsync(connection, transaction, duplicateTaxId));
            Assert.Equal("23505", taxIdException.SqlState);
            Assert.Equal("UX_Customer_Organization_TaxId", taxIdException.ConstraintName);
            await transaction.RollbackAsync();
        }

        Assert.NotEqual(customerIds.CustomerAId, customerIds.CustomerBId);
        await using var productTransaction = await connection.BeginTransactionAsync();
        await SetTenantContextAsync(connection, productTransaction, tenants.UserAId, tenants.OrganizationAId);
        var duplicateProduct = CreateUniqueTestProduct(tenants.OrganizationAId, "DUPLICATE");
        duplicateProduct.Code = "PRODUCT-SHARED";
        var duplicateProductException = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteInsertProductAsync(connection, productTransaction, duplicateProduct));
        Assert.Equal("23505", duplicateProductException.SqlState);
        Assert.Equal("UX_Product_Organization_Code", duplicateProductException.ConstraintName);
        await productTransaction.RollbackAsync();
        Assert.NotEqual(productIds.ProductAId, productIds.ProductBId);
    }

    [RequiresPostgresRlsFact]
    public async Task CustomerAndProductRuntimePrivilegesAreMinimumRequired()
    {
        await PrepareDatabaseAsync();
        await using var connection = await OpenRuntimeConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT has_table_privilege(current_user, 'public."Customer"', 'SELECT'),
                   has_table_privilege(current_user, 'public."Customer"', 'INSERT'),
                   has_table_privilege(current_user, 'public."Customer"', 'UPDATE'),
                   has_table_privilege(current_user, 'public."Customer"', 'DELETE'),
                   has_table_privilege(current_user, 'public."Customer"', 'TRUNCATE'),
                   has_table_privilege(current_user, 'public."Customer"', 'REFERENCES'),
                   has_table_privilege(current_user, 'public."Customer"', 'TRIGGER')
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
        Assert.True(reader.GetBoolean(2));
        Assert.False(reader.GetBoolean(3));
        Assert.False(reader.GetBoolean(4));
        Assert.False(reader.GetBoolean(5));
        Assert.False(reader.GetBoolean(6));
        await reader.DisposeAsync();
        await using var productCommand = new NpgsqlCommand(
            "SELECT has_table_privilege(current_user, 'public.\"Product\"', 'SELECT'), " +
            "has_table_privilege(current_user, 'public.\"Product\"', 'INSERT'), " +
            "has_table_privilege(current_user, 'public.\"Product\"', 'UPDATE'), " +
            "has_table_privilege(current_user, 'public.\"Product\"', 'DELETE'), " +
            "has_table_privilege(current_user, 'public.\"Product\"', 'TRUNCATE'), " +
            "has_table_privilege(current_user, 'public.\"Product\"', 'REFERENCES'), " +
            "has_table_privilege(current_user, 'public.\"Product\"', 'TRIGGER')", connection);
        await using var productReader = await productCommand.ExecuteReaderAsync();
        Assert.True(await productReader.ReadAsync());
        Assert.True(productReader.GetBoolean(0));
        Assert.True(productReader.GetBoolean(1));
        Assert.True(productReader.GetBoolean(2));
        Assert.False(productReader.GetBoolean(3));
        Assert.False(productReader.GetBoolean(4));
        Assert.False(productReader.GetBoolean(5));
        Assert.False(productReader.GetBoolean(6));
        await productReader.DisposeAsync();

        foreach (var table in new[] { "BillingRuleVersion", "VatRule", "ExemptionReason", "WithholdingRule", "InvoiceSeries", "Invoice", "InvoiceLine", "InvoiceTaxBreakdown", "InvoiceWithholdingBreakdown", "OrganizationSubscription", "AuditEvent" })
        {
            await using var privilegeCommand = new NpgsqlCommand(
                $"SELECT has_table_privilege(current_user, 'public.\"{table}\"', 'SELECT'), " +
                $"has_table_privilege(current_user, 'public.\"{table}\"', 'INSERT'), " +
                $"has_table_privilege(current_user, 'public.\"{table}\"', 'UPDATE'), " +
                $"has_table_privilege(current_user, 'public.\"{table}\"', 'DELETE'), " +
                $"has_table_privilege(current_user, 'public.\"{table}\"', 'TRUNCATE'), " +
                $"has_table_privilege(current_user, 'public.\"{table}\"', 'REFERENCES'), " +
                $"has_table_privilege(current_user, 'public.\"{table}\"', 'TRIGGER')", connection);
            await using var privilegeReader = await privilegeCommand.ExecuteReaderAsync();
            Assert.True(await privilegeReader.ReadAsync(), table);
            Assert.True(privilegeReader.GetBoolean(0), table);
            Assert.True(privilegeReader.GetBoolean(1), table);
            Assert.True((table != "AuditEvent") == privilegeReader.GetBoolean(2), table);
            Assert.Equal(table is "InvoiceLine" or "InvoiceTaxBreakdown" or "InvoiceWithholdingBreakdown", privilegeReader.GetBoolean(3));
            if (table == "AuditEvent")
            {
                Assert.False(privilegeReader.GetBoolean(2), table);
                Assert.False(privilegeReader.GetBoolean(3), table);
            }
            if (table == "OrganizationSubscription") Assert.False(privilegeReader.GetBoolean(3), table);
            for (var index = 4; index <= 6; index++)
            {
                Assert.False(privilegeReader.GetBoolean(index), $"{table} privilege index {index}");
            }
        }
    }

    [RequiresPostgresRlsFact]
    public async Task CustomerRlsDeniesRowsWhenOrganizationContextDoesNotMatch()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var customerIds = await SeedCustomersAsync(tenants);
        var productIds = await SeedProductsAsync(tenants);
        var fiscalIds = await SeedFiscalSettingsAsync(tenants);
        var invoiceIds = await SeedInvoicesAsync(tenants, customerIds, fiscalIds);

        await using var connection = await OpenRuntimeConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await SetTenantContextAsync(
            connection, transaction,
            tenants.UserAId, tenants.OrganizationAId);

        Assert.Equal(0, await CountAsync(
            connection, transaction,
            "SELECT count(*) FROM public.\"Customer\" WHERE \"Id\" = @id",
            customerIds.CustomerBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(
            connection, transaction,
            "UPDATE public.\"Customer\" SET \"Name\" = 'intrusión' WHERE \"Id\" = @id",
            customerIds.CustomerBId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"Product\" WHERE \"Id\" = @id", productIds.ProductBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"Product\" SET \"Description\" = 'intrusión' WHERE \"Id\" = @id",
            productIds.ProductBId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"BillingRuleVersion\" WHERE \"Id\" = @id", fiscalIds.VersionBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"VatRule\" SET \"Description\" = 'intrusión' WHERE \"Id\" = @id", fiscalIds.VatBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"InvoiceSeries\" SET \"Code\" = 'INTRUSION' WHERE \"Id\" = @id", fiscalIds.SeriesBId));
        Assert.Equal(0, await CountAsync(connection, transaction,
            "SELECT count(*) FROM public.\"Invoice\" WHERE \"Id\" = @id", invoiceIds.InvoiceBId));
        Assert.Equal(0, await ExecuteForOrganizationAsync(connection, transaction,
            "UPDATE public.\"Invoice\" SET \"CustomerNameSnapshot\" = 'intrusión' WHERE \"Id\" = @id", invoiceIds.InvoiceBId));
        var foreignVatException = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteInsertVatRuleAsync(connection, transaction,
                CreateVatRule(tenants.OrganizationBId, fiscalIds.VersionBId, "FOREIGN-INSERT")));
        Assert.Equal("42501", foreignVatException.SqlState);
        await transaction.RollbackAsync();

        await using var productTransaction = await connection.BeginTransactionAsync();
        await SetTenantContextAsync(connection, productTransaction,
            tenants.UserAId, tenants.OrganizationAId);
        var attemptedForeignProduct = CreateUniqueTestProduct(tenants.OrganizationBId, "FOREIGN-INSERT");
        var insertException = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteInsertProductAsync(connection, productTransaction, attemptedForeignProduct));
        Assert.Equal("42501", insertException.SqlState);
        await productTransaction.RollbackAsync();
    }

    [RequiresPostgresRlsFact]
    public async Task FiscalRulesAreImmutableAfterUseAndUniqueWithinTheirScope()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var fiscalIds = await SeedFiscalSettingsAsync(tenants);

        await using (var owner = await OpenOwnerConnectionAsync())
        {
            Assert.Equal(1, await CountAsync(owner, null,
                "SELECT count(*) FROM public.\"VatRule\" WHERE \"OrganizationId\" = @id AND \"BillingRuleVersionId\" = '" + fiscalIds.VersionAId + "' AND \"Code\" = 'VAT-SHARED'",
                tenants.OrganizationAId));
            Assert.Equal(1, await CountAsync(owner, null,
                "SELECT count(*) FROM public.\"InvoiceSeries\" WHERE \"OrganizationId\" = @id AND \"Code\" = 'SERIES-SHARED'",
                tenants.OrganizationAId));
            Assert.Equal(1, await CountAsync(owner, null,
                "SELECT count(*) FROM public.\"InvoiceSeries\" WHERE \"OrganizationId\" = @id AND \"Code\" = 'SERIES-SHARED'",
                tenants.OrganizationBId));
        }

        await using var connection = await OpenRuntimeConnectionAsync();
        await using (var duplicateVatTransaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(connection, duplicateVatTransaction, tenants.UserAId, tenants.OrganizationAId);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteInsertVatRuleAsync(
                connection, duplicateVatTransaction,
                CreateVatRule(tenants.OrganizationAId, fiscalIds.VersionAId, "VAT-SHARED", "Duplicado")));
            Assert.Equal("23505", exception.SqlState);
            Assert.Equal("UX_VatRule_Organization_Version_Code", exception.ConstraintName);
            await duplicateVatTransaction.RollbackAsync();
        }

        await using (var duplicateSeriesTransaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(connection, duplicateSeriesTransaction, tenants.UserAId, tenants.OrganizationAId);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteInsertInvoiceSeriesAsync(
                connection, duplicateSeriesTransaction,
                CreateInvoiceSeries(tenants.OrganizationAId, "SERIES-SHARED")));
            Assert.Equal("23505", exception.SqlState);
            Assert.Equal("UX_InvoiceSeries_Organization_Year_Type_Code", exception.ConstraintName);
            await duplicateSeriesTransaction.RollbackAsync();
        }

        await using (var lockTransaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(connection, lockTransaction, tenants.UserAId, tenants.OrganizationAId);
            await ExecuteForOrganizationAsync(connection, lockTransaction,
                "UPDATE public.\"BillingRuleVersion\" SET \"IsLocked\" = TRUE WHERE \"Id\" = @id",
                fiscalIds.VersionAId);
            await lockTransaction.CommitAsync();
        }

        await using (var childTransaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(connection, childTransaction, tenants.UserAId, tenants.OrganizationAId);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteForOrganizationAsync(
                connection, childTransaction,
                "UPDATE public.\"VatRule\" SET \"Description\" = 'cambio prohibido' WHERE \"Id\" = @id",
                fiscalIds.VatAId));
            Assert.Equal("23514", exception.SqlState);
            await childTransaction.RollbackAsync();
        }

        await using (var versionTransaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(connection, versionTransaction, tenants.UserAId, tenants.OrganizationAId);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteForOrganizationAsync(
                connection, versionTransaction,
                "UPDATE public.\"BillingRuleVersion\" SET \"EffectiveTo\" = CURRENT_DATE WHERE \"Id\" = @id",
                fiscalIds.VersionAId));
            Assert.Equal("23514", exception.SqlState);
            await versionTransaction.RollbackAsync();
        }
    }

    [RequiresPostgresRlsFact]
    public async Task InvoiceSeriesCounterReservationsAreAtomicAndOrganizationScoped()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var fiscalIds = await SeedFiscalSettingsAsync(tenants);
        var builder = new NpgsqlConnectionStringBuilder(RuntimeConnectionString) { MaxPoolSize = 3 };
        await using var first = new NpgsqlConnection(builder.ConnectionString);
        await using var second = new NpgsqlConnection(builder.ConnectionString);
        await first.OpenAsync();
        await second.OpenAsync();
        await using var firstTransaction = await first.BeginTransactionAsync();
        await using var secondTransaction = await second.BeginTransactionAsync();
        await SetTenantContextAsync(first, firstTransaction, tenants.UserAId, tenants.OrganizationAId);
        await SetTenantContextAsync(second, secondTransaction, tenants.UserAId, tenants.OrganizationAId);

        var firstNumber = await ReserveSeriesNumberAsync(first, firstTransaction, tenants.OrganizationAId, fiscalIds.SeriesAId);
        var secondReservation = ReserveSeriesNumberAsync(second, secondTransaction, tenants.OrganizationAId, fiscalIds.SeriesAId);
        await Task.Delay(150);
        Assert.False(secondReservation.IsCompleted);
        await firstTransaction.CommitAsync();
        var secondNumber = await secondReservation.WaitAsync(TimeSpan.FromSeconds(10));
        await secondTransaction.CommitAsync();

        Assert.Equal(1L, firstNumber);
        Assert.Equal(2L, secondNumber);

        await using var foreignConnection = await OpenRuntimeConnectionAsync();
        await using var foreignTransaction = await foreignConnection.BeginTransactionAsync();
        await SetTenantContextAsync(foreignConnection, foreignTransaction, tenants.UserAId, tenants.OrganizationAId);
        Assert.Null(await ReserveSeriesNumberAsync(
            foreignConnection, foreignTransaction, tenants.OrganizationBId, fiscalIds.SeriesBId));
        await foreignTransaction.RollbackAsync();

        await using var owner = await OpenOwnerConnectionAsync();
        Assert.Equal(3L, await ReadSeriesNextNumberAsync(owner, fiscalIds.SeriesAId));
        Assert.Equal(1L, await ReadSeriesNextNumberAsync(owner, fiscalIds.SeriesBId));
    }

    [RequiresPostgresRlsFact]
    public async Task RuntimeRoleCannotInsertRowsWithAnotherOrganizationId()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var attemptedOrganizationId = Guid.NewGuid();

        await using var connection = await OpenRuntimeConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await SetTenantContextAsync(
            connection,
            transaction,
            tenants.UserAId,
            tenants.OrganizationAId);

        var exception = await Assert.ThrowsAsync<PostgresException>(async () =>
            await ExecuteInsertOrganizationAsync(
                connection,
                transaction,
                attemptedOrganizationId));

        Assert.Equal("42501", exception.SqlState);
        await transaction.RollbackAsync();

        await using var owner = await OpenOwnerConnectionAsync();
        Assert.Equal(0, await CountAsync(
            owner,
            transaction: null,
            "SELECT count(*) FROM public.\"Organization\" WHERE \"Id\" = @id",
            attemptedOrganizationId));
    }

    [RequiresPostgresRlsFact]
    public async Task MembershipReadScopeIsOwnByDefaultAndOrganizationLimitedForAuthorizedManagement()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();
        var peerMembershipId = await AddMemberToOrganizationAsync(
            tenants.OrganizationAId);

        await using var connection = await OpenRuntimeConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await SetLocalSettingAsync(connection, transaction, "app.user_id", "");
        await SetLocalSettingAsync(connection, transaction, "app.organization_id", "");
        await SetLocalSettingAsync(
            connection,
            transaction,
            "app.organization_membership_management",
            "");

        // Sin un contexto establecido, no son visibles ni los datos de las
        // organizaciones ni sus registros de pertenencia.
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\""));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"Organization\""));

        // Establecer únicamente la identidad del usuario permite consultar su propia
        // membresía para iniciar el contexto de seguridad de la organización.
        await SetLocalSettingAsync(
            connection, transaction, "app.user_id", tenants.UserAId.ToString());
        Assert.Equal(1, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\" WHERE \"UserId\" = @id",
            tenants.UserAId));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"Organization\""));

        // Establecer también el contexto de organización no permite consultar
        // las membresías de otros usuarios.
        await SetLocalSettingAsync(
            connection, transaction, "app.organization_id", tenants.OrganizationAId.ToString());
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\" WHERE \"Id\" = @id",
            peerMembershipId));

        // La aplicación activa este ámbito local únicamente dentro de la acción
        // del controlador autorizada mediante ManagePermissions.
        await SetLocalSettingAsync(
            connection,
            transaction,
            "app.organization_membership_management",
            "true");
        Assert.Equal(1, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\" WHERE \"Id\" = @id",
            peerMembershipId));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\" WHERE \"Id\" = @id",
            tenants.MembershipBId));

        // Ni siquiera un ámbito de gestión explícito puede eludir los contextos
        // del usuario autenticado y de su organización.
        await SetLocalSettingAsync(connection, transaction, "app.user_id", "");
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\""));

        await SetLocalSettingAsync(
            connection, transaction, "app.user_id", tenants.UserAId.ToString());
        await SetLocalSettingAsync(connection, transaction, "app.organization_id", "");
        Assert.Equal(1, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\" WHERE \"UserId\" = @id",
            tenants.UserAId));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction,
            "SELECT count(*) FROM public.\"OrganizationMembership\" WHERE \"Id\" = @id",
            peerMembershipId));

        await transaction.CommitAsync();
    }

    [RequiresPostgresRlsFact]
    public async Task TransactionLocalTenantContextDoesNotLeakWhenConnectionIsReused()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync();

        await using var connection = await OpenRuntimeConnectionAsync();
        var backendPid = await ReadBackendPidAsync(connection);
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(
                connection,
                transaction,
                tenants.UserAId,
                tenants.OrganizationAId);
            await SetLocalSettingAsync(
                connection,
                transaction,
                "app.organization_membership_management",
                "true");
            Assert.Equal(1, await CountAsync(
                connection,
                transaction,
                "SELECT count(*) FROM public.\"Organization\""));
            await transaction.CommitAsync();
        }

        await connection.CloseAsync();
        await connection.OpenAsync();
        Assert.Equal(backendPid, await ReadBackendPidAsync(connection));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction: null,
            "SELECT count(*) FROM public.\"Organization\""));
        Assert.Equal(0, await CountAsync(
            connection,
            transaction: null,
            "SELECT count(*) FROM public.\"OrganizationMembership\""));
        Assert.True(string.IsNullOrEmpty(await ReadSettingAsync(
            connection,
            "app.organization_membership_management")));
    }

    [RequiresPostgresRlsFact]
    public async Task MiddlewareRollsBackEndpointWritesOnExceptionAndClearsLocalContext()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var targetMembershipId = await AddMemberToOrganizationAsync(
            tenants.OrganizationAId);
        await using var dbContext = CreateRuntimeDbContext();
        await dbContext.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var backendPid = await ReadBackendPidAsync(connection);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InvokeAuthenticatedMiddlewareAsync(
                dbContext,
                tenants.UserAId,
                CancellationToken.None,
                async (_, currentAccess) =>
                {
                    await WriteAdministrativeGrantAndOrganizationChangeAsync(
                        dbContext,
                        currentAccess,
                        tenants,
                        targetMembershipId);
                    throw new InvalidOperationException("Simulated endpoint failure.");
                }));

        Assert.Equal("Simulated endpoint failure.", exception.Message);
        await AssertContextClearedOnSameConnectionAsync(connection, backendPid);
        await AssertOrganizationAndGrantUnchangedAsync(
            tenants.OrganizationAId,
            targetMembershipId);
    }

    [RequiresPostgresRlsFact]
    public async Task MiddlewareRollsBackEndpointWritesWhenResponseIsHttp500()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var targetMembershipId = await AddMemberToOrganizationAsync(
            tenants.OrganizationAId);
        await using var dbContext = CreateRuntimeDbContext();
        await dbContext.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var backendPid = await ReadBackendPidAsync(connection);

        var context = await InvokeAuthenticatedMiddlewareAsync(
            dbContext,
            tenants.UserAId,
            CancellationToken.None,
            async (httpContext, currentAccess) =>
            {
                await WriteAdministrativeGrantAndOrganizationChangeAsync(
                    dbContext,
                    currentAccess,
                    tenants,
                    targetMembershipId);
                httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
            });

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        await AssertContextClearedOnSameConnectionAsync(connection, backendPid);
        await AssertOrganizationAndGrantUnchangedAsync(
            tenants.OrganizationAId,
            targetMembershipId);
    }

    [RequiresPostgresRlsFact]
    public async Task MiddlewareRollsBackEndpointWritesWhenResponseIsHttp400()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var targetMembershipId = await AddMemberToOrganizationAsync(
            tenants.OrganizationAId);
        await using var dbContext = CreateRuntimeDbContext();
        await dbContext.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var backendPid = await ReadBackendPidAsync(connection);

        var context = await InvokeAuthenticatedMiddlewareAsync(
            dbContext,
            tenants.UserAId,
            CancellationToken.None,
            async (httpContext, currentAccess) =>
            {
                await WriteAdministrativeGrantAndOrganizationChangeAsync(
                    dbContext,
                    currentAccess,
                    tenants,
                    targetMembershipId);
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            });

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        await AssertContextClearedOnSameConnectionAsync(connection, backendPid);
        await AssertOrganizationAndGrantUnchangedAsync(
            tenants.OrganizationAId,
            targetMembershipId);
    }

    [RequiresPostgresRlsFact]
    public async Task MiddlewareRollsBackEndpointWritesWhenRequestIsCanceled()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var targetMembershipId = await AddMemberToOrganizationAsync(
            tenants.OrganizationAId);
        await using var dbContext = CreateRuntimeDbContext();
        await dbContext.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var backendPid = await ReadBackendPidAsync(connection);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAuthenticatedMiddlewareAsync(
                dbContext,
                tenants.UserAId,
                cancellation.Token,
                async (_, currentAccess) =>
                {
                    await WriteAdministrativeGrantAndOrganizationChangeAsync(
                        dbContext,
                        currentAccess,
                        tenants,
                        targetMembershipId);
                    cancellation.Cancel();
                }));

        await AssertContextClearedOnSameConnectionAsync(connection, backendPid);
        await AssertOrganizationAndGrantUnchangedAsync(
            tenants.OrganizationAId,
            targetMembershipId);
    }

    [RequiresPostgresRlsFact]
    public async Task RealApiRuntimeRoleCannotGrantPermissionAcrossOrganizations()
    {
        await PrepareDatabaseAsync();
        await using var factory = new RlsApiFactory(RuntimeConnectionString);

        var admin = await CreateIdentityUserAsync(factory, "rls-admin-a@example.test");
        var member = await CreateIdentityUserAsync(factory, "rls-member-b@example.test");
        var tenants = await SeedTenantsAsync(admin.Id, member.Id, "Admin", "Standard");
        var sameOrganizationMembershipId = await AddMemberToOrganizationAsync(
            tenants.OrganizationAId);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false
        });

        var antiforgery = await GetAntiforgeryAsync(client);
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = admin.Email,
                Password = TestPassword
            })
        };
        login.Headers.Add("X-CSRF-TOKEN", antiforgery.Token);
        AddCookies(login, antiforgery.Cookies);
        using var loginResponse = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
        var sessionCookies = MergeCookies(antiforgery.Cookies, ReadCookies(loginResponse));

        var authenticatedAntiforgery = await GetAntiforgeryAsync(client, sessionCookies);
        using var sameOrganizationGrant = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/organization/members/{sameOrganizationMembershipId}/permissions")
        {
            Content = JsonContent.Create(new PermissionGrantRequest("ManageClients"))
        };
        sameOrganizationGrant.Headers.Add("X-CSRF-TOKEN", authenticatedAntiforgery.Token);
        AddCookies(sameOrganizationGrant, authenticatedAntiforgery.Cookies);

        using var sameOrganizationGrantResponse = await client.SendAsync(sameOrganizationGrant);
        Assert.Equal(HttpStatusCode.NoContent, sameOrganizationGrantResponse.StatusCode);

        var crossOrganizationAntiforgery = await GetAntiforgeryAsync(
            client,
            sessionCookies);
        using var crossOrganizationGrant = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/organization/members/{tenants.MembershipBId}/permissions")
        {
            Content = JsonContent.Create(new PermissionGrantRequest("ManageClients"))
        };
        crossOrganizationGrant.Headers.Add("X-CSRF-TOKEN", crossOrganizationAntiforgery.Token);
        AddCookies(crossOrganizationGrant, crossOrganizationAntiforgery.Cookies);
        using var crossOrganizationGrantResponse = await client.SendAsync(crossOrganizationGrant);

        Assert.Equal(HttpStatusCode.NotFound, crossOrganizationGrantResponse.StatusCode);
        await using var owner = await OpenOwnerConnectionAsync();
        Assert.Equal(1, await CountGrantAsync(
            owner,
            sameOrganizationMembershipId,
            "ManageClients"));
        Assert.Equal(0, await CountGrantAsync(
            owner,
            tenants.MembershipBId,
            "ManageClients"));
    }

    private static string RuntimeConnectionString
        => Environment.GetEnvironmentVariable("TFG_RLS_TEST_CONNECTION")
            ?? throw new InvalidOperationException("La conexión PostgreSQL de pruebas no está configurada.");

    private static string MigratorConnectionString
    {
        get
        {
            var password = Environment.GetEnvironmentVariable("TFG_RLS_TEST_MIGRATOR_PASSWORD");
            if (string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("La contraseña temporal del migrador no está configurada.");
            var builder = new NpgsqlConnectionStringBuilder(RuntimeConnectionString)
            {
                Username = MigratorRole,
                Password = password,
                Options = $"-c role={OwnerRole}"
            };
            return builder.ConnectionString;
        }
    }

    [RequiresPostgresRlsFact]
    public async Task ImportRecordsPersistWithIndependentMiddlewareAuthorizedRlsTransactions()
    {
        await PrepareDatabaseAsync();
        var tenants = await SeedTenantsAsync(roleA: "Admin");
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var invoices = await SeedInvoicesAsync(tenants, customers, fiscal);
        var firstBatchId = Guid.NewGuid();
        var firstResultId = Guid.NewGuid();
        var fingerprintId = Guid.NewGuid();
        var failedBatchId = Guid.NewGuid();
        var technicalFailureBatchId = Guid.NewGuid();
        var technicalFailureResultId = Guid.NewGuid();
        var duplicateBatchId = Guid.NewGuid();
        var duplicateResultId = Guid.NewGuid();
        var collisionBatchId = Guid.NewGuid();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(RuntimeConnectionString));
        services.AddScoped<IRlsContextInitializer, PostgresRlsContextInitializer>();
        services.AddScoped<CurrentOrganizationAccess>();
        services.AddScoped<ICurrentOrganizationAccess>(sp => sp.GetRequiredService<CurrentOrganizationAccess>());
        services.AddScoped<IOrganizationUnitOfWorkRunner, OrganizationUnitOfWorkRunner>();
        await using var provider = services.BuildServiceProvider();
        await using var requestScope = provider.CreateAsyncScope();
        var requestDb = requestScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var currentAccess = requestScope.ServiceProvider.GetRequiredService<CurrentOrganizationAccess>();
        var runner = requestScope.ServiceProvider.GetRequiredService<IOrganizationUnitOfWorkRunner>();

        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, tenants.UserAId.ToString())], "RLS integration test"));
        httpContext.SetEndpoint(new Endpoint(_ => Task.CompletedTask,
            new EndpointMetadataCollection(new IndependentOrganizationTransactionsAttribute()), "import-test"));
        var middleware = new OrganizationRequestContextMiddleware(Endpoint);
        async Task Endpoint(HttpContext context)
        {
            Assert.Null(requestDb.Database.CurrentTransaction);
            await runner.ExecuteAsync<Guid>(OrganizationPermission.ImportInvoices, (services, db, ct) =>
            {
                db.ImportBatches.Add(new ImportBatch
                {
                    Id = firstBatchId, OrganizationId = tenants.OrganizationAId,
                    InitiatedByMembershipId = tenants.MembershipAId, InitiatedByUserId = tenants.UserAId,
                    ReceivedAt = DateTimeOffset.UtcNow, FileName = "import.csv", FileFormat = "CSV",
                    Status = ImportBatchStatus.Processing, DetectedCount = 1
                });
                db.ImportResults.Add(new ImportResult
                {
                    Id = firstResultId, OrganizationId = tenants.OrganizationAId,
                    ImportBatchId = firstBatchId, InvoiceId = invoices.InvoiceAId,
                    OperationId = "op-1", SourceRowsJson = "[2,3]",
                    Status = ImportResultStatus.Processed,
                    CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
                });
                db.ImportedInvoiceFingerprints.Add(new ImportedInvoiceFingerprint
                {
                    Id = fingerprintId, OrganizationId = tenants.OrganizationAId,
                    CanonicalizationVersion = 1,
                    Sha256 = "7db0f689399ede1c315c86f02aed0efb22514b5c358295fdf304721d09f55007",
                    OriginalImportResultId = firstResultId, InvoiceId = invoices.InvoiceAId,
                    CreatedAt = DateTimeOffset.UtcNow
                });
                return Task.FromResult(firstBatchId);
            }, CancellationToken.None);

            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<Guid>(
                OrganizationPermission.ImportInvoices,
                async (services, db, ct) =>
                {
                    db.ImportBatches.Add(new ImportBatch
                    {
                        Id = failedBatchId, OrganizationId = tenants.OrganizationAId,
                        InitiatedByMembershipId = tenants.MembershipAId, InitiatedByUserId = tenants.UserAId,
                        ReceivedAt = DateTimeOffset.UtcNow, FileName = "failed.csv", FileFormat = "CSV"
                    });
                    await db.SaveChangesAsync(ct);
                    throw new InvalidOperationException("rollback this import unit");
                }, CancellationToken.None));

            await runner.ExecuteAsync<Guid>(OrganizationPermission.ImportInvoices, (services, db, ct) =>
            {
                db.ImportBatches.Add(new ImportBatch
                {
                    Id = duplicateBatchId, OrganizationId = tenants.OrganizationAId,
                    InitiatedByMembershipId = tenants.MembershipAId, InitiatedByUserId = tenants.UserAId,
                    ReceivedAt = DateTimeOffset.UtcNow, FileName = "retry.csv", FileFormat = "CSV",
                    Status = ImportBatchStatus.Completed
                });
                db.ImportResults.Add(new ImportResult
                {
                    Id = duplicateResultId, OrganizationId = tenants.OrganizationAId,
                    ImportBatchId = duplicateBatchId, DuplicateOfFingerprintId = fingerprintId,
                    OperationId = "op-duplicate", SourceRowsJson = "[2]",
                    Status = ImportResultStatus.Duplicate,
                    CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
                });
                return Task.FromResult(duplicateBatchId);
            }, CancellationToken.None);

            await runner.ExecuteAsync<Guid>(OrganizationPermission.ImportInvoices, (services, db, ct) =>
            {
                db.ImportBatches.Add(new ImportBatch
                {
                    Id = technicalFailureBatchId, OrganizationId = tenants.OrganizationAId,
                    InitiatedByMembershipId = tenants.MembershipAId, InitiatedByUserId = tenants.UserAId,
                    ReceivedAt = DateTimeOffset.UtcNow, FileName = "technical-failure.csv", FileFormat = "CSV",
                    Status = ImportBatchStatus.CompletedWithErrors, DetectedCount = 1,
                    ProcessedCount = 0, FailedCount = 1
                });
                db.ImportResults.Add(new ImportResult
                {
                    Id = technicalFailureResultId, OrganizationId = tenants.OrganizationAId,
                    ImportBatchId = technicalFailureBatchId, OperationId = "op-technical-failure",
                    SourceRowsJson = "[2]", Status = ImportResultStatus.Failed,
                    ErrorCode = "processing_failed", ErrorMessage = "Fallo técnico",
                    CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
                });
                return Task.FromResult(technicalFailureBatchId);
            }, CancellationToken.None);

            var secondInvoiceId = Guid.NewGuid();
            await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options))
            {
                var secondInvoice = CreateInvoice(tenants.OrganizationAId, customers.CustomerAId,
                    fiscal.VersionAId, "Empresa A");
                secondInvoice.Id = secondInvoiceId;
                foreach (var line in secondInvoice.Lines) line.InvoiceId = secondInvoiceId;
                foreach (var tax in secondInvoice.TaxBreakdowns) tax.InvoiceId = secondInvoiceId;
                owner.Invoices.Add(secondInvoice);
                await owner.SaveChangesAsync();
            }

            await Assert.ThrowsAsync<DbUpdateException>(() => runner.ExecuteAsync<Guid>(
                OrganizationPermission.ImportInvoices,
                (services, db, ct) =>
                {
                    var resultId = Guid.NewGuid();
                    db.ImportBatches.Add(new ImportBatch
                    {
                        Id = collisionBatchId, OrganizationId = tenants.OrganizationAId,
                        InitiatedByMembershipId = tenants.MembershipAId, InitiatedByUserId = tenants.UserAId,
                        ReceivedAt = DateTimeOffset.UtcNow, FileName = "collision.csv", FileFormat = "CSV"
                    });
                    db.ImportResults.Add(new ImportResult
                    {
                        Id = resultId, OrganizationId = tenants.OrganizationAId,
                        ImportBatchId = collisionBatchId, InvoiceId = secondInvoiceId,
                        OperationId = "op-collision", SourceRowsJson = "[2]",
                        Status = ImportResultStatus.Processed,
                        CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
                    });
                    db.ImportedInvoiceFingerprints.Add(new ImportedInvoiceFingerprint
                    {
                        Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                        CanonicalizationVersion = 1,
                        Sha256 = "7db0f689399ede1c315c86f02aed0efb22514b5c358295fdf304721d09f55007",
                        OriginalImportResultId = resultId, InvoiceId = secondInvoiceId,
                        CreatedAt = DateTimeOffset.UtcNow
                    });
                    return Task.FromResult(collisionBatchId);
                }, CancellationToken.None));

            context.Response.StatusCode = StatusCodes.Status200OK;
        }
        await middleware.InvokeAsync(httpContext, requestDb,
            requestScope.ServiceProvider.GetRequiredService<IRlsContextInitializer>(), currentAccess);

        Assert.Equal(StatusCodes.Status200OK, httpContext.Response.StatusCode);
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            Assert.True(await owner.ImportBatches.AnyAsync(x => x.Id == firstBatchId));
            Assert.False(await owner.ImportBatches.AnyAsync(x => x.Id == failedBatchId));
            Assert.False(await owner.ImportBatches.AnyAsync(x => x.Id == collisionBatchId));
            Assert.Equal(ImportResultStatus.Processed,
                await owner.ImportResults.Where(x => x.Id == firstResultId).Select(x => x.Status).SingleAsync());
            Assert.Equal(ImportResultStatus.Duplicate,
                await owner.ImportResults.Where(x => x.Id == duplicateResultId).Select(x => x.Status).SingleAsync());
            Assert.Equal(ImportResultStatus.Failed,
                await owner.ImportResults.Where(x => x.Id == technicalFailureResultId).Select(x => x.Status).SingleAsync());
            Assert.Equal(1,
                await owner.ImportBatches.Where(x => x.Id == technicalFailureBatchId).Select(x => x.FailedCount).SingleAsync());
            Assert.Equal(1, await owner.ImportedInvoiceFingerprints.CountAsync(x => x.OrganizationId == tenants.OrganizationAId));
        }

        // Una organización no puede asociar un resultado al lote de otra organización.
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            owner.ImportResults.Add(new ImportResult
            {
                Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationBId,
                ImportBatchId = firstBatchId, OperationId = "cross-tenant", SourceRowsJson = "[]",
                Status = ImportResultStatus.Pending, CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => owner.SaveChangesAsync());
            Assert.IsType<PostgresException>(exception.InnerException);
        }

        await using var runtime = await OpenRuntimeConnectionAsync();
        await using var transaction = await runtime.BeginTransactionAsync();
        await SetTenantContextAsync(runtime, transaction, tenants.UserBId, tenants.OrganizationBId);
        Assert.Equal(0, await CountAsync(runtime, transaction,
            "SELECT count(*) FROM public.\"ImportBatch\" WHERE \"Id\" = @id", firstBatchId));
        await transaction.CommitAsync();
    }

    [RequiresPostgresRlsFact]
    public async Task ConcurrentIdenticalImportsProduceOneDraftAndTenantScopedFingerprints()
    {
        await PrepareDatabaseAsync();
        var gate = new ImportFingerprintRaceGate();
        // Solo esta fábrica necesita dos conexiones runtime simultáneas; el destino no cambia.
        var connection = new NpgsqlConnectionStringBuilder(RuntimeConnectionString) { MaxPoolSize = 2 };
        await using var factory = new RlsApiFactory(connection.ConnectionString, gate);
        var importerA = await CreateIdentityUserAsync(factory, $"race-a-{Guid.NewGuid():N}@example.test");
        var importerB = await CreateIdentityUserAsync(factory, $"race-b-{Guid.NewGuid():N}@example.test");
        var tenants = await SeedTenantsAsync(importerA.Id, importerB.Id, roleA: "Admin", roleB: "Admin");
        await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        var now = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
        await using (var owner = await OpenVerifiedMigratorConnectionAsync())
        await using (var seed = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(owner).Options))
        {
            // Las descripciones fiscales también forman parte del contenido canónico.
            var vatA = await seed.VatRules.SingleAsync(x => x.Id == fiscal.VatAId);
            var vatB = await seed.VatRules.SingleAsync(x => x.Id == fiscal.VatBId);
            vatB.Description = vatA.Description;
            var plan = new BillingPlanOptions { Code = "BASIC", Name = "Básico ficticio", MonthlyInvoiceLimit = 50 };
            SubscriptionQuota.StartPlan(seed, tenants.OrganizationAId, tenants.UserAId, plan, now, fullInitialQuota: true);
            SubscriptionQuota.StartPlan(seed, tenants.OrganizationBId, tenants.UserBId, plan, now, fullInitialQuota: true);
            await seed.SaveChangesAsync();
        }

        async Task<ImportConcurrencySnapshot> ReadAsync(Guid user, Guid org, Guid series)
        {
            await using var db = await OpenCanonicalRuntimeContextAsync();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
            await SetTenantContextAsync((NpgsqlConnection)db.Database.GetDbConnection(), tx.GetDbTransaction(), user, org);
            var subscription = await db.OrganizationSubscriptions.AsNoTracking().SingleAsync(x => x.OrganizationId == org);
            var snapshot = new ImportConcurrencySnapshot(
                await db.ImportBatches.AsNoTracking().Where(x => x.OrganizationId == org).ToArrayAsync(),
                await db.ImportResults.AsNoTracking().Where(x => x.OrganizationId == org).ToArrayAsync(),
                await db.Invoices.AsNoTracking().Include(x => x.Lines).Where(x => x.OrganizationId == org).ToArrayAsync(),
                await db.ImportedInvoiceFingerprints.AsNoTracking().Where(x => x.OrganizationId == org).ToArrayAsync(),
                await db.InvoiceSeries.Where(x => x.Id == series && x.OrganizationId == org).Select(x => x.NextNumber).SingleAsync(),
                await SubscriptionQuota.ReadAsync(db, subscription, now, default));
            Assert.Empty(db.ChangeTracker.Entries());
            await tx.CommitAsync();
            return snapshot;
        }

        var beforeA = await ReadAsync(tenants.UserAId, tenants.OrganizationAId, fiscal.SeriesAId);
        var beforeB = await ReadAsync(tenants.UserBId, tenants.OrganizationBId, fiscal.SeriesBId);
        foreach (var before in new[] { beforeA, beforeB })
        {
            Assert.Empty(before.Batches); Assert.Empty(before.Results);
            Assert.Empty(before.Invoices); Assert.Empty(before.Fingerprints);
            Assert.Equal(0L, before.Quota.Used); Assert.Equal(50L, before.Quota.Limit);
        }
        using var clientA1 = factory.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
        using var clientA2 = factory.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
        using var clientB = factory.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
        var cookiesA = await SignInPostgresAsync(clientA1, importerA.Email!);
        var cookiesB = await SignInPostgresAsync(clientB, importerB.Email!);
        var csv = ImportCsv(ImportCsvRow("imp-conc-01", "CUSTOMER-SHARED", "Servicio ficticio concurrente", "1", "10"));
        using var request1 = await CreatePostgresUploadAsync(clientA1, cookiesA, csv, "race-a.csv", fiscal.VersionAId);
        using var request2 = await CreatePostgresUploadAsync(clientA2, cookiesA, csv, "race-b.csv", fiscal.VersionAId);
        ImportBatchResponse[] outcomes;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
        {
            Task<HttpResponseMessage>? task1 = null;
            Task<HttpResponseMessage>? task2 = null;
            try
            {
                task1 = clientA1.SendAsync(request1, timeout.Token);
                task2 = clientA2.SendAsync(request2, timeout.Token);
                await gate.BothArrived.WaitAsync(TimeSpan.FromSeconds(20), timeout.Token);
                gate.AssertIndependentLookups(tenants.OrganizationAId);
                output.WriteLine("HISTORY-RLS|IMPCONC01|BARRIER|Arrivals=2;Empty=True;SameKey=True;ContextsDistinct=True;TransactionsDistinct=True;ConnectionsDistinct=True");
                gate.Release();
                var responses = await Task.WhenAll(task1, task2).WaitAsync(TimeSpan.FromSeconds(30), timeout.Token);
                Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
                var first = await responses[0].Content.ReadFromJsonAsync<ImportBatchResponse>(timeout.Token);
                var second = await responses[1].Content.ReadFromJsonAsync<ImportBatchResponse>(timeout.Token);
                Assert.NotNull(first); Assert.NotNull(second);
                outcomes = [first, second];
            }
            finally
            {
                // No se dispone la fábrica mientras una de las solicitudes siga en curso.
                gate.Release();
                try { await timeout.CancelAsync(); }
                finally
                {
                    foreach (var task in new[] { task1, task2 })
                    {
                        if (task is null) continue;
                        try { using var response = await task; }
                        catch (Exception) { /* Se conserva la excepción original; ambas tareas quedan observadas. */ }
                    }
                }
            }
        }
        // Se conservan las evidencias antes de una aserción que podría detener el caso.
        for (var index = 0; index < outcomes.Length; index++)
        {
            var outcome = outcomes[index];
            var status = Enum.TryParse<ImportBatchStatus>(outcome.Status, out var parsed) && Enum.IsDefined(parsed)
                ? parsed.ToString() : "Unknown";
            output.WriteLine($"HISTORY-RLS|IMPCONC01|RESPONSE|Request={index + 1};Status={status};Complete={outcome.IsComplete};Detected={outcome.TotalOperations};Processed={outcome.ProcessedCount};Duplicate={outcome.DuplicateCount};Rejected={outcome.RejectedCount};Failed={outcome.FailedCount}");
        }
        gate.WriteFailureEvidence(output);
        var afterA = await ReadAsync(tenants.UserAId, tenants.OrganizationAId, fiscal.SeriesAId);
        var persistedBatches = afterA.Batches.OrderBy(x => x.Id).ToArray();
        for (var index = 0; index < persistedBatches.Length; index++)
        {
            var batch = persistedBatches[index];
            output.WriteLine($"HISTORY-RLS|IMPCONC01|BATCH|Batch={index + 1};Status={batch.Status};Detected={batch.DetectedCount};Processed={batch.ProcessedCount};Duplicate={batch.DuplicateCount};Rejected={batch.RejectedCount};Failed={batch.FailedCount};Drafts={batch.DraftCreatedCount}");
        }
        output.WriteLine($"HISTORY-RLS|IMPCONC01|PERSISTENCE|Batches={afterA.Batches.Length};Results={afterA.Results.Length};Processed={afterA.Results.Count(x => x.Status == ImportResultStatus.Processed)};Duplicate={afterA.Results.Count(x => x.Status == ImportResultStatus.Duplicate)};Rejected={afterA.Results.Count(x => x.Status == ImportResultStatus.Rejected)};Failed={afterA.Results.Count(x => x.Status == ImportResultStatus.Failed)};Pending={afterA.Results.Count(x => x.Status == ImportResultStatus.Pending)};Processing={afterA.Results.Count(x => x.Status == ImportResultStatus.Processing)};Drafts={afterA.Invoices.Count(x => x.Status == InvoiceStatus.Draft)};Fingerprints={afterA.Fingerprints.Length};Conflicts={gate.UniqueConflicts}");
        Assert.Equal(1, gate.UniqueConflicts);
        Assert.NotEqual(outcomes[0].ImportBatchId, outcomes[1].ImportBatchId);
        Assert.All(outcomes, outcome =>
        {
            Assert.Equal("Completed", outcome.Status); Assert.True(outcome.IsComplete);
            Assert.Equal(1, outcome.TotalOperations);
            Assert.Equal(1, outcome.ProcessedCount + outcome.DuplicateCount);
            Assert.Equal(0, outcome.RejectedCount); Assert.Equal(0, outcome.FailedCount);
            Assert.Null(outcome.ErrorCode); Assert.Empty(outcome.Issues);
        });
        Assert.Equal(1, outcomes.Sum(x => x.ProcessedCount));
        Assert.Equal(1, outcomes.Sum(x => x.DuplicateCount));
        AssertImportConcurrencySnapshot(afterA, beforeA, processed: 1, duplicates: 1);
        Assert.Equal(outcomes.Select(x => x.ImportBatchId).OrderBy(x => x), afterA.Batches.Select(x => x.Id).OrderBy(x => x));
        foreach (var outcome in outcomes)
        {
            var batch = Assert.Single(afterA.Batches, x => x.Id == outcome.ImportBatchId);
            Assert.Equal(outcome.ProcessedCount, batch.ProcessedCount);
            Assert.Equal(outcome.DuplicateCount, batch.DuplicateCount);
        }
        var original = Assert.Single(afterA.Fingerprints);
        gate.AssertStoredFingerprint(original);
        output.WriteLine("HISTORY-RLS|IMPCONC01|RACE|SQLSTATE=23505;Conflicts=1;Processed=1;Duplicate=1;Drafts=1;Fingerprints=1;Batches=2;CountersMatch=True");

        // La misma huella debe poder existir en otra organización, sin cambiar el contenido.
        using (var request = await CreatePostgresUploadAsync(clientB, cookiesB, csv, "same-content.csv", fiscal.VersionBId))
        using (var response = await clientB.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var outcome = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(outcome);
            Assert.Equal(1, outcome.ProcessedCount); Assert.Equal(0, outcome.DuplicateCount);
            Assert.Equal(0, outcome.RejectedCount); Assert.Equal(0, outcome.FailedCount);
        }
        var afterB = await ReadAsync(tenants.UserBId, tenants.OrganizationBId, fiscal.SeriesBId);
        AssertImportConcurrencySnapshot(afterB, beforeB, processed: 1, duplicates: 0);
        var other = Assert.Single(afterB.Fingerprints);
        Assert.Equal(original.CanonicalizationVersion, other.CanonicalizationVersion);
        Assert.Equal(original.Sha256, other.Sha256);
        Assert.NotEqual(original.OrganizationId, other.OrganizationId);
        Assert.NotEqual(original.Id, other.Id); Assert.NotEqual(original.InvoiceId, other.InvoiceId);
        Assert.NotEqual(original.OriginalImportResultId, other.OriginalImportResultId);
        output.WriteLine("HISTORY-RLS|IMPCONC01|TENANTS|SameVersion=True;SameHash=True;IndependentRecords=True;Processed=1");

        // Se mantiene incluso ID_Operacion: la cantidad, no el identificador, distingue esta factura.
        var changed = ImportCsv(ImportCsvRow("imp-conc-01", "CUSTOMER-SHARED", "Servicio ficticio concurrente", "2", "10"));
        Guid changedBatch;
        using (var request = await CreatePostgresUploadAsync(clientA1, cookiesA, changed, "different-content.csv", fiscal.VersionAId))
        using (var response = await clientA1.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var outcome = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(outcome);
            changedBatch = outcome.ImportBatchId;
            Assert.Equal(1, outcome.ProcessedCount); Assert.Equal(0, outcome.DuplicateCount);
            Assert.Equal(0, outcome.RejectedCount); Assert.Equal(0, outcome.FailedCount);
        }
        var finalA = await ReadAsync(tenants.UserAId, tenants.OrganizationAId, fiscal.SeriesAId);
        AssertImportConcurrencySnapshot(finalA, beforeA, processed: 2, duplicates: 1);
        var changedResult = Assert.Single(finalA.Results, x => x.ImportBatchId == changedBatch);
        var changedFingerprint = Assert.Single(finalA.Fingerprints, x => x.OriginalImportResultId == changedResult.Id);
        Assert.Equal(original.CanonicalizationVersion, changedFingerprint.CanonicalizationVersion);
        Assert.NotEqual(original.Sha256, changedFingerprint.Sha256);
        Assert.Equal(2m, Assert.Single(Assert.Single(finalA.Invoices, x => x.Id == changedResult.InvoiceId).Lines).Quantity);
        Assert.Equal(1, gate.UniqueConflicts);
        output.WriteLine("HISTORY-RLS|IMPCONC01|DISTINCT|QuantityChanged=True;HashDifferent=True;Processed=1;DraftsA=2;FingerprintsA=2");
        output.WriteLine("HISTORY-RLS|IMPCONC01|EFFECTS|Issued=0;NumberingUnchanged=True;QuotaUnchanged=True;Failed=0;Rejected=0;Pending=0");
    }

    private sealed record ImportConcurrencySnapshot(ImportBatch[] Batches, ImportResult[] Results,
        Invoice[] Invoices, ImportedInvoiceFingerprint[] Fingerprints, long NextNumber, MonthlyQuota Quota);

    private static void AssertImportConcurrencySnapshot(ImportConcurrencySnapshot actual,
        ImportConcurrencySnapshot before, int processed, int duplicates)
    {
        Assert.Equal(processed + duplicates, actual.Batches.Length);
        Assert.Equal(processed + duplicates, actual.Results.Length);
        Assert.Equal(processed, actual.Invoices.Length);
        Assert.Equal(processed, actual.Fingerprints.Length);
        Assert.Equal(processed, actual.Results.Count(x => x.Status == ImportResultStatus.Processed));
        Assert.Equal(duplicates, actual.Results.Count(x => x.Status == ImportResultStatus.Duplicate));
        Assert.All(actual.Invoices, invoice =>
        {
            Assert.Equal(InvoiceStatus.Draft, invoice.Status);
            Assert.Null(invoice.IssuedAt); Assert.Null(invoice.Number);
        });
        Assert.Equal(before.NextNumber, actual.NextNumber);
        Assert.Equal(before.Quota, actual.Quota);
        foreach (var batch in actual.Batches)
        {
            var result = Assert.Single(actual.Results, x => x.ImportBatchId == batch.Id);
            Assert.Equal(ImportBatchStatus.Completed, batch.Status);
            Assert.NotNull(batch.CompletedAt);
            Assert.Null(batch.ErrorCode); Assert.Null(batch.ErrorMessage);
            Assert.Equal(1, batch.DetectedCount);
            Assert.Equal(result.Status == ImportResultStatus.Processed ? 1 : 0, batch.ProcessedCount);
            Assert.Equal(batch.ProcessedCount, batch.DraftCreatedCount);
            Assert.Equal(result.Status == ImportResultStatus.Duplicate ? 1 : 0, batch.DuplicateCount);
            Assert.Equal(0, batch.RejectedCount); Assert.Equal(0, batch.FailedCount);
            Assert.Null(result.ErrorCode); Assert.Null(result.ErrorMessage); Assert.Null(result.ErrorDetails);
            Assert.Equal(batch.OrganizationId, result.OrganizationId);
            if (result.Status == ImportResultStatus.Processed)
            {
                Assert.NotNull(result.InvoiceId); Assert.Null(result.DuplicateOfFingerprintId);
                var fingerprint = Assert.Single(actual.Fingerprints, x => x.OriginalImportResultId == result.Id);
                Assert.Equal(result.InvoiceId, fingerprint.InvoiceId);
                Assert.Equal(result.OrganizationId, fingerprint.OrganizationId);
                Assert.Single(actual.Invoices, x => x.Id == fingerprint.InvoiceId && x.OrganizationId == result.OrganizationId);
            }
            else
            {
                Assert.Equal(ImportResultStatus.Duplicate, result.Status);
                Assert.Null(result.InvoiceId); Assert.NotNull(result.DuplicateOfFingerprintId);
                Assert.Single(actual.Fingerprints, x => x.Id == result.DuplicateOfFingerprintId
                    && x.OrganizationId == result.OrganizationId);
            }
        }
    }

    private sealed class ImportFingerprintRaceGate : DbCommandInterceptor, ISaveChangesInterceptor
    {
        private const string UniqueIndex = "UX_ImportedInvoiceFingerprint_Organization_Version_Hash";
        private readonly TaskCompletionSource<bool> _bothArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<Lookup> _lookups = [];
        private readonly List<FailureObservation> _failures = [];
        private readonly HashSet<Exception> _countedConflicts = new(ReferenceEqualityComparer.Instance);
        private int _uniqueConflicts;
        private sealed record FailureObservation(string Source, string ExceptionType, string PostgresType,
            string SqlState, bool ExpectedIndex, bool NewConflict, bool BillingVersionGuard);
        private sealed record Lookup(Guid ContextId, DbTransaction Transaction, NpgsqlConnection Connection,
            int BackendPid, Guid OrganizationId, short Version, string Hash);

        public Task BothArrived => _bothArrived.Task;
        public int UniqueConflicts => Volatile.Read(ref _uniqueConflicts);
        public void Release() => _release.TrySetResult(true);

        public void AssertIndependentLookups(Guid organizationId)
        {
            lock (_lookups)
            {
                Assert.Equal(2, _lookups.Count);
                var first = _lookups[0]; var second = _lookups[1];
                Assert.NotEqual(first.ContextId, second.ContextId);
                Assert.NotSame(first.Transaction, second.Transaction);
                Assert.NotSame(first.Connection, second.Connection);
                Assert.True(first.BackendPid > 0 && second.BackendPid > 0);
                Assert.NotEqual(first.BackendPid, second.BackendPid);
                Assert.Equal(organizationId, first.OrganizationId);
                Assert.Equal(first.OrganizationId, second.OrganizationId);
                Assert.Equal(first.Version, second.Version);
                Assert.Equal(first.Hash, second.Hash);
            }
        }

        public void AssertStoredFingerprint(ImportedInvoiceFingerprint fingerprint)
        {
            lock (_lookups)
            {
                Assert.Equal(2, _lookups.Count);
                Assert.All(_lookups, lookup =>
                {
                    Assert.Equal(fingerprint.OrganizationId, lookup.OrganizationId);
                    Assert.Equal(fingerprint.CanonicalizationVersion, lookup.Version);
                    Assert.Equal(fingerprint.Sha256, lookup.Hash);
                });
            }
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (_release.Task.IsCompleted || !command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal)
                || !command.CommandText.Contains("FROM \"ImportedInvoiceFingerprint\"", StringComparison.Ordinal))
                return result;
            try
            {
                Assert.False(result.HasRows);
                var connection = Assert.IsType<NpgsqlConnection>(command.Connection);
                Assert.NotNull(command.Transaction); Assert.NotNull(eventData.Context);
                var values = command.Parameters.Cast<DbParameter>().Select(x => x.Value).ToArray();
                var lookup = new Lookup(eventData.Context.ContextId.InstanceId, command.Transaction, connection,
                    connection.ProcessID, Assert.Single(values.OfType<Guid>()),
                    Convert.ToInt16(Assert.Single(values.Where(x => x is short or int))), Assert.Single(values.OfType<string>()));
                lock (_lookups)
                {
                    _lookups.Add(lookup);
                    Assert.InRange(_lookups.Count, 1, 2);
                    if (_lookups.Count == 2) _bothArrived.TrySetResult(true);
                }
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(25), cancellationToken);
                return result;
            }
            catch (Exception error)
            {
                _bothArrived.TrySetException(error);
                throw;
            }
        }

        public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
            => ObserveFailure("CommandSync", eventData.Exception);

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            ObserveFailure("CommandAsync", eventData.Exception);
            return Task.CompletedTask;
        }

        public void SaveChangesFailed(DbContextErrorEventData eventData)
            => ObserveFailure("SaveSync", eventData.Exception);

        public Task SaveChangesFailedAsync(DbContextErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            ObserveFailure("SaveAsync", eventData.Exception);
            return Task.CompletedTask;
        }

        private void ObserveFailure(string source, Exception error)
        {
            // Una misma excepción PostgreSQL puede llegar desde el comando y desde SaveChanges.
            // Se compara su referencia, no sus datos: dos errores distintos no deben fusionarse.
            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<Exception>();
            pending.Push(error);
            var foundPostgres = false;
            lock (_failures)
            {
                while (pending.TryPop(out var current))
                {
                    if (!visited.Add(current)) continue;
                    if (current is PostgresException postgres)
                    {
                        foundPostgres = true;
                        var expectedIndex = string.Equals(postgres.ConstraintName, UniqueIndex, StringComparison.Ordinal);
                        var newConflict = postgres.SqlState == PostgresErrorCodes.UniqueViolation && expectedIndex
                            && _countedConflicts.Add(postgres);
                        if (newConflict) Interlocked.Increment(ref _uniqueConflicts);
                        _failures.Add(new FailureObservation(source, TypeToken(error), TypeToken(postgres),
                            SafeToken(postgres.SqlState), expectedIndex, newConflict,
                            postgres.SqlState == "23514" && string.Equals(postgres.MessageText,
                                "A used billing rule version is immutable.", StringComparison.Ordinal)));
                    }
                    if (current.InnerException is { } inner) pending.Push(inner);
                    if (current is AggregateException aggregate)
                        foreach (var nested in aggregate.InnerExceptions) pending.Push(nested);
                }
                if (!foundPostgres)
                    _failures.Add(new FailureObservation(source, TypeToken(error), "None", "None", false, false, false));
            }
        }

        private static string TypeToken(Exception error) => SafeToken(error.GetType().FullName ?? error.GetType().Name);

        private static string SafeToken(string value)
            => new(value.Select(character => character is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
                or >= '0' and <= '9' or '.' ? character : '.').ToArray());

        public void WriteFailureEvidence(ITestOutputHelper evidence)
        {
            FailureObservation[] observations;
            lock (_failures) observations = _failures.ToArray();
            evidence.WriteLine($"HISTORY-RLS|IMPCONC01|OBSERVATIONS|PostgresObservations={observations.Count(x => x.PostgresType != "None")};Records={observations.Length};UniqueConflicts={UniqueConflicts}");
            foreach (var observation in observations)
                evidence.WriteLine($"HISTORY-RLS|IMPCONC01|EXCEPTION|Source={observation.Source};Type={observation.ExceptionType};PostgresType={observation.PostgresType};SqlState={observation.SqlState};ExpectedIndex={observation.ExpectedIndex};NewConflict={observation.NewConflict};BillingVersionGuard={observation.BillingVersionGuard}");
        }
    }

    [RequiresPostgresRlsFact]
    public async Task ImportCountersArePersistedWhileBatchIsProcessingInPostgres()
    {
        await PrepareDatabaseAsync();
        var gate = new ImportResultUpdateGate(targetUpdate: 7);
        await using var factory = new RlsApiFactory(RuntimeConnectionString, gate);
        var importer = await CreateIdentityUserAsync(factory, $"counter-{Guid.NewGuid():N}@example.test");
        var tenants = await SeedTenantsAsync(importer.Id);
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            owner.OrganizationPermissionGrants.Add(new OrganizationPermissionGrant
            {
                Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                OrganizationMembershipId = tenants.MembershipAId,
                Permission = nameof(OrganizationPermission.ImportInvoices)
            });
            await owner.SaveChangesAsync();
        }

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false
        });
        var cookies = await SignInPostgresAsync(client, importer.Email!);
        var rows = new[]
        {
            ImportCsvRow("counter-processed-1", "CUSTOMER-SHARED", "válida 1", "1", "10"),
            ImportCsvRow("counter-processed-2", "CUSTOMER-SHARED", "válida 2", "1", "11"),
            ImportCsvRow("counter-rejected", "MISSING-CUSTOMER", "rechazada", "1", "12"),
            ImportCsvRow("counter-pending", "CUSTOMER-SHARED", "pendiente", "1", "13")
        };
        using var request = await CreatePostgresUploadAsync(client, cookies,
            ImportCsv(rows), "processing-counters.csv", fiscal.VersionAId);

        HttpResponseMessage? response = null;
        Task<HttpResponseMessage>? uploadTask = null;
        try
        {
            uploadTask = client.SendAsync(request);
            await gate.Paused.WaitAsync(TimeSpan.FromSeconds(30));

            // Esta lectura independiente usa el rol migrador solo para observar el estado confirmado mientras
            // la petición runtime está en pausa. El aislamiento entre organizaciones se comprueba por separado en
            // ImportHttpFlowPersistsDraftsDuplicatesFailuresAndTenantScopedHistoryInPostgres.
            await using var observer = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options);
            var batch = await observer.ImportBatches.AsNoTracking().SingleAsync(x =>
                x.OrganizationId == tenants.OrganizationAId && x.FileName == "processing-counters.csv");
            Assert.Equal(ImportBatchStatus.Processing, batch.Status);
            Assert.Equal(4, batch.DetectedCount);
            Assert.Equal(2, batch.ProcessedCount);
            Assert.Equal(1, batch.RejectedCount);
            Assert.Equal(0, batch.DuplicateCount);
            Assert.Equal(0, batch.FailedCount);
            var statuses = await observer.ImportResults.AsNoTracking()
                .Where(x => x.OrganizationId == tenants.OrganizationAId && x.ImportBatchId == batch.Id)
                .Select(x => x.Status).ToListAsync();
            Assert.Equal(2, statuses.Count(x => x == ImportResultStatus.Processed));
            Assert.Equal(1, statuses.Count(x => x == ImportResultStatus.Rejected));
            Assert.Equal(1, statuses.Count(x => x is ImportResultStatus.Pending or ImportResultStatus.Processing));

            gate.Release();
            response = await uploadTask;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var outcome = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(outcome);
            Assert.Equal("CompletedWithErrors", outcome.Status);
            Assert.Equal(4, outcome.TotalOperations);
            Assert.Equal(3, outcome.ProcessedCount);
            Assert.Equal(1, outcome.RejectedCount);
            Assert.Equal(0, outcome.DuplicateCount);
            Assert.Equal(0, outcome.FailedCount);

            await using var completedRead = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(MigratorConnectionString).Options);
            var finalResults = await completedRead.ImportResults.AsNoTracking()
                .Where(x => x.OrganizationId == tenants.OrganizationAId
                    && x.ImportBatchId == outcome.ImportBatchId)
                .Select(x => x.Status).ToListAsync();
            Assert.Equal(4, finalResults.Count);
            Assert.Equal(3, finalResults.Count(x => x == ImportResultStatus.Processed));
            Assert.Equal(1, finalResults.Count(x => x == ImportResultStatus.Rejected));
            Assert.DoesNotContain(finalResults,
                x => x is ImportResultStatus.Pending or ImportResultStatus.Processing);
        }
        finally
        {
            gate.Release();
            if (uploadTask is not null && response is null)
            {
                try { response = await uploadTask.WaitAsync(TimeSpan.FromSeconds(30)); }
                catch { /* Se conserva el fallo original de la aserción o del tiempo de espera. */ }
            }
            response?.Dispose();
        }
    }

    [RequiresPostgresRlsFact]
    public async Task ImportHttpFlowPersistsDraftsDuplicatesFailuresAndTenantScopedHistoryInPostgres()
    {
        await PrepareDatabaseAsync();
        await using var factory = new RlsApiFactory(RuntimeConnectionString);
        var importer = await CreateIdentityUserAsync(factory, $"importer-{Guid.NewGuid():N}@example.test");
        var reader = await CreateIdentityUserAsync(factory, $"reader-{Guid.NewGuid():N}@example.test");
        var tenants = await SeedTenantsAsync(importer.Id, reader.Id);
        var customers = await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            owner.OrganizationPermissionGrants.Add(new OrganizationPermissionGrant
            {
                Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                OrganizationMembershipId = tenants.MembershipAId,
                Permission = nameof(OrganizationPermission.ImportInvoices)
            });
            await owner.SaveChangesAsync();
        }

        using var clientA = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false
        });
        using var clientB = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false
        });
        var cookiesA = await SignInPostgresAsync(clientA, importer.Email!);
        var cookiesB = await SignInPostgresAsync(clientB, reader.Email!);

        using (var anonymousHistory = await clientA.GetAsync("/api/imports"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousHistory.StatusCode);
        using (var versionsA = await SendPostgresGetAsync(clientA, cookiesA, "/api/imports/fiscal-rule-versions"))
        {
            Assert.Equal(HttpStatusCode.OK, versionsA.StatusCode);
            var versions = await versionsA.Content.ReadFromJsonAsync<ImportBillingRuleVersionOption[]>();
            Assert.NotNull(versions);
            Assert.Equal(fiscal.VersionAId, Assert.Single(versions).BillingRuleVersionId);
        }
        using (var versionsB = await SendPostgresGetAsync(clientB, cookiesB, "/api/imports/fiscal-rule-versions"))
            Assert.Equal(HttpStatusCode.Forbidden, versionsB.StatusCode);

        var groupedRows = new[]
        {
            ImportCsvRow("op-a", "CUSTOMER-SHARED", "línea primera", "2", "10"),
            ImportCsvRow("op-b", "CUSTOMER-SHARED", "segunda operación", "1", "30"),
            ImportCsvRow("op-rejected", "MISSING-CUSTOMER", "rechazada", "0", "-7"),
            ImportCsvRow("op-a", "CUSTOMER-SHARED", "línea tercera", "1", "5"),
            ImportCsvRow("op-d", "CUSTOMER-SHARED", "cuarta operación", "1", "12")
        };
        using var upload = await CreatePostgresUploadAsync(clientA, cookiesA,
            ImportCsv(groupedRows), "batch.csv", fiscal.VersionAId);
        using var uploadResponse = await clientA.SendAsync(upload);
        Assert.Equal(HttpStatusCode.OK, uploadResponse.StatusCode);
        var outcome = await uploadResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(outcome);
        Assert.Equal("CompletedWithErrors", outcome.Status);
        Assert.Equal(4, outcome.TotalOperations);
        Assert.Equal(3, outcome.ProcessedCount);
        Assert.Equal(1, outcome.RejectedCount);
        Assert.Equal(0, outcome.FailedCount);

        Guid xlsxBatchId;
        using (var xlsxRequest = await CreatePostgresUploadAsync(clientA, cookiesA,
            ImportXlsx(ImportTableValidator.ReferenceHeaders.ToArray(),
                ImportCsvRow("xlsx-op", "CUSTOMER-SHARED", "borrador XLSX", "1", "8").Split(';')),
            "workbook.xlsx", fiscal.VersionAId))
        using (var xlsxResponse = await clientA.SendAsync(xlsxRequest))
        {
            Assert.Equal(HttpStatusCode.OK, xlsxResponse.StatusCode);
            var xlsxOutcome = await xlsxResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(xlsxOutcome);
            Assert.Equal(1, xlsxOutcome.ProcessedCount);
            xlsxBatchId = xlsxOutcome.ImportBatchId;
        }

        Guid[] draftIds;
        Guid batchId = outcome.ImportBatchId;
        Guid processedResultId;
        Guid duplicateBatchId;
        Guid rlsFixtureBatchId;
        Guid postTransitionFailureBatchId;
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var persistedBatch = await owner.ImportBatches.AsNoTracking().SingleAsync(x => x.Id == batchId);
            Assert.Equal(4, persistedBatch.DetectedCount);
            Assert.Equal(3, persistedBatch.ProcessedCount);
            Assert.Equal(3, persistedBatch.DraftCreatedCount);
            Assert.Equal(1, persistedBatch.RejectedCount);
            Assert.Equal(0, persistedBatch.DuplicateCount);
            Assert.Equal(0, persistedBatch.FailedCount);
            var results = await owner.ImportResults.AsNoTracking()
                .Where(x => x.ImportBatchId == batchId).OrderBy(x => x.CreatedAt).ToListAsync();
            Assert.Equal(4, results.Count);
            processedResultId = results.Single(x => x.OperationId == "op-a").Id;
            Assert.Equal(new[] { "op-a", "op-b", "op-rejected", "op-d" },
                results.OrderBy(x => x.SourceRowsJson, StringComparer.Ordinal).Select(x => x.OperationId));
            Assert.Equal(ImportResultStatus.Rejected, results.Single(x => x.OperationId == "op-rejected").Status);
            Assert.Equal(3, results.Count(x => x.Status == ImportResultStatus.Processed));
            Assert.Equal(persistedBatch.ProcessedCount,
                results.Count(x => x.Status == ImportResultStatus.Processed));
            Assert.All(results.Where(x => x.Status == ImportResultStatus.Processed),
                x => Assert.Null(x.ErrorDetails));
            var rejectedDetails = results.Single(x => x.OperationId == "op-rejected").ErrorDetails;
            Assert.Collection(Assert.IsAssignableFrom<IReadOnlyList<ImportErrorDetail>>(rejectedDetails),
                error =>
                {
                    Assert.Equal("customer_not_found", error.Code);
                    Assert.Equal("No existe un cliente con ese código en la organización.", error.Message);
                    Assert.Equal(4, error.RowNumber);
                    Assert.Equal("Codigo_Cliente", error.Field);
                },
                error =>
                {
                    Assert.Equal("quantity_zero", error.Code);
                    Assert.Equal("La cantidad no puede ser cero.", error.Message);
                    Assert.Equal(4, error.RowNumber);
                    Assert.Equal("Cantidad", error.Field);
                },
                error =>
                {
                    Assert.Equal("negative_unit_price", error.Code);
                    Assert.Equal("El precio unitario no puede ser negativo.", error.Message);
                    Assert.Equal(4, error.RowNumber);
                    Assert.Equal("Precio_Unitario", error.Field);
                });
            Assert.Null(results.Single(x => x.OperationId == "op-rejected").InvoiceId);
            Assert.Equal(new[] { 2, 5 }, System.Text.Json.JsonSerializer.Deserialize<int[]>(
                results.Single(x => x.OperationId == "op-a").SourceRowsJson));
            draftIds = results.Where(x => x.InvoiceId != null).Select(x => x.InvoiceId!.Value).ToArray();
            var drafts = await owner.Invoices.AsNoTracking().Include(x => x.Lines)
                .Where(x => draftIds.Contains(x.Id)).ToListAsync();
            Assert.Equal(3, drafts.Count);
            var first = drafts.Single(x => x.Id == results.Single(r => r.OperationId == "op-a").InvoiceId);
            Assert.Equal(tenants.OrganizationAId, first.OrganizationId);
            Assert.Equal(InvoiceStatus.Draft, first.Status);
            Assert.Null(first.Number);
            Assert.Null(first.IssuedAt);
            Assert.Equal(new[] { "línea primera", "línea tercera" },
                first.Lines.OrderBy(x => x.LineOrder).Select(x => x.DescriptionSnapshot));
            Assert.Equal(25m, first.GrossAmount);
            Assert.All(drafts, x => Assert.Null(x.Number));
            Assert.Equal(0, await owner.Invoices.CountAsync(x => x.OrganizationId == tenants.OrganizationAId
                && x.Status == InvoiceStatus.Issued));
            Assert.Equal(1L, await owner.InvoiceSeries.Where(x => x.Id == fiscal.SeriesAId)
                .Select(x => x.NextNumber).SingleAsync());
            Assert.Equal(4, await owner.ImportedInvoiceFingerprints.CountAsync(x => x.OrganizationId == tenants.OrganizationAId));
        }

        // Se prueba la misma actualización condicional con tfg_runtime y el contexto de la otra
        // organización. RLS debe ocultar tanto el resultado ajeno como su lote a ExecuteUpdate de EF.
        await using (var runtimeDb = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(RuntimeConnectionString).Options))
        await using (var runtimeTransaction = await runtimeDb.Database.BeginTransactionAsync())
        {
            rlsFixtureBatchId = Guid.NewGuid();
            var foreignResultId = Guid.NewGuid();
            await using (var ownerSeed = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options))
            {
                ownerSeed.ImportBatches.Add(new ImportBatch
                {
                    Id = rlsFixtureBatchId, OrganizationId = tenants.OrganizationAId,
                    InitiatedByMembershipId = tenants.MembershipAId, InitiatedByUserId = tenants.UserAId, ReceivedAt = DateTimeOffset.UtcNow,
                    FileName = "foreign-processing.csv", FileFormat = "CSV",
                    Status = ImportBatchStatus.Processing, DetectedCount = 1
                });
                ownerSeed.ImportResults.Add(new ImportResult
                {
                    Id = foreignResultId, OrganizationId = tenants.OrganizationAId,
                    ImportBatchId = rlsFixtureBatchId, OperationId = "foreign-processing",
                    SourceRowsJson = "[2]", Status = ImportResultStatus.Processing,
                    CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
                });
                await ownerSeed.SaveChangesAsync();
            }

            var rls = new PostgresRlsContextInitializer(runtimeDb);
            await rls.SetUserIdAsync(tenants.UserBId, CancellationToken.None);
            await rls.SetOrganizationIdAsync(tenants.OrganizationBId, CancellationToken.None);
            var foreignResultUpdates = await runtimeDb.ImportResults
                .Where(x => x.Id == foreignResultId && x.OrganizationId == tenants.OrganizationAId
                    && x.ImportBatchId == rlsFixtureBatchId
                    && (x.Status == ImportResultStatus.Pending || x.Status == ImportResultStatus.Processing))
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Status, ImportResultStatus.Failed));
            var foreignBatchUpdates = await runtimeDb.ImportBatches
                .Where(x => x.Id == rlsFixtureBatchId && x.OrganizationId == tenants.OrganizationAId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.ProcessedCount, x => x.ProcessedCount + 1));
            Assert.Equal(0, foreignResultUpdates);
            Assert.Equal(0, foreignBatchUpdates);
            await runtimeTransaction.CommitAsync();
        }
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            Assert.Equal(ImportResultStatus.Processed,
                await owner.ImportResults.Where(x => x.Id == processedResultId).Select(x => x.Status).SingleAsync());
            Assert.Equal(3, await owner.ImportBatches.Where(x => x.Id == batchId)
                .Select(x => x.ProcessedCount).SingleAsync());
            Assert.Equal(ImportResultStatus.Processing,
                await owner.ImportResults.Where(x => x.OperationId == "foreign-processing")
                    .Select(x => x.Status).SingleAsync());
            Assert.Equal(0, await owner.ImportBatches.Where(x => x.FileName == "foreign-processing.csv")
                .Select(x => x.FailedCount).SingleAsync());
        }

        // Se reimporta el mismo contenido de factura con otro identificador de operación: debe
        // crearse un nuevo intento/resultado, pero no otro borrador, porque ID_Operacion no se incluye en el hash.
        using (var duplicateRequest = await CreatePostgresUploadAsync(clientA, cookiesA,
            ImportCsv(ImportCsvRow("operation-renamed", "CUSTOMER-SHARED", "segunda operación", "1", "30")),
            "duplicate.csv", fiscal.VersionAId))
        using (var duplicateResponse = await clientA.SendAsync(duplicateRequest))
        {
            Assert.Equal(HttpStatusCode.OK, duplicateResponse.StatusCode);
            var duplicate = await duplicateResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(duplicate);
            duplicateBatchId = duplicate.ImportBatchId;
            Assert.Equal(1, duplicate.DuplicateCount);
            Assert.Equal(0, duplicate.ProcessedCount);
            await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options);
            Assert.Equal(4, await owner.Invoices.CountAsync(x => x.OrganizationId == tenants.OrganizationAId));
            var duplicateResult = await owner.ImportResults.AsNoTracking()
                .SingleAsync(x => x.ImportBatchId == duplicate.ImportBatchId);
            Assert.Equal(ImportResultStatus.Duplicate, duplicateResult.Status);
            Assert.NotNull(duplicateResult.DuplicateOfFingerprintId);
            var fingerprint = await owner.ImportedInvoiceFingerprints.AsNoTracking()
                .SingleAsync(x => x.Id == duplicateResult.DuplicateOfFingerprintId);
            Assert.Equal(1, fingerprint.CanonicalizationVersion);
            Assert.Matches("^[0-9a-f]{64}$", fingerprint.Sha256);
        }

        var triggerName = $"tfg_import_failure_{Guid.NewGuid():N}";
        var functionName = $"tfg_import_failure_fn_{Guid.NewGuid():N}";
        Guid technicalBatchId;
        await ExecuteOwnerSqlAsync($"""
            CREATE FUNCTION public."{functionName}"() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."DescriptionSnapshot" = 'TECH_FAILURE_SENTINEL' THEN
                    RAISE EXCEPTION 'controlled integration failure';
                END IF;
                RETURN NEW;
            END; $$;
            CREATE TRIGGER "{triggerName}" BEFORE INSERT ON public."InvoiceLine"
            FOR EACH ROW EXECUTE FUNCTION public."{functionName}"();
            """);
        try
        {
            using var technicalRequest = await CreatePostgresUploadAsync(clientA, cookiesA,
                ImportCsv(
                    ImportCsvRow("before-failure", "CUSTOMER-SHARED", "antes del fallo", "1", "3"),
                    ImportCsvRow("technical-failure", "CUSTOMER-SHARED", "TECH_FAILURE_SENTINEL", "1", "4"),
                    ImportCsvRow("after-failure", "CUSTOMER-SHARED", "después del fallo", "1", "6")),
                "technical.csv", fiscal.VersionAId);
            using var technicalResponse = await clientA.SendAsync(technicalRequest);
            Assert.Equal(HttpStatusCode.OK, technicalResponse.StatusCode);
            var technicalOutcome = await technicalResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(technicalOutcome);
            technicalBatchId = technicalOutcome.ImportBatchId;
            Assert.Equal("CompletedWithErrors", technicalOutcome.Status);
            Assert.Equal(1, technicalOutcome.FailedCount);
            await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options);
            var batch = await owner.ImportBatches.SingleAsync(x => x.Id == technicalOutcome.ImportBatchId);
            Assert.Equal(3, batch.DetectedCount);
            Assert.Equal(2, batch.ProcessedCount);
            Assert.Equal(2, batch.DraftCreatedCount);
            Assert.Equal(0, batch.RejectedCount);
            Assert.Equal(0, batch.DuplicateCount);
            Assert.Equal(1, batch.FailedCount);
            var batchResults = await owner.ImportResults.AsNoTracking()
                .Where(x => x.OrganizationId == tenants.OrganizationAId && x.ImportBatchId == batch.Id)
                .ToListAsync();
            Assert.Equal(3, batchResults.Count);
            Assert.Equal(2, batchResults.Count(x => x.Status == ImportResultStatus.Processed));
            Assert.Equal(1, batchResults.Count(x => x.Status == ImportResultStatus.Failed));
            Assert.Equal(batch.DetectedCount, batch.ProcessedCount + batch.RejectedCount
                + batch.DuplicateCount + batch.FailedCount);
            var processedResultIds = batchResults.Where(x => x.Status == ImportResultStatus.Processed)
                .Select(x => x.Id).ToArray();
            Assert.All(batchResults.Where(x => x.Status == ImportResultStatus.Processed),
                x => Assert.NotNull(x.InvoiceId));
            Assert.Equal(2, await owner.ImportedInvoiceFingerprints.CountAsync(x =>
                x.OrganizationId == tenants.OrganizationAId && processedResultIds.Contains(x.OriginalImportResultId)));
            var failed = await owner.ImportResults.SingleAsync(x => x.ImportBatchId == batch.Id
                && x.OperationId == "technical-failure");
            Assert.Equal(ImportResultStatus.Failed, failed.Status);
            Assert.Null(failed.InvoiceId);
            Assert.Equal(6, await owner.Invoices.CountAsync(x => x.OrganizationId == tenants.OrganizationAId));
            Assert.Equal(6, await owner.ImportedInvoiceFingerprints.CountAsync(x => x.OrganizationId == tenants.OrganizationAId));
        }
        finally
        {
            await ExecuteOwnerSqlAsync($"DROP TRIGGER IF EXISTS \"{triggerName}\" ON public.\"InvoiceLine\"; DROP FUNCTION IF EXISTS public.\"{functionName}\"();");
        }

        // Se provoca un fallo después de ejecutar la actualización condicional a Processed, pero antes de que
        // la unidad de trabajo confirme el contador del lote. La transacción debe revertir la factura, el cambio
        // de estado del resultado, la huella y el contador de procesados; otra unidad puede registrar Failed después.
        var counterTriggerName = $"tfg_import_counter_failure_{Guid.NewGuid():N}";
        var counterFunctionName = $"tfg_import_counter_failure_fn_{Guid.NewGuid():N}";
        await ExecuteOwnerSqlAsync($"""
            CREATE FUNCTION public."{counterFunctionName}"() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."FileName" = 'post-transition-failure.csv'
                    AND NEW."ProcessedCount" > OLD."ProcessedCount" THEN
                    RAISE EXCEPTION 'controlled counter persistence failure';
                END IF;
                RETURN NEW;
            END; $$;
            CREATE TRIGGER "{counterTriggerName}" BEFORE UPDATE ON public."ImportBatch"
            FOR EACH ROW EXECUTE FUNCTION public."{counterFunctionName}"();
            """);
        try
        {
            int invoicesBefore;
            int fingerprintsBefore;
            await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options))
            {
                invoicesBefore = await owner.Invoices.CountAsync(x => x.OrganizationId == tenants.OrganizationAId);
                fingerprintsBefore = await owner.ImportedInvoiceFingerprints.CountAsync(
                    x => x.OrganizationId == tenants.OrganizationAId);
            }

            using var request = await CreatePostgresUploadAsync(clientA, cookiesA,
                ImportCsv(ImportCsvRow("post-transition-failure", "CUSTOMER-SHARED",
                    "rollback after conditional transition", "1", "9")),
                "post-transition-failure.csv", fiscal.VersionAId);
            using var response = await clientA.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var postTransitionOutcome = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(postTransitionOutcome);
            postTransitionFailureBatchId = postTransitionOutcome.ImportBatchId;
            Assert.Equal("CompletedWithErrors", postTransitionOutcome.Status);
            Assert.Equal(0, postTransitionOutcome.ProcessedCount);
            Assert.Equal(0, postTransitionOutcome.RejectedCount);
            Assert.Equal(0, postTransitionOutcome.DuplicateCount);
            Assert.Equal(1, postTransitionOutcome.FailedCount);

            await using var ownerAfter = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options);
            var failedBatch = await ownerAfter.ImportBatches.AsNoTracking()
                .SingleAsync(x => x.Id == postTransitionOutcome.ImportBatchId);
            var failedResult = await ownerAfter.ImportResults.AsNoTracking()
                .SingleAsync(x => x.ImportBatchId == postTransitionOutcome.ImportBatchId);
            Assert.Equal(0, failedBatch.ProcessedCount);
            Assert.Equal(1, failedBatch.FailedCount);
            Assert.Equal(ImportResultStatus.Failed, failedResult.Status);
            Assert.Null(failedResult.InvoiceId);
            Assert.Equal(invoicesBefore, await ownerAfter.Invoices.CountAsync(
                x => x.OrganizationId == tenants.OrganizationAId));
            Assert.Equal(fingerprintsBefore, await ownerAfter.ImportedInvoiceFingerprints.CountAsync(
                x => x.OrganizationId == tenants.OrganizationAId));
        }
        finally
        {
            await ExecuteOwnerSqlAsync($"DROP TRIGGER IF EXISTS \"{counterTriggerName}\" ON public.\"ImportBatch\"; DROP FUNCTION IF EXISTS public.\"{counterFunctionName}\"();");
        }

        // Los errores estructurales también conservan el lote recibido, pero nunca crean resultados de factura.
        Guid structuralBatchId;
        using (var structuralRequest = await CreatePostgresUploadAsync(clientA, cookiesA,
            Encoding.UTF8.GetBytes("Unknown;Header\nvalue;value"), "structural.csv", fiscal.VersionAId))
        using (var structuralResponse = await clientA.SendAsync(structuralRequest))
        {
            Assert.Equal(HttpStatusCode.BadRequest, structuralResponse.StatusCode);
            var structural = await structuralResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(structural);
            structuralBatchId = structural.ImportBatchId;
            Assert.Equal("StructuralRejected", structural.Status);
            await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(MigratorConnectionString).Options);
            Assert.Empty(await owner.ImportResults.Where(x => x.ImportBatchId == structural.ImportBatchId).ToListAsync());
        }

        using (var historyRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports?page=1&pageSize=100"))
        {
            AddCookies(historyRequest, cookiesB);
            using var historyResponse = await clientB.SendAsync(historyRequest);
            Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
            var page = await historyResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
            Assert.NotNull(page);
            Assert.Empty(page.Items);
        }
        using (var foreignDetailRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/imports/{batchId}"))
        {
            AddCookies(foreignDetailRequest, cookiesB);
            using var foreignDetailResponse = await clientB.SendAsync(foreignDetailRequest);
            Assert.Equal(HttpStatusCode.NotFound, foreignDetailResponse.StatusCode);
        }
        using (var ownHistory = new HttpRequestMessage(HttpMethod.Get, "/api/imports?page=1&pageSize=100"))
        {
            AddCookies(ownHistory, cookiesA);
            using var historyResponse = await clientA.SendAsync(ownHistory);
            Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
            var page = await historyResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
            Assert.NotNull(page);
            // Esta organización tiene siete lotes: cinco intentos normales de importación, el intento
            // revertido tras el cambio de estado y el lote de prueba en Processing usado para comprobar RLS.
            Assert.Equal(7, page.TotalCount);
            Assert.Contains(page.Items, x => x.Id == batchId);
        }
        Guid[] expectedHistoryIds;
        var expectedBatchIds = new[]
        {
            batchId, xlsxBatchId, duplicateBatchId, technicalBatchId, structuralBatchId,
            rlsFixtureBatchId, postTransitionFailureBatchId
        };
        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            expectedHistoryIds = await owner.ImportBatches.AsNoTracking()
                .Where(x => expectedBatchIds.Contains(x.Id))
                .OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.Id)
                .Select(x => x.Id).ToArrayAsync();
        }
        Assert.Equal(7, expectedHistoryIds.Length);
        foreach (var pageNumber in new[] { 1, 2, 3, 4 })
        {
            using var pageRequest = new HttpRequestMessage(HttpMethod.Get,
                $"/api/imports?page={pageNumber}&pageSize=2");
            AddCookies(pageRequest, cookiesA);
            using var pageResponse = await clientA.SendAsync(pageRequest);
            Assert.Equal(HttpStatusCode.OK, pageResponse.StatusCode);
            var historyPage = await pageResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
            Assert.NotNull(historyPage);
            Assert.Equal(7, historyPage.TotalCount);
            Assert.Equal(4, historyPage.TotalPages);
            Assert.Equal(expectedHistoryIds.Skip((pageNumber - 1) * 2).Take(2), historyPage.Items.Select(x => x.Id));
        }
        using (var detailRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/imports/{batchId}"))
        {
            AddCookies(detailRequest, cookiesA);
            using var detailResponse = await clientA.SendAsync(detailRequest);
            Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
            var detail = await detailResponse.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>();
            Assert.NotNull(detail);
            Assert.Equal(4, detail.TotalOperations);
            Assert.Equal(3, detail.DraftCreatedCount);
            // Ambas interfaces de la API deben devolver el mismo número de operaciones satisfactorias.
            // Esta aserción también evita que los resultados rechazados se cuenten dos veces.
            Assert.Equal(outcome.ProcessedCount, detail.ProcessedCount);
            Assert.Equal(1, detail.RejectedCount);
            Assert.Equal(new[] { "op-a", "op-b", "op-rejected", "op-d" },
                detail.Results.OrderBy(x => x.SourceRows[0]).Select(x => x.OperationId));
            var rejectedDetail = detail.Results.Single(x => x.OperationId == "op-rejected");
            Assert.Equal(3, rejectedDetail.ErrorDetails!.Count);
            Assert.Equal(new[] { "customer_not_found", "quantity_zero", "negative_unit_price" },
                rejectedDetail.ErrorDetails!.Select(x => x.Code));
            Assert.Equal(new[]
            {
                "No existe un cliente con ese código en la organización.",
                "La cantidad no puede ser cero.",
                "El precio unitario no puede ser negativo."
            }, rejectedDetail.ErrorDetails!.Select(x => x.Message));
            Assert.Equal(new int?[] { 4, 4, 4 }, rejectedDetail.ErrorDetails!.Select(x => x.RowNumber));
            Assert.Equal(new[] { "Codigo_Cliente", "Cantidad", "Precio_Unitario" },
                rejectedDetail.ErrorDetails!.Select(x => x.Field));
            Assert.All(detail.Results.Where(x => x.Status == nameof(ImportResultStatus.Processed)),
                x => Assert.Null(x.ErrorDetails));
            Assert.All(detail.Results, x => Assert.Null(x.AffectedFields));
        }
        using (var deniedUpload = await CreatePostgresUploadAsync(clientB, cookiesB,
            ImportCsv(ImportCsvRow("denied", "CUSTOMER-SHARED", "sin permiso", "1", "1")),
            "denied.csv", fiscal.VersionBId))
        using (var deniedResponse = await clientB.SendAsync(deniedUpload))
            Assert.Equal(HttpStatusCode.Forbidden, deniedResponse.StatusCode);

        await using (var runtime = await OpenRuntimeConnectionAsync())
        await using (var runtimeTransaction = await runtime.BeginTransactionAsync())
        {
            await SetTenantContextAsync(runtime, runtimeTransaction, tenants.UserBId, tenants.OrganizationBId);
            Assert.Equal(0, await CountAsync(runtime, runtimeTransaction,
                "SELECT count(*) FROM public.\"ImportBatch\" WHERE \"Id\" = @id", batchId));
            Assert.Equal(0, await CountAsync(runtime, runtimeTransaction,
                "SELECT count(*) FROM public.\"ImportResult\" WHERE \"ImportBatchId\" = @id", batchId));
            Assert.Equal(0, await CountAsync(runtime, runtimeTransaction,
                "SELECT count(*) FROM public.\"ImportedInvoiceFingerprint\" WHERE \"OrganizationId\" = @id",
                tenants.OrganizationAId));
            await runtimeTransaction.CommitAsync();
        }

        await using (var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var membership = await owner.OrganizationMemberships.SingleAsync(x => x.Id == tenants.MembershipBId);
            membership.IsActive = false;
            await owner.SaveChangesAsync();
        }
        using var inactiveHistory = new HttpRequestMessage(HttpMethod.Get, "/api/imports");
        AddCookies(inactiveHistory, cookiesB);
        using var inactiveResponse = await clientB.SendAsync(inactiveHistory);
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveResponse.StatusCode);
    }

    [RequiresPostgresRlsFact]
    public async Task ImportHistoryIsSharedWithinOrganizationWithoutImportPermissionAndIsTenantIsolated()
    {
        await PrepareDatabaseAsync();
        await using var factory = new RlsApiFactory(RuntimeConnectionString);
        var a1 = await CreateIdentityUserAsync(factory, $"history-a1-{Guid.NewGuid():N}@example.test");
        var a2 = await CreateIdentityUserAsync(factory, $"history-a2-{Guid.NewGuid():N}@example.test");
        var b1 = await CreateIdentityUserAsync(factory, $"history-b1-{Guid.NewGuid():N}@example.test");
        var tenants = await SeedTenantsAsync(a1.Id, b1.Id);
        var membershipA2 = CreateMembership(a2.Id, tenants.OrganizationAId, "Standard");
        // El propietario solo prepara datos ficticios en el clúster ya verificado.
        await using (var setup = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            setup.OrganizationMemberships.Add(membershipA2);
            setup.OrganizationPermissionGrants.Add(new OrganizationPermissionGrant
            {
                Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
                OrganizationMembershipId = tenants.MembershipAId,
                Permission = nameof(OrganizationPermission.ImportInvoices)
            });
            await setup.SaveChangesAsync();
        }
        await SeedCustomersAsync(tenants);
        var fiscal = await SeedFiscalSettingsAsync(tenants);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false
        });
        var cookiesA1 = await SignInPostgresAsync(client, a1.Email!);
        var cookiesA2 = await SignInPostgresAsync(client, a2.Email!);
        var cookiesB1 = await SignInPostgresAsync(client, b1.Email!);
        var csv = ImportCsv(
            ImportCsvRow("shared-history", "CUSTOMER-SHARED", "Primera linea", "1", "10"),
            ImportCsvRow("shared-history", "CUSTOMER-SHARED", "Segunda linea", "2", "10"));
        using var upload = await CreatePostgresUploadAsync(client, cookiesA1, csv, "shared-history.csv", fiscal.VersionAId);
        using var uploaded = await client.SendAsync(upload);
        output.WriteLine($"HISTORY-RLS|A1|UPLOAD|HTTP={(int)uploaded.StatusCode}");
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var outcome = await uploaded.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(outcome);
        var batchId = outcome.ImportBatchId;

        // Se recogen todas las respuestas antes de comprobar el acceso compartido.
        using var listA1Response = await SendPostgresGetAsync(client, cookiesA1, "/api/imports?page=1&pageSize=100");
        using var detailA1Response = await SendPostgresGetAsync(client, cookiesA1, $"/api/imports/{batchId}");
        using var listA2Response = await SendPostgresGetAsync(client, cookiesA2, "/api/imports?page=1&pageSize=100");
        using var detailA2Response = await SendPostgresGetAsync(client, cookiesA2, $"/api/imports/{batchId}");
        using var listB1Response = await SendPostgresGetAsync(client, cookiesB1, "/api/imports?page=1&pageSize=100");
        using var detailB1Response = await SendPostgresGetAsync(client, cookiesB1, $"/api/imports/{batchId}");
        using var deniedUpload = await CreatePostgresUploadAsync(client, cookiesA2, csv, "denied.csv", fiscal.VersionAId);
        using var deniedResponse = await client.SendAsync(deniedUpload);
        var listA1 = listA1Response.StatusCode == HttpStatusCode.OK
            ? await listA1Response.Content.ReadFromJsonAsync<ImportBatchHistoryPage>() : null;
        var listA2 = listA2Response.StatusCode == HttpStatusCode.OK
            ? await listA2Response.Content.ReadFromJsonAsync<ImportBatchHistoryPage>() : null;
        var listB1 = listB1Response.StatusCode == HttpStatusCode.OK
            ? await listB1Response.Content.ReadFromJsonAsync<ImportBatchHistoryPage>() : null;
        var detailA1 = detailA1Response.StatusCode == HttpStatusCode.OK
            ? await detailA1Response.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>() : null;
        var detailA2 = detailA2Response.StatusCode == HttpStatusCode.OK
            ? await detailA2Response.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>() : null;

        bool batchPersisted, twoLineDraft, noA2Grants;
        int batchCount;
        await using (var db = CreateRuntimeDbContext())
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await SetTenantContextAsync((NpgsqlConnection)db.Database.GetDbConnection(), transaction.GetDbTransaction(),
                a1.Id, tenants.OrganizationAId);
            batchPersisted = await db.ImportBatches.AnyAsync(x => x.Id == batchId
                && x.OrganizationId == tenants.OrganizationAId && x.InitiatedByMembershipId == tenants.MembershipAId
                && x.InitiatedByUserId == a1.Id
                && x.Status == ImportBatchStatus.Completed && x.DetectedCount == 1
                && x.ProcessedCount == 1 && x.DraftCreatedCount == 1);
            var invoiceId = await db.ImportResults.Where(x => x.ImportBatchId == batchId
                && x.Status == ImportResultStatus.Processed).Select(x => x.InvoiceId).SingleOrDefaultAsync();
            twoLineDraft = invoiceId is not null && await db.Invoices.AnyAsync(x => x.Id == invoiceId
                && x.Status == InvoiceStatus.Draft && x.Lines.Count == 2);
            batchCount = await db.ImportBatches.CountAsync(x => x.OrganizationId == tenants.OrganizationAId);
            noA2Grants = !await db.OrganizationPermissionGrants.AnyAsync(x => x.OrganizationMembershipId == membershipA2.Id);
        }

        int ownMemberships, otherMemberships;
        bool ordinaryContext;
        await using (var connection = await OpenRuntimeConnectionAsync())
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await SetTenantContextAsync(connection, transaction, a2.Id, tenants.OrganizationAId);
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FILTER (WHERE "UserId" = @own_user),
                       count(*) FILTER (WHERE "UserId" IN (@a1_user, @b1_user)),
                       COALESCE(current_setting('app.organization_membership_management', true), '') <> 'true'
                FROM public."OrganizationMembership"
                """, connection, transaction);
            command.Parameters.AddWithValue("own_user", a2.Id);
            command.Parameters.AddWithValue("a1_user", a1.Id);
            command.Parameters.AddWithValue("b1_user", b1.Id);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            ownMemberships = checked((int)reader.GetInt64(0));
            otherMemberships = checked((int)reader.GetInt64(1));
            ordinaryContext = reader.GetBoolean(2);
        }

        LogList("A1", listA1Response.StatusCode, listA1);
        LogList("A2", listA2Response.StatusCode, listA2);
        LogList("B1", listB1Response.StatusCode, listB1);
        output.WriteLine($"HISTORY-RLS|A1|DETAIL|HTTP={(int)detailA1Response.StatusCode};InitiatorMatches={detailA1?.InitiatedBy == a1.Email}");
        output.WriteLine($"HISTORY-RLS|A2|DETAIL|HTTP={(int)detailA2Response.StatusCode};InitiatorMatches={detailA2?.InitiatedBy == a1.Email}");
        output.WriteLine($"HISTORY-RLS|B1|DETAIL|HTTP={(int)detailB1Response.StatusCode}");
        output.WriteLine($"HISTORY-RLS|A2|UPLOAD|HTTP={(int)deniedResponse.StatusCode};NoGrants={noA2Grants}");
        output.WriteLine($"HISTORY-RLS|RUNTIME|PERSISTENCE|Batch={batchPersisted};TwoLineDraft={twoLineDraft};BatchCount={batchCount}");
        output.WriteLine($"HISTORY-RLS|A2|MEMBERSHIPS|Own={ownMemberships};Others={otherMemberships};OrdinaryContext={ordinaryContext}");

        var failures = new List<string>();
        Check(outcome.Status == "Completed" && outcome.TotalOperations == 1 && outcome.ProcessedCount == 1
            && outcome.RejectedCount == 0 && outcome.DuplicateCount == 0 && outcome.FailedCount == 0, "Resultado de importacion A1");
        Check(batchPersisted && twoLineDraft && batchCount == 1, "Persistencia del lote y borrador de dos lineas");
        Check(noA2Grants && deniedResponse.StatusCode == HttpStatusCode.Forbidden, "A2 no puede importar ni tiene concesiones");
        Check(listA1Response.StatusCode == HttpStatusCode.OK && OwnPage(listA1), "Listado A1");
        Check(listA2Response.StatusCode == HttpStatusCode.OK && OwnPage(listA2), "Listado A2 compartido y contadores");
        Check(detailA1Response.StatusCode == HttpStatusCode.OK && OwnDetail(detailA1), "Detalle A1");
        Check(detailA2Response.StatusCode == HttpStatusCode.OK && OwnDetail(detailA2), "Detalle A2 compartido");
        Check(listB1Response.StatusCode == HttpStatusCode.OK && listB1 is { TotalCount: 0, Items.Count: 0 }, "Listado B1 aislado");
        Check(detailB1Response.StatusCode == HttpStatusCode.NotFound, "Detalle B1 aislado");
        Check(ownMemberships == 1 && otherMemberships == 0 && ordinaryContext, "RLS ordinaria de membresias A2");

        // La desactivación no borra ni oculta la procedencia de una importación histórica.
        await using (var setup = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options))
        {
            var initiator = await setup.Users.SingleAsync(x => x.Id == a1.Id);
            initiator.IsActive = false;
            await setup.SaveChangesAsync();
        }
        using var inactiveListResponse = await SendPostgresGetAsync(client, cookiesA2, "/api/imports?page=1&pageSize=100");
        using var inactiveDetailResponse = await SendPostgresGetAsync(client, cookiesA2, $"/api/imports/{batchId}");
        var inactiveList = inactiveListResponse.StatusCode == HttpStatusCode.OK
            ? await inactiveListResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>() : null;
        var inactiveDetail = inactiveDetailResponse.StatusCode == HttpStatusCode.OK
            ? await inactiveDetailResponse.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>() : null;
        output.WriteLine($"HISTORY-RLS|A2|INACTIVE|ListHTTP={(int)inactiveListResponse.StatusCode};DetailHTTP={(int)inactiveDetailResponse.StatusCode};InitiatorMatches={inactiveDetail?.InitiatedBy == a1.Email}");
        Check(inactiveListResponse.StatusCode == HttpStatusCode.OK && OwnPage(inactiveList)
            && inactiveDetailResponse.StatusCode == HttpStatusCode.OK && OwnDetail(inactiveDetail), "Historial tras desactivar iniciador");
        Assert.True(failures.Count == 0, string.Join("; ", failures));

        bool OwnPage(ImportBatchHistoryPage? page) => page is { TotalCount: 1, TotalPages: 1, Items.Count: 1 }
            && page.Items[0].Id == batchId && page.Items[0].InitiatedBy == a1.Email
            && page.Items[0].TotalOperations == 1 && page.Items[0].ProcessedCount == 1
            && page.Items[0].EmittedCount == 0 && page.Items[0].RejectedCount == 0
            && page.Items[0].DuplicateCount == 0 && page.Items[0].FailedCount == 0;
        bool OwnDetail(ImportBatchHistoryDetail? detail) => detail is not null && detail.Id == batchId
            && detail.InitiatedBy == a1.Email && detail.TotalOperations == 1 && detail.ProcessedCount == 1
            && detail.DraftCreatedCount == 1 && detail.EmittedCount == 0 && detail.RejectedCount == 0
            && detail.DuplicateCount == 0 && detail.FailedCount == 0 && detail.Results.Count == 1
            && detail.Results[0].Status == "Processed" && detail.Results[0].InvoiceId is not null
            && detail.Results[0].SourceRows.SequenceEqual(new[] { 2, 3 });
        void Check(bool condition, string description) { if (!condition) failures.Add(description); }
        void LogList(string actor, HttpStatusCode status, ImportBatchHistoryPage? page)
            => output.WriteLine($"HISTORY-RLS|{actor}|LIST|HTTP={(int)status};TotalCount={page?.TotalCount};Items={page?.Items.Count};ContainsBatch={page?.Items.Any(x => x.Id == batchId) == true};InitiatorMatches={page?.Items.Any(x => x.Id == batchId && x.InitiatedBy == a1.Email) == true}");
    }

    [RequiresPostgresRlsFact]
    [Trait("Category", "ImportInitiatorMigration")]
    public async Task ImportInitiatorMigrationPreservesHistoryAndRejectsInconsistentReferences()
    {
        // Este caso se ejecuta solo en un clúster nuevo, nunca rebaja la base compartida de la suite.
        await using var owner = await OpenVerifiedMigratorConnectionAsync();
        await using (var empty = new NpgsqlCommand("SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NULL", owner))
            Assert.True((bool)(await empty.ExecuteScalarAsync())!);
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(owner).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261111094651_AddCustomerActivation");
        Assert.Equal(14, (await db.Database.GetAppliedMigrationsAsync()).Count());
        var orgA = CreateOrganization("Historial A");
        var orgB = CreateOrganization("Historial B");
        var userA = new ApplicationUser { Id = Guid.NewGuid(), UserName = "legacy-a@example.test", Email = "legacy-a@example.test", IsActive = true };
        var peer = new ApplicationUser { Id = Guid.NewGuid(), UserName = "legacy-peer@example.test", Email = "legacy-peer@example.test", IsActive = true };
        var userB = new ApplicationUser { Id = Guid.NewGuid(), UserName = "legacy-b@example.test", Email = "legacy-b@example.test", IsActive = true };
        var memberA = CreateMembership(userA.Id, orgA.Id, "Standard");
        var memberPeer = CreateMembership(peer.Id, orgA.Id, "Standard");
        var memberB = CreateMembership(userB.Id, orgB.Id, "Standard");
        db.Users.AddRange(userA, peer, userB);
        db.Organizations.AddRange(orgA, orgB);
        db.OrganizationMemberships.AddRange(memberA, memberPeer, memberB);
        await db.SaveChangesAsync();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await InsertLegacyBatch(first, orgA.Id, memberA.Id, ImportBatchStatus.CompletedWithErrors);
        await InsertLegacyBatch(second, orgB.Id, memberB.Id, ImportBatchStatus.Processing);
        foreach (var item in new[] { (first, orgA.Id, ImportResultStatus.Rejected), (second, orgB.Id, ImportResultStatus.Pending) })
            db.ImportResults.Add(new ImportResult
            {
                Id = Guid.NewGuid(), ImportBatchId = item.Item1, OrganizationId = item.Item2,
                OperationId = "legacy-operation", SourceRowsJson = "[2]", Status = item.Item3,
                ErrorCode = item.Item3 == ImportResultStatus.Rejected ? "legacy-validation" : null,
                ErrorMessage = item.Item3 == ImportResultStatus.Rejected ? "Incidencia ficticia" : null,
                CreatedAt = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero),
                UpdatedAt = new DateTimeOffset(2026, 11, 1, 10, 1, 0, TimeSpan.Zero)
            });
        await db.SaveChangesAsync();
        var batchesBefore = await Snapshot("ImportBatch");
        var resultsBefore = await Snapshot("ImportResult");

        // Se simula una restauración inconsistente solo en esta base desechable y sin alterar RLS.
        const string oldForeignKey = "FK_ImportBatch_OrganizationMembership_InitiatedByMembershipId_~";
        await Execute($"ALTER TABLE public.\"ImportBatch\" DROP CONSTRAINT \"{oldForeignKey}\"");
        var orphan = Guid.NewGuid();
        await InsertLegacyBatch(orphan, orgA.Id, Guid.NewGuid(), ImportBatchStatus.Processing);
        var invalidHistory = await Snapshot("ImportBatch");
        var failure = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(ImportInitiatorMigrationId));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal(14, (await db.Database.GetAppliedMigrationsAsync()).Count());
        await using (var column = new NpgsqlCommand("""
            SELECT count(*) FROM information_schema.columns
            WHERE table_schema='public' AND table_name='ImportBatch' AND column_name='InitiatedByUserId'
            """, owner))
            Assert.Equal(0L, await column.ExecuteScalarAsync());
        Assert.Equal(invalidHistory, await Snapshot("ImportBatch"));
        Assert.Equal(resultsBefore, await Snapshot("ImportResult"));
        output.WriteLine("HISTORY-RLS|MIGRATION|ABORT|Rejected=True;History=14;ColumnRolledBack=True;RowsPreserved=True");

        await using (var remove = new NpgsqlCommand("DELETE FROM public.\"ImportBatch\" WHERE \"Id\"=@id", owner))
        {
            remove.Parameters.AddWithValue("id", orphan);
            Assert.Equal(1, await remove.ExecuteNonQueryAsync());
        }
        await Execute($"""
            ALTER TABLE public."ImportBatch" ADD CONSTRAINT "{oldForeignKey}"
            FOREIGN KEY ("InitiatedByMembershipId", "OrganizationId")
            REFERENCES public."OrganizationMembership" ("Id", "OrganizationId") ON DELETE RESTRICT
            """);
        await migrator.MigrateAsync(ImportInitiatorMigrationId);
        Assert.Equal(MigrationIdsThrough15,
            (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.Equal(batchesBefore, await Snapshot("ImportBatch"));
        Assert.Equal(resultsBefore, await Snapshot("ImportResult"));
        var restored = await db.ImportBatches.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(userA.Id, restored.Single(x => x.Id == first).InitiatedByUserId);
        Assert.Equal(userB.Id, restored.Single(x => x.Id == second).InitiatedByUserId);
        output.WriteLine("HISTORY-RLS|MIGRATION|BACKFILL|History=15;Batches=2;Results=2;InitiatorsMatch=True;RowsPreserved=True");

        foreach (var pair in new[] { (memberA.Id, peer.Id), (memberA.Id, userB.Id), (memberB.Id, userA.Id) })
        {
            await using var runtime = await OpenRuntimeConnectionAsync();
            await using var tx = await runtime.BeginTransactionAsync();
            await SetTenantContextAsync(runtime, tx, userA.Id, orgA.Id);
            await using var insert = new NpgsqlCommand("""
                INSERT INTO public."ImportBatch"
                ("Id","OrganizationId","InitiatedByMembershipId","InitiatedByUserId","ReceivedAt","FileName","FileFormat",
                 "Status","DetectedCount","ProcessedCount","DraftCreatedCount","RejectedCount","DuplicateCount","FailedCount")
                VALUES (@id,@org,@member,@actor,@received,'invalid.csv','CSV',0,0,0,0,0,0,0)
                """, runtime, tx);
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("org", orgA.Id);
            insert.Parameters.AddWithValue("member", pair.Item1);
            insert.Parameters.AddWithValue("actor", pair.Item2);
            insert.Parameters.AddWithValue("received", DateTimeOffset.UtcNow);
            var rejected = await Assert.ThrowsAsync<PostgresException>(async () => { await insert.ExecuteNonQueryAsync(); });
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, rejected.SqlState);
        }
        output.WriteLine("HISTORY-RLS|MIGRATION|CONSTRAINTS|IncompatibleReferencesRejected=3;RuntimeRole=True");
        AuditEvidence("18", "HISTORY", "From=14;To=15;Migration16=False");

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, owner);
            await command.ExecuteNonQueryAsync();
        }
        async Task<string[]> Snapshot(string table)
        {
            if (table is not ("ImportBatch" or "ImportResult")) throw new ArgumentException(nameof(table));
            await using var command = new NpgsqlCommand($"SELECT (to_jsonb(r) - 'InitiatedByUserId')::text FROM public.\"{table}\" r ORDER BY \"Id\"", owner);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
            return rows.ToArray();
        }
        async Task InsertLegacyBatch(Guid id, Guid org, Guid member, ImportBatchStatus status)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO public."ImportBatch"
                ("Id","OrganizationId","InitiatedByMembershipId","ReceivedAt","CompletedAt","FileName","FileFormat",
                 "Status","DetectedCount","ProcessedCount","DraftCreatedCount","RejectedCount","DuplicateCount","FailedCount")
                VALUES (@id,@org,@member,@received,CASE WHEN @status=4 THEN @received + interval '1 minute' ELSE NULL END,
                        'legacy.csv','CSV',@status,1,0,0,CASE WHEN @status=4 THEN 1 ELSE 0 END,0,0)
                """, owner);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("member", member);
            command.Parameters.AddWithValue("received", new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero));
            command.Parameters.AddWithValue("status", (int)status);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static byte[] ImportCsv(params string[] rows)
        => Encoding.UTF8.GetBytes(string.Join(';', ImportTableValidator.ReferenceHeaders) + "\n" + string.Join('\n', rows));

    private static byte[] ImportXlsx(params string[][] rows)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddXlsxEntry(archive, "xl/workbook.xml", "<?xml version=\"1.0\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Facturas\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            AddXlsxEntry(archive, "xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            var sheet = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
            {
                sheet.Append($"<row r=\"{rowIndex + 1}\">");
                for (var columnIndex = 0; columnIndex < rows[rowIndex].Length; columnIndex++)
                {
                    var cell = ExcelColumnName(columnIndex + 1) + (rowIndex + 1);
                    var value = System.Security.SecurityElement.Escape(rows[rowIndex][columnIndex]) ?? string.Empty;
                    sheet.Append($"<c r=\"{cell}\" t=\"inlineStr\"><is><t>{value}</t></is></c>");
                }
                sheet.Append("</row>");
            }
            sheet.Append("</sheetData></worksheet>");
            AddXlsxEntry(archive, "xl/worksheets/sheet1.xml", sheet.ToString());
        }
        return output.ToArray();
    }

    private static void AddXlsxEntry(ZipArchive archive, string name, string contents)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(contents);
    }

    private static string ExcelColumnName(int value)
    {
        var output = string.Empty;
        while (value > 0)
        {
            value--;
            output = (char)('A' + value % 26) + output;
            value /= 26;
        }
        return output;
    }

    private static string ImportCsvRow(string operation, string customer, string description, string quantity, string price)
        => string.Join(';', operation, "2026-11-07", customer, "", description, quantity, price, "", "", "VAT-SHARED", "", "");

    private static async Task<Dictionary<string, string>> SignInPostgresAsync(HttpClient client, string email)
    {
        var antiforgery = await GetAntiforgeryAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = JsonContent.Create(new { UserName = email, Password = TestPassword })
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery.Token);
        AddCookies(request, antiforgery.Cookies);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return MergeCookies(antiforgery.Cookies, ReadCookies(response));
    }

    private static async Task<HttpRequestMessage> CreatePostgresUploadAsync(HttpClient client,
        IReadOnlyDictionary<string, string> cookies, byte[] file, string fileName, Guid fiscalVersionId)
    {
        var antiforgery = await GetAntiforgeryAsync(client, cookies);
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(fiscalVersionId.ToString()), "BillingRuleVersionId");
        content.Add(new ByteArrayContent(file), "file", fileName);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/imports") { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery.Token);
        AddCookies(request, antiforgery.Cookies);
        return request;
    }

    private static async Task<HttpResponseMessage> SendPostgresGetAsync(HttpClient client,
        IReadOnlyDictionary<string, string> cookies, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        AddCookies(request, cookies);
        return await client.SendAsync(request);
    }

    private static async Task<NpgsqlConnection> OpenVerifiedMigratorConnectionAsync()
    {
        const string clusterPrefix = "tfg-rls-native-";
        if (Environment.GetEnvironmentVariable("TFG_RLS_TEST_MODE") != "native")
            throw new InvalidOperationException("La suite PostgreSQL/RLS requiere el lanzador nativo de pruebas.");

        var clusterName = Environment.GetEnvironmentVariable("TFG_RLS_TEST_CLUSTER_NAME");
        if (clusterName is null || !clusterName.StartsWith(clusterPrefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(clusterName[clusterPrefix.Length..], "N", out var runId) || runId == Guid.Empty)
            throw new InvalidOperationException("Falta un identificador válido del clúster PostgreSQL temporal.");

        var runtimeBuilder = new NpgsqlConnectionStringBuilder(RuntimeConnectionString);
        Assert.Equal("127.0.0.1", runtimeBuilder.Host);
        Assert.Equal(DatabaseName, runtimeBuilder.Database);
        Assert.Equal(RuntimeRole, runtimeBuilder.Username);
        Assert.True(runtimeBuilder.Pooling);
        Assert.Equal(1, runtimeBuilder.MaxPoolSize);
        if (runtimeBuilder.Port is < 1 or > 65535 or 5432 or 55432)
            throw new InvalidOperationException("La suite requiere un puerto PostgreSQL temporal fuera de los puertos reservados.");
        if (string.IsNullOrWhiteSpace(runtimeBuilder.Password))
            throw new InvalidOperationException("La contraseña temporal del runtime no está configurada.");

        await using (var connection = await OpenRuntimeConnectionAsync())
        {
            await VerifyTemporaryConnectionAsync(connection, runtimeBuilder.Port, clusterName, RuntimeRole, RuntimeRole);
        }
        var owner = new NpgsqlConnection(MigratorConnectionString);
        try
        {
            await owner.OpenAsync();
            await VerifyTemporaryConnectionAsync(owner, runtimeBuilder.Port, clusterName, MigratorRole, OwnerRole);
            return owner;
        }
        catch
        {
            await owner.DisposeAsync();
            throw;
        }
    }

    private static async Task PrepareDatabaseAsync()
    {
        await using var owner = await OpenVerifiedMigratorConnectionAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                owner,
                npgsql => npgsql.MigrationsAssembly(
                    typeof(ApplicationDbContext).Assembly.FullName))
            .Options;
        await using (var dbContext = new ApplicationDbContext(options))
        {
            await dbContext.Database.MigrateAsync();
        }

        var expectedMigrations = MigrationIdsThrough15.Append(AuditIntegrityMigrationId).Append(InvoiceIntegrityMigrationId).ToArray();
        await using (var migrationsCommand = new NpgsqlCommand(
            "SELECT \"MigrationId\" FROM public.\"__EFMigrationsHistory\" ORDER BY \"MigrationId\"",
            owner))
        await using (var migrationsReader = await migrationsCommand.ExecuteReaderAsync())
        {
            var appliedMigrations = new List<string>();
            while (await migrationsReader.ReadAsync())
            {
                appliedMigrations.Add(migrationsReader.GetString(0));
            }

            Assert.Equal(expectedMigrations, appliedMigrations);
        }

        // Los permisos DML amplios permiten comprobar que RLS bloquea operaciones entre empresas
        // incluso si el rol runtime tiene permiso para intentarlas.
        await using var grantCommand = new NpgsqlCommand(
            """
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO tfg_runtime;
            GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO tfg_runtime;

            -- En las tablas siguientes se aplican permisos acotados por tabla.
            REVOKE ALL PRIVILEGES ON TABLE public."Customer" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."Customer" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."Product" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."Product" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."BillingRuleVersion" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."BillingRuleVersion" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."VatRule" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."VatRule" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."ExemptionReason" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."ExemptionReason" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."WithholdingRule" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."WithholdingRule" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."InvoiceSeries" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."InvoiceSeries" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."Invoice" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."Invoice" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."InvoiceLine" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public."InvoiceLine" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."InvoiceTaxBreakdown" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public."InvoiceTaxBreakdown" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."InvoiceWithholdingBreakdown" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public."InvoiceWithholdingBreakdown" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."OrganizationSubscription" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."OrganizationSubscription" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."AuditEvent" FROM tfg_runtime;
            GRANT SELECT, INSERT ON TABLE public."AuditEvent" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."InvoiceRelation" FROM tfg_runtime;
            GRANT SELECT, INSERT ON TABLE public."InvoiceRelation" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."ImportBatch" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."ImportBatch" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."ImportResult" FROM tfg_runtime;
            GRANT SELECT, INSERT, UPDATE ON TABLE public."ImportResult" TO tfg_runtime;
            REVOKE ALL PRIVILEGES ON TABLE public."ImportedInvoiceFingerprint" FROM tfg_runtime;
            GRANT SELECT, INSERT ON TABLE public."ImportedInvoiceFingerprint" TO tfg_runtime;
            """,
            owner);
        await grantCommand.ExecuteNonQueryAsync();

        await using var runtime = await OpenRuntimeConnectionAsync();
        await using var roleAssertions = new NpgsqlCommand(
            "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user",
            runtime);
        await using (var roleReader = await roleAssertions.ExecuteReaderAsync())
        {
            Assert.True(await roleReader.ReadAsync());
            Assert.False(roleReader.GetBoolean(0));
            Assert.False(roleReader.GetBoolean(1));
        }

        await using (var relationPrivileges = new NpgsqlCommand(
            "SELECT has_table_privilege(current_user, 'public.\"InvoiceRelation\"', 'SELECT'), " +
            "has_table_privilege(current_user, 'public.\"InvoiceRelation\"', 'INSERT'), " +
            "has_table_privilege(current_user, 'public.\"InvoiceRelation\"', 'UPDATE'), " +
            "has_table_privilege(current_user, 'public.\"InvoiceRelation\"', 'DELETE')", runtime))
        await using (var privilegeReader = await relationPrivileges.ExecuteReaderAsync())
        {
            Assert.True(await privilegeReader.ReadAsync());
            Assert.True(privilegeReader.GetBoolean(0));
            Assert.True(privilegeReader.GetBoolean(1));
            Assert.False(privilegeReader.GetBoolean(2));
            Assert.False(privilegeReader.GetBoolean(3));
        }

        await using (var importPrivileges = new NpgsqlCommand(
            "SELECT has_table_privilege(current_user, 'public.\"ImportBatch\"', 'UPDATE'), " +
            "has_table_privilege(current_user, 'public.\"ImportResult\"', 'UPDATE'), " +
            "has_table_privilege(current_user, 'public.\"ImportedInvoiceFingerprint\"', 'INSERT'), " +
            "has_table_privilege(current_user, 'public.\"ImportedInvoiceFingerprint\"', 'UPDATE'), " +
            "has_table_privilege(current_user, 'public.\"ImportedInvoiceFingerprint\"', 'DELETE')", runtime))
        await using (var importPrivilegeReader = await importPrivileges.ExecuteReaderAsync())
        {
            Assert.True(await importPrivilegeReader.ReadAsync());
            Assert.True(importPrivilegeReader.GetBoolean(0));
            Assert.True(importPrivilegeReader.GetBoolean(1));
            Assert.True(importPrivilegeReader.GetBoolean(2));
            Assert.False(importPrivilegeReader.GetBoolean(3));
            Assert.False(importPrivilegeReader.GetBoolean(4));
        }

        await using var assertions = new NpgsqlCommand(
            """
            SELECT relname, relrowsecurity, relforcerowsecurity
            FROM pg_class
            WHERE oid = ANY (ARRAY[
                'public."Organization"'::regclass,
                'public."OrganizationMembership"'::regclass,
                'public."OrganizationPermissionGrant"'::regclass,
                'public."Customer"'::regclass,
                'public."Product"'::regclass,
                'public."BillingRuleVersion"'::regclass,
                'public."VatRule"'::regclass,
                'public."ExemptionReason"'::regclass,
                'public."WithholdingRule"'::regclass,
                'public."InvoiceSeries"'::regclass,
                'public."Invoice"'::regclass,
                'public."InvoiceLine"'::regclass,
                'public."InvoiceTaxBreakdown"'::regclass,
                'public."InvoiceWithholdingBreakdown"'::regclass,
                'public."OrganizationSubscription"'::regclass,
                'public."AuditEvent"'::regclass,
                'public."InvoiceRelation"'::regclass
                ,'public."ImportBatch"'::regclass
                ,'public."ImportResult"'::regclass
                ,'public."ImportedInvoiceFingerprint"'::regclass
            ])
            ORDER BY relname
            """,
            runtime);
        var rlsTables = 0;
        await using (var assertionsReader = await assertions.ExecuteReaderAsync())
        {
            while (await assertionsReader.ReadAsync())
            {
                Assert.True(assertionsReader.GetBoolean(1), assertionsReader.GetString(0));
                Assert.True(assertionsReader.GetBoolean(2), assertionsReader.GetString(0));
                rlsTables++;
            }
        }

        Assert.Equal(20, rlsTables);

        await using var importPolicies = new NpgsqlCommand(
            "SELECT count(*) FROM pg_policies WHERE schemaname = 'public' " +
            "AND tablename IN ('ImportBatch', 'ImportResult', 'ImportedInvoiceFingerprint') " +
            "AND policyname LIKE 'P_Import%';", runtime);
        Assert.Equal(6, Convert.ToInt32(await importPolicies.ExecuteScalarAsync()));
    }

    private static ApplicationDbContext CreateRuntimeDbContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(RuntimeConnectionString)
            .Options;
        return new ApplicationDbContext(options);
    }

    private static async Task<HttpContext> InvokeAuthenticatedMiddlewareAsync(
        ApplicationDbContext dbContext,
        Guid userId,
        CancellationToken requestAborted,
        Func<HttpContext, CurrentOrganizationAccess, Task> endpoint)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.RequestAborted = requestAborted;
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString())
        ],
        authenticationType: "RLS integration test"));

        var currentAccess = new CurrentOrganizationAccess();
        var middleware = new OrganizationRequestContextMiddleware(
            context => endpoint(context, currentAccess));
        await middleware.InvokeAsync(
            httpContext,
            dbContext,
            new PostgresRlsContextInitializer(dbContext),
            currentAccess);
        return httpContext;
    }

    private static async Task ExecuteOwnerSqlAsync(string sql)
    {
        await using var owner = await OpenOwnerConnectionAsync();
        await using var command = new NpgsqlCommand(sql, owner);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertIssueRollbackStateAsync(Guid invoiceId, Guid seriesId)
    {
        await using var owner = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString).Options);
        var invoice = await owner.Invoices.SingleAsync(x => x.Id == invoiceId);
        var series = await owner.InvoiceSeries.SingleAsync(x => x.Id == seriesId);
        Assert.Equal(InvoiceStatus.Draft, invoice.Status);
        Assert.Null(invoice.Number);
        Assert.Null(invoice.IntegrityVersion);
        Assert.Null(invoice.IntegrityHash);
        Assert.Equal(1L, series.NextNumber);
        Assert.False(await owner.AuditEvents.AnyAsync(x => x.EntityId == invoiceId));
    }

    private static async Task WriteAdministrativeGrantAndOrganizationChangeAsync(
        ApplicationDbContext dbContext,
        CurrentOrganizationAccess currentAccess,
        Tenants tenants,
        Guid targetMembershipId)
    {
        Assert.Equal(OrganizationRole.Admin, currentAccess.Role);
        Assert.True(OrganizationPermissionPolicy.Allows(
            OrganizationRole.Admin,
            membershipIsActive: true,
            OrganizationPermission.ManagePermissions));

        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("La prueba requiere la transacción del middleware.");
        await SetLocalSettingAsync(
            (NpgsqlConnection)dbContext.Database.GetDbConnection(),
            transaction.GetDbTransaction(),
            "app.organization_membership_management",
            "true");
        var organization = await dbContext.Organizations
            .SingleAsync(x => x.Id == tenants.OrganizationAId);
        organization.BusinessName = "Cambio que debe revertirse";
        dbContext.OrganizationPermissionGrants.Add(new OrganizationPermissionGrant
        {
            Id = Guid.NewGuid(),
            OrganizationId = tenants.OrganizationAId,
            OrganizationMembershipId = targetMembershipId,
            Permission = "ManageClients"
        });
        await dbContext.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task AssertContextClearedOnSameConnectionAsync(
        NpgsqlConnection connection,
        int expectedBackendPid)
    {
        Assert.Equal(expectedBackendPid, await ReadBackendPidAsync(connection));
        await using var command = new NpgsqlCommand(
            """
            SELECT
                NULLIF(current_setting('app.user_id', true), '') IS NULL,
                NULLIF(current_setting('app.organization_id', true), '') IS NULL,
                NULLIF(current_setting('app.organization_membership_management', true), '') IS NULL
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
        Assert.True(reader.GetBoolean(2));
    }

    private static async Task AssertOrganizationAndGrantUnchangedAsync(
        Guid organizationId,
        Guid membershipId)
    {
        await using var owner = await OpenOwnerConnectionAsync();
        Assert.Equal("Empresa A", await ReadOrganizationNameAsync(owner, organizationId));
        Assert.Equal(0, await CountGrantAsync(owner, membershipId, "ManageClients"));
    }

    private static async Task<Tenants> SeedTenantsAsync(
        Guid? userAId = null,
        Guid? userBId = null,
        string roleA = "Standard",
        string roleB = "Standard")
    {
        userAId ??= Guid.NewGuid();
        userBId ??= Guid.NewGuid();
        var orgA = CreateOrganization("Empresa A");
        var orgB = CreateOrganization("Empresa B");
        var membershipA = CreateMembership(userAId.Value, orgA.Id, roleA);
        var membershipB = CreateMembership(userBId.Value, orgB.Id, roleB);

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString)
            .Options;
        await using var dbContext = new ApplicationDbContext(options);
        if (!await dbContext.Users.AnyAsync(user => user.Id == userAId.Value))
        {
            dbContext.Users.Add(new ApplicationUser
            {
                Id = userAId.Value,
                UserName = $"{userAId.Value:N}@example.test",
                NormalizedUserName = $"{userAId.Value:N}@EXAMPLE.TEST",
                Email = $"{userAId.Value:N}@example.test",
                NormalizedEmail = $"{userAId.Value:N}@EXAMPLE.TEST",
                CreatedAt = DateTime.UtcNow,
                IsActive = true
            });
        }

        if (!await dbContext.Users.AnyAsync(user => user.Id == userBId.Value))
        {
            dbContext.Users.Add(new ApplicationUser
            {
                Id = userBId.Value,
                UserName = $"{userBId.Value:N}@example.test",
                NormalizedUserName = $"{userBId.Value:N}@EXAMPLE.TEST",
                Email = $"{userBId.Value:N}@example.test",
                NormalizedEmail = $"{userBId.Value:N}@EXAMPLE.TEST",
                CreatedAt = DateTime.UtcNow,
                IsActive = true
            });
        }
        dbContext.Organizations.AddRange(orgA, orgB);
        dbContext.OrganizationMemberships.AddRange(membershipA, membershipB);
        dbContext.OrganizationPermissionGrants.Add(new OrganizationPermissionGrant
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgB.Id,
            OrganizationMembershipId = membershipB.Id,
            Permission = "ManageProducts"
        });
        await dbContext.SaveChangesAsync();

        return new Tenants(
            userAId.Value,
            userBId.Value,
            orgA.Id,
            orgB.Id,
            membershipA.Id,
            membershipB.Id);
    }

    private static async Task<(Guid CustomerAId, Guid CustomerBId)> SeedCustomersAsync(Tenants tenants)
    {
        var customerA = CreateTestCustomer(tenants.OrganizationAId, "A");
        var customerB = CreateTestCustomer(tenants.OrganizationBId, "B");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString)
            .Options;
        await using var dbContext = new ApplicationDbContext(options);
        dbContext.Customers.AddRange(customerA, customerB);
        await dbContext.SaveChangesAsync();
        return (customerA.Id, customerB.Id);
    }

    private static async Task<(Guid ProductAId, Guid ProductBId)> SeedProductsAsync(Tenants tenants)
    {
        var productA = CreateTestProduct(tenants.OrganizationAId, "A");
        var productB = CreateTestProduct(tenants.OrganizationBId, "B");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString)
            .Options;
        await using var dbContext = new ApplicationDbContext(options);
        dbContext.Products.AddRange(productA, productB);
        await dbContext.SaveChangesAsync();
        return (productA.Id, productB.Id);
    }

    private static async Task<FiscalIds> SeedFiscalSettingsAsync(Tenants tenants)
    {
        var versionA = CreateBillingRuleVersion(tenants.OrganizationAId);
        var versionB = CreateBillingRuleVersion(tenants.OrganizationBId);
        var vatA = CreateVatRule(tenants.OrganizationAId, versionA.Id, "VAT-SHARED", "IVA A");
        var vatB = CreateVatRule(tenants.OrganizationBId, versionB.Id, "VAT-SHARED", "IVA B");
        var exemptionA = new ExemptionReason
        {
            Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationAId,
            BillingRuleVersionId = versionA.Id, Code = "EXEMPT-SHARED",
            Description = "Motivo A", IsEnabled = true
        };
        var exemptionB = new ExemptionReason
        {
            Id = Guid.NewGuid(), OrganizationId = tenants.OrganizationBId,
            BillingRuleVersionId = versionB.Id, Code = "EXEMPT-SHARED",
            Description = "Motivo B", IsEnabled = true
        };
        var withholdingA = CreateWithholdingRule(tenants.OrganizationAId, versionA.Id, "WITHHOLD-SHARED");
        var withholdingB = CreateWithholdingRule(tenants.OrganizationBId, versionB.Id, "WITHHOLD-SHARED");
        var seriesA = CreateInvoiceSeries(tenants.OrganizationAId, "SERIES-SHARED");
        var seriesB = CreateInvoiceSeries(tenants.OrganizationBId, "SERIES-SHARED");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString)
            .Options;
        await using var dbContext = new ApplicationDbContext(options);
        dbContext.BillingRuleVersions.AddRange(versionA, versionB);
        dbContext.VatRules.AddRange(vatA, vatB);
        dbContext.ExemptionReasons.AddRange(exemptionA, exemptionB);
        dbContext.WithholdingRules.AddRange(withholdingA, withholdingB);
        dbContext.InvoiceSeries.AddRange(seriesA, seriesB);
        await dbContext.SaveChangesAsync();
        return new FiscalIds(versionA.Id, versionB.Id, vatA.Id, vatB.Id,
            exemptionA.Id, exemptionB.Id, withholdingA.Id, withholdingB.Id,
            seriesA.Id, seriesB.Id);
    }

    private static async Task<InvoiceIds> SeedInvoicesAsync(Tenants tenants,
        (Guid CustomerAId, Guid CustomerBId) customers, FiscalIds fiscal)
    {
        var invoiceA = CreateInvoice(tenants.OrganizationAId, customers.CustomerAId, fiscal.VersionAId, "Empresa A");
        var invoiceB = CreateInvoice(tenants.OrganizationBId, customers.CustomerBId, fiscal.VersionBId, "Empresa B");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(MigratorConnectionString).Options;
        await using var dbContext = new ApplicationDbContext(options);
        dbContext.Invoices.AddRange(invoiceA, invoiceB);
        await dbContext.SaveChangesAsync();
        return new(invoiceA.Id, invoiceB.Id);
    }

    private static Invoice CreateInvoice(Guid organizationId, Guid customerId, Guid versionId, string company)
    {
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, CustomerId = customerId,
            BillingRuleVersionId = versionId, InvoiceDate = new DateOnly(2026, 1, 1), Status = InvoiceStatus.Draft,
            IssuerBusinessName = company, IssuerTaxId = "TEST", IssuerFiscalAddress = "Test address",
            IssuerPostalCode = "00000", IssuerCity = "Madrid", IssuerCountryCode = "ES",
            CustomerCodeSnapshot = "C-TEST", CustomerNameSnapshot = company, CustomerTaxIdSnapshot = "TEST",
            GrossAmount = 10, LineDiscountAmount = 0, NetBeforeGlobalDiscount = 10, GlobalDiscountAmount = 0,
            TaxableBase = 10, VatAmount = 0, TotalAmount = 10, CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        invoice.Lines.Add(new InvoiceLine { Id = Guid.NewGuid(), OrganizationId = organizationId,
            InvoiceId = invoice.Id, LineOrder = 0, DescriptionSnapshot = "Concepto de prueba", Quantity = 1,
            UnitPrice = 10, GrossAmount = 10, LineDiscountAmount = 0, NetAmount = 10,
            VatRuleCodeSnapshot = "VAT", VatRuleDescriptionSnapshot = "IVA prueba", VatRatePercentSnapshot = 0,
            BillingRuleVersionNumberSnapshot = 1 });
        invoice.TaxBreakdowns.Add(new InvoiceTaxBreakdown { Id = Guid.NewGuid(), OrganizationId = organizationId,
            InvoiceId = invoice.Id, VatRuleCodeSnapshot = "VAT", VatRuleDescriptionSnapshot = "IVA prueba",
            VatRatePercentSnapshot = 0, BillingRuleVersionNumberSnapshot = 1,
            BaseBeforeGlobalDiscount = 10, GlobalDiscountAllocated = 0, TaxableBase = 10, VatAmount = 0 });
        return invoice;
    }

    private static BillingRuleVersion CreateBillingRuleVersion(Guid organizationId)
        => new()
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, VersionNumber = 1,
            CreatedAt = DateTimeOffset.UtcNow
        };

    private static VatRule CreateVatRule(
        Guid organizationId, Guid versionId, string code, string description = "IVA test")
        => new()
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            BillingRuleVersionId = versionId, Code = code,
            Description = description, RatePercent = 0m, IsEnabled = true
        };

    private static WithholdingRule CreateWithholdingRule(
        Guid organizationId, Guid versionId, string code)
        => new()
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            BillingRuleVersionId = versionId, Code = code,
            Description = "Retención test", RatePercent = 15m,
            ApplicationBaseCode = "BASE-TEST", IsEnabled = true
        };

    private static InvoiceSeries CreateInvoiceSeries(Guid organizationId, string code)
        => new()
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            Code = code, FiscalYear = 2026, DocumentType = InvoiceDocumentType.Ordinary,
            InitialNumber = 1, NextNumber = 1
        };

    private static async Task ExecuteInsertVatRuleAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        VatRule rule)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO public.\"VatRule\" (\"Id\", \"OrganizationId\", \"BillingRuleVersionId\", \"Code\", \"Description\", \"RatePercent\", \"IsEnabled\") " +
            "VALUES (@id, @organization_id, @version_id, @code, @description, @rate, @enabled)",
            connection, (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", rule.Id);
        command.Parameters.AddWithValue("organization_id", rule.OrganizationId);
        command.Parameters.AddWithValue("version_id", rule.BillingRuleVersionId);
        command.Parameters.AddWithValue("code", rule.Code);
        command.Parameters.AddWithValue("description", rule.Description);
        command.Parameters.AddWithValue("rate", rule.RatePercent);
        command.Parameters.AddWithValue("enabled", rule.IsEnabled);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteInsertInvoiceSeriesAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        InvoiceSeries series)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO public.\"InvoiceSeries\" (\"Id\", \"OrganizationId\", \"Code\", \"FiscalYear\", \"DocumentType\", \"InitialNumber\", \"NextNumber\") " +
            "VALUES (@id, @organization_id, @code, @year, @type, @initial, @next)",
            connection, (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", series.Id);
        command.Parameters.AddWithValue("organization_id", series.OrganizationId);
        command.Parameters.AddWithValue("code", series.Code);
        command.Parameters.AddWithValue("year", series.FiscalYear!.Value);
        command.Parameters.AddWithValue("type", (int)series.DocumentType!.Value);
        command.Parameters.AddWithValue("initial", series.InitialNumber);
        command.Parameters.AddWithValue("next", series.NextNumber);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long?> ReserveSeriesNumberAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        Guid organizationId,
        Guid seriesId)
    {
        await using var command = new NpgsqlCommand(
            "UPDATE public.\"InvoiceSeries\" SET \"NextNumber\" = \"NextNumber\" + 1 " +
            "WHERE \"OrganizationId\" = @organization_id AND \"Id\" = @series_id " +
            "RETURNING \"NextNumber\" - 1",
            connection, (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("organization_id", organizationId);
        command.Parameters.AddWithValue("series_id", seriesId);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    private static async Task<long> ReadSeriesNextNumberAsync(NpgsqlConnection connection, Guid seriesId)
    {
        await using var command = new NpgsqlCommand(
            "SELECT \"NextNumber\" FROM public.\"InvoiceSeries\" WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", seriesId);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<string> ReadVatRuleDescriptionAsync(NpgsqlConnection connection, Guid id)
    {
        await using var command = new NpgsqlCommand(
            "SELECT \"Description\" FROM public.\"VatRule\" WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", id);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> ReadInvoiceSeriesCodeAsync(NpgsqlConnection connection, Guid id)
    {
        await using var command = new NpgsqlCommand(
            "SELECT \"Code\" FROM public.\"InvoiceSeries\" WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", id);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static Product CreateTestProduct(Guid organizationId, string suffix)
        => new()
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = "PRODUCT-SHARED",
            Description = $"Servicio {suffix}",
            IsEnabled = true
        };

    private static Product CreateUniqueTestProduct(Guid organizationId, string suffix)
        => new()
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = $"P-{Guid.NewGuid():N}"[..10],
            Description = $"Producto {suffix}",
            IsEnabled = true
        };

    private static async Task ExecuteInsertProductAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        Product product)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO public.\"Product\" (\"Id\", \"OrganizationId\", \"Code\", \"Description\", \"IsEnabled\") " +
            "VALUES (@id, @organization_id, @code, @description, @is_enabled)",
            connection,
            (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", product.Id);
        command.Parameters.AddWithValue("organization_id", product.OrganizationId);
        command.Parameters.AddWithValue("code", product.Code);
        command.Parameters.AddWithValue("description", product.Description);
        command.Parameters.AddWithValue("is_enabled", product.IsEnabled);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadProductDescriptionAsync(NpgsqlConnection connection, Guid productId)
    {
        await using var command = new NpgsqlCommand(
            "SELECT \"Description\" FROM public.\"Product\" WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", productId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static Customer CreateTestCustomer(Guid organizationId, string suffix)
        => new()
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = "CUSTOMER-SHARED",
            Name = $"Cliente {suffix}",
            TaxId = "NIF-SHARED"
        };

    private static Customer CreateUniqueTestCustomer(Guid organizationId, string suffix)
    {
        var unique = Guid.NewGuid().ToString("N")[..8];
        return new Customer
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = $"C-{unique}",
            Name = $"Cliente {suffix}",
            TaxId = $"NIF-{unique}"
        };
    }

    private static async Task ExecuteInsertCustomerAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        Customer customer)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO public."Customer"
                ("Id", "OrganizationId", "Code", "Name", "TaxId")
            VALUES (@id, @organization_id, @code, @name, @tax_id)
            """,
            connection,
            (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", customer.Id);
        command.Parameters.AddWithValue("organization_id", customer.OrganizationId);
        command.Parameters.AddWithValue("code", customer.Code);
        command.Parameters.AddWithValue("name", customer.Name);
        command.Parameters.AddWithValue("tax_id", customer.TaxId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> AddMemberToOrganizationAsync(Guid organizationId)
    {
        var userId = Guid.NewGuid();
        var userName = $"{userId:N}@example.test";
        var membership = CreateMembership(userId, organizationId, "Standard");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(MigratorConnectionString)
            .Options;

        await using var dbContext = new ApplicationDbContext(options);
        dbContext.Users.Add(new ApplicationUser
        {
            Id = userId,
            UserName = userName,
            NormalizedUserName = userName.ToUpperInvariant(),
            Email = userName,
            NormalizedEmail = userName.ToUpperInvariant(),
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        });
        dbContext.OrganizationMemberships.Add(membership);
        await dbContext.SaveChangesAsync();

        return membership.Id;
    }

    private static Organization CreateOrganization(string name)
        => new()
        {
            Id = Guid.NewGuid(),
            BusinessName = name,
            TaxId = $"TEST-{Guid.NewGuid():N}"[..13],
            FiscalAddress = "Calle de prueba 1",
            PostalCode = "28000",
            City = "Madrid",
            CountryCode = "ES",
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };

    private static OrganizationMembership CreateMembership(
        Guid userId,
        Guid organizationId,
        string role)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Role = role,
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };

    private static async Task<ApplicationUser> CreateIdentityUserAsync(
        RlsApiFactory factory,
        string email)
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        var result = await userManager.CreateAsync(user, TestPassword);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(error => error.Code)));
        return user;
    }

    private static async Task VerifyTemporaryConnectionAsync(
        NpgsqlConnection connection, int expectedPort, string expectedCluster,
        string expectedSessionUser, string expectedCurrentUser)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT current_database(), session_user, current_user, host(inet_server_addr()),
                   inet_server_port(), current_setting('server_version_num')::integer,
                   current_setting('cluster_name')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(DatabaseName, reader.GetString(0));
        Assert.Equal(expectedSessionUser, reader.GetString(1));
        Assert.Equal(expectedCurrentUser, reader.GetString(2));
        Assert.Equal("127.0.0.1", reader.GetString(3));
        Assert.Equal(expectedPort, reader.GetInt32(4));
        Assert.Equal(17, reader.GetInt32(5) / 10000);
        Assert.Equal(expectedCluster, reader.GetString(6));
    }

    private static async Task<NpgsqlConnection> OpenRuntimeConnectionAsync()
    {
        var connection = new NpgsqlConnection(RuntimeConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<NpgsqlConnection> OpenOwnerConnectionAsync()
    {
        var connection = new NpgsqlConnection(MigratorConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task SetTenantContextAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        Guid userId,
        Guid organizationId)
    {
        await using var command = new NpgsqlCommand(
            "SELECT set_config('app.user_id', @user_id, true), set_config('app.organization_id', @organization_id, true)",
            connection,
            (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("user_id", userId.ToString());
        command.Parameters.AddWithValue("organization_id", organizationId.ToString());
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SetLocalSettingAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        string name,
        string value)
    {
        await using var command = new NpgsqlCommand(
            "SELECT set_config(@setting_name, @setting_value, true)",
            connection,
            (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("setting_name", name);
        command.Parameters.AddWithValue("setting_value", value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ReadSettingAsync(
        NpgsqlConnection connection,
        string name)
    {
        await using var command = new NpgsqlCommand(
            "SELECT current_setting(@setting_name, true)",
            connection);
        command.Parameters.AddWithValue("setting_name", name);
        return (string?)await command.ExecuteScalarAsync();
    }

    private static async Task<long> CountAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction? transaction,
        string sql,
        Guid? id = null)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction as NpgsqlTransaction);
        if (id is not null)
        {
            command.Parameters.AddWithValue("id", id.Value);
        }

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> ExecuteForOrganizationAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        string sql,
        Guid id)
    {
        await using var command = new NpgsqlCommand(sql, connection, (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteInsertOrganizationAsync(
        NpgsqlConnection connection,
        System.Data.Common.DbTransaction transaction,
        Guid id)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO public."Organization"
                ("Id", "BusinessName", "TaxId", "FiscalAddress", "PostalCode", "City", "CountryCode", "CreatedAt", "IsActive")
            VALUES (@id, 'Intrusión', @tax_id, 'Calle 1', '28000', 'Madrid', 'ES', @created_at, TRUE)
            """,
            connection,
            (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tax_id", $"TEST-{Guid.NewGuid():N}"[..13]);
        command.Parameters.AddWithValue("created_at", DateTime.UtcNow);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadOrganizationNameAsync(
        NpgsqlConnection connection,
        Guid organizationId)
    {
        await using var command = new NpgsqlCommand(
            "SELECT \"BusinessName\" FROM public.\"Organization\" WHERE \"Id\" = @id",
            connection);
        command.Parameters.AddWithValue("id", organizationId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> ReadMembershipRoleAsync(
        NpgsqlConnection connection,
        Guid membershipId)
    {
        await using var command = new NpgsqlCommand(
            "SELECT \"Role\" FROM public.\"OrganizationMembership\" WHERE \"Id\" = @id",
            connection);
        command.Parameters.AddWithValue("id", membershipId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> CountGrantAsync(
        NpgsqlConnection connection,
        Guid membershipId,
        string permission)
    {
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM public.\"OrganizationPermissionGrant\" WHERE \"OrganizationMembershipId\" = @id AND \"Permission\" = @permission",
            connection);
        command.Parameters.AddWithValue("id", membershipId);
        command.Parameters.AddWithValue("permission", permission);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> ReadBackendPidAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT pg_backend_pid()", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<AntiforgeryTokens> GetAntiforgeryAsync(
        HttpClient client,
        IReadOnlyDictionary<string, string>? existingCookies = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/account/antiforgery");
        if (existingCookies is not null)
        {
            AddCookies(request, existingCookies);
        }

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<AntiforgeryTokenResponse>())!.RequestToken;
        return new AntiforgeryTokens(
            token,
            MergeCookies(existingCookies ?? new Dictionary<string, string>(), ReadCookies(response)));
    }

    private static Dictionary<string, string> ReadCookies(HttpResponseMessage response)
        => response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Select(value => value.Split(';', 2)[0])
                .Select(value => value.Split('=', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0], parts => parts[1])
            : new Dictionary<string, string>();

    private static Dictionary<string, string> MergeCookies(
        params IReadOnlyDictionary<string, string>[] cookies)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var set in cookies)
        {
            foreach (var cookie in set)
            {
                result[cookie.Key] = cookie.Value;
            }
        }

        return result;
    }

    private static void AddCookies(
        HttpRequestMessage request,
        IReadOnlyDictionary<string, string> cookies)
    {
        if (cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record Tenants(
        Guid UserAId,
        Guid UserBId,
        Guid OrganizationAId,
        Guid OrganizationBId,
        Guid MembershipAId,
        Guid MembershipBId);

    private sealed record FiscalIds(
        Guid VersionAId,
        Guid VersionBId,
        Guid VatAId,
        Guid VatBId,
        Guid ExemptionAId,
        Guid ExemptionBId,
        Guid WithholdingAId,
        Guid WithholdingBId,
        Guid SeriesAId,
        Guid SeriesBId);
    private sealed record InvoiceIds(Guid InvoiceAId, Guid InvoiceBId);

    private sealed record AntiforgeryTokens(
        string Token,
        Dictionary<string, string> Cookies);

    private sealed class RlsApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _runtimeConnectionString;
        private readonly IInterceptor? _commandInterceptor;
        private readonly TestDatabaseConfigurationEnvironment _databaseConfiguration =
            TestDatabaseConfigurationEnvironment.Acquire();

        public RlsApiFactory(string runtimeConnectionString, IInterceptor? commandInterceptor = null)
        {
            _runtimeConnectionString = runtimeConnectionString;
            _commandInterceptor = commandInterceptor;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.RemoveAll<ApplicationDbContext>();
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>(options =>
                {
                    options.UseNpgsql(_runtimeConnectionString);
                    if (_commandInterceptor is not null)
                        options.AddInterceptors(_commandInterceptor);
                });
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            _databaseConfiguration.Dispose();
        }

    }

    private sealed class FailBasicAssignment : SaveChangesInterceptor
    {
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<OrganizationSubscription>().Any(x => x.State == EntityState.Added))
            {
                Triggered = true;
                throw new InvalidOperationException("Fallo de prueba durante la asignación inicial.");
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class ImportResultUpdateGate(int targetUpdate) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource<bool> _paused =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _importResultUpdates;

        public Task Paused => _paused.Task;

        public void Release() => _release.TrySetResult(true);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await PauseIfTargetAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await PauseIfTargetAsync(command, cancellationToken);
            return result;
        }

        private async Task PauseIfTargetAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (!command.CommandText.Contains("UPDATE \"ImportResult\"", StringComparison.Ordinal)
                || Interlocked.Increment(ref _importResultUpdates) != targetUpdate)
                return;

            _paused.TrySetResult(true);
            await _release.Task.WaitAsync(cancellationToken);
        }
    }
}
