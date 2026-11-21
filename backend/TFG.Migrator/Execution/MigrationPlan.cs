namespace TFG.Migrator.Execution;

public sealed record MigrationPlan(
    IReadOnlyList<string> Available,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Pending)
{
    public static MigrationPlan Create(
        IReadOnlyList<string> expected,
        IReadOnlyList<string> available,
        IReadOnlyList<string> applied)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(available);
        ArgumentNullException.ThrowIfNull(applied);

        if (!available.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidOperationException("Las migraciones disponibles no coinciden con las migraciones oficiales esperadas.");

        if (applied.Count > available.Count ||
            !applied.SequenceEqual(available.Take(applied.Count), StringComparer.Ordinal))
        {
            throw new InvalidOperationException("Las migraciones aplicadas no forman un prefijo ordenado de las migraciones oficiales.");
        }

        return new MigrationPlan(
            Array.AsReadOnly(available.ToArray()),
            Array.AsReadOnly(applied.ToArray()),
            Array.AsReadOnly(available.Skip(applied.Count).ToArray()));
    }
}
