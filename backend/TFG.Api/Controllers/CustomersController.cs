using Microsoft.AspNetCore.Mvc;
using TFG.Api.Authorization;
using TFG.Api.Diagnostics;
using TFG.Application.Authorization;
using TFG.Application.Customers;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/customers")]
[RequireOrganizationPermission(OrganizationPermission.ManageClients)]
public sealed class CustomersController(
    CustomerService customerService,
    ICurrentOrganizationAccess currentAccess) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CustomerView>>> List(CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        if (HttpContext.RequestServices.GetService<CustomerResolutionProbe>() is { } probe)
            await probe.ObserveAsync(HttpContext.TraceIdentifier, cancellationToken);

        return Ok(await customerService.ListAsync(organizationId, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CustomerView>> Get(Guid id, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        var customer = await customerService.GetAsync(organizationId, id, cancellationToken);
        return customer is null ? NotFound() : Ok(customer);
    }

    [HttpPost]
    public async Task<ActionResult<CustomerView>> Create(
        CustomerRequest request,
        CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var customer = await customerService.CreateAsync(organizationId, request.ToData(), cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = customer.Id }, customer);
        }
        catch (CustomerValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(
                exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
        }
        catch (CustomerConflictException exception)
        {
            return Conflict(new { error = exception.Message, field = exception.Field });
        }
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<CustomerView>> Update(
        Guid id,
        CustomerRequest request,
        CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var customer = await customerService.UpdateAsync(organizationId, id, request.ToData(), cancellationToken);
            return customer is null ? NotFound() : Ok(customer);
        }
        catch (CustomerValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(
                exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
        }
        catch (CustomerConflictException exception)
        {
            return Conflict(new { error = exception.Message, field = exception.Field });
        }
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<ActionResult<CustomerView>> UpdateStatus(
        Guid id,
        CustomerStatusRequest request,
        CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        if (request.IsActive is not { } isActive) return BadRequest(new { error = "is_active_required" });
        var customer = await customerService.UpdateStatusAsync(organizationId, id, isActive, cancellationToken);
        return customer is null ? NotFound() : Ok(customer);
    }
}

public sealed class CustomerStatusRequest
{
    public bool? IsActive { get; init; }
}

public sealed class CustomerRequest
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string TaxId { get; init; } = string.Empty;
    public string? FiscalAddress { get; init; }
    public string? PostalCode { get; init; }
    public string? City { get; init; }
    public string? Province { get; init; }
    public string? CountryCode { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }

    public CustomerData ToData() => new(Code, Name, TaxId, FiscalAddress,
        PostalCode, City, Province, CountryCode, Email, Phone);
}
