using Microsoft.AspNetCore.Mvc;
using TFG.Api.Authorization;
using TFG.Application.Authorization;
using TFG.Application.BillingSeries;
using TFG.Domain.Entities;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/fiscal/series")]
[RequireOrganizationPermission(OrganizationPermission.ManageFiscalSettings)]
public sealed class InvoiceSeriesController(
    InvoiceSeriesService service,
    ICurrentOrganizationAccess currentAccess) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<InvoiceSeriesView>>> List(CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        return Ok(await service.ListAsync(organizationId, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<InvoiceSeriesView>> Get(Guid id, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        var series = await service.GetAsync(organizationId, id, cancellationToken);
        return series is null ? NotFound() : Ok(series);
    }

    [HttpPost]
    public async Task<ActionResult<InvoiceSeriesView>> Create(InvoiceSeriesRequest request, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var series = await service.CreateAsync(organizationId,
                new InvoiceSeriesData(request.Code, 1, request.FiscalYear, request.DocumentType), cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = series.Id }, series);
        }
        catch (InvoiceSeriesValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
        }
        catch (InvoiceSeriesConflictException exception) { return Conflict(new { error = exception.Message }); }
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<InvoiceSeriesView>> Update(Guid id, InvoiceSeriesUpdateRequest request, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var series = await service.UpdateAsync(organizationId, id,
                new InvoiceSeriesUpdateData(request.Code), cancellationToken);
            return series is null ? NotFound() : Ok(series);
        }
        catch (InvoiceSeriesValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
        }
        catch (InvoiceSeriesConflictException exception) { return Conflict(new { error = exception.Message }); }
    }
}

public sealed class InvoiceSeriesRequest
{
    public string Code { get; init; } = string.Empty;
    public int FiscalYear { get; init; }
    public InvoiceDocumentType? DocumentType { get; init; }
}

public sealed class InvoiceSeriesUpdateRequest
{
    public string Code { get; init; } = string.Empty;
}
