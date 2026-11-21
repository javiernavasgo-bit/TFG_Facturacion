using TFG.Migrator.Preflight;

if (args.Length > 1 || (args.Length == 1 && args[0] is not ("preflight" or "migrate" or "migrate-development" or "migrate-isolated-installation")))
{
    Console.Error.WriteLine("Uso: TFG.Migrator [preflight|migrate|migrate-development|migrate-isolated-installation]. No se admiten argumentos de destino ni de conexión.");
    return 2;
}

var operation = args.Length == 0 ? "preflight" : args[0];

var environment = Environment.GetEnvironmentVariables()
    .Cast<System.Collections.DictionaryEntry>()
    .Where(entry => entry.Key is string)
    .ToDictionary(entry => (string)entry.Key, entry => entry.Value as string, StringComparer.Ordinal);

if (!MigratorOptions.TryCreate(environment, out var options, out var configurationErrors))
{
    Console.Error.WriteLine("PREFLIGHT NO APTO — No se han ejecutado migraciones.");
    foreach (var error in configurationErrors)
        Console.Error.WriteLine($"- {error}");
    return 2;
}

try
{
    var preflightService = new PreflightService(new PostgresPreflightReader());
    if (operation == "preflight")
    {
        var result = await preflightService.RunAsync(options!);
        if (!result.IsApproved)
        {
            Console.Error.WriteLine("PREFLIGHT NO APTO — No se han ejecutado migraciones.");
            foreach (var error in result.Errors)
                Console.Error.WriteLine($"- {error}");
            return 1;
        }

        Console.WriteLine("PREFLIGHT APTO — No se han ejecutado migraciones.");
        return 0;
    }

    var migrator = new TFG.Migrator.Execution.MigratorExecutionService(preflightService);
    var migrationResult = operation switch
    {
        "migrate-development" => await migrator.RunDevelopmentMigrationsAsync(options!, Console.WriteLine),
        "migrate-isolated-installation" => await migrator.RunIsolatedInstallationMigrationsAsync(options!, Console.WriteLine),
        _ => await migrator.RunMigrationsAsync(options!, Console.WriteLine)
    };
    if (!migrationResult.IsApproved)
    {
        Console.Error.WriteLine("MIGRATE NO APTO — ejecución detenida.");
        if (migrationResult.SafeError is not null)
            Console.Error.WriteLine(migrationResult.SafeError);
        return 1;
    }

    var plan = migrationResult.Plan!;
    Console.WriteLine($"MIGRATE APTO — disponibles={plan.Available.Count}; aplicadas_antes={plan.Applied.Count}; pendientes={plan.Pending.Count}.");
    return 0;
}
catch (Exception)
{
    Console.Error.WriteLine(operation != "preflight"
        ? "MIGRATE NO APTO — ejecución detenida."
        : "PREFLIGHT NO APTO — No se han ejecutado migraciones.");
    Console.Error.WriteLine("No se pudo completar la conexión o la lectura del catálogo; no se muestran detalles de conexión.");
    return 1;
}
