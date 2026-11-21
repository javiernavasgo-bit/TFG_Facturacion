using TFG.Domain.Entities;

namespace TFG.Application.Imports;

/// <summary>
/// Derives mutually exclusive outcome counters from result states. Detected includes pending
/// and processing items; only terminal batches satisfy the sum-of-outcomes invariant.
/// </summary>
public sealed record ImportBatchCounts(
    int Detected, int Processed, int Drafts, int Rejected, int Duplicates, int Failed,
    ImportBatchStatus? TerminalStatus)
{
    /// <summary>
    /// Applies one terminal result transition and its batch counter together in the current unit
    /// of work. Callers must also protect the persisted result transition against races.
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
