using System.Globalization;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace TFG.Api.Configuration;

public static class DatabaseConnectionConfiguration
{
    private const string SectionName = "Database";
    private const string RuntimeUsername = "tfg_runtime";

    public static string BuildConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionName);
        var host = section["Host"];
        var portText = section["Port"];
        var database = section["Name"];
        var username = section["Username"];
        var password = section["Password"];
        var invalidKeys = new List<string>();

        if (string.IsNullOrWhiteSpace(host))
            invalidKeys.Add("Database:Host");

        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
            invalidKeys.Add("Database:Port");

        if (string.IsNullOrWhiteSpace(database))
            invalidKeys.Add("Database:Name");

        if (string.IsNullOrWhiteSpace(username))
            invalidKeys.Add("Database:Username");
        else if (!string.Equals(username, RuntimeUsername, StringComparison.Ordinal))
            invalidKeys.Add("Database:Username (debe ser tfg_runtime)");

        if (string.IsNullOrWhiteSpace(password))
            invalidKeys.Add("Database:Password");

        if (invalidKeys.Count > 0)
            throw new InvalidOperationException(
                $"Configuración PostgreSQL ausente o inválida: {string.Join(", ", invalidKeys)}.");

        try
        {
            return new NpgsqlConnectionStringBuilder
            {
                Host = host!.Trim(),
                Port = port,
                Database = database!.Trim(),
                Username = username!,
                Password = password!
            }.ConnectionString;
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException(
                "Configuración PostgreSQL inválida en Database:Host, Database:Port, Database:Name o Database:Username.");
        }
    }
}
