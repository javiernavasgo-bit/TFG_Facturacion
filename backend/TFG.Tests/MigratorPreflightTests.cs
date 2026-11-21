using Microsoft.EntityFrameworkCore;
using Npgsql;
using TFG.Migrator.Execution;
using TFG.Migrator.Preflight;

namespace TFG.Tests;

public sealed class MigratorPreflightTests
{
    private const string Secret = "migrator-secret-test-only";

    [Theory]
    [InlineData("localhost", "El host autorizado")]
    [InlineData("192.168.1.2", "El host autorizado")]
    public void ConfigurationRejectsUnapprovedHost(string host, string expectedMessage)
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_HOST"] = host;

        AssertInvalidConfiguration(values, expectedMessage);
    }

    [Theory]
    [InlineData("5433", "El modo development solo permite el puerto 5432")]
    [InlineData("0", "TFG_MIGRATOR_PORT debe ser un puerto válido")]
    [InlineData("not-a-port", "TFG_MIGRATOR_PORT debe ser un puerto válido")]
    public void ConfigurationRejectsUnapprovedPort(string port, string expectedMessage)
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_PORT"] = port;

        AssertInvalidConfiguration(values, expectedMessage);
    }

    [Fact]
    public void ConfigurationRejectsUnapprovedDatabase()
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_DATABASE"] = "another_database";

        AssertInvalidConfiguration(values, "El modo development solo permite la base tfg_facturacion");
    }

    [Fact]
    public void ConfigurationRejectsUnapprovedUsername()
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_USERNAME"] = "postgres";

        AssertInvalidConfiguration(values, "El usuario autorizado debe ser tfg_migrator");
    }

    [Fact]
    public void ConfigurationRejectsMissingEffectiveRole()
    {
        var values = ValidDevelopmentEnvironment();
        values.Remove("TFG_MIGRATOR_EFFECTIVE_ROLE");

        AssertInvalidConfiguration(values, "Falta TFG_MIGRATOR_EFFECTIVE_ROLE");
    }

    [Fact]
    public void TestConfigurationRejectsMissingTemporaryCredentialWithoutExposingSecrets()
    {
        var values = ValidTestEnvironment();
        values.Remove(MigratorOptions.TestPasswordVariable);
        values[MigratorOptions.DevelopmentPasswordVariable] = Secret;

        AssertInvalidConfiguration(values, "Falta la credencial requerida");
    }

    [Fact]
    public void ConfigurationRejectsDifferentEffectiveRole()
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_EFFECTIVE_ROLE"] = "postgres";

        AssertInvalidConfiguration(values, "El rol efectivo autorizado debe ser tfg_owner");
    }

    [Fact]
    public void ConfigurationRejectsIncompatibleConnectionInputs()
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_CONNECTION_STRING"] = $"Host=127.0.0.1;Password={Secret}";
        values["TFG_MIGRATOR_OPTIONS"] = "-c role=postgres";

        AssertInvalidConfiguration(values, "No se permite configurar una cadena de conexión completa");
        Assert.Contains("No se permite configurar opciones Npgsql externas.",
            CreateErrors(values));
    }

    [Fact]
    public void ConfigurationRejectsUnknownModeWithoutSecretExposure()
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_MODE"] = "anything";

        AssertInvalidConfiguration(values, "TFG_MIGRATOR_MODE");
    }

    [Fact]
    public void TestModeOnlyAcceptsFixedTemporaryDatabaseOnNonDevelopmentPort()
    {
        var values = ValidTestEnvironment();
        values["TFG_MIGRATOR_DATABASE"] = "tfg_facturacion";
        values["TFG_MIGRATOR_PORT"] = "5432";

        var errors = CreateErrors(values);
        Assert.Contains(errors, x => x.Contains("solo permite la base temporal", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("no puede ser el puerto de desarrollo", StringComparison.Ordinal));
    }

    [Fact]
    public void TestModeAcceptsOnlyTheControlledTemporaryTarget()
    {
        var options = CreateOptions(ValidTestEnvironment());

        Assert.Equal(MigratorMode.TemporaryTests, options.Mode);
        Assert.Equal(MigratorOptions.TestDatabase, options.Database);
        Assert.Equal("127.0.0.1", options.Host);
        Assert.NotEqual(5432, options.Port);
        Assert.NotEqual(55432, options.Port);
    }

    [Fact]
    public void ConnectionPolicyRejectsPoolingAndWrongRoleOptions()
    {
        var options = CreateOptions(ValidDevelopmentEnvironment());
        var builder = options.BuildConnectionString();
        builder.Pooling = true;
        builder.Options = "-c role=postgres";

        var errors = ConnectionStringPolicy.Validate(options, builder);
        Assert.Contains(errors, x => x.Contains("pooling deshabilitado", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("rol efectivo", StringComparison.Ordinal));
    }

    [Fact]
    public void ConnectionPolicyUsesTemporaryLoginAndEffectiveRoleAndRejectsMissingCredential()
    {
        var options = CreateOptions(ValidTestEnvironment());
        var builder = options.BuildConnectionString();

        Assert.Equal(MigratorOptions.MigratorRole, builder.Username);
        Assert.Equal("-c role=tfg_owner", builder.Options);
        Assert.Equal(Secret, builder.Password);
        Assert.Empty(ConnectionStringPolicy.Validate(options, builder));

        builder.Password = string.Empty;
        var validation = ConnectionStringPolicy.Validate(options, builder);

        Assert.Contains(validation, x => x.Contains("no tiene credencial", StringComparison.Ordinal));
        Assert.DoesNotContain(validation, x => x.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluatorRejectsIncorrectDatabaseAndSchemaOwners()
    {
        var snapshot = ValidSnapshot() with
        {
            Identity = ValidSnapshot().Identity with
            {
                DatabaseOwner = "postgres",
                PublicSchemaOwner = "postgres"
            }
        };

        var result = PreflightEvaluator.Evaluate(CreateOptions(ValidDevelopmentEnvironment()), snapshot);

        Assert.Contains(result.Errors, x => x.Contains("propietario de la base", StringComparison.Ordinal));
        Assert.Contains(result.Errors, x => x.Contains("propietario de public", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluatorAcceptsExpectedEmptyDevelopmentPreflightSnapshot()
    {
        var result = PreflightEvaluator.Evaluate(
            CreateOptions(ValidDevelopmentEnvironment()), ValidSnapshot());

        Assert.True(result.IsApproved);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void EvaluatorAllowsKnownMigrationPrefixOnlyForMigrationOperation()
    {
        var snapshot = ValidSnapshot() with
        {
            MigrationHistoryExists = true,
            MigrationIds = PreflightEvaluator.ExpectedMigrationIds.Take(2).ToArray(),
            UserObjects = [new DatabaseObject("public", "Organization", "r")]
        };
        var options = CreateOptions(ValidDevelopmentEnvironment());

        var ordinaryPreflight = PreflightEvaluator.Evaluate(options, snapshot);
        var migrationPreflight = PreflightEvaluator.Evaluate(options, snapshot, allowKnownMigrationHistory: true);

        Assert.Contains(ordinaryPreflight.Errors,
            x => x.Contains("base sin historial", StringComparison.Ordinal));
        Assert.True(migrationPreflight.IsApproved, string.Join("; ", migrationPreflight.Errors));

        var emptyHistoryWithObjects = snapshot with
        {
            MigrationIds = [],
            UserObjects = [new DatabaseObject("public", "Unexpected", "r")]
        };
        var rejected = PreflightEvaluator.Evaluate(
            options, emptyHistoryWithObjects, allowKnownMigrationHistory: true);
        Assert.Contains(rejected.Errors, x => x.Contains("objetos de usuario", StringComparison.Ordinal));
    }

    [Fact]
    public void MigrationPlanReturnsOnlyUnappliedOfficialMigrationsInOrder()
    {
        var expected = PreflightEvaluator.ExpectedMigrationIds;
        var applied = expected.Take(5).ToArray();

        var plan = MigrationPlan.Create(expected, expected, applied);

        Assert.Equal(expected, plan.Available);
        Assert.Equal(applied, plan.Applied);
        Assert.Equal(expected.Skip(5), plan.Pending);
    }

    [Fact]
    public void MigrationPlanIsIdempotentWhenAllOfficialMigrationsAreApplied()
    {
        var expected = PreflightEvaluator.ExpectedMigrationIds;

        var plan = MigrationPlan.Create(expected, expected, expected);

        Assert.Empty(plan.Pending);
    }

    [Fact]
    public void MigrationPlanRejectsUnknownAvailableOrNonPrefixAppliedMigrations()
    {
        var expected = PreflightEvaluator.ExpectedMigrationIds;

        Assert.Throws<InvalidOperationException>(() =>
            MigrationPlan.Create(expected, expected.Append("unexpected").ToArray(), []));
        Assert.Throws<InvalidOperationException>(() =>
            MigrationPlan.Create(expected, expected, [expected[1]]));
    }

    [Fact]
    public async Task MigrationSequenceStopsAtFirstFailure()
    {
        var calls = new List<string>();
        var log = new List<string>();
        var sequence = new[] { "m1", "m2", "m3" };

        var result = await MigrationSequenceRunner.RunAsync(
            sequence,
            (migrationId, _) =>
            {
                calls.Add(migrationId);
                return migrationId == "m2"
                    ? Task.FromException(new InvalidOperationException("test-only failure"))
                    : Task.CompletedTask;
            },
            log.Add);

        Assert.Equal(["m1", "m2"], calls);
        Assert.Equal(["m1"], result.Applied);
        Assert.Equal("m2", result.FailedMigrationId);
        Assert.False(result.IsSuccessful);
        Assert.DoesNotContain(log, line => line.Contains("m3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MigrationModeRejectsDevelopmentTargetBeforeConnecting()
    {
        var options = CreateOptions(ValidDevelopmentEnvironment());
        var service = new MigratorExecutionService(new PreflightService(new PostgresPreflightReader()));

        var result = await service.RunMigrationsAsync(options, _ => { });

        Assert.False(result.IsApproved);
        Assert.Contains("migrate-development", result.SafeError, StringComparison.Ordinal);
    }

    [Fact]
    public void DevelopmentMigrationRequiresExplicitAuthorizationAndExactTarget()
    {
        var options = CreateOptions(ValidDevelopmentEnvironment());

        Assert.False(MigrationTargetPolicy.IsAllowed(options, explicitlyAuthorizeDevelopment: false));
        Assert.True(MigrationTargetPolicy.IsAllowed(options, explicitlyAuthorizeDevelopment: true));
    }

    [Theory]
    [InlineData("Host", "localhost")]
    [InlineData("Port", "5433")]
    [InlineData("Database", "another_database")]
    [InlineData("Username", "postgres")]
    [InlineData("EffectiveRole", "postgres")]
    public void DevelopmentMigrationRejectsEveryDifferentConnectionTarget(string field, string value)
    {
        var options = CreateOptions(ValidDevelopmentEnvironment());
        options = field switch
        {
            "Host" => options with { Host = value },
            "Port" => options with { Port = int.Parse(value) },
            "Database" => options with { Database = value },
            "Username" => options with { Username = value },
            "EffectiveRole" => options with { EffectiveRole = value },
            _ => throw new InvalidOperationException("Unknown test field.")
        };

        Assert.False(MigrationTargetPolicy.IsAllowed(options, explicitlyAuthorizeDevelopment: true));
    }

    [Fact]
    public void TemporaryMigrationTargetRemainsAllowedWithoutDevelopmentAuthorization()
    {
        var options = CreateOptions(ValidTestEnvironment());

        Assert.True(MigrationTargetPolicy.IsAllowed(options, explicitlyAuthorizeDevelopment: false));
        Assert.False(MigrationTargetPolicy.IsAllowed(options, explicitlyAuthorizeDevelopment: true));
        Assert.False(MigrationTargetPolicy.IsAllowed(
            options with { Database = MigratorOptions.DevelopmentDatabase },
            explicitlyAuthorizeDevelopment: false));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1/32")]
    public void EvaluatorAcceptsOnlyLoopbackAddressRepresentations(string address)
    {
        var snapshot = ValidSnapshot() with
        {
            Identity = ValidSnapshot().Identity with { ServerAddress = address }
        };

        var result = PreflightEvaluator.Evaluate(
            CreateOptions(ValidDevelopmentEnvironment()), snapshot);

        Assert.DoesNotContain(result.Errors,
            x => x.Contains("dirección efectiva", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("127.0.0.2")]
    [InlineData("127.0.0.2/32")]
    [InlineData("127.0.0.1/24")]
    [InlineData("::1")]
    public void EvaluatorRejectsNonExactLoopbackAddress(string address)
    {
        var snapshot = ValidSnapshot() with
        {
            Identity = ValidSnapshot().Identity with { ServerAddress = address }
        };

        var result = PreflightEvaluator.Evaluate(
            CreateOptions(ValidDevelopmentEnvironment()), snapshot);

        Assert.Contains(result.Errors, x => x.Contains("dirección efectiva", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tfg_owner", "superuser")]
    [InlineData("tfg_owner", "createdb")]
    [InlineData("tfg_owner", "createrole")]
    [InlineData("tfg_owner", "replication")]
    [InlineData("tfg_owner", "bypassrls")]
    [InlineData("tfg_migrator", "superuser")]
    [InlineData("tfg_migrator", "createdb")]
    [InlineData("tfg_migrator", "createrole")]
    [InlineData("tfg_migrator", "replication")]
    [InlineData("tfg_migrator", "bypassrls")]
    [InlineData("tfg_runtime", "superuser")]
    [InlineData("tfg_runtime", "createdb")]
    [InlineData("tfg_runtime", "createrole")]
    [InlineData("tfg_runtime", "replication")]
    [InlineData("tfg_runtime", "bypassrls")]
    public void EvaluatorRejectsRolesWithAdministrativePrivileges(string roleName, string privilege)
    {
        var snapshot = ValidSnapshot();
        var roles = snapshot.Roles.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        var role = roles[roleName];
        roles[roleName] = privilege switch
        {
            "superuser" => role with { IsSuperuser = true },
            "createdb" => role with { CanCreateDatabase = true },
            "createrole" => role with { CanCreateRoles = true },
            "replication" => role with { CanReplicate = true },
            "bypassrls" => role with { CanBypassRls = true },
            _ => throw new ArgumentOutOfRangeException(nameof(privilege))
        };

        var result = PreflightEvaluator.Evaluate(
            CreateOptions(ValidDevelopmentEnvironment()), snapshot with { Roles = roles });

        Assert.Contains(result.Errors, x => x.Contains($"{roleName} tiene privilegios administrativos", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluatorRejectsIncorrectMembership()
    {
        var result = PreflightEvaluator.Evaluate(
            CreateOptions(ValidDevelopmentEnvironment()),
            ValidSnapshot() with { MigratorCanAssumeOwner = false, RuntimeIsMemberOfOwner = true });

        Assert.Contains(result.Errors, x => x.Contains("tfg_migrator no puede asumir", StringComparison.Ordinal));
        Assert.Contains(result.Errors, x => x.Contains("tfg_runtime no debe pertenecer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tfg_owner")]
    [InlineData("tfg_migrator")]
    [InlineData("tfg_runtime")]
    public void EvaluatorRejectsUnexpectedRoleMembership(string roleName)
    {
        var snapshot = ValidSnapshot();
        var roles = snapshot.Roles.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        roles[roleName] = roles[roleName] with
        {
            HasUnexpectedRoleMembership = true
        };

        var result = PreflightEvaluator.Evaluate(
            CreateOptions(ValidDevelopmentEnvironment()), snapshot with { Roles = roles });

        Assert.Contains(result.Errors, x => x.Contains(
            $"{roleName} tiene una membresía de rol no permitida", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluatorRejectsUnknownMigrationAndUnexpectedObjects()
    {
        var snapshot = ValidSnapshot() with
        {
            MigrationHistoryExists = true,
            MigrationIds = ["unknown_migration"],
            UserObjects = [new DatabaseObject("public", "Unexpected", "r")]
        };

        var result = PreflightEvaluator.Evaluate(
            CreateOptions(ValidDevelopmentEnvironment()), snapshot);

        Assert.Contains(result.Errors, x => x.Contains("migración desconocida", StringComparison.Ordinal));
        Assert.Contains(result.Errors, x => x.Contains("objetos de usuario", StringComparison.Ordinal));
    }

    [Fact]
    public void InvalidConfigurationErrorsNeverContainPassword()
    {
        var values = ValidDevelopmentEnvironment();
        values["TFG_MIGRATOR_HOST"] = "invalid-host";
        values[MigratorOptions.DevelopmentPasswordVariable] = Secret;

        var errors = CreateErrors(values);

        Assert.DoesNotContain(errors, x => x.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public void OptionsSummaryRedactsPassword()
    {
        var options = CreateOptions(ValidDevelopmentEnvironment());

        Assert.DoesNotContain(Secret, options.ToString(), StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", options.ToString(), StringComparison.Ordinal);
    }

    private static void AssertInvalidConfiguration(Dictionary<string, string?> values, string expected)
    {
        var errors = CreateErrors(values);
        Assert.Contains(errors, x => x.Contains(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(errors, x => x.Contains(Secret, StringComparison.Ordinal));
    }

    private static IReadOnlyList<string> CreateErrors(Dictionary<string, string?> values)
    {
        MigratorOptions.TryCreate(values, out _, out var errors);
        return errors;
    }

    private static MigratorOptions CreateOptions(Dictionary<string, string?> values)
    {
        Assert.True(MigratorOptions.TryCreate(values, out var options, out var errors), string.Join("; ", errors));
        return options!;
    }

    private const string InstallationCluster = "tfg-install-0123456789abcdef0123456789ABCDEF";

    [Fact]
    public void InstallationConfigurationAcceptsOnlyTheExplicitTemporaryTarget()
    {
        var options = CreateOptions(ValidInstallationEnvironment());
        Assert.Equal(MigratorMode.IsolatedInstallation, options.Mode);
        Assert.Equal(InstallationCluster, options.ExpectedClusterName);
        var connection = options.BuildConnectionString();
        Assert.Equal("TFG.Migrator isolated-installation preflight", connection.ApplicationName);
        Assert.False(connection.Pooling);
        Assert.Empty(ConnectionStringPolicy.Validate(options, connection));
    }

    [Theory]
    [InlineData("TFG_MIGRATOR_HOST", "localhost")]
    [InlineData("TFG_MIGRATOR_HOST", "127.0.0.1,localhost")]
    [InlineData("TFG_MIGRATOR_PORT", "0")]
    [InlineData("TFG_MIGRATOR_PORT", "65536")]
    [InlineData("TFG_MIGRATOR_PORT", "5432")]
    [InlineData("TFG_MIGRATOR_PORT", "55432")]
    [InlineData("TFG_MIGRATOR_DATABASE", "tfg_rls_isolation_test")]
    [InlineData("TFG_MIGRATOR_USERNAME", "postgres")]
    [InlineData("TFG_MIGRATOR_EFFECTIVE_ROLE", "tfg_runtime")]
    [InlineData(MigratorOptions.InstallationPasswordVariable, null)]
    [InlineData(MigratorOptions.InstallationClusterVariable, null)]
    [InlineData(MigratorOptions.InstallationClusterVariable, "tfg-install-0123456789abcdef0123456789abcdeg")]
    [InlineData(MigratorOptions.InstallationClusterVariable, "tfg-install-0123456789abcdef0123456789abcdef\n")]
    [InlineData("TFG_MIGRATOR_CONNECTION_STRING", "Host=localhost")]
    [InlineData("TFG_MIGRATOR_OPTIONS", "-c role=postgres")]
    [InlineData("PGOPTIONS", "-c role=postgres")]
    public void InstallationConfigurationRejectsInvalidInputs(string key, string? value)
    {
        var values = ValidInstallationEnvironment();
        values[key] = value;
        values[MigratorOptions.DevelopmentPasswordVariable] = Secret;
        values[MigratorOptions.TestPasswordVariable] = Secret;

        Assert.False(MigratorOptions.TryCreate(values, out var options, out var errors));
        Assert.Null(options);
        Assert.DoesNotContain(Secret, string.Join(" ", errors));
    }

    [Theory]
    [InlineData(MigratorMode.IsolatedInstallation, MigratorMode.IsolatedInstallation, true)]
    [InlineData(MigratorMode.IsolatedInstallation, MigratorMode.Development, false)]
    [InlineData(MigratorMode.IsolatedInstallation, MigratorMode.TemporaryTests, false)]
    [InlineData(MigratorMode.Development, MigratorMode.IsolatedInstallation, false)]
    [InlineData(MigratorMode.TemporaryTests, MigratorMode.IsolatedInstallation, false)]
    public void MigrationOperationMustMatchTheMode(MigratorMode mode, MigratorMode operation, bool allowed)
    {
        var options = CreateOptions(mode switch
        {
            MigratorMode.Development => ValidDevelopmentEnvironment(),
            MigratorMode.TemporaryTests => ValidTestEnvironment(),
            _ => ValidInstallationEnvironment()
        });

        Assert.Equal(allowed, MigrationTargetPolicy.IsAllowed(options, operation));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("cluster")]
    [InlineData("session_user")]
    [InlineData("current_user")]
    [InlineData("version")]
    [InlineData("address")]
    [InlineData("port")]
    [InlineData("database")]
    public void InstallationPreflightRequiresTheVerifiedServerIdentity(string? mismatch)
    {
        var options = CreateOptions(ValidInstallationEnvironment());
        var snapshot = ValidSnapshot();
        var identity = snapshot.Identity with { ServerPort = options.Port, ClusterName = InstallationCluster };
        identity = mismatch switch
        {
            "cluster" => identity with { ClusterName = InstallationCluster.ToLowerInvariant() },
            "session_user" => identity with { SessionUser = "postgres" },
            "current_user" => identity with { CurrentUser = "tfg_migrator" },
            "version" => identity with { ServerVersionNumber = 160011 },
            "address" => identity with { ServerAddress = "::1" },
            "port" => identity with { ServerPort = 5432 },
            "database" => identity with { Database = "tfg_rls_isolation_test" },
            _ => identity
        };

        Assert.Equal(mismatch is null,
            PreflightEvaluator.Evaluate(options, snapshot with { Identity = identity }).IsApproved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallationGuardRejectsPhysicalOpeningBeforeNpgsql(bool asyncOpening)
    {
        // Sin cadena de conexión, la prueba nunca puede conectarse a PostgreSQL.
        await using var connection = new NpgsqlConnection();
        var options = new DbContextOptionsBuilder<DbContext>()
            .UseNpgsql(connection)
            .AddInterceptors(new VerifiedSessionInterceptor())
            .Options;
        await using var context = new DbContext(options);

        var error = asyncOpening
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => context.Database.OpenConnectionAsync())
            : Assert.Throws<InvalidOperationException>(() => context.Database.OpenConnection());

        Assert.Contains("después de verificar la sesión", error.Message);
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    private static Dictionary<string, string?> ValidInstallationEnvironment() => new(StringComparer.Ordinal)
    {
        ["TFG_MIGRATOR_MODE"] = "isolated-installation",
        ["TFG_MIGRATOR_HOST"] = "127.0.0.1",
        ["TFG_MIGRATOR_PORT"] = "50890",
        ["TFG_MIGRATOR_DATABASE"] = "tfg_facturacion",
        ["TFG_MIGRATOR_USERNAME"] = "tfg_migrator",
        ["TFG_MIGRATOR_EFFECTIVE_ROLE"] = "tfg_owner",
        [MigratorOptions.InstallationClusterVariable] = InstallationCluster,
        [MigratorOptions.InstallationPasswordVariable] = Secret
    };

    private static Dictionary<string, string?> ValidDevelopmentEnvironment() => new(StringComparer.Ordinal)
    {
        ["TFG_MIGRATOR_MODE"] = "development",
        ["TFG_MIGRATOR_HOST"] = "127.0.0.1",
        ["TFG_MIGRATOR_PORT"] = "5432",
        ["TFG_MIGRATOR_DATABASE"] = "tfg_facturacion",
        ["TFG_MIGRATOR_USERNAME"] = "tfg_migrator",
        ["TFG_MIGRATOR_EFFECTIVE_ROLE"] = "tfg_owner",
        [MigratorOptions.DevelopmentPasswordVariable] = Secret
    };

    private static Dictionary<string, string?> ValidTestEnvironment() => new(StringComparer.Ordinal)
    {
        ["TFG_MIGRATOR_MODE"] = "test",
        ["TFG_RLS_TEST_MODE"] = "native",
        ["TFG_MIGRATOR_HOST"] = "127.0.0.1",
        ["TFG_MIGRATOR_PORT"] = "55433",
        ["TFG_MIGRATOR_DATABASE"] = "tfg_rls_isolation_test",
        ["TFG_MIGRATOR_USERNAME"] = "tfg_migrator",
        ["TFG_MIGRATOR_EFFECTIVE_ROLE"] = "tfg_owner",
        [MigratorOptions.TestPasswordVariable] = Secret
    };

    private static PreflightSnapshot ValidSnapshot() => new(
        new ServerIdentity("tfg_facturacion", "127.0.0.1", 5432, 170011, "tfg_migrator", "tfg_owner", 1234,
            "tfg_owner", "tfg_owner"),
        new Dictionary<string, RoleFacts>(StringComparer.Ordinal)
        {
            ["tfg_owner"] = new("tfg_owner", false, false, false, false, false, false, false),
            ["tfg_migrator"] = new("tfg_migrator", true, false, false, false, false, false, false),
            ["tfg_runtime"] = new("tfg_runtime", true, false, false, false, false, false, false)
        },
        MigratorCanAssumeOwner: true,
        RuntimeIsMemberOfOwner: false,
        RuntimeCanConnect: true,
        RuntimeCanCreateDatabaseObjects: false,
        RuntimeCanCreateTemporaryObjects: false,
        RuntimeCanUsePublicSchema: true,
        RuntimeCanCreateInPublicSchema: false,
        UserSchemas: ["public"],
        Extensions: ["plpgsql"],
        MigrationHistoryExists: false,
        MigrationIds: [],
        UserObjects: []);
}
