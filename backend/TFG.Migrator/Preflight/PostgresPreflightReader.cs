using Npgsql;

namespace TFG.Migrator.Preflight;

public sealed class PostgresPreflightReader
{
    public async Task<PreflightSnapshot> ReadAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        var identity = await ReadIdentityAsync(connection, transaction, cancellationToken);
        var roles = await ReadRolesAsync(connection, transaction, cancellationToken);
        var (migratorCanAssumeOwner, runtimeIsMemberOfOwner) =
            await ReadMembershipsAsync(connection, transaction, cancellationToken);
        var runtimePermissions = await ReadRuntimePermissionsAsync(connection, transaction, cancellationToken);
        var schemas = await ReadSchemasAsync(connection, transaction, cancellationToken);
        var extensions = await ReadExtensionsAsync(connection, transaction, cancellationToken);
        var (historyExists, migrationIds) =
            await ReadMigrationHistoryAsync(connection, transaction, cancellationToken);
        var objects = await ReadUserObjectsAsync(connection, transaction, cancellationToken);

        return new PreflightSnapshot(
            identity,
            roles,
            migratorCanAssumeOwner,
            runtimeIsMemberOfOwner,
            runtimePermissions.CanConnect,
            runtimePermissions.CanCreateDatabase,
            runtimePermissions.CanCreateTemporary,
            runtimePermissions.PublicSchemaUsage,
            runtimePermissions.PublicSchemaCreate,
            schemas,
            extensions,
            historyExists,
            migrationIds,
            objects);
    }

    private static async Task<ServerIdentity> ReadIdentityAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT current_database(),
                   COALESCE(host(inet_server_addr()), ''),
                   current_setting('port')::integer,
                   current_setting('server_version_num')::integer,
                   session_user::text,
                   current_user::text,
                   pg_backend_pid(),
                   pg_get_userbyid(d.datdba),
                   pg_get_userbyid(n.nspowner),
                   current_setting('cluster_name')
            FROM pg_database d
            CROSS JOIN pg_namespace n
            WHERE d.datname = current_database() AND n.nspname = 'public';
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("No se pudo verificar la identidad de base y esquema.");

        return new ServerIdentity(
            reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3),
            reader.GetString(4), reader.GetString(5), reader.GetInt32(6),
            reader.GetString(7), reader.GetString(8), reader.GetString(9));
    }

    private static async Task<IReadOnlyDictionary<string, RoleFacts>> ReadRolesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT r.rolname, r.rolcanlogin, r.rolsuper, r.rolcreatedb, r.rolcreaterole,
                   r.rolreplication, r.rolbypassrls,
                   EXISTS (
                       SELECT 1
                       FROM pg_roles granted
                       WHERE granted.oid <> r.oid
                         AND pg_has_role(r.oid, granted.oid, 'MEMBER')
                         AND NOT (r.rolname = 'tfg_migrator' AND granted.rolname = 'tfg_owner')
                         -- PostgreSQL 17 implicitly makes the current database owner a member
                         -- of pg_database_owner; tfg_migrator reaches it through tfg_owner.
                         AND NOT (r.rolname IN ('tfg_owner', 'tfg_migrator')
                                  AND granted.rolname = 'pg_database_owner')
                   )
            FROM pg_roles r
            WHERE r.rolname = ANY (@role_names);
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("role_names", new[]
        {
            MigratorOptions.OwnerRole, MigratorOptions.MigratorRole, MigratorOptions.RuntimeRole
        });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var roles = new Dictionary<string, RoleFacts>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            var role = new RoleFacts(
                reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3),
                reader.GetBoolean(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.GetBoolean(7));
            roles.Add(role.Name, role);
        }
        return roles;
    }

    private static async Task<(bool CanConnect, bool CanCreateDatabase, bool CanCreateTemporary,
        bool PublicSchemaUsage, bool PublicSchemaCreate)> ReadRuntimePermissionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT has_database_privilege('tfg_runtime', current_database(), 'CONNECT'),
                   has_database_privilege('tfg_runtime', current_database(), 'CREATE'),
                   has_database_privilege('tfg_runtime', current_database(), 'TEMP'),
                   has_schema_privilege('tfg_runtime', 'public', 'USAGE'),
                   has_schema_privilege('tfg_runtime', 'public', 'CREATE');
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return (false, true, true, false, true);
        return (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2),
            reader.GetBoolean(3), reader.GetBoolean(4));
    }

    private static async Task<(bool MigratorCanAssumeOwner, bool RuntimeIsMemberOfOwner)> ReadMembershipsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT CASE WHEN migrator.oid IS NULL OR owner_role.oid IS NULL THEN false
                        ELSE pg_has_role(migrator.oid, owner_role.oid, 'SET') END,
                   CASE WHEN runtime.oid IS NULL OR owner_role.oid IS NULL THEN false
                        ELSE pg_has_role(runtime.oid, owner_role.oid, 'MEMBER') END
            FROM (SELECT oid FROM pg_roles WHERE rolname = 'tfg_migrator') migrator
            FULL JOIN (SELECT oid FROM pg_roles WHERE rolname = 'tfg_owner') owner_role ON true
            FULL JOIN (SELECT oid FROM pg_roles WHERE rolname = 'tfg_runtime') runtime ON true
            LIMIT 1;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return (false, false);
        return (reader.GetBoolean(0), reader.GetBoolean(1));
    }

    private static async Task<IReadOnlyList<string>> ReadSchemasAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT nspname
            FROM pg_namespace
            WHERE nspname <> 'pg_catalog'
              AND nspname <> 'information_schema'
              AND nspname NOT LIKE 'pg_toast%'
              AND nspname NOT LIKE 'pg_temp_%'
            ORDER BY nspname;
            """;
        return await ReadStringsAsync(connection, transaction, sql, cancellationToken);
    }

    private static async Task<IReadOnlyList<string>> ReadExtensionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = "SELECT extname FROM pg_extension ORDER BY extname;";
        return await ReadStringsAsync(connection, transaction, sql, cancellationToken);
    }

    private static async Task<(bool Exists, IReadOnlyList<string> MigrationIds)> ReadMigrationHistoryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string existsSql = "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL;";
        await using (var existsCommand = new NpgsqlCommand(existsSql, connection, transaction))
        {
            var exists = (bool)(await existsCommand.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("No se pudo consultar el historial EF."));
            if (!exists)
                return (false, Array.Empty<string>());
        }

        const string migrationsSql = "SELECT \"MigrationId\" FROM public.\"__EFMigrationsHistory\" ORDER BY \"MigrationId\";";
        return (true, await ReadStringsAsync(connection, transaction, migrationsSql, cancellationToken));
    }

    private static async Task<IReadOnlyList<DatabaseObject>> ReadUserObjectsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string relationsSql = """
            SELECT n.nspname, c.relname, c.relkind::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname <> 'pg_catalog'
              AND n.nspname <> 'information_schema'
              AND n.nspname NOT LIKE 'pg_toast%'
              AND n.nspname NOT LIKE 'pg_temp_%'
              AND c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f')
              AND NOT (n.nspname = 'public' AND c.relname = '__EFMigrationsHistory')
            ORDER BY n.nspname, c.relname;
            """;
        const string functionsSql = """
            SELECT n.nspname, p.proname, 'routine'
            FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname <> 'pg_catalog'
              AND n.nspname <> 'information_schema'
              AND n.nspname NOT LIKE 'pg_toast%'
              AND n.nspname NOT LIKE 'pg_temp_%'
            ORDER BY n.nspname, p.proname;
            """;
        const string typesSql = """
            SELECT n.nspname, t.typname, 'type'
            FROM pg_type t
            JOIN pg_namespace n ON n.oid = t.typnamespace
            WHERE n.nspname <> 'pg_catalog'
              AND n.nspname <> 'information_schema'
              AND n.nspname NOT LIKE 'pg_toast%'
              AND n.nspname NOT LIKE 'pg_temp_%'
              AND t.typtype <> 'p'
            ORDER BY n.nspname, t.typname;
            """;

        var objects = new List<DatabaseObject>();
        await using (var command = new NpgsqlCommand(relationsSql, connection, transaction))
            await ReadObjectsAsync(command, objects, cancellationToken);
        await using (var command = new NpgsqlCommand(functionsSql, connection, transaction))
            await ReadObjectsAsync(command, objects, cancellationToken);
        await using (var command = new NpgsqlCommand(typesSql, connection, transaction))
            await ReadObjectsAsync(command, objects, cancellationToken);
        return objects;
    }

    private static async Task ReadObjectsAsync(
        NpgsqlCommand command,
        ICollection<DatabaseObject> objects,
        CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            objects.Add(new DatabaseObject(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
    }

    private static async Task<IReadOnlyList<string>> ReadStringsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
            values.Add(reader.GetString(0));
        return values;
    }
}
