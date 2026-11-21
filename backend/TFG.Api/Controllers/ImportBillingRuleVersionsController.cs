using Microsoft.AspNetCore.Mvc;
using TFG.Api.Authorization;
using TFG.Application.Authorization;
using TFG.Application.BillingRules;

namespace TFG.Api.Controllers;

public sealed record ImportBillingRuleVersionOption(
    Guid BillingRuleVersionId,
    int VersionNumber,
    bool IsLocked,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo);

[ApiController]
[Route("api/imports/fiscal-rule-versions")]
[RequireOrganizationPermission(OrganizationPermission.ImportInvoices)]
public sealed class ImportBillingRuleVersionsController(
    BillingRuleVersionService service,
    ICurrentOrganizationAccess currentAccess) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ImportBillingRuleVersionOption>>> List(
        CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId)
            return Unauthorized();

        var versions = await service.ListAsync(organizationId, cancellationToken);
        return Ok(versions.Select(version => new ImportBillingRuleVersionOption(
            version.Id,
            version.VersionNumber,
            version.IsLocked,
            version.EffectiveFrom,
            version.EffectiveTo)).ToArray());
    }
}
