using TFG.Migrator.Preflight;

namespace TFG.Migrator.Execution;

public static class MigrationTargetPolicy
{
    public static bool IsAllowed(MigratorOptions options, bool explicitlyAuthorizeDevelopment)
        => IsAllowed(options, explicitlyAuthorizeDevelopment ? MigratorMode.Development : MigratorMode.TemporaryTests);

    public static bool IsAllowed(MigratorOptions options, MigratorMode operationMode)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.Equals(options.Host, "127.0.0.1", StringComparison.Ordinal) ||
            !string.Equals(options.Username, MigratorOptions.MigratorRole, StringComparison.Ordinal) ||
            !string.Equals(options.EffectiveRole, MigratorOptions.OwnerRole, StringComparison.Ordinal))
        {
            return false;
        }

        if (options.Mode != operationMode)
            return false;

        if (operationMode == MigratorMode.IsolatedInstallation)
        {
            return options.Port is >= 1 and <= 65535 and not 5432 and not 55432 &&
                string.Equals(options.Database, MigratorOptions.DevelopmentDatabase, StringComparison.Ordinal) &&
                MigratorOptions.IsInstallationClusterName(options.ExpectedClusterName) &&
                !string.IsNullOrWhiteSpace(options.Password);
        }

        if (operationMode == MigratorMode.Development)
        {
            return options.Mode == MigratorMode.Development &&
                options.Port == 5432 &&
                string.Equals(options.Database, MigratorOptions.DevelopmentDatabase, StringComparison.Ordinal);
        }

        return options.Mode == MigratorMode.TemporaryTests &&
            string.Equals(options.Database, MigratorOptions.TestDatabase, StringComparison.Ordinal) &&
            options.Port is > 0 and not 5432 and not 55432;
    }
}
