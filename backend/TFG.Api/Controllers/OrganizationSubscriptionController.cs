using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text.Json;
using TFG.Api.Authorization;
using TFG.Api.Subscriptions;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/subscription")]
[RequireOrganizationPermission(OrganizationPermission.ManageSubscription)]
public sealed class OrganizationSubscriptionController(
    ApplicationDbContext db,
    ICurrentOrganizationAccess access,
    IOptions<BillingPlanCatalogOptions> catalog,
    TimeProvider timeProvider) : ControllerBase
{
    [HttpGet("plans")]
    public ActionResult<IReadOnlyList<BillingPlanOptions>> Plans()
        => Ok(catalog.Value.Plans.OrderBy(x => x.Code, StringComparer.Ordinal).ToArray());

    [HttpGet]
    public async Task<IActionResult> Current(CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        var subscription = await db.OrganizationSubscriptions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == org && x.EndedAt == null, ct);
        return subscription is null ? NotFound() : Ok(await ToViewAsync(subscription, timeProvider.GetUtcNow(), ct));
    }

    [HttpPut]
    public async Task<IActionResult> ChangePlan(ChangeOrganizationPlanRequest request, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        var plan = catalog.Value.Find(request.PlanCode);
        if (plan is null || string.IsNullOrWhiteSpace(plan.Name) || plan.MonthlyInvoiceLimit <= 0)
            return BadRequest(new { error = "invalid_configured_plan" });
        if (!await SubscriptionQuota.LockOrganizationAsync(db, org, ct)) return NotFound();

        var now = timeProvider.GetUtcNow();
        var existing = await db.OrganizationSubscriptions.SingleOrDefaultAsync(x => x.OrganizationId == org && x.EndedAt == null, ct);
        if (existing is not null && string.Equals(existing.PlanCode, plan.Code.Trim(), StringComparison.OrdinalIgnoreCase))
            return Ok(await ToViewAsync(existing, now, ct));
        if (existing is not null) existing.EndedAt = now;
        var subscription = SubscriptionQuota.StartPlan(db, org, access.UserId, plan, now, fullInitialQuota: false);
        await db.SaveChangesAsync(ct);
        return Ok(await ToViewAsync(subscription, now, ct));
    }

    [HttpPost("quota-extensions")]
    public async Task<IActionResult> ExtendQuota(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        if (!Guid.TryParseExact(idempotencyKey, "D", out var requestId) || requestId == Guid.Empty)
            return BadRequest(new { error = "valid_idempotency_key_required" });
        if (!await SubscriptionQuota.LockOrganizationAsync(db, org, ct)) return NotFound();

        var eventId = SubscriptionQuota.ExtensionId(org, requestId);
        var previous = await db.AuditEvents.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == eventId
                && x.EventType == SubscriptionQuota.ExtensionEvent, ct);
        if (previous is not null)
            return Ok(new QuotaExtensionView(eventId, SubscriptionQuota.Period(previous.OccurredAt), SubscriptionQuota.ExtensionSize));

        var now = timeProvider.GetUtcNow();
        var subscription = await db.OrganizationSubscriptions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == org && x.EndedAt == null, ct);
        if (subscription is null) return Conflict(new { error = "subscription_required" });
        var quota = await SubscriptionQuota.ReadAsync(db, subscription, now, ct);
        if (quota.Used < quota.Limit) return Conflict(new { error = "monthly_quota_not_exhausted" });
        db.AuditEvents.Add(new AuditEvent
        {
            Id = eventId, OrganizationId = org, ActorUserId = access.UserId,
            EventType = SubscriptionQuota.ExtensionEvent, EntityId = subscription.Id, OccurredAt = now,
            DataJson = JsonSerializer.Serialize(new { quota.Period, Added = SubscriptionQuota.ExtensionSize })
        });
        await db.SaveChangesAsync(ct);
        return Ok(new QuotaExtensionView(eventId, quota.Period, SubscriptionQuota.ExtensionSize));
    }

    private async Task<SubscriptionView> ToViewAsync(OrganizationSubscription x, DateTimeOffset now, CancellationToken ct)
        => new(x.Id, x.PlanCode, x.PlanNameSnapshot, x.MonthlyInvoiceLimit, x.FirstMonthInvoiceLimit,
            x.StartedAt, x.EndedAt, await SubscriptionQuota.ReadAsync(db, x, now, ct));
}

public sealed class ChangeOrganizationPlanRequest { public string? PlanCode { get; init; } }
public sealed record SubscriptionView(Guid Id, string PlanCode, string PlanName, int MonthlyInvoiceLimit,
    int? FirstMonthInvoiceLimit, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, MonthlyQuota Quota);
public sealed record QuotaExtensionView(Guid Id, DateOnly Period, int Added);
