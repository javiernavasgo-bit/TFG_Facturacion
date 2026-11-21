using Microsoft.Extensions.Configuration;
using Npgsql;
using TFG.Api.Configuration;

namespace TFG.Tests;

public sealed class DatabaseConnectionConfigurationTests
{
    private static readonly Dictionary<string, string?> ValidValues = new()
    {
        ["Database:Host"] = "db.example.test",
        ["Database:Port"] = "5544",
        ["Database:Name"] = "tfg_isolated_demo",
        ["Database:Username"] = "tfg_runtime",
        ["Database:Password"] = "test-secret-value"
    };

    [Fact]
    public void ValidConfigurationBuildsExpectedConnection()
    {
        var builder = new NpgsqlConnectionStringBuilder(
            DatabaseConnectionConfiguration.BuildConnectionString(CreateConfiguration(ValidValues)));

        Assert.Equal("db.example.test", builder.Host);
        Assert.Equal(5544, builder.Port);
        Assert.Equal("tfg_isolated_demo", builder.Database);
        Assert.Equal("tfg_runtime", builder.Username);
        Assert.Equal("test-secret-value", builder.Password);
    }

    [Fact]
    public void MissingConfigurationReportsRequiredKeysWithoutSecret()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnectionConfiguration.BuildConnectionString(
                CreateConfiguration(new Dictionary<string, string?>())));

        Assert.Contains("Database:Host", exception.Message);
        Assert.Contains("Database:Port", exception.Message);
        Assert.Contains("Database:Name", exception.Message);
        Assert.Contains("Database:Username", exception.Message);
        Assert.Contains("Database:Password", exception.Message);
        Assert.DoesNotContain("test-secret-value", exception.Message);
    }

    [Theory]
    [InlineData("Database:Host")]
    [InlineData("Database:Port")]
    [InlineData("Database:Name")]
    [InlineData("Database:Username")]
    [InlineData("Database:Password")]
    public void MissingRequiredFieldIsRejected(string key)
    {
        var values = new Dictionary<string, string?>(ValidValues);
        values.Remove(key);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnectionConfiguration.BuildConnectionString(CreateConfiguration(values)));

        Assert.Contains(key, exception.Message);
        Assert.DoesNotContain("test-secret-value", exception.Message);
    }

    [Theory]
    [InlineData("Database:Host")]
    [InlineData("Database:Name")]
    [InlineData("Database:Username")]
    [InlineData("Database:Password")]
    public void EmptyRequiredTextFieldIsRejected(string key)
    {
        var values = new Dictionary<string, string?>(ValidValues) { [key] = "  " };

        var exception = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnectionConfiguration.BuildConnectionString(CreateConfiguration(values)));

        Assert.Contains(key, exception.Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("not-a-port")]
    [InlineData("")]
    public void InvalidPortIsRejected(string port)
    {
        var values = new Dictionary<string, string?>(ValidValues) { ["Database:Port"] = port };

        var exception = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnectionConfiguration.BuildConnectionString(CreateConfiguration(values)));

        Assert.Contains("Database:Port", exception.Message);
    }

    [Fact]
    public void NonRuntimeUsernameIsRejected()
    {
        var values = new Dictionary<string, string?>(ValidValues) { ["Database:Username"] = "postgres" };

        var exception = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnectionConfiguration.BuildConnectionString(CreateConfiguration(values)));

        Assert.Contains("Database:Username", exception.Message);
        Assert.DoesNotContain("postgres", exception.Message);
        Assert.DoesNotContain("test-secret-value", exception.Message);
    }

    [Fact]
    public void ConfigurationDoesNotFallBackToFixedDestination()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnectionConfiguration.BuildConnectionString(CreateConfiguration(
                new Dictionary<string, string?> { ["Database:Password"] = "test-secret-value" })));

        Assert.Contains("Database:Host", exception.Message);
        Assert.Contains("Database:Port", exception.Message);
        Assert.Contains("Database:Name", exception.Message);
        Assert.DoesNotContain("localhost", exception.Message);
        Assert.DoesNotContain("5432", exception.Message);
        Assert.DoesNotContain("tfg_facturacion", exception.Message);
    }

    private static IConfiguration CreateConfiguration(IDictionary<string, string?> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
