namespace TFG.Migrator.Preflight;

public static class PreflightEvaluator
{
    private static readonly string[] ExpectedMigrationIdValues =
    [
        "20261102103234_InitialIdentityAndOrganization",
        "20261102123832_EnableOrganizationRls",
        "20261102142620_AddOrganizationPermissionGrants",
        "20261103120000_RestrictOrganizationMembershipRead",
        "20261103155133_AddCustomer",
        "20261103161726_AddProduct",
        "20261103163720_AddBillingRulesAndInvoiceSeries",
        "20261103183201_AddInvoiceDrafts",
        "20261105172729_TransactionalInvoiceIssuance",
        "20261105182639_InvoiceRectificationAndCancellation",
        "20261105200545_AddInvoiceImportPersistence",
        "20261107175927_AddImportResultFailures",
        "20261108121921_AddImportResultErrorDetails",
        "20261111094651_AddCustomerActivation",
        "20261123083747_AddImportBatchInitiatedByUserId",
        "20261124083217_AddAuditEventIntegrity",
        "20261124125202_AddInvoiceIntegrity"
    ];

    public static IReadOnlyList<string> ExpectedMigrationIds { get; } =
        Array.AsReadOnly(ExpectedMigrationIdValues);

    public static PreflightResult Evaluate(
        MigratorOptions options,
        PreflightSnapshot snapshot,
        bool allowKnownMigrationHistory = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);

        var errors = new List<string>();
        var identity = snapshot.Identity;

        if (!string.Equals(identity.Database, options.Database, StringComparison.Ordinal))
            errors.Add("La base efectiva no coincide con la base autorizada.");
        if (options.Mode == MigratorMode.IsolatedInstallation
            ? !string.Equals(identity.ServerAddress, "127.0.0.1", StringComparison.Ordinal)
            : !IsLoopbackAddress(identity.ServerAddress))
            errors.Add("La dirección efectiva del servidor no es 127.0.0.1.");
        if (options.Mode == MigratorMode.IsolatedInstallation &&
            (!MigratorOptions.IsInstallationClusterName(options.ExpectedClusterName) ||
             !string.Equals(identity.ClusterName, options.ExpectedClusterName, StringComparison.Ordinal)))
        {
            errors.Add("cluster_name no coincide con el clúster temporal autorizado.");
        }
        if (identity.ServerPort != options.Port)
            errors.Add("El puerto efectivo del servidor no coincide con el puerto autorizado.");
        if (identity.ServerVersionNumber / 10000 != 17)
            errors.Add("El servidor no es PostgreSQL 17.");
        if (!string.Equals(identity.SessionUser, MigratorOptions.MigratorRole, StringComparison.Ordinal))
            errors.Add("session_user no es tfg_migrator.");
        if (!string.Equals(identity.CurrentUser, MigratorOptions.OwnerRole, StringComparison.Ordinal))
            errors.Add("current_user no es tfg_owner.");
        if (!string.Equals(identity.DatabaseOwner, MigratorOptions.OwnerRole, StringComparison.Ordinal))
            errors.Add("El propietario de la base debe ser tfg_owner.");
        if (!string.Equals(identity.PublicSchemaOwner, MigratorOptions.OwnerRole, StringComparison.Ordinal))
            errors.Add("El propietario de public debe ser tfg_owner.");

        ValidateRole(snapshot.Roles, MigratorOptions.OwnerRole, canLogin: false, errors);
        ValidateRole(snapshot.Roles, MigratorOptions.MigratorRole, canLogin: true, errors);
        ValidateRole(snapshot.Roles, MigratorOptions.RuntimeRole, canLogin: true, errors);

        if (!snapshot.MigratorCanAssumeOwner)
            errors.Add("tfg_migrator no puede asumir el rol tfg_owner.");
        if (snapshot.RuntimeIsMemberOfOwner)
            errors.Add("tfg_runtime no debe pertenecer a tfg_owner.");
        if (!snapshot.RuntimeCanConnect)
            errors.Add("tfg_runtime debe tener CONNECT sobre la base.");
        if (snapshot.RuntimeCanCreateDatabaseObjects)
            errors.Add("tfg_runtime no debe tener CREATE sobre la base.");
        if (snapshot.RuntimeCanCreateTemporaryObjects)
            errors.Add("tfg_runtime no debe tener TEMP sobre la base.");
        if (!snapshot.RuntimeCanUsePublicSchema)
            errors.Add("tfg_runtime debe tener USAGE sobre public.");
        if (snapshot.RuntimeCanCreateInPublicSchema)
            errors.Add("tfg_runtime no debe tener CREATE sobre public.");

        if (snapshot.MigrationHistoryExists)
        {
            var appliedIds = snapshot.MigrationIds;
            for (var index = 0; index < appliedIds.Count; index++)
            {
                var migrationId = appliedIds[index];
                if (!ExpectedMigrationIdValues.Contains(migrationId, StringComparer.Ordinal))
                {
                    errors.Add($"El historial contiene una migración desconocida: {migrationId}.");
                    break;
                }
                if (index >= ExpectedMigrationIdValues.Length ||
                    !string.Equals(migrationId, ExpectedMigrationIdValues[index], StringComparison.Ordinal))
                {
                    errors.Add("El historial de migraciones no coincide con un prefijo ordenado de las migraciones oficiales.");
                    break;
                }
            }

            if (!allowKnownMigrationHistory)
                errors.Add("El preflight de esta fase requiere una base sin historial de migraciones.");
        }
        else if (snapshot.MigrationIds.Count > 0)
        {
            errors.Add("Se informaron migraciones aunque no existe __EFMigrationsHistory.");
        }

        if (snapshot.UserSchemas.Any(x => !string.Equals(x, "public", StringComparison.Ordinal)))
            errors.Add("Se encontraron esquemas de usuario distintos de public.");
        if (snapshot.Extensions.Any(x => !string.Equals(x, "plpgsql", StringComparison.Ordinal)))
            errors.Add("Se encontraron extensiones distintas de plpgsql.");
        if (snapshot.UserObjects.Count > 0 &&
            (!allowKnownMigrationHistory || !snapshot.MigrationHistoryExists || snapshot.MigrationIds.Count == 0))
        {
            var sample = string.Join(", ", snapshot.UserObjects.Take(5)
                .Select(x => $"{x.Schema}.{x.Name} ({x.Kind})"));
            errors.Add($"Se encontraron objetos de usuario antes de las migraciones: {sample}.");
        }

        return new PreflightResult(errors);
    }

    private static bool IsLoopbackAddress(string address) =>
        string.Equals(address, "127.0.0.1", StringComparison.Ordinal) ||
        string.Equals(address, "127.0.0.1/32", StringComparison.Ordinal);

    private static void ValidateRole(
        IReadOnlyDictionary<string, RoleFacts> roles,
        string name,
        bool canLogin,
        ICollection<string> errors)
    {
        if (!roles.TryGetValue(name, out var role))
        {
            errors.Add($"No existe el rol requerido {name}.");
            return;
        }

        if (role.CanLogin != canLogin)
            errors.Add($"El atributo LOGIN de {name} no coincide con el esperado.");
        if (role.IsSuperuser || role.CanCreateDatabase || role.CanCreateRoles || role.CanReplicate ||
            role.CanBypassRls)
            errors.Add($"{name} tiene privilegios administrativos no permitidos.");
        if (role.HasUnexpectedRoleMembership)
            errors.Add($"{name} tiene una membresía de rol no permitida.");
    }
}
