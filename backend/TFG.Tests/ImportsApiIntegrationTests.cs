using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TFG.Application.Imports;
using TFG.Api.Controllers;
using TFG.Api.Imports;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Identity;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

[CollectionDefinition("Imports API", DisableParallelization = true)]
public sealed class ImportsApiCollection { }

[Collection("Imports API")]
public sealed class ImportsApiIntegrationTests
{
    private const string TestPassword = "Str0ng!Passw0rd";
    private const string Headers = "ID_Operacion;Fecha_Factura;Codigo_Cliente;Codigo_Producto;Concepto;Cantidad;Precio_Unitario;Tipo_Descuento;Valor_Descuento;Tipo_IVA;Motivo_Exencion;Codigo_Retencion";

    [Fact]
    public async Task AnonymousRequestReturns401()
    {
        await using var factory = new ImportsApiFactory();
        using var client = CreateClient(factory);
        var csrf = await GetAntiforgeryAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/imports")
        {
            Content = FormContent("not-a-guid", null, "missing.csv")
        };
        AddCsrf(request, csrf);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task InactiveMembershipReturns401AndStandardMemberWithoutGrantReturns403()
    {
        await using var factory = new ImportsApiFactory();
        var inactive = await factory.CreateTenantAsync("inactive@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var inactiveCookies = await SignInAsync(client, inactive.Email);
        await factory.SetMembershipActiveAsync(inactive.MembershipId, false);
        using var inactiveRequest = await CreateUploadRequestAsync(client, inactiveCookies, Csv(Row("op")), "a.csv", inactive.RuleVersionId);
        using var inactiveResponse = await client.SendAsync(inactiveRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveResponse.StatusCode);

        var noPermission = await factory.CreateTenantAsync("readonly@example.test", grantImport: false);
        var noPermissionCookies = await SignInAsync(client, noPermission.Email);
        using var deniedRequest = await CreateUploadRequestAsync(client, noPermissionCookies, Csv(Row("op")), "a.csv", noPermission.RuleVersionId);
        using var deniedResponse = await client.SendAsync(deniedRequest);
        Assert.Equal(HttpStatusCode.Forbidden, deniedResponse.StatusCode);
    }

    [Fact]
    public async Task ValidCsvCreatesDraftAndReturnsTenantScopedSummary()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("importer@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);
        using var request = await CreateUploadRequestAsync(client, cookies, Csv(Row("op-1")), "../factura <á>.csv", tenant.RuleVersionId);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(body);
        Assert.Equal("Completed", body.Status);
        Assert.True(body.IsComplete);
        Assert.Equal(1, body.TotalOperations);
        Assert.Equal(1, body.ProcessedCount);
        Assert.Equal(0, body.RejectedCount);
        Assert.Equal(0, body.DuplicateCount);
        Assert.Equal(0, body.FailedCount);
        Assert.Empty(body.Issues);
        var batch = await factory.GetBatchAsync(body.ImportBatchId);
        Assert.NotNull(batch);
        Assert.Equal(body.ProcessedCount, batch.ProcessedCount);
        Assert.Equal(body.ProcessedCount, batch.DraftCreatedCount);
        Assert.Equal(tenant.OrganizationId, batch.OrganizationId);
        Assert.DoesNotContain("..", batch.FileName, StringComparison.Ordinal);
        var results = await factory.GetResultsAsync(body.ImportBatchId);
        Assert.Single(results);
        Assert.Equal(ImportResultStatus.Processed, results[0].Status);
        Assert.Equal(1, await factory.CountInvoicesAsync(tenant.OrganizationId));
    }

    [Fact]
    public async Task InactiveCustomerOperationIsRejectedWithoutBlockingValidOperationsInTheBatch()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("inactive-customer-import@example.test", grantImport: true);
        await factory.SetCustomerActiveAsync(tenant.OrganizationId, "CLI-1", false);
        await factory.AddCustomerAsync(tenant.OrganizationId, "CLI-2");
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);
        using var request = await CreateUploadRequestAsync(client, cookies,
            Csv(Row("inactive-op", customer: "CLI-1"), Row("active-op", customer: "CLI-2")),
            "mixed-customers.csv", tenant.RuleVersionId);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var batch = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(batch);
        Assert.Equal(1, batch.ProcessedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Equal(0, batch.FailedCount);
        Assert.Equal(1, await factory.CountInvoicesAsync(tenant.OrganizationId));
        Assert.Equal(1, await factory.CountFingerprintsAsync(tenant.OrganizationId));
        var results = await factory.GetResultsAsync(batch.ImportBatchId);
        var rejected = Assert.Single(results, x => x.OperationId == "inactive-op");
        Assert.Equal(ImportResultStatus.Rejected, rejected.Status);
        Assert.Equal("customer_inactive", rejected.ErrorCode);
        Assert.Contains(rejected.ErrorDetails!, x => x.Code == "customer_inactive" && x.Field == "Codigo_Cliente");
        Assert.Single(results, x => x.OperationId == "active-op" && x.Status == ImportResultStatus.Processed);
    }

    [Fact]
    public async Task XlsxIsProcessedAndUnknownOrganizationFieldIsRejectedWithoutCreatingBatch()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("xlsx@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);

        using var request = await CreateUploadRequestAsync(client, cookies,
            CreateXlsx([Headers.Split(';'), Row("xlsx-op").Split(';')]), "invoices.xlsx", tenant.RuleVersionId);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(body);
        Assert.Equal(1, body.ProcessedCount);
        Assert.Equal(1, await factory.CountInvoicesAsync(tenant.OrganizationId));

        var before = await factory.CountBatchesAsync(tenant.OrganizationId);
        using var tampered = await CreateUploadRequestAsync(client, cookies, Csv(Row("forged")), "b.csv",
            tenant.RuleVersionId, organizationId: Guid.NewGuid());
        using var tamperedResponse = await client.SendAsync(tampered);
        Assert.Equal(HttpStatusCode.BadRequest, tamperedResponse.StatusCode);
        Assert.Equal(before, await factory.CountBatchesAsync(tenant.OrganizationId));
        using var forgedActor = await CreateUploadRequestAsync(client, cookies,
            Csv(Row("forged-actor")), "actor.csv", tenant.RuleVersionId);
        ((MultipartFormDataContent)forgedActor.Content!).Add(new StringContent(Guid.NewGuid().ToString()), "InitiatedByUserId");
        using var forgedActorResponse = await client.SendAsync(forgedActor);
        Assert.Equal(HttpStatusCode.BadRequest, forgedActorResponse.StatusCode);
        Assert.Equal(before, await factory.CountBatchesAsync(tenant.OrganizationId));
    }

    [Fact]
    public async Task PartialValidationAndDuplicateOutcomesHaveSeparateCounters()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("partial@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);

        using var partialRequest = await CreateUploadRequestAsync(client, cookies,
            Csv(Row("good-1", description: "Servicio 1"),
                Row("good-2", description: "Servicio 2"),
                Row("good-3", description: "Servicio 3"),
                Row("bad", customer: "missing")), "partial.csv", tenant.RuleVersionId);
        using var partialResponse = await client.SendAsync(partialRequest);
        Assert.Equal(HttpStatusCode.OK, partialResponse.StatusCode);
        var partial = await partialResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(partial);
        Assert.Equal("CompletedWithErrors", partial.Status);
        Assert.Equal(4, partial.TotalOperations);
        Assert.Equal(3, partial.ProcessedCount);
        Assert.Equal(1, partial.RejectedCount);
        Assert.Equal(0, partial.DuplicateCount);
        Assert.Equal(0, partial.FailedCount);
        Assert.Single(partial.Issues);
        Assert.Equal("bad", partial.Issues[0].OperationId);
        Assert.Equal(3, await factory.CountInvoicesAsync(tenant.OrganizationId));

        var persistedBatch = await factory.GetBatchAsync(partial.ImportBatchId);
        Assert.NotNull(persistedBatch);
        Assert.Equal(4, persistedBatch.DetectedCount);
        Assert.Equal(3, persistedBatch.ProcessedCount);
        Assert.Equal(3, persistedBatch.DraftCreatedCount);
        Assert.Equal(1, persistedBatch.RejectedCount);
        Assert.Equal(0, persistedBatch.DuplicateCount);
        Assert.Equal(0, persistedBatch.FailedCount);
        var persistedResults = await factory.GetResultsAsync(partial.ImportBatchId);
        Assert.Equal(4, persistedResults.Length);
        Assert.Equal(3, persistedResults.Count(x => x.Status == ImportResultStatus.Processed));
        Assert.Equal(1, persistedResults.Count(x => x.Status == ImportResultStatus.Rejected));
        Assert.Equal(persistedBatch.ProcessedCount,
            persistedResults.Count(x => x.Status == ImportResultStatus.Processed));
        Assert.All(persistedResults.Where(x => x.Status == ImportResultStatus.Processed),
            x => Assert.Null(x.ErrorDetails));
        var persistedRejected = Assert.Single(persistedResults, x => x.Status == ImportResultStatus.Rejected);
        Assert.Equal("customer_not_found", persistedRejected.ErrorCode);
        Assert.NotNull(persistedRejected.ErrorMessage);
        Assert.Collection(persistedRejected.ErrorDetails!,
            error =>
            {
                Assert.Equal("customer_not_found", error.Code);
                Assert.Equal(5, error.RowNumber);
                Assert.Equal("Codigo_Cliente", error.Field);
            });

        using (var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports"))
        {
            AddCookies(listRequest, cookies);
            using var listResponse = await client.SendAsync(listRequest);
            Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
            var page = await listResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
            Assert.NotNull(page);
            var listed = Assert.Single(page.Items, x => x.Id == partial.ImportBatchId);
            Assert.Equal(4, listed.TotalOperations);
            Assert.Equal(3, listed.ProcessedCount);
            Assert.Equal(1, listed.RejectedCount);
        }
        using (var detailRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/imports/{partial.ImportBatchId}"))
        {
            AddCookies(detailRequest, cookies);
            using var detailResponse = await client.SendAsync(detailRequest);
            Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
            var detail = await detailResponse.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>();
            Assert.NotNull(detail);
            Assert.Equal(4, detail.TotalOperations);
            Assert.Equal(3, detail.ProcessedCount);
            Assert.Equal(3, detail.DraftCreatedCount);
            Assert.Equal(1, detail.RejectedCount);
            Assert.Equal(0, detail.DuplicateCount);
            Assert.Equal(0, detail.FailedCount);
            Assert.Equal(4, detail.Results.Count);
            Assert.Equal(3, detail.Results.Count(x => x.Status == nameof(ImportResultStatus.Processed)));
            Assert.Equal(1, detail.Results.Count(x => x.Status == nameof(ImportResultStatus.Rejected)));
            var detailErrors = Assert.Single(detail.Results, x => x.Status == nameof(ImportResultStatus.Rejected));
            Assert.Equal("customer_not_found", Assert.Single(detailErrors.ErrorCodes));
            Assert.NotEmpty(Assert.Single(detailErrors.Messages));
            Assert.Equal("customer_not_found", Assert.Single(detailErrors.ErrorDetails!).Code);
        }

        using var duplicateRequest = await CreateUploadRequestAsync(client, cookies,
            Csv(Row("different-operation", description: "Servicio 1")), "again.csv", tenant.RuleVersionId);
        using var duplicateResponse = await client.SendAsync(duplicateRequest);
        Assert.Equal(HttpStatusCode.OK, duplicateResponse.StatusCode);
        var duplicate = await duplicateResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(duplicate);
        Assert.Equal(1, duplicate.DuplicateCount);
        Assert.Equal(0, duplicate.ProcessedCount);
        Assert.Equal(0, duplicate.RejectedCount);
        Assert.Equal(0, duplicate.FailedCount);
        Assert.Equal(3, await factory.CountInvoicesAsync(tenant.OrganizationId));
        var duplicateBatch = await factory.GetBatchAsync(duplicate.ImportBatchId);
        Assert.NotNull(duplicateBatch);
        Assert.Equal(1, duplicateBatch.DetectedCount);
        Assert.Equal(0, duplicateBatch.ProcessedCount);
        Assert.Equal(1, duplicateBatch.DuplicateCount);
        var duplicateResult = Assert.Single(await factory.GetResultsAsync(duplicate.ImportBatchId));
        Assert.Equal(ImportResultStatus.Duplicate, duplicateResult.Status);
        Assert.Null(duplicateResult.ErrorDetails);
    }

    [Fact]
    public async Task ValidationErrorDetailsPreserveAllIssuesOrderAndOptionalLocations()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("error-details@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);

        static string ValidationRow(string operation, string description, string quantity, string price)
            => string.Join(';', operation, "2026-11-07", "CLI-1", "", description,
                quantity, price, "", "", "VAT21", "", "");

        using var request = await CreateUploadRequestAsync(client, cookies,
            Csv(ValidationRow("multi-error", "cantidad cero", "0", "10"),
                ValidationRow("multi-error", "precio negativo", "1", "-5")),
            "multiple-errors.csv", tenant.RuleVersionId);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var outcome = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(outcome);
        Assert.Equal(1, outcome.RejectedCount);
        Assert.Equal(0, outcome.ProcessedCount);
        var postIssue = Assert.Single(outcome.Issues);
        Assert.Equal("quantity_zero", postIssue.Code);
        Assert.Contains("quantity_zero; negative_unit_price", postIssue.Message);

        var rejected = Assert.Single(await factory.GetResultsAsync(outcome.ImportBatchId));
        Assert.Equal(ImportResultStatus.Rejected, rejected.Status);
        Assert.Equal("quantity_zero", rejected.ErrorCode);
        Assert.Equal("quantity_zero; negative_unit_price", rejected.ErrorMessage);
        Assert.Collection(rejected.ErrorDetails!,
            error =>
            {
                Assert.Equal("quantity_zero", error.Code);
                Assert.Equal("La cantidad no puede ser cero.", error.Message);
                Assert.Equal(2, error.RowNumber);
                Assert.Equal("Cantidad", error.Field);
            },
            error =>
            {
                Assert.Equal("negative_unit_price", error.Code);
                Assert.Equal("El precio unitario no puede ser negativo.", error.Message);
                Assert.Equal(3, error.RowNumber);
                Assert.Equal("Precio_Unitario", error.Field);
            });

        using (var detailRequest = new HttpRequestMessage(HttpMethod.Get,
                   $"/api/imports/{outcome.ImportBatchId}"))
        {
            AddCookies(detailRequest, cookies);
            using var detailResponse = await client.SendAsync(detailRequest);
            Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
            var detail = await detailResponse.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>();
            Assert.NotNull(detail);
            var detailResult = Assert.Single(detail.Results);
            Assert.Equal(rejected.ErrorDetails, detailResult.ErrorDetails);
            Assert.Equal(rejected.ErrorCode, Assert.Single(detailResult.ErrorCodes));
            Assert.Equal(rejected.ErrorMessage, Assert.Single(detailResult.Messages));
        }

        using var missingVersionRequest = await CreateUploadRequestAsync(client, cookies,
            Csv(Row("missing-version")), "missing-version.csv", Guid.NewGuid());
        using var missingVersionResponse = await client.SendAsync(missingVersionRequest);
        Assert.Equal(HttpStatusCode.OK, missingVersionResponse.StatusCode);
        var missingVersionOutcome = await missingVersionResponse.Content.ReadFromJsonAsync<ImportBatchResponse>();
        Assert.NotNull(missingVersionOutcome);
        var missingVersionResult = Assert.Single(await factory.GetResultsAsync(missingVersionOutcome.ImportBatchId));
        var missingVersionError = Assert.Single(missingVersionResult.ErrorDetails!);
        Assert.Equal("billing_rules_version_not_found", missingVersionError.Code);
        Assert.Null(missingVersionError.RowNumber);
        Assert.Null(missingVersionError.Field);
    }

    [Fact]
    public async Task StructuralErrorsAndUnsupportedFormatAreRecordedWithCorrectHttpCodes()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("structural@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);

        var cases = new (byte[] Bytes, string Name, HttpStatusCode Status, string ErrorCode)[]
        {
            ([], "empty.csv", HttpStatusCode.BadRequest, "empty_file"),
            (Encoding.UTF8.GetBytes(Headers + "\n\"broken"), "broken.csv", HttpStatusCode.BadRequest, "malformed_csv"),
            ([1, 2, 3, 4], "corrupt.xlsx", HttpStatusCode.BadRequest, "corrupt_xlsx"),
            (Csv(Row("op")), "unsupported.txt", HttpStatusCode.UnsupportedMediaType, "unsupported_format")
        };
        foreach (var item in cases)
        {
            using var request = await CreateUploadRequestAsync(client, cookies, item.Bytes, item.Name, tenant.RuleVersionId);
            using var response = await client.SendAsync(request);
            Assert.Equal(item.Status, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(body);
            Assert.Equal(item.ErrorCode, body.ErrorCode);
            Assert.True(body.IsComplete);
        }
        Assert.Equal(cases.Length, await factory.CountBatchesAsync(tenant.OrganizationId));
    }

    [Fact]
    public async Task MissingFileAndWrongContentTypeReturn400And415()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("request@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);

        var csrf = await GetAntiforgeryAsync(client, cookies);
        using var missing = new HttpRequestMessage(HttpMethod.Post, "/api/imports")
        {
            Content = FormContent(tenant.RuleVersionId.ToString(), null, null)
        };
        AddCsrf(missing, csrf);
        using var missingResponse = await client.SendAsync(missing);
        Assert.Equal(HttpStatusCode.BadRequest, missingResponse.StatusCode);

        using var wrongContentType = new HttpRequestMessage(HttpMethod.Post, "/api/imports")
        {
            Content = new StringContent("not multipart", Encoding.UTF8, "application/json")
        };
        AddCsrf(wrongContentType, csrf);
        using var wrongResponse = await client.SendAsync(wrongContentType);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongResponse.StatusCode);
    }

    [Fact]
    public async Task OverLimitFileReturns413AndDoesNotExposeParserDetails()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("limit@example.test", grantImport: true);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);
        var tooLarge = new byte[checked((int)InvoiceImportFileReader.MaximumFileBytes + 1)];
        using var request = await CreateUploadRequestAsync(client, cookies, tooLarge, "large.csv", tenant.RuleVersionId);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.DoesNotContain("System.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProcessingAndTechnicalOutcomeAreNotMisrepresentedAsSuccessfulCompletion()
    {
        var pending = new FixedOutcomeOrchestrator(new ImportBatchOutcome(Guid.NewGuid(), ImportBatchStatus.Processing,
            3, 1, 0, 0, 0, null, []));
        await using (var factory = new ImportsApiFactory(_ => pending))
        {
            var tenant = await factory.CreateTenantAsync("processing@example.test", grantImport: true, seedFiscal: false);
            using var client = CreateClient(factory);
            var cookies = await SignInAsync(client, tenant.Email);
            using var request = await CreateUploadRequestAsync(client, cookies, Csv(Row("op")), "a.csv", tenant.RuleVersionId);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(body);
            Assert.Equal("Processing", body.Status);
            Assert.False(body.IsComplete);
            Assert.Equal(3, body.TotalOperations);
            Assert.Equal(1, body.ProcessedCount);
            Assert.Equal(0, body.RejectedCount);
            Assert.Equal(0, body.DuplicateCount);
            Assert.Equal(0, body.FailedCount);
        }

        var partialFailure = new FixedOutcomeOrchestrator(new ImportBatchOutcome(Guid.NewGuid(), ImportBatchStatus.CompletedWithErrors,
            1, 0, 0, 0, 1, null,
            [new ImportBatchIssue("op-technical", ImportResultStatus.Failed, "processing_failed", "Error técnico", [2])]));
        await using (var factory = new ImportsApiFactory(_ => partialFailure))
        {
            var tenant = await factory.CreateTenantAsync("failure@example.test", grantImport: true, seedFiscal: false);
            using var client = CreateClient(factory);
            var cookies = await SignInAsync(client, tenant.Email);
            using var request = await CreateUploadRequestAsync(client, cookies, Csv(Row("op")), "a.csv", tenant.RuleVersionId);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<ImportBatchResponse>();
            Assert.NotNull(body);
            Assert.Equal(1, body.TotalOperations);
            Assert.Equal(0, body.ProcessedCount);
            Assert.Equal(0, body.RejectedCount);
            Assert.Equal(0, body.DuplicateCount);
            Assert.Equal(1, body.FailedCount);
            Assert.Equal("Failed", body.Issues.Single().Status);
            Assert.True(body.IsComplete);
        }
    }

    [Fact]
    public async Task OrchestratorRechecksPermissionAndReceivesNoRequestWideTransaction()
    {
        var probe = new PermissionRevokingState();
        await using var factory = new ImportsApiFactory(sp => new PermissionRevokingOrchestrator(
            sp.GetRequiredService<IOrganizationUnitOfWorkRunner>(),
            sp.GetRequiredService<ICurrentOrganizationAccess>(),
            sp.GetRequiredService<ApplicationDbContext>(), probe));
        var tenant = await factory.CreateTenantAsync("revoke@example.test", grantImport: true, seedFiscal: false);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);
        using var request = await CreateUploadRequestAsync(client, cookies, Csv(Row("op")), "a.csv", tenant.RuleVersionId);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(probe.SawRequestTransactionReleased);
        Assert.True(probe.SawSeparateUnitOfWorkContext);
        Assert.True(probe.PermissionWasRechecked);
    }

    [Fact]
    public async Task HistoryListIsAvailableWithoutImportPermissionAndPagesTenantBatchesByDate()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("history@example.test", grantImport: false, seedFiscal: false);
        var otherTenant = await factory.CreateTenantAsync("other-history@example.test", grantImport: false, seedFiscal: false);
        var now = DateTimeOffset.Parse("2026-11-07T12:00:00Z");
        var older = await factory.SeedBatchAsync(tenant, now.AddDays(-2), ImportBatchStatus.Completed,
            detected: 4, processed: 2, rejected: 1, duplicates: 1, failed: 0);
        var sameDateLowerId = await factory.SeedBatchAsync(tenant, now, ImportBatchStatus.Processing,
            detected: 3, processed: 1, rejected: 0, duplicates: 0, failed: 0, id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var newest = await factory.SeedBatchAsync(tenant, now, ImportBatchStatus.StructuralRejected,
            detected: 0, processed: 0, rejected: 0, duplicates: 0, failed: 0, id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        await factory.SeedBatchAsync(otherTenant, now.AddDays(1), ImportBatchStatus.Completed,
            detected: 1, processed: 1, rejected: 0, duplicates: 0, failed: 0);

        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);
        using var firstPageRequest = new HttpRequestMessage(HttpMethod.Get,
            $"/api/imports?page=1&pageSize=2&organizationId={otherTenant.OrganizationId}");
        AddCookies(firstPageRequest, cookies);
        using var firstPageResponse = await client.SendAsync(firstPageRequest);

        Assert.Equal(HttpStatusCode.OK, firstPageResponse.StatusCode);
        var firstPage = await firstPageResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
        Assert.NotNull(firstPage);
        Assert.Equal(1, firstPage.Page);
        Assert.Equal(2, firstPage.PageSize);
        Assert.Equal(3, firstPage.TotalCount);
        Assert.Equal(2, firstPage.TotalPages);
        Assert.Equal(new[] { newest, sameDateLowerId }, firstPage.Items.Select(x => x.Id));
        Assert.Equal("history@example.test", firstPage.Items[0].InitiatedBy);
        Assert.Equal("StructuralRejected", firstPage.Items[0].Status);
        Assert.Equal(3, firstPage.Items[1].TotalOperations);

        using var secondPageRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports?page=2&pageSize=2");
        AddCookies(secondPageRequest, cookies);
        using var secondPageResponse = await client.SendAsync(secondPageRequest);
        var secondPage = await secondPageResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
        Assert.NotNull(secondPage);
        Assert.Equal(new[] { older }, secondPage.Items.Select(x => x.Id));
        Assert.Equal(2, secondPage.Items[0].ProcessedCount);
        Assert.Equal(1, secondPage.Items[0].RejectedCount);
        Assert.Equal(1, secondPage.Items[0].DuplicateCount);
        Assert.Equal(0, secondPage.Items[0].FailedCount);

        using var maxPageRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports?pageSize=10000");
        AddCookies(maxPageRequest, cookies);
        using var maxPageResponse = await client.SendAsync(maxPageRequest);
        var maxPage = await maxPageResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
        Assert.NotNull(maxPage);
        Assert.Equal(100, maxPage.PageSize);
        Assert.Equal(3, maxPage.Items.Count);
    }

    [Fact]
    public async Task HistoryListReturnsEmptyPageAndRejectsAnonymousOrInvalidPage()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("empty-history@example.test", grantImport: false, seedFiscal: false);
        using var client = CreateClient(factory);

        using var anonymous = await client.GetAsync("/api/imports");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var cookies = await SignInAsync(client, tenant.Email);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/imports");
        AddCookies(request, cookies);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
        Assert.NotNull(page);
        Assert.Empty(page.Items);
        Assert.Equal(1, page.Page);
        Assert.Equal(20, page.PageSize);
        Assert.Equal(0, page.TotalCount);
        Assert.Equal(0, page.TotalPages);

        using var invalidPage = new HttpRequestMessage(HttpMethod.Get, "/api/imports?page=0");
        AddCookies(invalidPage, cookies);
        using var invalidResponse = await client.SendAsync(invalidPage);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
    }

    [Fact]
    public async Task HistoryDetailReturnsOwnResultsInSourceOrderAndHidesForeignBatch()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("detail-history@example.test", grantImport: false);
        var otherTenant = await factory.CreateTenantAsync("foreign-history@example.test", grantImport: false);
        var receivedAt = DateTimeOffset.Parse("2026-11-07T10:00:00Z");
        var batchId = await factory.SeedBatchAsync(tenant, receivedAt, ImportBatchStatus.CompletedWithErrors,
            detected: 4, processed: 1, rejected: 1, duplicates: 1, failed: 1);
        var invoiceId = await factory.SeedInvoiceAsync(tenant, InvoiceStatus.Draft);
        await factory.SeedInvoiceAsync(tenant, InvoiceStatus.Issued);
        await factory.SeedInvoiceAsync(otherTenant, InvoiceStatus.Issued);
        await factory.SeedResultAsync(tenant, batchId, "processed-op", ImportResultStatus.Processed,
            [7], receivedAt.AddSeconds(1), invoiceId: invoiceId);
        await factory.SeedResultAsync(tenant, batchId, "rejected-op", ImportResultStatus.Rejected,
            [3, 4], receivedAt.AddSeconds(2), errorCode: "customer_not_found", errorMessage: "No existe el cliente.");
        await factory.SeedResultAsync(tenant, batchId, "duplicate-op", ImportResultStatus.Duplicate,
            [9], receivedAt.AddSeconds(3));
        await factory.SeedResultAsync(tenant, batchId, "failed-op", ImportResultStatus.Failed,
            [2], receivedAt.AddSeconds(4), errorCode: "processing_failed", errorMessage: "Error técnico.");
        var foreignBatch = await factory.SeedBatchAsync(otherTenant, receivedAt, ImportBatchStatus.Completed,
            detected: 0, processed: 0, rejected: 0, duplicates: 0, failed: 0);

        using var client = CreateClient(factory);
        using var anonymousDetail = await client.GetAsync($"/api/imports/{batchId}");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousDetail.StatusCode);
        var cookies = await SignInAsync(client, tenant.Email);
        using var ownRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/imports/{batchId}");
        AddCookies(ownRequest, cookies);
        using var ownResponse = await client.SendAsync(ownRequest);

        Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
        var detail = await ownResponse.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>();
        Assert.NotNull(detail);
        Assert.Equal(batchId, detail.Id);
        Assert.Equal("detail-history@example.test", detail.InitiatedBy);
        Assert.Equal(4, detail.TotalOperations);
        Assert.Equal(1, detail.ProcessedCount);
        Assert.Equal(1, detail.DraftCreatedCount);
        Assert.Equal(0, detail.EmittedCount);
        Assert.Equal(1, detail.RejectedCount);
        Assert.Equal(1, detail.DuplicateCount);
        Assert.Equal(1, detail.FailedCount);
        Assert.Equal(new[] { "failed-op", "rejected-op", "processed-op", "duplicate-op" },
            detail.Results.Select(x => x.OperationId));
        var processed = detail.Results.Single(x => x.OperationId == "processed-op");
        Assert.Equal(invoiceId, processed.InvoiceId);
        Assert.Equal(new[] { 7 }, processed.SourceRows);
        var rejected = detail.Results.Single(x => x.OperationId == "rejected-op");
        Assert.Equal("customer_not_found", Assert.Single(rejected.ErrorCodes));
        Assert.Equal("No existe el cliente.", Assert.Single(rejected.Messages));
        Assert.Null(rejected.AffectedFields);

        await factory.SetInvoiceStatusAsync(tenant.OrganizationId, invoiceId, InvoiceStatus.Issued);
        using var updatedDetailRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/imports/{batchId}");
        AddCookies(updatedDetailRequest, cookies);
        using var updatedDetailResponse = await client.SendAsync(updatedDetailRequest);
        Assert.Equal(HttpStatusCode.OK, updatedDetailResponse.StatusCode);
        var updatedDetail = await updatedDetailResponse.Content.ReadFromJsonAsync<ImportBatchHistoryDetail>();
        Assert.NotNull(updatedDetail);
        Assert.Equal(1, updatedDetail.EmittedCount);
        Assert.Equal(1, updatedDetail.ProcessedCount);

        using var updatedListRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports?page=1&pageSize=20");
        AddCookies(updatedListRequest, cookies);
        using var updatedListResponse = await client.SendAsync(updatedListRequest);
        Assert.Equal(HttpStatusCode.OK, updatedListResponse.StatusCode);
        var updatedList = await updatedListResponse.Content.ReadFromJsonAsync<ImportBatchHistoryPage>();
        Assert.NotNull(updatedList);
        var updatedItem = Assert.Single(updatedList.Items);
        Assert.Equal(1, updatedItem.EmittedCount);
        Assert.Equal(1, updatedItem.ProcessedCount);

        using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/imports/{foreignBatch}");
        AddCookies(foreignRequest, cookies);
        using var foreignResponse = await client.SendAsync(foreignRequest);
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        using var missingRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/imports/{Guid.NewGuid()}");
        AddCookies(missingRequest, cookies);
        using var missingResponse = await client.SendAsync(missingRequest);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
    }

    [Fact]
    public async Task HistoryReturns401ForAuthenticatedUserWithoutActiveMembership()
    {
        await using var factory = new ImportsApiFactory();
        var tenant = await factory.CreateTenantAsync("inactive-history@example.test", grantImport: false, seedFiscal: false);
        using var client = CreateClient(factory);
        var cookies = await SignInAsync(client, tenant.Email);
        await factory.SetMembershipActiveAsync(tenant.MembershipId, false);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/imports");
        AddCookies(request, cookies);
        using var response = await client.SendAsync(request);

        // El middleware de organización existente responde con 401 en todas las rutas protegidas
        // si el usuario autenticado no tiene una membresía activa; los endpoints del historial mantienen ese comportamiento.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ImportFiscalVersionOptionsRequireImportPermissionAndAreTenantScoped()
    {
        await using var factory = new ImportsApiFactory();
        var importer = await factory.CreateTenantAsync("version-reader@example.test", grantImport: true);
        var otherImporter = await factory.CreateTenantAsync("other-version-reader@example.test", grantImport: true);
        var noPermission = await factory.CreateTenantAsync("no-version-reader@example.test", grantImport: false, seedFiscal: false);
        using var client = CreateClient(factory);

        var importerCookies = await SignInAsync(client, importer.Email);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"/api/imports/fiscal-rule-versions?organizationId={otherImporter.OrganizationId}");
        AddCookies(request, importerCookies);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var options = await response.Content.ReadFromJsonAsync<ImportBillingRuleVersionOption[]>();
        Assert.NotNull(options);
        var option = Assert.Single(options);
        Assert.Equal(importer.RuleVersionId, option.BillingRuleVersionId);
        Assert.Equal(1, option.VersionNumber);
        Assert.False(option.IsLocked);

        var deniedCookies = await SignInAsync(client, noPermission.Email);
        using var deniedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports/fiscal-rule-versions");
        AddCookies(deniedRequest, deniedCookies);
        using var deniedResponse = await client.SendAsync(deniedRequest);
        Assert.Equal(HttpStatusCode.Forbidden, deniedResponse.StatusCode);

        using var anonymousRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports/fiscal-rule-versions");
        using var anonymousResponse = await client.SendAsync(anonymousRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        await factory.SetMembershipActiveAsync(importer.MembershipId, false);
        using var inactiveRequest = new HttpRequestMessage(HttpMethod.Get, "/api/imports/fiscal-rule-versions");
        AddCookies(inactiveRequest, importerCookies);
        using var inactiveResponse = await client.SendAsync(inactiveRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveResponse.StatusCode);
    }

    private static byte[] Csv(params string[] rows)
        => Encoding.UTF8.GetBytes(Headers + "\n" + string.Join('\n', rows));

    private static string Row(string operation, string customer = "CLI-1", string description = "Servicio")
        => string.Join(';', operation, "2026-11-07", customer, "", description, "1", "10", "", "", "VAT21", "", "");

    private static byte[] CreateXlsx(IReadOnlyList<string[]> rows)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(archive, "xl/workbook.xml", "<?xml version=\"1.0\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Facturas\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            AddEntry(archive, "xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            var sheet = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            for (var r = 0; r < rows.Count; r++)
            {
                sheet.Append($"<row r=\"{r + 1}\">");
                for (var c = 0; c < rows[r].Length; c++)
                    sheet.Append($"<c r=\"{ExcelColumn(c + 1)}{r + 1}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(rows[r][c])}</t></is></c>");
                sheet.Append("</row>");
            }
            sheet.Append("</sheetData></worksheet>");
            AddEntry(archive, "xl/worksheets/sheet1.xml", sheet.ToString());
        }
        return output.ToArray();
    }

    private static void AddEntry(ZipArchive archive, string name, string value)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(value);
    }

    private static string ExcelColumn(int value)
    {
        var output = string.Empty;
        while (value > 0) { value--; output = (char)('A' + value % 26) + output; value /= 26; }
        return output;
    }

    private static HttpClient CreateClient(ImportsApiFactory factory)
        => factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false
        });

    private static async Task<Dictionary<string, string>> SignInAsync(HttpClient client, string email)
    {
        var csrf = await GetAntiforgeryAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = JsonContent.Create(new { UserName = email, Password = TestPassword })
        };
        AddCsrf(request, csrf);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return MergeCookies(csrf.Cookies, ReadCookies(response));
    }

    private static async Task<HttpRequestMessage> CreateUploadRequestAsync(HttpClient client,
        IReadOnlyDictionary<string, string> cookies, byte[]? file, string fileName, Guid versionId,
        Guid? organizationId = null)
    {
        var csrf = await GetAntiforgeryAsync(client, cookies);
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(versionId.ToString()), "BillingRuleVersionId");
        if (organizationId is { } org) content.Add(new StringContent(org.ToString()), "OrganizationId");
        if (file is not null)
        {
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(part, "file", fileName);
        }
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/imports") { Content = content };
        AddCsrf(request, csrf);
        return request;
    }

    private static MultipartFormDataContent FormContent(string versionId, byte[]? file, string? fileName)
    {
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(versionId), "BillingRuleVersionId");
        if (file is not null) content.Add(new ByteArrayContent(file), "file", fileName ?? "file.csv");
        return content;
    }

    private static async Task<AntiforgeryData> GetAntiforgeryAsync(HttpClient client,
        IReadOnlyDictionary<string, string>? cookies = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/account/antiforgery");
        if (cookies is not null) AddCookies(request, cookies);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<AntiforgeryTokenResponse>();
        Assert.NotNull(result);
        return new AntiforgeryData(result.RequestToken, MergeCookies(cookies ?? new Dictionary<string, string>(), ReadCookies(response)));
    }

    private static void AddCsrf(HttpRequestMessage request, AntiforgeryData csrf)
    {
        request.Headers.Add("X-CSRF-TOKEN", csrf.Token);
        AddCookies(request, csrf.Cookies);
    }

    private static void AddCookies(HttpRequestMessage request, IReadOnlyDictionary<string, string> cookies)
    {
        if (cookies.Count != 0) request.Headers.Add("Cookie", string.Join("; ", cookies.Select(x => $"{x.Key}={x.Value}")));
    }

    private static Dictionary<string, string> ReadCookies(HttpResponseMessage response)
        => response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Select(x => x.Split(';', 2)[0]).Select(x => x.Split('=', 2))
                .Where(x => x.Length == 2).ToDictionary(x => x[0], x => x[1], StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

    private static Dictionary<string, string> MergeCookies(params IReadOnlyDictionary<string, string>[] sets)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var set in sets) foreach (var (key, value) in set) merged[key] = value;
        return merged;
    }

    private sealed record AntiforgeryData(string Token, Dictionary<string, string> Cookies);

    private sealed class FixedOutcomeOrchestrator(ImportBatchOutcome outcome) : IInvoiceImportOrchestrator
    {
        public Task<ImportBatchOutcome> ProcessAsync(Stream file, string fileName, string extension,
            Guid billingRuleVersionId, CancellationToken cancellationToken = default)
            => Task.FromResult(outcome);
    }

    private sealed class PermissionRevokingState
    {
        public bool SawRequestTransactionReleased { get; private set; }
        public bool SawSeparateUnitOfWorkContext { get; private set; }
        public bool PermissionWasRechecked { get; private set; }
        public void SetRequestTransactionReleased(bool value) => SawRequestTransactionReleased = value;
        public void SetSeparateUnitOfWorkContext(bool value) => SawSeparateUnitOfWorkContext = value;
        public void SetPermissionWasRechecked() => PermissionWasRechecked = true;
    }

    private sealed class PermissionRevokingOrchestrator(IOrganizationUnitOfWorkRunner runner,
        ICurrentOrganizationAccess access, ApplicationDbContext requestDb, PermissionRevokingState state) : IInvoiceImportOrchestrator
    {

        public async Task<ImportBatchOutcome> ProcessAsync(Stream file, string fileName, string extension,
            Guid billingRuleVersionId, CancellationToken cancellationToken = default)
        {
            state.SetRequestTransactionReleased(requestDb.Database.CurrentTransaction is null);
            await runner.ExecuteAsync(OrganizationPermission.ImportInvoices, async (_, db, ct) =>
            {
                state.SetSeparateUnitOfWorkContext(!ReferenceEquals(requestDb, db));
                var grant = await db.OrganizationPermissionGrants.SingleAsync(x => x.OrganizationId == access.OrganizationId
                    && x.OrganizationMembershipId == access.MembershipId && x.Permission == nameof(OrganizationPermission.ImportInvoices), ct);
                db.OrganizationPermissionGrants.Remove(grant);
                return true;
            }, cancellationToken);

            try
            {
                await runner.ExecuteAsync(OrganizationPermission.ImportInvoices, (_, _, _) => Task.FromResult(true), cancellationToken);
            }
            catch (UnauthorizedAccessException) { state.SetPermissionWasRechecked(); throw; }
            return new(Guid.NewGuid(), ImportBatchStatus.Completed, 0, 0, 0, 0, 0);
        }
    }

    private sealed record TestTenant(string Email, Guid UserId, Guid OrganizationId,
        Guid MembershipId, Guid RuleVersionId);

    private sealed class ImportsApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _databaseName = $"imports-api-{Guid.NewGuid():N}";
        private readonly Func<IServiceProvider, IInvoiceImportOrchestrator>? _orchestratorFactory;
        private readonly TestDatabaseConfigurationEnvironment _databaseConfiguration =
            TestDatabaseConfigurationEnvironment.Acquire();

        public ImportsApiFactory(Func<IServiceProvider, IInvoiceImportOrchestrator>? orchestratorFactory = null)
        {
            _orchestratorFactory = orchestratorFactory;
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
                services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(_databaseName)
                    .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
                services.RemoveAll<IRlsContextInitializer>();
                services.AddScoped<IRlsContextInitializer, NoOpRlsContextInitializer>();
                services.RemoveAll<IInvoiceImportOrchestrator>();
                if (_orchestratorFactory is null)
                    services.AddScoped<IInvoiceImportOrchestrator>(sp => sp.GetRequiredService<InvoiceImportOrchestrator>());
                else
                    services.AddScoped(_orchestratorFactory);
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            _databaseConfiguration.Dispose();
        }

        public async Task<TestTenant> CreateTenantAsync(string email, bool grantImport, bool seedFiscal = true)
        {
            using var scope = Services.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, IsActive = true };
            var create = await manager.CreateAsync(user, TestPassword);
            Assert.True(create.Succeeded, string.Join(",", create.Errors.Select(x => x.Code)));

            var organizationId = Guid.NewGuid();
            var membershipId = Guid.NewGuid();
            var ruleVersionId = Guid.NewGuid();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Organizations.Add(new Organization
            {
                Id = organizationId, BusinessName = "Empresa de pruebas", TaxId = "TEST-ORG",
                FiscalAddress = "Calle de pruebas 1", PostalCode = "28000", City = "Madrid",
                CountryCode = "ES", CreatedAt = DateTime.UtcNow, IsActive = true
            });
            db.OrganizationMemberships.Add(new OrganizationMembership
            {
                Id = membershipId, OrganizationId = organizationId, UserId = user.Id,
                Role = "Standard", CreatedAt = DateTime.UtcNow, IsActive = true
            });
            if (grantImport)
                db.OrganizationPermissionGrants.Add(new OrganizationPermissionGrant
                {
                    Id = Guid.NewGuid(), OrganizationId = organizationId,
                    OrganizationMembershipId = membershipId, Permission = nameof(OrganizationPermission.ImportInvoices)
                });
            if (seedFiscal)
            {
                db.Customers.Add(new Customer
                {
                    Id = Guid.NewGuid(), OrganizationId = organizationId, Code = "CLI-1", Name = "Cliente de pruebas",
                    TaxId = "X123", CountryCode = "ES"
                });
                var version = new BillingRuleVersion
                {
                    Id = ruleVersionId, OrganizationId = organizationId, VersionNumber = 1,
                    CreatedAt = DateTimeOffset.UtcNow, IsLocked = false
                };
                version.VatRules.Add(new VatRule
                {
                    Id = Guid.NewGuid(), OrganizationId = organizationId, BillingRuleVersionId = ruleVersionId,
                    Code = "VAT21", Description = "IVA 21 %", RatePercent = 21m, IsEnabled = true
                });
                db.BillingRuleVersions.Add(version);
            }
            await db.SaveChangesAsync();
            return new(email, user.Id, organizationId, membershipId, ruleVersionId);
        }

        public async Task SetMembershipActiveAsync(Guid membershipId, bool active)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var membership = await db.OrganizationMemberships.SingleAsync(x => x.Id == membershipId);
            membership.IsActive = active;
            await db.SaveChangesAsync();
        }

        public async Task SetCustomerActiveAsync(Guid organizationId, string code, bool active)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var customer = await db.Customers.SingleAsync(x => x.OrganizationId == organizationId && x.Code == code);
            customer.IsActive = active;
            await db.SaveChangesAsync();
        }

        public async Task AddCustomerAsync(Guid organizationId, string code)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Customers.Add(new Customer
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, Code = code,
                Name = "Cliente activo adicional", TaxId = $"NIF-{code}", IsActive = true
            });
            await db.SaveChangesAsync();
        }

        public async Task SetInvoiceStatusAsync(Guid organizationId, Guid invoiceId, InvoiceStatus status)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invoice = await db.Invoices.SingleAsync(x => x.OrganizationId == organizationId && x.Id == invoiceId);
            invoice.Status = status;
            await db.SaveChangesAsync();
        }

        public async Task<Guid> SeedBatchAsync(TestTenant tenant, DateTimeOffset receivedAt, ImportBatchStatus status,
            int detected, int processed, int rejected, int duplicates, int failed, Guid? id = null)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var batchId = id ?? Guid.NewGuid();
            db.ImportBatches.Add(new ImportBatch
            {
                Id = batchId,
                OrganizationId = tenant.OrganizationId,
                InitiatedByMembershipId = tenant.MembershipId,
                InitiatedByUserId = tenant.UserId,
                ReceivedAt = receivedAt,
                CompletedAt = status is ImportBatchStatus.Completed or ImportBatchStatus.CompletedWithErrors
                    or ImportBatchStatus.StructuralRejected or ImportBatchStatus.Failed ? receivedAt.AddMinutes(1) : null,
                FileName = "history.csv",
                FileFormat = "CSV",
                Status = status,
                DetectedCount = detected,
                ProcessedCount = processed,
                DraftCreatedCount = processed,
                RejectedCount = rejected,
                DuplicateCount = duplicates,
                FailedCount = failed
            });
            await db.SaveChangesAsync();
            return batchId;
        }

        public async Task<Guid> SeedInvoiceAsync(TestTenant tenant, InvoiceStatus status)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var customerId = await db.Customers.Where(x => x.OrganizationId == tenant.OrganizationId)
                .Select(x => x.Id).SingleAsync();
            var invoiceId = Guid.NewGuid();
            db.Invoices.Add(new Invoice
            {
                Id = invoiceId,
                OrganizationId = tenant.OrganizationId,
                CustomerId = customerId,
                BillingRuleVersionId = tenant.RuleVersionId,
                InvoiceDate = new DateOnly(2026, 11, 7),
                Status = status,
                DocumentType = InvoiceDocumentType.Ordinary,
                DocumentTypeSnapshot = status == InvoiceStatus.Issued ? "Ordinary" : null,
                Number = status == InvoiceStatus.Issued ? 1 : null,
                SeriesCodeSnapshot = status == InvoiceStatus.Issued ? "TEST" : null,
                IssuedAt = status == InvoiceStatus.Issued ? DateTimeOffset.UtcNow : null,
                IssuerBusinessName = "Empresa de pruebas",
                IssuerTaxId = "TEST-ORG",
                IssuerFiscalAddress = "Calle de pruebas 1",
                IssuerPostalCode = "28000",
                IssuerCity = "Madrid",
                IssuerCountryCode = "ES",
                CustomerCodeSnapshot = "CLI-1",
                CustomerNameSnapshot = "Cliente de pruebas",
                CustomerTaxIdSnapshot = "X123",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
            return invoiceId;
        }

        public async Task SeedResultAsync(TestTenant tenant, Guid batchId, string operationId,
            ImportResultStatus status, int[] sourceRows, DateTimeOffset createdAt,
            Guid? invoiceId = null, string? errorCode = null, string? errorMessage = null)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ImportResults.Add(new ImportResult
            {
                Id = Guid.NewGuid(),
                OrganizationId = tenant.OrganizationId,
                ImportBatchId = batchId,
                InvoiceId = invoiceId,
                OperationId = operationId,
                SourceRowsJson = JsonSerializer.Serialize(sourceRows),
                Status = status,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                CreatedAt = createdAt,
                UpdatedAt = createdAt
            });
            await db.SaveChangesAsync();
        }

        public async Task<ImportBatch?> GetBatchAsync(Guid id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ImportBatches.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id);
        }

        public async Task<ImportResult[]> GetResultsAsync(Guid batchId)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ImportResults.AsNoTracking()
                .Where(x => x.ImportBatchId == batchId).ToArrayAsync();
        }

        public async Task<int> CountBatchesAsync(Guid organizationId)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ImportBatches
                .CountAsync(x => x.OrganizationId == organizationId);
        }

        public async Task<int> CountInvoicesAsync(Guid organizationId)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Invoices
                .CountAsync(x => x.OrganizationId == organizationId);
        }

        public async Task<int> CountFingerprintsAsync(Guid organizationId)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ImportedInvoiceFingerprints
                .CountAsync(x => x.OrganizationId == organizationId);
        }

    }

    private sealed class NoOpRlsContextInitializer : IRlsContextInitializer
    {
        public Task SetUserIdAsync(Guid userId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetOrganizationIdAsync(Guid organizationId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
