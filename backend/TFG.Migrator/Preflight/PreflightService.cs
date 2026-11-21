using System.Data;
using Npgsql;

namespace TFG.Migrator.Preflight;

public sealed class PreflightService(PostgresPreflightReader reader)
{
    public async Task<PreflightResult> RunAsync(
        MigratorOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var connectionBuilder = options.BuildConnectionString();
        var connectionErrors = ConnectionStringPolicy.Validate(options, connectionBuilder);
        if (connectionErrors.Count > 0)
            return new PreflightResult(connectionErrors);

        await using var connection = new NpgsqlConnection(connectionBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return await RunOnOpenConnectionAsync(options, connection, allowKnownMigrationHistory: false,
            cancellationToken);
    }

    internal async Task<PreflightResult> RunOnOpenConnectionAsync(
        MigratorOptions options,
        NpgsqlConnection connection,
        bool allowKnownMigrationHistory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("La conexión de preflight debe estar abierta.");

        var connectionBuilder = new NpgsqlConnectionStringBuilder(connection.ConnectionString);
        var connectionErrors = ConnectionStringPolicy.ValidateAuthenticatedConnection(options, connectionBuilder);
        if (connectionErrors.Count > 0)
            return new PreflightResult(connectionErrors);

        await using var transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            await ExecuteAsync(connection, transaction, "SET TRANSACTION READ ONLY;", cancellationToken);
            await ExecuteAsync(connection, transaction, "SET LOCAL statement_timeout = '5000ms';", cancellationToken);
            await ExecuteAsync(connection, transaction, "SET LOCAL lock_timeout = '2000ms';", cancellationToken);

            var snapshot = await reader.ReadAsync(connection, transaction, cancellationToken);
            var result = PreflightEvaluator.Evaluate(options, snapshot, allowKnownMigrationHistory);
            await transaction.RollbackAsync(cancellationToken);
            return result;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                // La conexión se cierra inmediatamente; no se exponen detalles que puedan
                // contener parámetros de conexión.
            }
            throw;
        }
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

public static class ConnectionStringPolicy
{
    public static IReadOnlyList<string> Validate(
        MigratorOptions options,
        NpgsqlConnectionStringBuilder builder) =>
        ValidateCore(options, builder, credentialRequired: true);

    internal static IReadOnlyList<string> ValidateAuthenticatedConnection(
        MigratorOptions options,
        NpgsqlConnectionStringBuilder builder) =>
        ValidateCore(options, builder, credentialRequired: false);

    private static IReadOnlyList<string> ValidateCore(
        MigratorOptions options,
        NpgsqlConnectionStringBuilder builder,
        bool credentialRequired)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(builder);
        var errors = new List<string>();
        if (options.Mode == MigratorMode.IsolatedInstallation &&
            !TFG.Migrator.Execution.MigrationTargetPolicy.IsAllowed(options, MigratorMode.IsolatedInstallation))
        {
            errors.Add("El destino de instalación aislada no está autorizado.");
        }

        if (!string.Equals(builder.Host, options.Host, StringComparison.Ordinal))
            errors.Add("La cadena construida no conserva el host validado.");
        if (builder.Port != options.Port)
            errors.Add("La cadena construida no conserva el puerto validado.");
        if (!string.Equals(builder.Database, options.Database, StringComparison.Ordinal))
            errors.Add("La cadena construida no conserva la base validada.");
        if (!string.Equals(builder.Username, MigratorOptions.MigratorRole, StringComparison.Ordinal))
            errors.Add("La cadena construida no usa tfg_migrator.");
        if (!string.Equals(builder.Options, $"-c role={MigratorOptions.OwnerRole}", StringComparison.Ordinal))
            errors.Add("Las opciones Npgsql no establecen exclusivamente el rol efectivo previsto.");
        if (builder.Pooling)
            errors.Add("El preflight requiere pooling deshabilitado.");
        if (!string.Equals(builder.ApplicationName, options.ApplicationName, StringComparison.Ordinal))
        {
            errors.Add("ApplicationName no coincide con el modo validado.");
        }
        if (credentialRequired && string.IsNullOrWhiteSpace(builder.Password))
            errors.Add("La cadena construida no tiene credencial.");

        return errors;
    }
}
