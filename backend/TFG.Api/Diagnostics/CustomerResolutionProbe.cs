using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Diagnostics;

internal sealed class CustomerResolutionProbe(
    ApplicationDbContext dbContext,
    ILogger<CustomerResolutionProbe> logger)
{
    private const string Savepoint = "diagnostics_customer_resolution";
    private const string CatalogQuery = """
        SELECT current_database()::text, session_user::text, current_user::text,
               pg_catalog.pg_backend_pid(), pg_catalog.current_schemas(true)::text[],
               n.nspname::text, c.relname::text,
               c.oid IS NOT NULL AND c.oid = pg_catalog.to_regclass('public."Customer"'),
               EXISTS (
                   SELECT 1 FROM pg_catalog.pg_attribute a
                   WHERE a.attrelid = c.oid AND a.attname = 'IsActive'
                     AND a.attnum > 0 AND NOT a.attisdropped
               )
        FROM (SELECT pg_catalog.to_regclass('"Customer"') AS oid) resolved
        LEFT JOIN pg_catalog.pg_class c ON c.oid = resolved.oid
        LEFT JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        """;

    public async Task ObserveAsync(string traceId, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested
            || !dbContext.Database.IsNpgsql()
            || dbContext.Database.CurrentTransaction is not { SupportsSavepoints: true } transaction
            || dbContext.Database.GetDbConnection() is not NpgsqlConnection { State: ConnectionState.Open } connection
            || transaction.GetDbTransaction() is not NpgsqlTransaction postgresTransaction
            || postgresTransaction.Connection != connection)
        {
            return;
        }

        var savepointCreated = false;
        try
        {
            // PostgreSQL deja la transacción abortada si falla una sentencia. La sonda solo se ejecuta
            // cuando sus errores pueden aislarse mediante un savepoint ya establecido.
            await transaction.CreateSavepointAsync(Savepoint, CancellationToken.None);
            savepointCreated = true;

            await using var command = new NpgsqlCommand(CatalogQuery, connection, postgresTransaction)
            {
                CommandTimeout = 2
            };
            string database, sessionUser, currentUser, searchPath, schema, relation;
            int backendPid;
            bool? resolvesPublicCustomer;
            bool hasIsActive;
            await using (var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken))
            {
                if (!await reader.ReadAsync(cancellationToken))
                    throw new InvalidOperationException();

                database = reader.GetString(0);
                sessionUser = reader.GetString(1);
                currentUser = reader.GetString(2);
                backendPid = reader.GetInt32(3);
                searchPath = string.Join(", ", reader.GetFieldValue<string[]>(4));
                schema = reader.IsDBNull(5) ? "(sin resolver)" : reader.GetString(5);
                relation = reader.IsDBNull(6) ? "(sin resolver)" : reader.GetString(6);
                resolvesPublicCustomer = reader.IsDBNull(7) ? null : reader.GetBoolean(7);
                hasIsActive = reader.GetBoolean(8);
            }

            await transaction.ReleaseSavepointAsync(Savepoint, CancellationToken.None);
            savepointCreated = false;

            logger.LogInformation(
                "CustomerResolution Trace={TraceId} Database={Database} SessionUser={SessionUser} "
                + "CurrentUser={CurrentUser} BackendPid={BackendPid} EffectiveSearchPath={SearchPath} "
                + "Schema={Schema} Relation={Relation} IsPublicCustomer={IsPublicCustomer} HasIsActive={HasIsActive}",
                traceId, database, sessionUser, currentUser, backendPid, searchPath,
                schema, relation, resolvesPublicCustomer, hasIsActive);
        }
        catch (Exception exception)
        {
            if (savepointCreated)
            {
                try
                {
                    await transaction.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                }
                catch (Exception)
                {
                    logger.LogWarning("CustomerResolution Trace={TraceId} Stage=SavepointRecovery", traceId);
                    return;
                }
            }

            logger.LogWarning("CustomerResolution Trace={TraceId} Stage={Stage} SQLSTATE={SqlState}",
                traceId, savepointCreated ? "Catalog" : "Savepoint", (exception as PostgresException)?.SqlState);
        }
    }
}
