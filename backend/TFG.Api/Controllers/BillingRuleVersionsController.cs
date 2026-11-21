using Microsoft.AspNetCore.Mvc;
using TFG.Api.Authorization;
using TFG.Application.Authorization;
using TFG.Application.BillingRules;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/fiscal/rule-versions")]
[RequireOrganizationPermission(OrganizationPermission.ManageFiscalSettings)]
public sealed class BillingRuleVersionsController(
    BillingRuleVersionService service,
    ICurrentOrganizationAccess currentAccess) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BillingRuleVersionView>>> List(CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        return Ok(await service.ListAsync(organizationId, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BillingRuleVersionView>> Get(Guid id, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        var version = await service.GetAsync(organizationId, id, cancellationToken);
        return version is null ? NotFound() : Ok(version);
    }

    [HttpPost]
    public async Task<ActionResult<BillingRuleVersionView>> Create(BillingRuleVersionRequest request, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var version = await service.CreateAsync(organizationId, request.ToData(), cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = version.Id }, version);
        }
        catch (BillingRuleValidationException exception) { return ValidationError(exception); }
        catch (BillingRuleConflictException exception) { return Conflict(new { error = exception.Message }); }
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<BillingRuleVersionView>> Update(Guid id, BillingRuleVersionRequest request, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var version = await service.UpdateAsync(organizationId, id, request.ToData(), cancellationToken);
            return version is null ? NotFound() : Ok(version);
        }
        catch (BillingRuleValidationException exception) { return ValidationError(exception); }
        catch (BillingRuleConflictException exception) { return Conflict(new { error = exception.Message }); }
    }

    private static BadRequestObjectResult ValidationError(BillingRuleValidationException exception)
        => new(new ValidationProblemDetails(exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
}

public sealed class BillingRuleVersionRequest
{
    public DateOnly? EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public IReadOnlyList<VatRuleData>? VatRules { get; init; } = [];
    public IReadOnlyList<ExemptionReasonData>? ExemptionReasons { get; init; } = [];
    public IReadOnlyList<WithholdingRuleData>? WithholdingRules { get; init; } = [];

    public BillingRuleVersionData ToData() => new(EffectiveFrom, EffectiveTo,
        VatRules ?? [], ExemptionReasons ?? [], WithholdingRules ?? []);
}
