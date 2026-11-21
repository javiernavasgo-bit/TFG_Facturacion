using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace TFG.Infrastructure.Persistence;

public class ApplicationDbContextFactory
    : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("TFG_EF_DESIGN_CONNECTION_STRING");
        var targetDatabase = Environment.GetEnvironmentVariable("TFG_EF_DESIGN_TARGET_DATABASE");
        if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(targetDatabase))
        {
            throw new InvalidOperationException(
                "EF Tools exige TFG_EF_DESIGN_CONNECTION_STRING y TFG_EF_DESIGN_TARGET_DATABASE explícitos; no hay destino predeterminado.");
        }

        NpgsqlConnectionStringBuilder connectionBuilder;
        try
        {
            connectionBuilder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException("La conexión de diseño EF no es válida.", exception);
        }

        if (string.Equals(connectionBuilder.Database, "tfg_facturacion", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "EF Tools bloquea expresamente el destino tfg_facturacion.");
        }

        if (!string.Equals(connectionBuilder.Database, targetDatabase, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "TFG_EF_DESIGN_TARGET_DATABASE no coincide con la base indicada en la conexión de diseño EF.");
        }

        connectionBuilder.ApplicationName = "TFG EF Design Tools";

        var optionsBuilder =
            new DbContextOptionsBuilder<ApplicationDbContext>();

        optionsBuilder.UseNpgsql(
            connectionBuilder.ConnectionString,
            options => options.MigrationsAssembly(
                typeof(ApplicationDbContext).Assembly.FullName));

        return new ApplicationDbContext(optionsBuilder.Options);
    }
}
