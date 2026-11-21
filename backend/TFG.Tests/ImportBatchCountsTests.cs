using TFG.Application.Imports;
using TFG.Domain.Entities;

namespace TFG.Tests;

public sealed class ImportBatchCountsTests
{
    [Fact]
    public void CountsTerminalStatesInMutuallyExclusiveCounters()
    {
        var counts = ImportBatchCounts.From([
            ImportResultStatus.Processed,
            ImportResultStatus.Rejected,
            ImportResultStatus.Duplicate,
            ImportResultStatus.Failed,
            ImportResultStatus.Failed
        ]);

        Assert.Equal(5, counts.Detected);
        Assert.Equal(1, counts.Processed);
        Assert.Equal(1, counts.Drafts);
        Assert.Equal(1, counts.Rejected);
        Assert.Equal(1, counts.Duplicates);
        Assert.Equal(2, counts.Failed);
        Assert.Equal(ImportBatchStatus.CompletedWithErrors, counts.TerminalStatus);
        Assert.Equal(counts.Detected,
            counts.Processed + counts.Rejected + counts.Duplicates + counts.Failed);

        var batch = new ImportBatch();
        counts.Apply(batch);
        Assert.Equal(5, batch.DetectedCount);
        Assert.Equal(1, batch.ProcessedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Equal(1, batch.DuplicateCount);
        Assert.Equal(counts.Failed, batch.FailedCount);
        Assert.Equal(counts.Drafts, batch.DraftCreatedCount);
        Assert.Equal(batch.DetectedCount,
            batch.ProcessedCount + batch.RejectedCount + batch.DuplicateCount + batch.FailedCount);
        Assert.Equal(ImportBatchStatus.CompletedWithErrors, batch.Status);
        Assert.NotNull(batch.CompletedAt);
    }

    [Fact]
    public void ThreeProcessedAndOneRejectedKeepProcessedCountAtThree()
    {
        var counts = ImportBatchCounts.From([
            ImportResultStatus.Processed,
            ImportResultStatus.Processed,
            ImportResultStatus.Processed,
            ImportResultStatus.Rejected
        ]);

        Assert.Equal(4, counts.Detected);
        Assert.Equal(3, counts.Processed);
        Assert.Equal(1, counts.Rejected);
        Assert.Equal(0, counts.Duplicates);
        Assert.Equal(0, counts.Failed);
        Assert.Equal(ImportBatchStatus.CompletedWithErrors, counts.TerminalStatus);
        var batch = new ImportBatch();
        counts.Apply(batch);
        Assert.Equal(4, batch.DetectedCount);
        Assert.Equal(3, batch.ProcessedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Equal(0, batch.DuplicateCount);
        Assert.Equal(0, batch.FailedCount);
        Assert.Equal(batch.DetectedCount,
            batch.ProcessedCount + batch.RejectedCount + batch.DuplicateCount + batch.FailedCount);
        Assert.Equal(counts.Detected,
            counts.Processed + counts.Rejected + counts.Duplicates + counts.Failed);
    }

    [Fact]
    public void FullyProcessedBatchUsesProcessedCountAndCompletesSuccessfully()
    {
        var counts = ImportBatchCounts.From([
            ImportResultStatus.Processed,
            ImportResultStatus.Processed,
            ImportResultStatus.Processed
        ]);

        Assert.Equal(3, counts.Detected);
        Assert.Equal(3, counts.Processed);
        Assert.Equal(3, counts.Drafts);
        Assert.Equal(ImportBatchStatus.Completed, counts.TerminalStatus);
    }

    [Fact]
    public void KeepsBatchProcessingWhileAnyItemIsPendingOrProcessing()
    {
        var counts = ImportBatchCounts.From([
            ImportResultStatus.Processed,
            ImportResultStatus.Processing,
            ImportResultStatus.Pending
        ]);

        Assert.Null(counts.TerminalStatus);
        Assert.Equal(3, counts.Detected);
        Assert.Equal(1, counts.Processed);
        Assert.Equal(0, counts.Rejected);
        Assert.Equal(0, counts.Duplicates);
        Assert.Equal(0, counts.Failed);
        Assert.True(counts.Processed < counts.Detected);
    }

    [Theory]
    [InlineData(ImportResultStatus.Pending, ImportResultStatus.Processed)]
    [InlineData(ImportResultStatus.Processing, ImportResultStatus.Processed)]
    [InlineData(ImportResultStatus.Pending, ImportResultStatus.Rejected)]
    [InlineData(ImportResultStatus.Processing, ImportResultStatus.Rejected)]
    [InlineData(ImportResultStatus.Pending, ImportResultStatus.Duplicate)]
    [InlineData(ImportResultStatus.Processing, ImportResultStatus.Duplicate)]
    [InlineData(ImportResultStatus.Pending, ImportResultStatus.Failed)]
    [InlineData(ImportResultStatus.Processing, ImportResultStatus.Failed)]
    public void TerminalTransitionUpdatesOnlyItsCounter(ImportResultStatus previous, ImportResultStatus terminal)
    {
        var batch = new ImportBatch();
        var result = new ImportResult { Status = previous };

        Assert.True(ImportBatchCounts.TryApplyTerminalTransition(batch, result, terminal));
        Assert.Equal(terminal, result.Status);
        Assert.Equal(terminal == ImportResultStatus.Processed ? 1 : 0, batch.ProcessedCount);
        Assert.Equal(terminal == ImportResultStatus.Processed ? 1 : 0, batch.DraftCreatedCount);
        Assert.Equal(terminal == ImportResultStatus.Rejected ? 1 : 0, batch.RejectedCount);
        Assert.Equal(terminal == ImportResultStatus.Duplicate ? 1 : 0, batch.DuplicateCount);
        Assert.Equal(terminal == ImportResultStatus.Failed ? 1 : 0, batch.FailedCount);
    }

    [Theory]
    [InlineData(ImportResultStatus.Processed)]
    [InlineData(ImportResultStatus.Rejected)]
    [InlineData(ImportResultStatus.Duplicate)]
    [InlineData(ImportResultStatus.Failed)]
    public void RepeatingTerminalTransitionDoesNotIncrementAgain(ImportResultStatus terminal)
    {
        var batch = new ImportBatch();
        var result = new ImportResult { Status = ImportResultStatus.Processing };

        Assert.True(ImportBatchCounts.TryApplyTerminalTransition(batch, result, terminal));
        Assert.False(ImportBatchCounts.TryApplyTerminalTransition(batch, result, terminal));

        Assert.Equal(terminal == ImportResultStatus.Processed ? 1 : 0, batch.ProcessedCount);
        Assert.Equal(terminal == ImportResultStatus.Processed ? 1 : 0, batch.DraftCreatedCount);
        Assert.Equal(terminal == ImportResultStatus.Rejected ? 1 : 0, batch.RejectedCount);
        Assert.Equal(terminal == ImportResultStatus.Duplicate ? 1 : 0, batch.DuplicateCount);
        Assert.Equal(terminal == ImportResultStatus.Failed ? 1 : 0, batch.FailedCount);
    }

    [Fact]
    public void PartialBatchCountersRemainConsistentIfProcessingStops()
    {
        var batch = new ImportBatch { Status = ImportBatchStatus.Processing, DetectedCount = 10 };
        var results = Enumerable.Range(0, 10)
            .Select(_ => new ImportResult { Status = ImportResultStatus.Pending }).ToArray();

        for (var i = 0; i < 3; i++)
            Assert.True(ImportBatchCounts.TryApplyTerminalTransition(batch, results[i], ImportResultStatus.Processed));
        for (var i = 3; i < 5; i++)
            Assert.True(ImportBatchCounts.TryApplyTerminalTransition(batch, results[i], ImportResultStatus.Rejected));
        Assert.True(ImportBatchCounts.TryApplyTerminalTransition(batch, results[5], ImportResultStatus.Duplicate));

        Assert.Equal(10, batch.DetectedCount);
        Assert.Equal(3, batch.ProcessedCount);
        Assert.Equal(2, batch.RejectedCount);
        Assert.Equal(1, batch.DuplicateCount);
        Assert.Equal(0, batch.FailedCount);
        Assert.Equal(6, results.Count(x => x.Status is ImportResultStatus.Processed
            or ImportResultStatus.Rejected or ImportResultStatus.Duplicate or ImportResultStatus.Failed));

        var reconciled = ImportBatchCounts.From(results.Select(x => x.Status));
        reconciled.Apply(batch);
        Assert.Equal(3, batch.ProcessedCount);
        Assert.Equal(2, batch.RejectedCount);
        Assert.Equal(1, batch.DuplicateCount);
        Assert.Equal(0, batch.FailedCount);
        Assert.Equal(ImportBatchStatus.Processing, batch.Status);
        Assert.Null(batch.CompletedAt);
    }
}
