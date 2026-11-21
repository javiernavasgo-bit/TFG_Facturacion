using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;

namespace TFG.Migrator.Preflight;

public sealed record MigratorOptions(
    MigratorMode Mode,
    string Host,
    int Port,
    string Database,
    string Username,
    string EffectiveRole,
    string Password,
    string? ExpectedClusterName = null)
{
    public const string OwnerRole = "tfg_owner";
    public const string MigratorRole = "tfg_migrator";
    public const string RuntimeRole = "tfg_runtime";
    public const string DevelopmentDatabase = "tfg_facturacion";
    public const string TestDatabase = "tfg_rls_isolation_test";
    public const string DevelopmentPasswordVariable = "TFG_MIGRATIONS_PASSWORD";
    public const string TestPasswordVariable = "TFG_RLS_TEST_MIGRATOR_PASSWORD";
    public const string InstallationPasswordVariable = "TFG_INSTALLATION_TEST_MIGRATOR_PASSWORD";
    public const string InstallationClusterVariable = "TFG_INSTALLATION_TEST_CLUSTER_NAME";

    internal string ApplicationName => Mode switch
    {
        MigratorMode.Development => "TFG.Migrator development preflight",
        MigratorMode.IsolatedInstallation => "TFG.Migrator isolated-installation preflight",
        _ => "TFG.Migrator temporary-test preflight"
    };

    internal static bool IsInstallationClusterName(string? name) =>
        name is not null && Regex.IsMatch(name, @"\Atfg-install-[0-9a-fA-F]{32}\z");

    public override string ToString() =>
        $"MigratorOptions {{ Mode = {Mode}, Host = {Host}, Port = {Port}, Database = {Database}, " +
        $"Username = {Username}, EffectiveRole = {EffectiveRole}, Password = [REDACTED] }}";

    public static bool TryCreate(
        IReadOnlyDictionary<string, string?> environment,
        out MigratorOptions? options,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var problems = new List<string>();
        options = null;

        string? Get(string name) => environment.TryGetValue(name, out var value) ? value : null;

        var modeText = Get("TFG_MIGRATOR_MODE");
        var mode = modeText switch
        {
            "test" => MigratorMode.TemporaryTests,
            "development" => MigratorMode.Development,
            "isolated-installation" => MigratorMode.IsolatedInstallation,
            _ => (MigratorMode?)null
        };
        if (mode is null)
        {
            problems.Add("TFG_MIGRATOR_MODE debe ser 'test', 'development' o 'isolated-installation'.");
            errors = problems;
            return false;
        }

        if (!string.IsNullOrWhiteSpace(Get("TFG_MIGRATOR_CONNECTION_STRING")))
            problems.Add("No se permite configurar una cadena de conexión completa.");
        if (!string.IsNullOrWhiteSpace(Get("TFG_MIGRATOR_OPTIONS")))
            problems.Add("No se permite configurar opciones Npgsql externas.");

        var host = Get("TFG_MIGRATOR_HOST");
        var portText = Get("TFG_MIGRATOR_PORT");
        var database = Get("TFG_MIGRATOR_DATABASE");
        var username = Get("TFG_MIGRATOR_USERNAME");
        var effectiveRole = Get("TFG_MIGRATOR_EFFECTIVE_ROLE");
        var passwordName = mode switch
        {
            MigratorMode.Development => DevelopmentPasswordVariable,
            MigratorMode.IsolatedInstallation => InstallationPasswordVariable,
            _ => TestPasswordVariable
        };
        var clusterName = mode == MigratorMode.IsolatedInstallation ? Get(InstallationClusterVariable) : null;
        var password = Get(passwordName);

        if (string.IsNullOrWhiteSpace(host))
            problems.Add("Falta TFG_MIGRATOR_HOST.");
        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            problems.Add("TFG_MIGRATOR_PORT debe ser un puerto válido.");
            port = 0;
        }
        if (string.IsNullOrWhiteSpace(database))
            problems.Add("Falta TFG_MIGRATOR_DATABASE.");
        if (string.IsNullOrWhiteSpace(username))
            problems.Add("Falta TFG_MIGRATOR_USERNAME.");
        if (string.IsNullOrWhiteSpace(effectiveRole))
            problems.Add("Falta TFG_MIGRATOR_EFFECTIVE_ROLE.");
        if (string.IsNullOrWhiteSpace(password))
            problems.Add($"Falta la credencial requerida en {passwordName}.");

        if (!string.Equals(host, "127.0.0.1", StringComparison.Ordinal))
            problems.Add("El host autorizado debe ser 127.0.0.1.");
        if (!string.Equals(username, MigratorRole, StringComparison.Ordinal))
            problems.Add($"El usuario autorizado debe ser {MigratorRole}.");
        if (!string.Equals(effectiveRole, OwnerRole, StringComparison.Ordinal))
            problems.Add($"El rol efectivo autorizado debe ser {OwnerRole}.");

        if (mode == MigratorMode.Development)
        {
            if (port != 5432)
                problems.Add("El modo development solo permite el puerto 5432.");
            if (!string.Equals(database, DevelopmentDatabase, StringComparison.Ordinal))
                problems.Add($"El modo development solo permite la base {DevelopmentDatabase}.");
        }
        else if (mode == MigratorMode.IsolatedInstallation)
        {
            if (port is 5432 or 55432)
                problems.Add("El modo isolated-installation excluye los puertos 5432 y 55432.");
            if (!string.Equals(database, DevelopmentDatabase, StringComparison.Ordinal))
                problems.Add($"El modo isolated-installation solo permite la base {DevelopmentDatabase}.");
            if (!IsInstallationClusterName(clusterName))
                problems.Add($"{InstallationClusterVariable} debe tener el formato tfg-install- seguido de 32 caracteres hexadecimales.");
            if (!string.IsNullOrWhiteSpace(Get("PGOPTIONS")))
                problems.Add("El modo isolated-installation no admite PGOPTIONS heredado.");
        }
        else
        {
            if (!string.Equals(Get("TFG_RLS_TEST_MODE"), "native", StringComparison.Ordinal)
                && !string.Equals(Get("TFG_RLS_TEST_MODE"), "docker", StringComparison.Ordinal))
            {
                problems.Add("El modo test requiere TFG_RLS_TEST_MODE=native o docker.");
            }
            if (port == 5432)
                problems.Add("El puerto de pruebas no puede ser el puerto de desarrollo 5432.");
            if (port == 55432)
                problems.Add("El puerto de pruebas no puede ser el puerto reservado al clúster demo 55432.");
            if (!string.Equals(database, TestDatabase, StringComparison.Ordinal))
                problems.Add($"El modo test solo permite la base temporal {TestDatabase}.");
        }

        if (problems.Count > 0)
        {
            errors = problems;
            return false;
        }

        options = new MigratorOptions(
            mode!.Value,
            host!,
            port,
            database!,
            username!,
            effectiveRole!,
            password!,
            clusterName);
        errors = Array.Empty<string>();
        return true;
    }

    public NpgsqlConnectionStringBuilder BuildConnectionString()
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = Host,
            Port = Port,
            Database = Database,
            Username = Username,
            Password = Password,
            Options = $"-c role={OwnerRole}",
            Pooling = false,
            Timeout = 5,
            CommandTimeout = 10,
            ApplicationName = ApplicationName,
            PersistSecurityInfo = false
        };

        return builder;
    }
}
