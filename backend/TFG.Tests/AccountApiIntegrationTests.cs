using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TFG.Api.Authorization;
using TFG.Api.Controllers;
using TFG.Application.Authorization;
using TFG.Application.Customers;
using TFG.Application.Products;
using TFG.Application.BillingRules;
using TFG.Application.BillingSeries;
using TFG.Domain.Entities;
using TFG.Infrastructure.Identity;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

[CollectionDefinition("Account API integration", DisableParallelization = true)]
public sealed class AccountApiIntegrationCollection
{
}

[Collection("Account API integration")]
public sealed class AccountApiIntegrationTests
{
    private const string TestPassword = "Str0ng!Passw0rd";

    [Fact]
    public async Task CustomerApiCreatesListsUpdatesAndRejectsDuplicateTaxIdWithinOrganization()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Admin");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        var token = await GetAntiforgeryTokenAsync(client, cookies);

        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/customers")
        {
            Content = JsonContent.Create(new
            {
                Code = " cli-001 ", Name = " Cliente Uno ", TaxId = " x123 ",
                FiscalAddress = "Calle Uno", Email = "contacto@example.test"
            })
        };
        createRequest.Headers.Add("X-CSRF-TOKEN", token.RequestToken);
        AddCookies(createRequest, token.Cookies);
        using var createResponse = await client.SendAsync(createRequest);

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var customer = await createResponse.Content.ReadFromJsonAsync<CustomerView>();
        Assert.NotNull(customer);
        Assert.Equal("CLI-001", customer.Code);
        Assert.Equal("Cliente Uno", customer.Name);
        Assert.Equal("X123", customer.TaxId);

        using var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/customers");
        AddCookies(listRequest, cookies);
        using var listResponse = await client.SendAsync(listRequest);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var listed = await listResponse.Content.ReadFromJsonAsync<CustomerView[]>();
        Assert.NotNull(listed);
        Assert.Single(listed);

        var updateToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var updateRequest = new HttpRequestMessage(
            HttpMethod.Put, $"/api/customers/{customer.Id}")
        {
            Content = JsonContent.Create(new
            {
                Code = "CLI-001", Name = "Cliente actualizado", TaxId = "X123",
                FiscalAddress = (string?)null, Email = (string?)null
            })
        };
        updateRequest.Headers.Add("X-CSRF-TOKEN", updateToken.RequestToken);
        AddCookies(updateRequest, updateToken.Cookies);
        using var updateResponse = await client.SendAsync(updateRequest);
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = await updateResponse.Content.ReadFromJsonAsync<CustomerView>();
        Assert.NotNull(updated);
        Assert.Equal("Cliente actualizado", updated.Name);

        var duplicateToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var duplicateRequest = new HttpRequestMessage(HttpMethod.Post, "/api/customers")
        {
            Content = JsonContent.Create(new { Code = "CLI-002", Name = "Otro", TaxId = "x123" })
        };
        duplicateRequest.Headers.Add("X-CSRF-TOKEN", duplicateToken.RequestToken);
        AddCookies(duplicateRequest, duplicateToken.Cookies);
        using var duplicateResponse = await client.SendAsync(duplicateRequest);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
    }

    [Fact]
    public async Task CustomerStatusCanBeChangedWithoutDeletingOrReleasingUniqueValues()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Admin");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        var createToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/customers")
        {
            Content = JsonContent.Create(new { Code = "CLI-STATUS", Name = "Cliente", TaxId = "NIF-STATUS" })
        };
        createRequest.Headers.Add("X-CSRF-TOKEN", createToken.RequestToken);
        AddCookies(createRequest, createToken.Cookies);
        using var createResponse = await client.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<CustomerView>();
        Assert.NotNull(created);
        Assert.True(created.IsActive);

        var deactivateToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var deactivateRequest = new HttpRequestMessage(HttpMethod.Patch, $"/api/customers/{created.Id}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        deactivateRequest.Headers.Add("X-CSRF-TOKEN", deactivateToken.RequestToken);
        AddCookies(deactivateRequest, deactivateToken.Cookies);
        using var deactivateResponse = await client.SendAsync(deactivateRequest);
        Assert.Equal(HttpStatusCode.OK, deactivateResponse.StatusCode);
        var inactive = await deactivateResponse.Content.ReadFromJsonAsync<CustomerView>();
        Assert.NotNull(inactive);
        Assert.False(inactive.IsActive);

        using var missingCsrfRequest = new HttpRequestMessage(HttpMethod.Patch, $"/api/customers/{created.Id}/status")
        {
            Content = JsonContent.Create(new { isActive = true })
        };
        AddCookies(missingCsrfRequest, cookies);
        using var missingCsrfResponse = await client.SendAsync(missingCsrfRequest);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrfResponse.StatusCode);

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/customers/{created.Id}");
        AddCookies(getRequest, cookies);
        using var getResponse = await client.SendAsync(getRequest);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.False((await getResponse.Content.ReadFromJsonAsync<CustomerView>())!.IsActive);
        using var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/customers");
        AddCookies(listRequest, cookies);
        using var listResponse = await client.SendAsync(listRequest);
        Assert.Contains(await listResponse.Content.ReadFromJsonAsync<CustomerView[]>() ?? [], x => x.Id == created.Id && !x.IsActive);

        var duplicateCodeToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var duplicateCodeRequest = new HttpRequestMessage(HttpMethod.Post, "/api/customers")
        {
            Content = JsonContent.Create(new { Code = "CLI-STATUS", Name = "Otro", TaxId = "NIF-OTHER" })
        };
        duplicateCodeRequest.Headers.Add("X-CSRF-TOKEN", duplicateCodeToken.RequestToken);
        AddCookies(duplicateCodeRequest, duplicateCodeToken.Cookies);
        using var duplicateCodeResponse = await client.SendAsync(duplicateCodeRequest);
        Assert.Equal(HttpStatusCode.Conflict, duplicateCodeResponse.StatusCode);

        var duplicateTaxToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var duplicateTaxRequest = new HttpRequestMessage(HttpMethod.Post, "/api/customers")
        {
            Content = JsonContent.Create(new { Code = "CLI-OTHER", Name = "Otro", TaxId = "NIF-STATUS" })
        };
        duplicateTaxRequest.Headers.Add("X-CSRF-TOKEN", duplicateTaxToken.RequestToken);
        AddCookies(duplicateTaxRequest, duplicateTaxToken.Cookies);
        using var duplicateTaxResponse = await client.SendAsync(duplicateTaxRequest);
        Assert.Equal(HttpStatusCode.Conflict, duplicateTaxResponse.StatusCode);

        var reactivateToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var reactivateRequest = new HttpRequestMessage(HttpMethod.Patch, $"/api/customers/{created.Id}/status")
        {
            Content = JsonContent.Create(new { isActive = true })
        };
        reactivateRequest.Headers.Add("X-CSRF-TOKEN", reactivateToken.RequestToken);
        AddCookies(reactivateRequest, reactivateToken.Cookies);
        using var reactivateResponse = await client.SendAsync(reactivateRequest);
        Assert.Equal(HttpStatusCode.OK, reactivateResponse.StatusCode);
        Assert.True((await reactivateResponse.Content.ReadFromJsonAsync<CustomerView>())!.IsActive);
    }

    [Fact]
    public async Task CustomerStatusRequiresAuthentication()
    {
        await using var factory = new AccountApiFactory();
        using var client = CreateHttpsClient(factory);
        var token = await GetAntiforgeryTokenAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Patch,
            $"/api/customers/{Guid.NewGuid()}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        request.Headers.Add("X-CSRF-TOKEN", token.RequestToken);
        AddCookies(request, token.Cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ProductApiCreatesListsUpdatesAndRejectsDuplicateCode()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Admin");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        var token = await GetAntiforgeryTokenAsync(client, cookies);
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/products")
        {
            Content = JsonContent.Create(new { Code = " prod-001 ", Description = " Servicio de diseño ", IsEnabled = true, OrganizationId = Guid.NewGuid() })
        };
        createRequest.Headers.Add("X-CSRF-TOKEN", token.RequestToken);
        AddCookies(createRequest, token.Cookies);
        using var createResponse = await client.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var product = await createResponse.Content.ReadFromJsonAsync<ProductView>();
        Assert.NotNull(product);
        Assert.Equal("PROD-001", product.Code);
        Assert.Equal("Servicio de diseño", product.Description);
        Assert.True(product.IsEnabled);

        using var detailRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/products/{product.Id}");
        AddCookies(detailRequest, cookies);
        using var detailResponse = await client.SendAsync(detailRequest);
        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);

        using var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/products");
        AddCookies(listRequest, cookies);
        using var listResponse = await client.SendAsync(listRequest);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        Assert.Single(await listResponse.Content.ReadFromJsonAsync<ProductView[]>() ?? []);

        var updateToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var updateRequest = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{product.Id}")
        {
            Content = JsonContent.Create(new { product.Code, Description = "Servicio actualizado", IsEnabled = false })
        };
        updateRequest.Headers.Add("X-CSRF-TOKEN", updateToken.RequestToken);
        AddCookies(updateRequest, updateToken.Cookies);
        using var updateResponse = await client.SendAsync(updateRequest);
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = await updateResponse.Content.ReadFromJsonAsync<ProductView>();
        Assert.NotNull(updated);
        Assert.Equal("Servicio actualizado", updated.Description);
        Assert.False(updated.IsEnabled);

        var duplicateToken = await GetAntiforgeryTokenAsync(client, cookies);
        using var duplicateRequest = new HttpRequestMessage(HttpMethod.Post, "/api/products")
        {
            Content = JsonContent.Create(new { Code = "prod-001", Description = "Otro servicio", IsEnabled = true })
        };
        duplicateRequest.Headers.Add("X-CSRF-TOKEN", duplicateToken.RequestToken);
        AddCookies(duplicateRequest, duplicateToken.Cookies);
        using var duplicateResponse = await client.SendAsync(duplicateRequest);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
    }

    [Fact]
    public async Task StandardMemberWithoutManageProductsCannotAccessProductApi()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Standard");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/products");
        AddCookies(request, cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task FiscalAdministratorCanManageRuleVersionsAndInvoiceSeries()
    {
        await using var factory = new AccountApiFactory();
        var userId = await factory.CreateUserAsync(role: "Admin");
        var membership = await factory.GetMembershipForUserAsync(userId);
        Assert.NotNull(membership);
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        var antiforgery = await GetAntiforgeryTokenAsync(client, cookies);

        using var versionRequest = new HttpRequestMessage(HttpMethod.Post, "/api/fiscal/rule-versions")
        {
            Content = JsonContent.Create(new
            {
                OrganizationId = Guid.NewGuid(),
                VatRules = new[] { new { Code = " zero ", Description = "Tipo cero", RatePercent = 0m, IsEnabled = true } },
                ExemptionReasons = new[] { new { Code = " ex-1 ", Description = "Motivo exento", IsEnabled = true } },
                WithholdingRules = new[] { new { Code = " ret-1 ", Description = "Retención", RatePercent = 15m, ApplicationBaseCode = " base-1 ", IsEnabled = true } }
            })
        };
        versionRequest.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(versionRequest, antiforgery.Cookies);
        using var versionResponse = await client.SendAsync(versionRequest);
        Assert.Equal(HttpStatusCode.Created, versionResponse.StatusCode);
        var version = await versionResponse.Content.ReadFromJsonAsync<BillingRuleVersionView>();
        Assert.NotNull(version);
        Assert.Equal(1, version.VersionNumber);
        Assert.Single(version.VatRules);
        Assert.Equal("ZERO", version.VatRules[0].Code);
        Assert.Equal(0m, version.VatRules[0].RatePercent);
        Assert.Single(version.ExemptionReasons);
        Assert.Single(version.WithholdingRules);
        Assert.Equal("BASE-1", version.WithholdingRules[0].ApplicationBaseCode);

        var seriesAntiforgery = await GetAntiforgeryTokenAsync(client, cookies);
        using var seriesRequest = new HttpRequestMessage(HttpMethod.Post, "/api/fiscal/series")
        {
            Content = JsonContent.Create(new { Code = " serie-2026 ", FiscalYear = 2026, DocumentType = 0, OrganizationId = Guid.NewGuid() })
        };
        seriesRequest.Headers.Add("X-CSRF-TOKEN", seriesAntiforgery.RequestToken);
        AddCookies(seriesRequest, seriesAntiforgery.Cookies);
        using var seriesResponse = await client.SendAsync(seriesRequest);
        Assert.Equal(HttpStatusCode.Created, seriesResponse.StatusCode);
        var series = await seriesResponse.Content.ReadFromJsonAsync<InvoiceSeriesView>();
        Assert.NotNull(series);
        Assert.Equal("SERIE-2026", series.Code);
        Assert.Equal(1L, series.InitialNumber);
        Assert.Equal(1L, series.NextNumber);
        Assert.Equal(2026, series.FiscalYear);

        var updateAntiforgery = await GetAntiforgeryTokenAsync(client, cookies);
        using var updateRequest = new HttpRequestMessage(HttpMethod.Put, $"/api/fiscal/series/{series.Id}")
        {
            Content = JsonContent.Create(new { Code = " serie-renombrada " })
        };
        updateRequest.Headers.Add("X-CSRF-TOKEN", updateAntiforgery.RequestToken);
        AddCookies(updateRequest, updateAntiforgery.Cookies);
        using var updateResponse = await client.SendAsync(updateRequest);
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = await updateResponse.Content.ReadFromJsonAsync<InvoiceSeriesView>();
        Assert.NotNull(updated);
        Assert.Equal("SERIE-RENOMBRADA", updated.Code);

        using var seriesListRequest = new HttpRequestMessage(HttpMethod.Get, "/api/fiscal/series");
        AddCookies(seriesListRequest, cookies);
        using var seriesListResponse = await client.SendAsync(seriesListRequest);
        Assert.Equal(HttpStatusCode.OK, seriesListResponse.StatusCode);
        Assert.Single(await seriesListResponse.Content.ReadFromJsonAsync<InvoiceSeriesView[]>() ?? []);

        using var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/fiscal/rule-versions");
        AddCookies(listRequest, cookies);
        using var listResponse = await client.SendAsync(listRequest);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        Assert.Single(await listResponse.Content.ReadFromJsonAsync<BillingRuleVersionView[]>() ?? []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FiscalVersionCopyUsesNewIdsAndPreservesSource(bool sourceLocked)
    {
        const string path = "/api/fiscal/rule-versions";
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Admin");
        await factory.CreateUserAsync(email: "foreign-admin@example.test", role: "Admin");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        var antiforgery = await GetAntiforgeryTokenAsync(client, cookies);
        var input = new BillingRuleVersionData(new DateOnly(2026, 1, 1), null,
            [new(null, "IVA21", "IVA general 21 €", 21m, true)],
            [new(null, "EX-1", "Exención", false)],
            [new(null, "RET-1", "Retención", 15m, "BASE-1", true)]);

        async Task<HttpResponseMessage> Write(HttpMethod method, string url, BillingRuleVersionData data, bool includeToken = true)
        {
            using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(data) };
            AddCookies(request, antiforgery.Cookies);
            if (includeToken) request.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
            return await client.SendAsync(request);
        }

        using var created = await Write(HttpMethod.Post, path, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = Assert.IsType<BillingRuleVersionView>(await created.Content.ReadFromJsonAsync<BillingRuleVersionView>());
        if (sourceLocked)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.BillingRuleVersions.SingleAsync(x => x.Id == source.Id);
            stored.IsLocked = true;
            await db.SaveChangesAsync();
        }

        var corrected = input.VatRules[0] with { Description = "IVA general 21 %" };
        var copyInput = input with { VatRules = [corrected] };
        using var withoutAntiforgery = await Write(HttpMethod.Post, path, copyInput, includeToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, withoutAntiforgery.StatusCode);
        using var invalid = await Write(HttpMethod.Post, path, copyInput with { VatRules = [corrected, corrected] });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var copied = await Write(HttpMethod.Post, path, copyInput);
        Assert.Equal(HttpStatusCode.Created, copied.StatusCode);
        var copy = Assert.IsType<BillingRuleVersionView>(await copied.Content.ReadFromJsonAsync<BillingRuleVersionView>());
        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal(source.VersionNumber + 1, copy.VersionNumber);
        Assert.Equal(source.EffectiveFrom, copy.EffectiveFrom);
        Assert.False(copy.IsLocked);
        Assert.NotEqual(source.VatRules[0].Id, copy.VatRules[0].Id);
        Assert.NotEqual(source.ExemptionReasons[0].Id, copy.ExemptionReasons[0].Id);
        Assert.NotEqual(source.WithholdingRules[0].Id, copy.WithholdingRules[0].Id);
        Assert.Equal(corrected.Description, copy.VatRules[0].Description);
        Assert.Equal(21m, copy.VatRules[0].RatePercent);
        Assert.False(copy.ExemptionReasons[0].IsEnabled);
        using var edited = await Write(HttpMethod.Put, $"{path}/{copy.Id}", copyInput with
        {
            VatRules = [corrected with { Id = copy.VatRules[0].Id }],
            ExemptionReasons = copy.ExemptionReasons,
            WithholdingRules = copy.WithholdingRules
        });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        if (sourceLocked)
        {
            using var blocked = await Write(HttpMethod.Put, $"{path}/{source.Id}", copyInput);
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        }
        using var ownRequest = new HttpRequestMessage(HttpMethod.Get, $"{path}/{source.Id}");
        AddCookies(ownRequest, cookies);
        using var own = await client.SendAsync(ownRequest);
        own.EnsureSuccessStatusCode();
        var unchanged = Assert.IsType<BillingRuleVersionView>(await own.Content.ReadFromJsonAsync<BillingRuleVersionView>());
        Assert.Equal(sourceLocked, unchanged.IsLocked);
        Assert.Equal(source.VatRules, unchanged.VatRules);
        Assert.Equal(source.ExemptionReasons, unchanged.ExemptionReasons);
        Assert.Equal(source.WithholdingRules, unchanged.WithholdingRules);

        using var foreignClient = CreateHttpsClient(factory);
        var foreignCookies = await SignInAsync(foreignClient, "foreign-admin@example.test");
        using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, $"{path}/{copy.Id}");
        AddCookies(foreignRequest, foreignCookies);
        using var foreign = await foreignClient.SendAsync(foreignRequest);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public async Task StandardMemberCannotManageFiscalSettingsOrSeries()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Standard");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");

        foreach (var path in new[] { "/api/fiscal/rule-versions", "/api/fiscal/series" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            AddCookies(request, cookies);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var antiforgery = await GetAntiforgeryTokenAsync(client, cookies);
        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/fiscal/rule-versions")
        {
            Content = JsonContent.Create(new BillingRuleVersionData(null, null, [], [], []))
        };
        AddCookies(create, antiforgery.Cookies);
        create.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        using var denied = await client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task ProductApiDoesNotExposeAnotherOrganizationProduct()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Admin");
        var otherUserId = await factory.CreateUserAsync(email: "other@example.test", role: "Admin");
        var otherMembership = await factory.GetMembershipForUserAsync(otherUserId);
        Assert.NotNull(otherMembership);
        using var firstClient = CreateHttpsClient(factory);
        using var secondClient = CreateHttpsClient(factory);
        var firstCookies = await SignInAsync(firstClient, "member@example.test");
        var secondCookies = await SignInAsync(secondClient, "other@example.test");
        var token = await GetAntiforgeryTokenAsync(firstClient, firstCookies);
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/products")
        {
            Content = JsonContent.Create(new { Code = "P-1", Description = "Servicio", IsEnabled = true, OrganizationId = otherMembership.OrganizationId })
        };
        createRequest.Headers.Add("X-CSRF-TOKEN", token.RequestToken);
        AddCookies(createRequest, token.Cookies);
        using var createResponse = await firstClient.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var product = await createResponse.Content.ReadFromJsonAsync<ProductView>();
        Assert.NotNull(product);

        using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/products/{product.Id}");
        AddCookies(foreignRequest, secondCookies);
        using var foreignResponse = await secondClient.SendAsync(foreignRequest);
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        using var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/products");
        AddCookies(listRequest, secondCookies);
        using var listResponse = await secondClient.SendAsync(listRequest);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        Assert.Empty(await listResponse.Content.ReadFromJsonAsync<ProductView[]>() ?? []);
    }

    [Fact]
    public async Task CustomerApiDoesNotExposeAnotherOrganizationCustomer()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Admin");
        await factory.CreateUserAsync(
            email: "other@example.test", role: "Admin");
        using var firstClient = CreateHttpsClient(factory);
        using var secondClient = CreateHttpsClient(factory);
        var firstCookies = await SignInAsync(firstClient, "member@example.test");
        var secondCookies = await SignInAsync(secondClient, "other@example.test");
        var token = await GetAntiforgeryTokenAsync(firstClient, firstCookies);

        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/customers")
        {
            Content = JsonContent.Create(new { Code = "C-1", Name = "Cliente", TaxId = "NIF-1" })
        };
        createRequest.Headers.Add("X-CSRF-TOKEN", token.RequestToken);
        AddCookies(createRequest, token.Cookies);
        using var createResponse = await firstClient.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var customer = await createResponse.Content.ReadFromJsonAsync<CustomerView>();
        Assert.NotNull(customer);

        using var foreignRequest = new HttpRequestMessage(
            HttpMethod.Get, $"/api/customers/{customer.Id}");
        AddCookies(foreignRequest, secondCookies);
        using var foreignResponse = await secondClient.SendAsync(foreignRequest);
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        var secondToken = await GetAntiforgeryTokenAsync(secondClient, secondCookies);
        using var foreignStatusRequest = new HttpRequestMessage(
            HttpMethod.Patch, $"/api/customers/{customer.Id}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        foreignStatusRequest.Headers.Add("X-CSRF-TOKEN", secondToken.RequestToken);
        AddCookies(foreignStatusRequest, secondToken.Cookies);
        using var foreignStatusResponse = await secondClient.SendAsync(foreignStatusRequest);
        Assert.Equal(HttpStatusCode.NotFound, foreignStatusResponse.StatusCode);

        using var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/customers");
        AddCookies(listRequest, secondCookies);
        using var listResponse = await secondClient.SendAsync(listRequest);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        Assert.Empty(await listResponse.Content.ReadFromJsonAsync<CustomerView[]>() ?? []);
    }

    [Fact]
    public async Task StandardMemberWithoutManageClientsCannotAccessCustomerApi()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Standard");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/customers");
        AddCookies(request, cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var token = await GetAntiforgeryTokenAsync(client, cookies);
        using var statusRequest = new HttpRequestMessage(HttpMethod.Patch,
            $"/api/customers/{Guid.NewGuid()}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        statusRequest.Headers.Add("X-CSRF-TOKEN", token.RequestToken);
        AddCookies(statusRequest, token.Cookies);
        using var statusResponse = await client.SendAsync(statusRequest);
        Assert.Equal(HttpStatusCode.Forbidden, statusResponse.StatusCode);
    }

    [Fact]
    public async Task CustomerApiRejectsMissingRequiredFields()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(role: "Admin");
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");
        var token = await GetAntiforgeryTokenAsync(client, cookies);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/customers")
        {
            Content = JsonContent.Create(new { Code = " ", Name = " ", TaxId = " " })
        };
        request.Headers.Add("X-CSRF-TOKEN", token.RequestToken);
        AddCookies(request, token.Cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var details = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(details);
        Assert.Contains(nameof(CustomerData.Code), details.Errors.Keys);
        Assert.Contains(nameof(CustomerData.Name), details.Errors.Keys);
        Assert.Contains(nameof(CustomerData.TaxId), details.Errors.Keys);
    }

    [Fact]
    public void AdministrativeRlsContextSetterIsNotExposedByInfrastructureToControllers()
    {
        var infrastructureMethods = typeof(PostgresRlsContextInitializer)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public);
        Assert.DoesNotContain(
            infrastructureMethods,
            method => method.Name.Contains("MembershipManagement", StringComparison.Ordinal));

        var controllerConstructor = Assert.Single(
            typeof(OrganizationPermissionsController).GetConstructors());
        var parameterTypes = controllerConstructor.GetParameters()
            .Select(parameter => parameter.ParameterType)
            .ToArray();
        Assert.Contains(typeof(IOrganizationMembershipManagementReadService), parameterTypes);
        Assert.DoesNotContain(typeof(PostgresRlsContextInitializer), parameterTypes);
    }

    [Fact]
    public async Task ProtectedAccountEndpointRejectsAnonymousRequest()
    {
        await using var factory = new AccountApiFactory();
        using var client = CreateHttpsClient(factory);

        var response = await client.GetAsync("/api/account/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task LoginRequiresAntiforgeryToken()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync();
        using var client = CreateHttpsClient(factory);

        var response = await client.PostAsJsonAsync(
            "/api/account/login",
            new { UserName = "member@example.test", Password = TestPassword });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ValidLoginCreatesAuthenticatedSessionAndLogoutRevokesIt()
    {
        await using var factory = new AccountApiFactory();
        var userId = await factory.CreateUserAsync();
        using var client = CreateHttpsClient(factory);

        var loginToken = await GetAntiforgeryTokenAsync(client);
        using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = "member@example.test",
                Password = TestPassword
            })
        };
        loginRequest.Headers.Add("X-CSRF-TOKEN", loginToken.RequestToken);
        AddCookies(loginRequest, loginToken.Cookies);

        using var loginResponse = await client.SendAsync(loginRequest);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
        var authCookie = Assert.Single(
            ReadSetCookieHeaders(loginResponse),
            cookie => cookie.StartsWith("TFG.Auth=", StringComparison.Ordinal));
        Assert.Contains("secure", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", authCookie, StringComparison.OrdinalIgnoreCase);

        var sessionCookies = MergeCookies(
            loginToken.Cookies,
            ReadCookies(loginResponse));
        using var profileRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/account/me");
        AddCookies(profileRequest, sessionCookies);

        using var profileResponse = await client.SendAsync(profileRequest);
        Assert.Equal(HttpStatusCode.OK, profileResponse.StatusCode);
        var profile = await profileResponse.Content
            .ReadFromJsonAsync<CurrentUserResponse>();
        Assert.NotNull(profile);
        Assert.Equal(userId, profile.Id);
        Assert.Equal("member@example.test", profile.UserName);

        // Los tokens antiforgery están vinculados a la identidad actual; por eso se obtiene uno
        // nuevo después de iniciar sesión y antes de enviar la petición de cierre de sesión que modifica el estado.
        using var tokenRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/account/antiforgery");
        AddCookies(tokenRequest, sessionCookies);
        using var tokenResponse = await client.SendAsync(tokenRequest);
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        var logoutToken = await tokenResponse.Content
            .ReadFromJsonAsync<AntiforgeryTokenResponse>();
        Assert.NotNull(logoutToken);
        sessionCookies = MergeCookies(sessionCookies, ReadCookies(tokenResponse));

        using var logoutRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/logout");
        logoutRequest.Headers.Add("X-CSRF-TOKEN", logoutToken.RequestToken);
        AddCookies(logoutRequest, sessionCookies);

        using var logoutResponse = await client.SendAsync(logoutRequest);
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);

        sessionCookies = MergeCookies(sessionCookies, ReadCookies(logoutResponse));
        using var afterLogoutRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/account/me");
        AddCookies(afterLogoutRequest, sessionCookies);
        using var afterLogoutResponse = await client.SendAsync(afterLogoutRequest);

        Assert.Equal(HttpStatusCode.Unauthorized, afterLogoutResponse.StatusCode);
    }

    [Fact]
    public async Task InvalidCredentialsDoNotCreateAuthenticatedSession()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync();
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);

        using var loginRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = "member@example.test",
                Password = "incorrect-password"
            })
        };
        loginRequest.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(loginRequest, antiforgery.Cookies);

        using var loginResponse = await client.SendAsync(loginRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, loginResponse.StatusCode);
        Assert.Empty(ReadCookies(loginResponse));
    }

    [Fact]
    public async Task InactiveIdentityCannotSignIn()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(isActive: false);
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);

        using var loginRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = "member@example.test",
                Password = TestPassword
            })
        };
        loginRequest.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(loginRequest, antiforgery.Cookies);

        using var loginResponse = await client.SendAsync(loginRequest);

        Assert.Equal(HttpStatusCode.Unauthorized, loginResponse.StatusCode);
        Assert.Empty(ReadCookies(loginResponse));
    }

    [Fact]
    public async Task IdentityWithoutActiveOrganizationMembershipCannotSignIn()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync(includeMembership: false);
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);

        using var loginRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = "member@example.test",
                Password = TestPassword
            })
        };
        loginRequest.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(loginRequest, antiforgery.Cookies);

        using var loginResponse = await client.SendAsync(loginRequest);

        Assert.Equal(HttpStatusCode.Unauthorized, loginResponse.StatusCode);
        Assert.Empty(ReadCookies(loginResponse));
    }

    [Fact]
    public async Task DeactivatedIdentityCannotUseAnExistingSession()
    {
        await using var factory = new AccountApiFactory();
        var userId = await factory.CreateUserAsync();
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");

        await factory.SetUserActiveAsync(userId, isActive: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/account/me");
        AddCookies(request, cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task DeactivatedMembershipCannotUseAnExistingSession()
    {
        await using var factory = new AccountApiFactory();
        var userId = await factory.CreateUserAsync();
        var membership = await factory.GetMembershipForUserAsync(userId);
        Assert.NotNull(membership);
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");

        await factory.SetMembershipActiveAsync(membership.Id, isActive: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/account/me");
        AddCookies(request, cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AuthenticatedCallerCanUseAnonymousLoginEndpointWithoutNestedTransaction()
    {
        await using var factory = new AccountApiFactory();
        await factory.CreateUserAsync();
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "member@example.test");

        var refreshedCookies = await SignInAsync(
            client,
            "member@example.test",
            cookies);

        using var profileRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/account/me");
        AddCookies(profileRequest, refreshedCookies);
        using var profileResponse = await client.SendAsync(profileRequest);

        Assert.Equal(HttpStatusCode.OK, profileResponse.StatusCode);
    }

    [Fact]
    public async Task OrganizationAdminCannotGrantPermissionToAnotherOrganizationMember()
    {
        await using var factory = new AccountApiFactory();
        var adminUserId = await factory.CreateUserAsync(
            email: "admin-a@example.test",
            role: "Admin");
        var otherTenantUserId = await factory.CreateUserAsync(
            email: "member-b@example.test");
        var otherTenantMembership = await factory.GetMembershipForUserAsync(otherTenantUserId);
        Assert.NotNull(otherTenantMembership);
        using var client = CreateHttpsClient(factory);
        var cookies = await SignInAsync(client, "admin-a@example.test");
        var antiforgery = await GetAntiforgeryTokenAsync(client, cookies);

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/organization/members/{otherTenantMembership.Id}/permissions")
        {
            Content = JsonContent.Create(new PermissionGrantRequest("ManageClients"))
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(request, antiforgery.Cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(await factory.HasGrantAsync(
            otherTenantMembership.Id,
            "ManageClients"));
        Assert.NotEqual(adminUserId, otherTenantUserId);
    }

    [Fact]
    public async Task LocalRecoveryTokenResetsPasswordAndAllowsNewLogin()
    {
        await using var factory = new AccountApiFactory(
            remoteAddress: IPAddress.Loopback);
        await factory.CreateUserAsync();
        using var client = CreateHttpsClient(factory);

        var requestToken = await GetAntiforgeryTokenAsync(client);
        using var recoveryRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/password-recovery")
        {
            Content = JsonContent.Create(new PasswordRecoveryRequest("member@example.test"))
        };
        recoveryRequest.Headers.Add("X-CSRF-TOKEN", requestToken.RequestToken);
        AddCookies(recoveryRequest, requestToken.Cookies);
        using var recoveryResponse = await client.SendAsync(recoveryRequest);

        Assert.Equal(HttpStatusCode.OK, recoveryResponse.StatusCode);
        Assert.True(recoveryResponse.Headers.CacheControl?.NoStore);
        var recovery = await recoveryResponse.Content
            .ReadFromJsonAsync<PasswordRecoveryResponse>();
        Assert.NotNull(recovery);
        Assert.False(string.IsNullOrWhiteSpace(recovery.DevelopmentResetToken));

        var confirmationToken = await GetAntiforgeryTokenAsync(
            client,
            requestToken.Cookies);
        const string newPassword = "An0ther!StrongPassw0rd";
        using var confirmRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/password-recovery/confirm")
        {
            Content = JsonContent.Create(new ConfirmPasswordRecoveryRequest(
                "member@example.test",
                recovery.DevelopmentResetToken!,
                newPassword))
        };
        confirmRequest.Headers.Add("X-CSRF-TOKEN", confirmationToken.RequestToken);
        AddCookies(confirmRequest, confirmationToken.Cookies);
        using var confirmResponse = await client.SendAsync(confirmRequest);

        Assert.Equal(HttpStatusCode.NoContent, confirmResponse.StatusCode);

        var loginToken = await GetAntiforgeryTokenAsync(client);
        using var loginRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = "member@example.test",
                Password = newPassword
            })
        };
        loginRequest.Headers.Add("X-CSRF-TOKEN", loginToken.RequestToken);
        AddCookies(loginRequest, loginToken.Cookies);
        using var loginResponse = await client.SendAsync(loginRequest);

        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
    }

    [Fact]
    public async Task RecoveryDoesNotReturnTokenWhenRemoteAddressIsNull()
    {
        await AssertExistingAccountRecoveryIsUnavailableAsync(remoteAddress: null);
    }

    [Fact]
    public async Task RecoveryDoesNotReturnTokenForRemoteAddressEvenWithForwardedLoopbackHeader()
    {
        await AssertExistingAccountRecoveryIsUnavailableAsync(
            IPAddress.Parse("203.0.113.25"),
            forwardedFor: "127.0.0.1");
    }

    [Fact]
    public async Task RecoveryDoesNotReturnTokenThroughForwardedLoopbackRequest()
    {
        await AssertExistingAccountRecoveryIsUnavailableAsync(
            IPAddress.Loopback,
            forwardedFor: "203.0.113.25");
    }

    private static async Task AssertExistingAccountRecoveryIsUnavailableAsync(
        IPAddress? remoteAddress,
        string? forwardedFor = null)
    {
        await using var factory = new AccountApiFactory(remoteAddress: remoteAddress);
        await factory.CreateUserAsync();
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/password-recovery")
        {
            Content = JsonContent.Create(new PasswordRecoveryRequest("member@example.test"))
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(request, antiforgery.Cookies);
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("DevelopmentResetToken", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecoveryDoesNotRevealWhetherAccountExists()
    {
        await using var factory = new AccountApiFactory(
            remoteAddress: IPAddress.Loopback);
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/password-recovery")
        {
            Content = JsonContent.Create(new PasswordRecoveryRequest("missing@example.test"))
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(request, antiforgery.Cookies);

        using var response = await client.SendAsync(request);
        var recovery = await response.Content
            .ReadFromJsonAsync<PasswordRecoveryResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(recovery);
        Assert.Null(recovery.DevelopmentResetToken);
        Assert.Equal(
            "Si la cuenta existe, se ha preparado la recuperación para esta demostración local.",
            recovery.Message);
    }

    [Fact]
    public async Task RecoveryEndpointsAreUnavailableOutsideDevelopment()
    {
        await using var factory = new AccountApiFactory("Production");
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/password-recovery")
        {
            Content = JsonContent.Create(new PasswordRecoveryRequest("member@example.test"))
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(request, antiforgery.Cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RegistrationCreatesOrganizationAdminAndAuthenticatedSession()
    {
        await using var factory = new AccountApiFactory();
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);

        using var registerRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/register")
        {
            Content = JsonContent.Create(new
            {
                Email = "owner@example.test",
                Password = TestPassword,
                BusinessName = "Empresa de prueba",
                TaxId = "TEST-001",
                FiscalAddress = "Calle de prueba 1",
                PostalCode = "28000",
                City = "Madrid",
                CountryCode = "ES"
            })
        };
        registerRequest.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(registerRequest, antiforgery.Cookies);

        using var registerResponse = await client.SendAsync(registerRequest);

        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);
        var cookies = MergeCookies(antiforgery.Cookies, ReadCookies(registerResponse));
        var userId = (await registerResponse.Content
            .ReadFromJsonAsync<CurrentUserResponse>())!.Id;
        var membership = await factory.GetMembershipForUserAsync(userId);
        Assert.NotNull(membership);
        Assert.Equal("Admin", membership.Role);
        Assert.True(membership.IsActive);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var subscription = await db.OrganizationSubscriptions.SingleAsync(x => x.OrganizationId == membership.OrganizationId);
            Assert.Equal("BASIC", subscription.PlanCode);
            Assert.Equal(50, subscription.MonthlyInvoiceLimit);
            Assert.Equal(50, subscription.FirstMonthInvoiceLimit);
            Assert.Equal(userId, subscription.ChangedByUserId);
            Assert.True(await db.AuditEvents.AnyAsync(x => x.OrganizationId == membership.OrganizationId
                && x.EntityId == subscription.Id && x.EventType == "Subscription.BasicAssigned"));
        }

        using var profileRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/account/me");
        AddCookies(profileRequest, cookies);
        using var profileResponse = await client.SendAsync(profileRequest);

        Assert.Equal(HttpStatusCode.OK, profileResponse.StatusCode);
    }

    [Fact]
    public async Task OnlyOrganizationAdminCanGrantStandardMemberPermissions()
    {
        await using var factory = new AccountApiFactory();
        using var client = CreateHttpsClient(factory);
        var antiforgery = await GetAntiforgeryTokenAsync(client);
        using var registerRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/register")
        {
            Content = JsonContent.Create(new
            {
                Email = "owner@example.test",
                Password = TestPassword,
                BusinessName = "Empresa de prueba",
                TaxId = "TEST-002",
                FiscalAddress = "Calle de prueba 2",
                PostalCode = "28000",
                City = "Madrid",
                CountryCode = "ES"
            })
        };
        registerRequest.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(registerRequest, antiforgery.Cookies);
        using var registerResponse = await client.SendAsync(registerRequest);
        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);

        var adminCookies = MergeCookies(
            antiforgery.Cookies,
            ReadCookies(registerResponse));
        var adminProfile = (await registerResponse.Content
            .ReadFromJsonAsync<CurrentUserResponse>())!;
        var adminMembership = await factory.GetMembershipForUserAsync(adminProfile.Id);
        Assert.NotNull(adminMembership);
        var standardMembershipId = await factory.CreateStandardMemberAsync(
            adminMembership.OrganizationId);

        var adminToken = await GetAntiforgeryTokenAsync(client, adminCookies);
        using var grantRequest = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/organization/members/{standardMembershipId}/permissions")
        {
            Content = JsonContent.Create(new PermissionGrantRequest("ManageClients"))
        };
        grantRequest.Headers.Add("X-CSRF-TOKEN", adminToken.RequestToken);
        AddCookies(grantRequest, adminToken.Cookies);
        using var grantResponse = await client.SendAsync(grantRequest);
        Assert.Equal(HttpStatusCode.NoContent, grantResponse.StatusCode);
        Assert.True(await factory.HasGrantAsync(
            standardMembershipId,
            "ManageClients"));
        Assert.Equal(1, factory.AdministrativeContextEnableCount);

        var standardToken = await GetAntiforgeryTokenAsync(client);
        using var standardLoginRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = "standard@example.test",
                Password = TestPassword
            })
        };
        standardLoginRequest.Headers.Add("X-CSRF-TOKEN", standardToken.RequestToken);
        AddCookies(standardLoginRequest, standardToken.Cookies);
        using var standardLoginResponse = await client.SendAsync(standardLoginRequest);
        Assert.Equal(HttpStatusCode.NoContent, standardLoginResponse.StatusCode);
        var standardCookies = MergeCookies(
            standardToken.Cookies,
            ReadCookies(standardLoginResponse));

        var standardPermissionToken = await GetAntiforgeryTokenAsync(
            client,
            standardCookies);
        using var deniedGrantRequest = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/organization/members/{standardMembershipId}/permissions")
        {
            Content = JsonContent.Create(new PermissionGrantRequest("ImportInvoices"))
        };
        deniedGrantRequest.Headers.Add(
            "X-CSRF-TOKEN",
            standardPermissionToken.RequestToken);
        AddCookies(deniedGrantRequest, standardPermissionToken.Cookies);
        using var deniedGrantResponse = await client.SendAsync(deniedGrantRequest);

        Assert.Equal(HttpStatusCode.Forbidden, deniedGrantResponse.StatusCode);
        Assert.Equal(1, factory.AdministrativeContextEnableCount);
        Assert.False(await factory.HasGrantAsync(
            standardMembershipId,
            "ImportInvoices"));
    }

    [Fact]
    public async Task OrganizationContactChangeIsScopedValidatedAndAuditedOnlyWhenValuesChange()
    {
        await using var factory = new AccountApiFactory();
        const string adminEmail = "profile-admin@example.test";
        const string otherEmail = "profile-other@example.test";
        const string standardEmail = "profile-standard@example.test";
        var adminId = await factory.CreateUserAsync(email: adminEmail, role: "Admin");
        var otherId = await factory.CreateUserAsync(email: otherEmail, role: "Admin");
        await factory.CreateUserAsync(email: standardEmail);
        var owner = (await factory.GetMembershipForUserAsync(adminId))!;
        var other = (await factory.GetMembershipForUserAsync(otherId))!;
        using var client = CreateHttpsClient(factory);
        const string route = "/api/organization/profile";
        var cookies = await SignInAsync(client, adminEmail);
        var token = await GetAntiforgeryTokenAsync(client, cookies);

        async Task<HttpResponseMessage> Put(object body, AntiforgeryResponse? antiforgery, Dictionary<string, string> session)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, route) { Content = JsonContent.Create(body) };
            if (antiforgery is not null) request.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
            AddCookies(request, antiforgery?.Cookies ?? session);
            return await client.SendAsync(request);
        }

        using var get = new HttpRequestMessage(HttpMethod.Get, route);
        AddCookies(get, cookies);
        using var original = await client.SendAsync(get);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        var before = (await original.Content.ReadFromJsonAsync<OrganizationProfileView>())!;
        var contact = new OrganizationContactUpdate("Calle nueva, 3", "28850", "Torrejón de Ardoz",
            "Madrid", "es", "+34000000001", "contacto@example.test");
        foreach (var invalid in new object[] {
            contact with { City = " " }, contact with { CountryCode = "1E" }, contact with { Email = "inválido" },
            contact with { PostalCode = new string('0', 11) },
            new { contact.FiscalAddress, contact.PostalCode, contact.City, contact.CountryCode,
                BusinessName = "Cambio prohibido", TaxId = "OTRO" },
            new { contact.FiscalAddress, contact.PostalCode, contact.City, contact.CountryCode, OrganizationId = other.OrganizationId }
        })
        {
            using var rejected = await Put(invalid, token, cookies);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        using var withoutToken = await Put(contact, null, cookies);
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        using var saved = await Put(contact, token, cookies);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var after = (await saved.Content.ReadFromJsonAsync<OrganizationProfileView>())!;
        Assert.Equal(before.BusinessName, after.BusinessName);
        Assert.Equal(before.TaxId, after.TaxId);
        Assert.Equal(contact.FiscalAddress, after.FiscalAddress);
        Assert.Equal(contact.City, after.City);
        Assert.Equal(contact.Phone, after.Phone);
        Assert.Equal(contact.Email, after.Email);
        Assert.Equal("ES", after.CountryCode);
        using var replay = await Put(contact, token, cookies);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);

        var standard = await SignInAsync(client, standardEmail);
        var standardToken = await GetAntiforgeryTokenAsync(client, standard);
        using var forbidden = await Put(contact, standardToken, standard);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.NotEqual(contact.City, (await db.Organizations.SingleAsync(x => x.Id == other.OrganizationId)).City);
        Assert.Equal(adminEmail, (await db.Users.SingleAsync(x => x.Id == adminId)).Email);
        var audit = Assert.Single(await db.AuditEvents.Where(x => x.EventType == "Organization.ContactUpdated").ToListAsync());
        Assert.Equal(owner.OrganizationId, audit.OrganizationId);
        Assert.Equal(owner.OrganizationId, audit.EntityId);
        Assert.Equal(adminId, audit.ActorUserId);
        Assert.NotEqual(default, audit.OccurredAt);
        using var payload = JsonDocument.Parse(audit.DataJson);
        var changed = payload.RootElement.GetProperty("ChangedFields").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("City", changed);
        Assert.Contains("Email", changed);
        Assert.Contains("Phone", changed);
        Assert.DoesNotContain("TaxId", changed);
        Assert.DoesNotContain("contacto@example.test", audit.DataJson);
    }

    private static async Task<AntiforgeryResponse> GetAntiforgeryTokenAsync(
        HttpClient client,
        Dictionary<string, string>? existingCookies = null)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/account/antiforgery");
        if (existingCookies is not null)
        {
            AddCookies(request, existingCookies);
        }

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<AntiforgeryResponse>();
        Assert.NotNull(result);
        var antiforgeryCookie = ReadSetCookieHeaders(response)
            .SingleOrDefault(cookie => cookie.StartsWith(
                "TFG.Antiforgery=",
                StringComparison.Ordinal));
        if (antiforgeryCookie is not null)
        {
            Assert.Contains("secure", antiforgeryCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", antiforgeryCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=strict", antiforgeryCookie, StringComparison.OrdinalIgnoreCase);
        }

        return result with
        {
            Cookies = MergeCookies(existingCookies ?? [], ReadCookies(response))
        };
    }

    private static HttpClient CreateHttpsClient(AccountApiFactory factory)
        => factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false
        });

    private static async Task<Dictionary<string, string>> SignInAsync(
        HttpClient client,
        string email,
        IReadOnlyDictionary<string, string>? existingCookies = null)
    {
        var antiforgery = await GetAntiforgeryTokenAsync(
            client,
            existingCookies?.ToDictionary(pair => pair.Key, pair => pair.Value));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = JsonContent.Create(new
            {
                UserName = email,
                Password = TestPassword
            })
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery.RequestToken);
        AddCookies(request, antiforgery.Cookies);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return MergeCookies(antiforgery.Cookies, ReadCookies(response));
    }

    private static Dictionary<string, string> ReadCookies(HttpResponseMessage response)
    {
        return ReadSetCookieHeaders(response)
            .Select(value => value.Split(';', 2)[0])
            .Select(value => value.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1]);
    }

    private static IEnumerable<string> ReadSetCookieHeaders(
        HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return [];
        }

        return values;
    }

    private static Dictionary<string, string> MergeCookies(
        params Dictionary<string, string>[] cookies)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cookieSet in cookies)
        {
            foreach (var cookie in cookieSet)
            {
                merged[cookie.Key] = cookie.Value;
            }
        }

        return merged;
    }

    private static void AddCookies(
        HttpRequestMessage request,
        IReadOnlyDictionary<string, string> cookies)
    {
        if (cookies.Count > 0)
        {
            request.Headers.Add(
                "Cookie",
                string.Join("; ", cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
        }
    }

    private sealed record AntiforgeryResponse(
        string RequestToken,
        Dictionary<string, string> Cookies);

    private sealed class AccountApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _databaseName = $"identity-tests-{Guid.NewGuid():N}";
        private readonly string _environment;
        private readonly IPAddress? _remoteAddress;
        private readonly TestDatabaseConfigurationEnvironment _databaseConfiguration =
            TestDatabaseConfigurationEnvironment.Acquire();

        public AccountApiFactory(
            string environment = "Development",
            IPAddress? remoteAddress = null)
        {
            _environment = environment;
            _remoteAddress = remoteAddress;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(_environment);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddSingleton<IStartupFilter>(
                    new RemoteAddressStartupFilter(_remoteAddress));
                services.RemoveAll<ApplicationDbContext>();
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>(options =>
                    options.UseInMemoryDatabase(_databaseName)
                        .ConfigureWarnings(warnings => warnings.Ignore(
                            InMemoryEventId.TransactionIgnoredWarning)));
                services.RemoveAll<IRlsContextInitializer>();
                services.AddSingleton<InMemoryRlsContextState>();
                services.AddScoped<InMemoryRlsContextInitializer>();
                services.AddScoped<IRlsContextInitializer>(services =>
                    services.GetRequiredService<InMemoryRlsContextInitializer>());
                services.RemoveAll<IOrganizationMembershipManagementReadService>();
                services.AddScoped<IOrganizationMembershipManagementReadService,
                    InMemoryOrganizationMembershipManagementReadService>();
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            _databaseConfiguration.Dispose();
        }

        public async Task<Guid> CreateUserAsync(
            bool isActive = true,
            string email = "member@example.test",
            bool includeMembership = true,
            string role = "Standard")
        {
            using var scope = Services.CreateScope();
            var userManager = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                IsActive = isActive
            };
            var result = await userManager.CreateAsync(user, TestPassword);
            Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(error => error.Code)));

            if (includeMembership)
            {
                var dbContext = scope.ServiceProvider
                    .GetRequiredService<ApplicationDbContext>();
                var organization = CreateTestOrganization();
                dbContext.Organizations.Add(organization);
                dbContext.OrganizationMemberships.Add(new OrganizationMembership
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = organization.Id,
                    UserId = user.Id,
                    Role = role,
                    CreatedAt = DateTime.UtcNow,
                    IsActive = true
                });
                await dbContext.SaveChangesAsync();
            }

            return user.Id;
        }

        public async Task SetUserActiveAsync(Guid userId, bool isActive)
        {
            using var scope = Services.CreateScope();
            var dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();
            var user = await dbContext.Users.SingleAsync(user => user.Id == userId);
            user.IsActive = isActive;
            await dbContext.SaveChangesAsync();
        }

        public async Task SetMembershipActiveAsync(Guid membershipId, bool isActive)
        {
            using var scope = Services.CreateScope();
            var dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();
            var membership = await dbContext.OrganizationMemberships
                .SingleAsync(membership => membership.Id == membershipId);
            membership.IsActive = isActive;
            await dbContext.SaveChangesAsync();
        }

        private static Organization CreateTestOrganization()
            => new()
            {
                Id = Guid.NewGuid(),
                BusinessName = "Empresa de prueba",
                TaxId = "TEST-SEED",
                FiscalAddress = "Calle de prueba 1",
                PostalCode = "28000",
                City = "Madrid",
                CountryCode = "ES",
                CreatedAt = DateTime.UtcNow,
                IsActive = true
            };

        public async Task<OrganizationMembership?> GetMembershipForUserAsync(Guid userId)
        {
            using var scope = Services.CreateScope();
            var dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();
            return await dbContext.OrganizationMemberships
                .AsNoTracking()
                .SingleOrDefaultAsync(membership => membership.UserId == userId);
        }

        public async Task<Guid> CreateStandardMemberAsync(Guid organizationId)
        {
            using var scope = Services.CreateScope();
            var userManager = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();
            var dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();
            var user = new ApplicationUser
            {
                UserName = "standard@example.test",
                Email = "standard@example.test",
                EmailConfirmed = true
            };
            var result = await userManager.CreateAsync(user, TestPassword);
            Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(error => error.Code)));

            var membership = new OrganizationMembership
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                UserId = user.Id,
                Role = "Standard",
                CreatedAt = DateTime.UtcNow,
                IsActive = true
            };
            dbContext.OrganizationMemberships.Add(membership);
            await dbContext.SaveChangesAsync();
            return membership.Id;
        }

        public async Task<bool> HasGrantAsync(Guid membershipId, string permission)
        {
            using var scope = Services.CreateScope();
            var dbContext = scope.ServiceProvider
                .GetRequiredService<ApplicationDbContext>();
            return await dbContext.OrganizationPermissionGrants
                .AnyAsync(grant => grant.OrganizationMembershipId == membershipId
                    && grant.Permission == permission);
        }

        public int AdministrativeContextEnableCount
            => Services.GetRequiredService<InMemoryRlsContextState>().EnableCount;
    }

    private sealed class InMemoryRlsContextState
    {
        public int EnableCount { get; set; }
    }

    private sealed class InMemoryRlsContextInitializer :
        IRlsContextInitializer
    {
        private readonly InMemoryRlsContextState _state;

        public InMemoryRlsContextInitializer(InMemoryRlsContextState state)
        {
            _state = state;
        }

        public Task SetUserIdAsync(Guid userId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task SetOrganizationIdAsync(
            Guid organizationId,
            CancellationToken cancellationToken)
            => Task.CompletedTask;

    }

    private sealed class InMemoryOrganizationMembershipManagementReadService :
        IOrganizationMembershipManagementReadService
    {
        private readonly IAuthorizationService _authorizationService;
        private readonly InMemoryRlsContextState _state;

        public InMemoryOrganizationMembershipManagementReadService(
            IAuthorizationService authorizationService,
            InMemoryRlsContextState state)
        {
            _authorizationService = authorizationService;
            _state = state;
        }

        public async Task<bool> TryEnableAsync(
            System.Security.Claims.ClaimsPrincipal user,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await _authorizationService.AuthorizeAsync(
                user,
                resource: null,
                OrganizationPermissionPolicyNames.For(
                    OrganizationPermission.ManagePermissions));
            if (!result.Succeeded)
            {
                return false;
            }

            _state.EnableCount++;
            return true;
        }
    }

    private sealed class RemoteAddressStartupFilter(IPAddress? remoteAddress) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            => app =>
            {
                app.Use(async (context, continuation) =>
                {
                    context.Connection.RemoteIpAddress = remoteAddress;
                    await continuation();
                });
                next(app);
            };
    }
}
