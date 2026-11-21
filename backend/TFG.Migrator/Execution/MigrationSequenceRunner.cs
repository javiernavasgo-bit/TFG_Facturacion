namespace TFG.Migrator.Execution;

public sealed record MigrationSequenceResult(
    IReadOnlyList<string> Applied,
    string? FailedMigrationId)
{
    public bool IsSuccessful => FailedMigrationId is null;
}

public static class MigrationSequenceRunner
{
    public static async Task<MigrationSequenceResult> RunAsync(
        IReadOnlyList<string> pending,
        Func<string, CancellationToken, Task> apply,
        Action<string> log,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(log);

        var applied = new List<string>();
        foreach (var migrationId in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            log($"Aplicando migración {migrationId}.");
            try
            {
                await apply(migrationId, cancellationToken);
                applied.Add(migrationId);
                log($"Migración aplicada: {migrationId}.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                log($"Falló la migración {migrationId}; se detuvo la ejecución.");
                return new MigrationSequenceResult(Array.AsReadOnly(applied.ToArray()), migrationId);
            }
        }

        return new MigrationSequenceResult(Array.AsReadOnly(applied.ToArray()), null);
    }
}
