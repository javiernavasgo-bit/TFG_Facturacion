using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Subscriptions;

public static class SubscriptionQuota
{
    public const int ExtensionSize = 50;
    public const string ExtensionEvent = "Subscription.QuotaExtended";
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    public static DateOnly LocalDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Madrid).DateTime);

    public static DateOnly Period(DateTimeOffset instant)
    {
        var localDate = LocalDate(instant);
        return new DateOnly(localDate.Year, localDate.Month, 1);
    }

    public static int ProratedLimit(int monthlyLimit, DateOnly startDate)
    {
        if (monthlyLimit <= 0) throw new ArgumentOutOfRangeException(nameof(monthlyLimit));
        var days = DateTime.DaysInMonth(startDate.Year, startDate.Month);
        return (int)((long)monthlyLimit * (days - startDate.Day + 1) / days);
    }

    public static async Task<MonthlyQuota> ReadAsync(ApplicationDbContext db, OrganizationSubscription subscription,
        DateTimeOffset now, CancellationToken ct)
    {
        var period = Period(now);
        var start = StartUtc(period);
        var end = StartUtc(period.AddMonths(1));
        var organizationId = subscription.OrganizationId;
        var used = await db.Invoices.LongCountAsync(x => x.OrganizationId == organizationId
            && x.Status == InvoiceStatus.Issued && x.IssuedAt >= start && x.IssuedAt < end, ct);
        var extensions = await db.AuditEvents.LongCountAsync(x => x.OrganizationId == organizationId
            && x.EventType == ExtensionEvent && x.OccurredAt >= start && x.OccurredAt < end, ct);
        var baseLimit = Period(subscription.StartedAt) == period
            ? subscription.FirstMonthInvoiceLimit ?? ProratedLimit(subscription.MonthlyInvoiceLimit, LocalDate(subscription.StartedAt))
            : subscription.MonthlyInvoiceLimit;
        return new MonthlyQuota(period, used, checked(baseLimit + extensions * ExtensionSize));
    }

    public static OrganizationSubscription StartPlan(ApplicationDbContext db, Guid org, Guid actor,
        BillingPlanOptions plan, DateTimeOffset now, bool fullInitialQuota)
    {
        var subscription = new OrganizationSubscription
        {
            Id = Guid.NewGuid(), OrganizationId = org, ChangedByUserId = actor,
            PlanCode = plan.Code.Trim().ToUpperInvariant(), PlanNameSnapshot = plan.Name.Trim(),
            MonthlyInvoiceLimit = plan.MonthlyInvoiceLimit, StartedAt = now,
            FirstMonthInvoiceLimit = fullInitialQuota
                ? plan.MonthlyInvoiceLimit : ProratedLimit(plan.MonthlyInvoiceLimit, LocalDate(now))
        };
        db.OrganizationSubscriptions.Add(subscription);
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(), OrganizationId = org, ActorUserId = actor, OccurredAt = now,
            EventType = fullInitialQuota ? "Subscription.BasicAssigned" : "Subscription.PlanChanged",
            EntityId = subscription.Id,
            DataJson = JsonSerializer.Serialize(new { subscription.PlanCode, subscription.MonthlyInvoiceLimit, subscription.FirstMonthInvoiceLimit })
        });
        return subscription;
    }

    // Es estable por organización y petición, incluso si esta se repite después del cambio de mes.
    // La clave primaria existente de AuditEvent impide insertar un duplicado en la base de datos.
    public static Guid ExtensionId(Guid organizationId, Guid requestId)
    {
        var key = $"FacturaFlow/{ExtensionEvent}/{organizationId:D}/{requestId:D}";
        return new Guid(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
    }

    public static async Task<bool> LockOrganizationAsync(ApplicationDbContext db, Guid org, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("La operación de cuota requiere la transacción RLS de la petición.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "SELECT \"Id\" FROM public.\"Organization\" WHERE \"Id\" = @org FOR UPDATE";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "org";
        parameter.Value = org;
        command.Parameters.Add(parameter);
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    private static DateTimeOffset StartUtc(DateOnly date) =>
        new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Madrid));
}

public sealed record MonthlyQuota(DateOnly Period, long Used, long Limit);
