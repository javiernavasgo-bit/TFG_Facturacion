using Microsoft.EntityFrameworkCore;
using Npgsql;
using TFG.Infrastructure.Persistence;
using TFG.Migrator.Preflight;

namespace TFG.Migrator.Execution;

public sealed record MigrationExecutionResult(
    bool IsApproved,
    MigrationPlan? Plan,
    string? FailedMigrationId,
    string? SafeError);

public sealed class MigratorExecutionService(PreflightService preflightService)
{
    public Task<MigrationExecutionResult> RunMigrationsAsync(
        MigratorOptions options,
        Action<string> log,
        CancellationToken cancellationToken = default)
        => RunMigrationsCoreAsync(options, log, MigratorMode.TemporaryTests, cancellationToken);

    public Task<MigrationExecutionResult> RunDevelopmentMigrationsAsync(
        MigratorOptions options,
        Action<string> log,
        CancellationToken cancellationToken = default)
        => RunMigrationsCoreAsync(options, log, MigratorMode.Development, cancellationToken);

    public Task<MigrationExecutionResult> RunIsolatedInstallationMigrationsAsync(
        MigratorOptions options,
        Action<string> log,
        CancellationToken cancellationToken = default)
        => RunMigrationsCoreAsync(options, log, MigratorMode.IsolatedInstallation, cancellationToken);

    private async Task<MigrationExecutionResult> RunMigrationsCoreAsync(
        MigratorOptions options,
        Action<string> log,
        MigratorMode operationMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);

        if (!MigrationTargetPolicy.IsAllowed(options, operationMode))
        {
            var message = (options.Mode, operationMode) switch
            {
                (MigratorMode.IsolatedInstallation, _) or (_, MigratorMode.IsolatedInstallation)
                    => "La instalación aislada requiere migrate-isolated-installation y un destino temporal autorizado.",
                (MigratorMode.Development, _)
                    => "La migración de desarrollo requiere la operación explícita migrate-development y el destino local autorizado.",
                _ => "Migrate solo está permitido en la base temporal de pruebas y en un puerto temporal autorizado."
            };
            return new MigrationExecutionResult(false, null, null, message);
        }

        var connectionBuilder = options.BuildConnectionString();
        var connectionErrors = ConnectionStringPolicy.Validate(options, connectionBuilder);
        if (connectionErrors.Count > 0)
            return new MigrationExecutionResult(false, null, null, string.Join(" ", connectionErrors));

        await using var connection = new NpgsqlConnection(connectionBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        // El preflight de solo lectura y EF Core usan la misma conexión abierta.
        var preflight = await preflightService.RunOnOpenConnectionAsync(
            options, connection, allowKnownMigrationHistory: true, cancellationToken);
        if (!preflight.IsApproved)
            return new MigrationExecutionResult(false, null, null, string.Join(" ", preflight.Errors));

        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connection, provider => provider.MigrationsAssembly(
                typeof(ApplicationDbContext).Assembly.FullName));
        if (operationMode == MigratorMode.IsolatedInstallation)
            dbOptions.AddInterceptors(new VerifiedSessionInterceptor());

        await using var dbContext = new ApplicationDbContext(dbOptions.Options);
        try
        {
            var available = dbContext.Database.GetMigrations().ToArray();
            var applied = (await dbContext.Database.GetAppliedMigrationsAsync()).ToArray();
            MigrationPlan plan;
            try
            {
                plan = MigrationPlan.Create(PreflightEvaluator.ExpectedMigrationIds, available, applied);
            }
            catch (InvalidOperationException exception)
            {
                return new MigrationExecutionResult(false, null, null, exception.Message);
            }

            foreach (var migrationId in plan.Available)
                log($"Migración disponible: {migrationId}.");
            foreach (var migrationId in plan.Applied)
                log($"Migración ya aplicada: {migrationId}.");
            foreach (var migrationId in plan.Pending)
                log($"Migración pendiente: {migrationId}.");

            var sequenceResult = await MigrationSequenceRunner.RunAsync(
                plan.Pending,
                (migrationId, token) => dbContext.Database.MigrateAsync(migrationId, token),
                log,
                cancellationToken);
            if (!sequenceResult.IsSuccessful)
                return new MigrationExecutionResult(false, plan, sequenceResult.FailedMigrationId,
                    "La migración falló. No se intentaron migraciones posteriores.");

            var finalApplied = (await dbContext.Database.GetAppliedMigrationsAsync()).ToArray();
            if (!finalApplied.SequenceEqual(plan.Available, StringComparer.Ordinal))
                return new MigrationExecutionResult(false, plan, null,
                    "El historial final no coincide con las migraciones oficiales disponibles.");

            return new MigrationExecutionResult(true, plan, null, null);
        }
        catch
        {
            return new MigrationExecutionResult(false, null, null,
                "No se pudo completar la inspección o ejecución de migraciones; no se muestran detalles de conexión.");
        }
    }
}
