using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TFG.Application.Integrity;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence;

internal sealed class AuditIntegritySaveChangesInterceptor : SaveChangesInterceptor
{
    internal static readonly AuditIntegritySaveChangesInterceptor Instance = new();

    private AuditIntegritySaveChangesInterceptor() { }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        SealAddedEvents(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        SealAddedEvents(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void SealAddedEvents(DbContext? context)
    {
        if (context is null) return;
        context.ChangeTracker.DetectChanges();
        foreach (var entry in context.ChangeTracker.Entries<AuditEvent>()
                     .Where(x => x.State == EntityState.Added))
        {
            if (entry.Properties.Any(x => x.Metadata.ClrType == typeof(Guid) && x.IsTemporary))
                throw new InvalidOperationException("No se puede sellar un evento con identificadores temporales.");

            var value = entry.Entity;
            var utc = value.OccurredAt.ToUniversalTime();
            // PostgreSQL conserva microsegundos; se descartan los ticks inferiores antes de calcular.
            value.OccurredAt = new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
            value.IntegrityVersion = IntegrityCanonicalizer.CurrentVersion;
            value.IntegrityHash = IntegrityCanonicalizer.Compute(
                IntegrityProjections.Audit(value, IntegrityCanonicalizer.CurrentVersion)).Sha256;
        }
    }
}
