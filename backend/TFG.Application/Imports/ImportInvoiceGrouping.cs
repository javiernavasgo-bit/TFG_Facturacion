namespace TFG.Application.Imports;

public sealed record ImportInvoiceGroup(string OperationId, IReadOnlyList<ImportSourceRow> Rows);

/// <summary>Agrupa un archivo estructuralmente válido sin cambiar los valores de las filas ni su orden original.</summary>
public static class InvoiceImportGrouper
{
    public static IReadOnlyList<ImportInvoiceGroup> Group(ImportFileReadResult file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var groupsByOperation = new Dictionary<string, List<ImportSourceRow>>(StringComparer.Ordinal);
        var orderedOperations = new List<string>();

        foreach (var row in file.Rows)
        {
            if (!row.NormalizedValues.TryGetValue("ID_Operacion", out var operationId)
                || string.IsNullOrWhiteSpace(operationId))
                throw new ArgumentException("El archivo debe haber superado la validación estructural de ID_Operacion.", nameof(file));

            if (!groupsByOperation.TryGetValue(operationId, out var rows))
            {
                groupsByOperation.Add(operationId, rows = []);
                orderedOperations.Add(operationId);
            }
            rows.Add(row);
        }

        return orderedOperations
            .Select(operationId => new ImportInvoiceGroup(operationId, groupsByOperation[operationId].AsReadOnly()))
            .ToArray();
    }
}
