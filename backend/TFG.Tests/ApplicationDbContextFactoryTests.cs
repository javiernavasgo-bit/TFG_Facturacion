using Microsoft.EntityFrameworkCore;
using TFG.Infrastructure.Persistence;

namespace TFG.Tests;

[CollectionDefinition("EF design context factory", DisableParallelization = true)]
public sealed class EfDesignFactoryCollection { }

[Collection("EF design context factory")]
public sealed class ApplicationDbContextFactoryTests
{
    private const string ConnectionKey = "TFG_EF_DESIGN_CONNECTION_STRING";
    private const string TargetKey = "TFG_EF_DESIGN_TARGET_DATABASE";

    [Fact]
    public void FactoryRequiresExplicitConnectionAndTarget()
    {
        using var environment = new DesignEnvironment(null, null);
        var error = Assert.Throws<InvalidOperationException>(() => new ApplicationDbContextFactory().CreateDbContext([]));
        Assert.Contains("explícitos", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FactoryRejectsDevelopmentDatabaseEvenWhenExplicitlyRequested()
    {
        using var environment = new DesignEnvironment(
            "Host=127.0.0.1;Port=5432;Database=tfg_facturacion;Username=design_test;Password=placeholder",
            "tfg_facturacion");
        var error = Assert.Throws<InvalidOperationException>(() => new ApplicationDbContextFactory().CreateDbContext([]));
        Assert.Contains("bloquea", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FactoryRejectsTargetThatDoesNotMatchConnectionDatabase()
    {
        using var environment = new DesignEnvironment(
            "Host=127.0.0.1;Port=5432;Database=tfg_temp_test;Username=design_test;Password=placeholder",
            "another_database");
        var error = Assert.Throws<InvalidOperationException>(() => new ApplicationDbContextFactory().CreateDbContext([]));
        Assert.Contains("no coincide", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FactoryAcceptsMatchingExplicitNonDevelopmentTargetWithoutOpeningConnection()
    {
        using var environment = new DesignEnvironment(
            "Host=127.0.0.1;Port=65431;Database=tfg_ef_factory_test;Username=design_test;Password=placeholder",
            "tfg_ef_factory_test");
        using var context = new ApplicationDbContextFactory().CreateDbContext([]);
        Assert.Equal("tfg_ef_factory_test", context.Database.GetDbConnection().Database);
        Assert.False(context.Database.GetDbConnection().State == System.Data.ConnectionState.Open);
    }

    private sealed class DesignEnvironment : IDisposable
    {
        private readonly string? _previousConnection = Environment.GetEnvironmentVariable(ConnectionKey);
        private readonly string? _previousTarget = Environment.GetEnvironmentVariable(TargetKey);

        public DesignEnvironment(string? connection, string? target)
        {
            Environment.SetEnvironmentVariable(ConnectionKey, connection);
            Environment.SetEnvironmentVariable(TargetKey, target);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(ConnectionKey, _previousConnection);
            Environment.SetEnvironmentVariable(TargetKey, _previousTarget);
        }
    }
}
