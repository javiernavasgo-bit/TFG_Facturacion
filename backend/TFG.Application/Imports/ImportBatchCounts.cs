using TFG.Domain.Entities;

namespace TFG.Application.Imports;

/// <summary>
/// Calcula los contadores de resultados a partir de sus estados, que son
/// mutuamente excluyentes. El total de elementos detectados incluye también
/// los pendientes y los que están en procesamiento. Solo los lotes finalizados
/// cumplen la condición de que la suma de los resultados coincida con el total.
/// </summary>
public sealed record ImportBatchCounts(
    int Detected, int Processed, int Drafts, int Rejected, int Duplicates, int Failed,
    ImportBatchStatus? TerminalStatus)
{
    /// <summary>
    /// Aplica conjuntamente el cambio de un resultado a su estado final y la
    /// actualización del contador correspondiente, dentro de la unidad de trabajo
    /// actual. El código que llama a este método también debe proteger el cambio
    /// de estado almacenado frente a modificaciones concurrentes.
    /// </summary>
    public static bool TryApplyTerminalTransition(
        ImportBatch batch, ImportResult result, ImportResultStatus terminalStatus)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(result);
        if (terminalStatus is not (ImportResultStatus.Processed or ImportResultStatus.Rejected
            or ImportResultStatus.Duplicate or ImportResultStatus.Failed))
            throw new ArgumentOutOfRangeException(nameof(terminalStatus), "El estado debe ser terminal.");

        if (result.Status is not (ImportResultStatus.Pending or ImportResultStatus.Processing))
            return false;

        result.Status = terminalStatus;
        switch (terminalStatus)
        {
            case ImportResultStatus.Processed:
                batch.ProcessedCount++;
                batch.DraftCreatedCount++;
                break;
            case ImportResultStatus.Rejected:
                batch.RejectedCount++;
                break;
            case ImportResultStatus.Duplicate:
                batch.DuplicateCount++;
                break;
            case ImportResultStatus.Failed:
                batch.FailedCount++;
                break;
        }
        return true;
    }

    public static ImportBatchCounts From(IEnumerable<ImportResultStatus> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        var values = statuses.ToArray();
        var pending = values.Any(x => x is ImportResultStatus.Pending or ImportResultStatus.Processing);
        var processed = values.Count(x => x == ImportResultStatus.Processed);
        var rejected = values.Count(x => x == ImportResultStatus.Rejected);
        var duplicates = values.Count(x => x == ImportResultStatus.Duplicate);
        var failed = values.Count(x => x == ImportResultStatus.Failed);
        return new(values.Length, processed, processed,
            rejected, duplicates, failed,
            pending ? null : rejected + failed > 0 ? ImportBatchStatus.CompletedWithErrors : ImportBatchStatus.Completed);
    }

    public void Apply(ImportBatch batch)
    {
        batch.DetectedCount = Detected;
        batch.ProcessedCount = Processed;
        batch.DraftCreatedCount = Drafts;
        batch.RejectedCount = Rejected;
        batch.DuplicateCount = Duplicates;
        batch.FailedCount = Failed;
        if (TerminalStatus is { } status)
        {
            batch.Status = status;
            batch.CompletedAt = DateTimeOffset.UtcNow;
        }
    }
}
