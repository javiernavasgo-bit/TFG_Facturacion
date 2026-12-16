using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TFG.Application.Imports;

public sealed record ImportSourceRow(
    int RowNumber,
    IReadOnlyDictionary<string, string?> OriginalValues,
    IReadOnlyDictionary<string, string?> NormalizedValues);

public enum ImportDataIssueKind
{
    InvalidDate,
    InvalidDecimal
}

public sealed record ImportDataIssue(int RowNumber, string Column, ImportDataIssueKind Kind, string Code);

public sealed record ImportFileReadResult(
    string Format,
    IReadOnlyList<string> Headers,
    IReadOnlyList<ImportSourceRow> Rows,
    IReadOnlyList<ImportDataIssue> DataIssues);

public sealed record ImportTable(IReadOnlyList<string?> Headers, IReadOnlyList<ImportTableRow> Rows);
public sealed record ImportTableRow(int RowNumber, IReadOnlyList<string?> Values);

public sealed class ImportStructuralException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Lee la estructura de tablas del anexo A, versión 2.6.
/// No realiza la agrupación de las operaciones de facturación.
/// </summary>
public static class InvoiceImportFileReader
{
    public const long MaximumFileBytes = 10L * 1024 * 1024;
    public const long MaximumExpandedXlsxBytes = 50L * 1024 * 1024;
    public const int MaximumRows = 100_000;

    public static async Task<ImportFileReadResult> ReadAsync(
        Stream source, string fileExtension, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var extension = fileExtension?.Trim().ToLowerInvariant();
        if (extension is not (".csv" or ".xlsx"))
            throw new ImportStructuralException("unsupported_format", "El formato de archivo no está admitido.");

        MemoryStream? buffered = null;
        try
        {
            if (source.CanSeek)
            {
                if (source.Length > MaximumFileBytes)
                    throw new ImportStructuralException("file_too_large", "El archivo supera el límite de 10 MiB.");
            }
            else
            {
                buffered = new MemoryStream();
                var chunk = new byte[81920];
                while (true)
                {
                    var read = await source.ReadAsync(chunk, cancellationToken);
                    if (read == 0) break;
                    if (buffered.Length + read > MaximumFileBytes)
                        throw new ImportStructuralException("file_too_large", "El archivo supera el límite de 10 MiB.");
                    await buffered.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
                }
                buffered.Position = 0;
                source = buffered;
            }

            var table = extension switch
            {
                ".csv" => await CsvInvoiceImportReader.ReadAsync(source, cancellationToken),
                ".xlsx" => await XlsxInvoiceImportReader.ReadAsync(source, cancellationToken),
                _ => throw new ImportStructuralException("unsupported_format", "El formato de archivo no está admitido.")
            };
            return ImportTableValidator.Validate(table, extension == ".csv" ? "CSV" : "XLSX");
        }
        finally { buffered?.Dispose(); }
    }
}

/// <summary>
/// Lee archivos CSV con codificación UTF-8 estricta, utilizando el punto y coma
/// como separador y admitiendo campos entrecomillados según las convenciones RFC.
/// </summary>
public static class CsvInvoiceImportReader
{
    public static async Task<ImportTable> ReadAsync(Stream source, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length == 0)
            throw new ImportStructuralException("empty_file", "El archivo está vacío.");

        string text;
        try
        {
            var bytes = buffer.ToArray();
            var offset = bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()) ? 3 : 0;
            text = new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            throw new ImportStructuralException("invalid_encoding", "El archivo CSV debe estar codificado en UTF-8.");
        }
        if (text.Length == 0)
            throw new ImportStructuralException("empty_file", "El archivo está vacío.");

        var records = ParseRecords(text);
        if (records.Count == 0 || records[0].Values.All(string.IsNullOrWhiteSpace))
            throw new ImportStructuralException("missing_headers", "El archivo no contiene una fila de encabezados.");

        var firstLine = text.AsSpan(0, text.IndexOfAny('\r', '\n') is var i && i >= 0 ? i : text.Length);
        if (records[0].Values.Count == 1 && !firstLine.Contains(';') && firstLine.Contains(','))
            throw new ImportStructuralException("invalid_separator", "El CSV debe utilizar punto y coma como separador.");

        return new ImportTable(records[0].Values, records.Skip(1)
            .Select(r => new ImportTableRow(r.RowNumber, r.Values)).ToArray());
    }

    private sealed record CsvRecord(int RowNumber, IReadOnlyList<string?> Values);

    private static List<CsvRecord> ParseRecords(string text)
    {
        var records = new List<CsvRecord>();
        var values = new List<string?>();
        var field = new StringBuilder();
        var inQuotes = false;
        var afterQuote = false;
        var recordStart = 1;
        var line = 1;
        var recordTouched = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else { inQuotes = false; afterQuote = true; }
                }
                else
                {
                    field.Append(c);
                    if (c == '\n') line++;
                    else if (c == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')) line++;
                }
                recordTouched = true;
                continue;
            }

            if (afterQuote && c is not (';' or '\r' or '\n' or ' ' or '\t'))
                throw new ImportStructuralException("malformed_csv", "El CSV contiene una fila mal formada.");
            if (c == '"')
            {
                if (field.Length != 0 || afterQuote)
                    throw new ImportStructuralException("malformed_csv", "El CSV contiene una fila mal formada.");
                inQuotes = true;
                recordTouched = true;
            }
            else if (c == ';')
            {
                values.Add(afterQuote ? field.ToString() : field.ToString());
                field.Clear(); afterQuote = false; recordTouched = true;
            }
            else if (c is '\r' or '\n')
            {
                values.Add(field.ToString());
                records.Add(new CsvRecord(recordStart, values.ToArray()));
                if (records.Count > InvoiceImportFileReader.MaximumRows + 1)
                    throw new ImportStructuralException("row_limit_exceeded", "El archivo supera las 100.000 filas admitidas.");
                values.Clear(); field.Clear(); afterQuote = false; recordTouched = false;
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                line++; recordStart = line;
            }
            else
            {
                if (afterQuote && c is ' ' or '\t') { recordTouched = true; continue; }
                field.Append(c); recordTouched = true;
            }
        }

        if (inQuotes)
            throw new ImportStructuralException("malformed_csv", "El CSV contiene comillas sin cerrar.");
        if (recordTouched || values.Count > 0 || field.Length > 0 || afterQuote)
        {
            values.Add(field.ToString());
            records.Add(new CsvRecord(recordStart, values.ToArray()));
            if (records.Count > InvoiceImportFileReader.MaximumRows + 1)
                throw new ImportStructuralException("row_limit_exceeded", "El archivo supera las 100.000 filas admitidas.");
        }
        return records;
    }
}

/// <summary>
/// Lector básico de tablas XLSX en modo de solo lectura, basado en las API
/// ZIP/XML de .NET. Únicamente recupera los valores almacenados en las celdas;
/// no evalúa fórmulas ni escribe el contenido del libro en disco.
/// </summary>
public static class XlsxInvoiceImportReader
{
    private static readonly XNamespace SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelationshipsNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationshipsNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static Task<ImportTable> ReadAsync(Stream source, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.CanSeek && source.Length == 0)
            throw new ImportStructuralException("empty_file", "El archivo está vacío.");
        try
        {
            using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            long expandedBytes = 0;
            foreach (var entry in archive.Entries)
            {
                if (entry.Length > InvoiceImportFileReader.MaximumExpandedXlsxBytes - expandedBytes)
                    throw new ImportStructuralException("expanded_file_too_large", "El XLSX supera el límite de 50 MiB descomprimidos.");
                expandedBytes += entry.Length;
            }
            var workbook = LoadXml(archive, "xl/workbook.xml");
            var sheet = workbook.Root?.Element(SpreadsheetNs + "sheets")?.Elements(SpreadsheetNs + "sheet")
                .FirstOrDefault(e => string.Equals((string?)e.Attribute("name"), "Facturas", StringComparison.Ordinal));
            if (sheet is null)
                throw new ImportStructuralException("worksheet_missing", "El libro no contiene la hoja Facturas.");

            var relationId = (string?)sheet.Attribute(RelationshipsNs + "id");
            if (string.IsNullOrEmpty(relationId))
                throw new ImportStructuralException("invalid_xlsx", "El libro XLSX no tiene una relación de hoja válida.");
            var relationships = LoadXml(archive, "xl/_rels/workbook.xml.rels");
            var target = relationships.Root?.Elements(PackageRelationshipsNs + "Relationship")
                .FirstOrDefault(e => (string?)e.Attribute("Id") == relationId);
            if (target is null || string.Equals((string?)target.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase))
                throw new ImportStructuralException("invalid_xlsx", "El libro XLSX no tiene una relación de hoja válida.");

            var worksheetPath = ResolveWorkbookTarget((string?)target.Attribute("Target"));
            var worksheet = LoadXml(archive, worksheetPath);
            var sharedStrings = ReadSharedStrings(archive);
            var parsedRows = new List<ImportTableRow>();
            foreach (var row in worksheet.Descendants(SpreadsheetNs + "row"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (parsedRows.Count >= InvoiceImportFileReader.MaximumRows + 1)
                    throw new ImportStructuralException("row_limit_exceeded", "El archivo supera las 100.000 filas admitidas.");
                var rowNumber = (int?)row.Attribute("r") ?? parsedRows.Count + 1;
                var cells = new SortedDictionary<int, string?>();
                foreach (var cell in row.Elements(SpreadsheetNs + "c"))
                {
                    var reference = (string?)cell.Attribute("r");
                    if (reference is null) continue;
                    var column = ColumnIndex(reference);
                    var type = (string?)cell.Attribute("t");
                    var value = type switch
                    {
                        "inlineStr" => string.Concat(cell.Element(SpreadsheetNs + "is")?.Descendants(SpreadsheetNs + "t").Select(t => t.Value) ?? []),
                        "s" => SharedString(cell.Element(SpreadsheetNs + "v")?.Value, sharedStrings),
                        "b" => cell.Element(SpreadsheetNs + "v")?.Value,
                        _ => cell.Element(SpreadsheetNs + "v")?.Value
                    };
                    cells[column] = value;
                }
                if (cells.Count == 0) { parsedRows.Add(new ImportTableRow(rowNumber, [])); continue; }
                var values = new string?[cells.Keys.Max() + 1];
                foreach (var (column, value) in cells) values[column] = value;
                parsedRows.Add(new ImportTableRow(rowNumber, values));
            }

            if (parsedRows.Count == 0 || parsedRows[0].Values.All(string.IsNullOrWhiteSpace))
                throw new ImportStructuralException("missing_headers", "El archivo no contiene una fila de encabezados.");
            var headers = parsedRows[0].Values;
            var dataRows = parsedRows.Skip(1).Select(row =>
            {
                if (row.Values.Count > headers.Count && row.Values.Skip(headers.Count).Any(x => !string.IsNullOrWhiteSpace(x)))
                    throw new ImportStructuralException("row_column_count_mismatch", "Una fila contiene más columnas que el encabezado.");
                var values = new string?[headers.Count];
                for (var i = 0; i < Math.Min(values.Length, row.Values.Count); i++) values[i] = row.Values[i];
                return new ImportTableRow(row.RowNumber, values);
            }).ToArray();
            return Task.FromResult(new ImportTable(headers, dataRows));
        }
        catch (ImportStructuralException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or ArgumentException or FormatException)
        {
            throw new ImportStructuralException("corrupt_xlsx", "El archivo XLSX está dañado o no tiene una estructura válida.");
        }
    }

    private static XDocument LoadXml(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path) ?? throw new InvalidDataException("Missing workbook part.");
        using var stream = entry.Open();
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static IReadOnlyList<string> ReadSharedStrings(ZipArchive archive)
    {
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return [];
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var doc = XDocument.Load(reader, LoadOptions.None);
        return doc.Root?.Elements(SpreadsheetNs + "si")
            .Select(si => string.Concat(si.Descendants(SpreadsheetNs + "t").Select(t => t.Value))).ToArray() ?? [];
    }

    private static string ResolveWorkbookTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new InvalidDataException("Missing worksheet target.");
        var normalized = target.Replace('\\', '/');
        var path = normalized.StartsWith('/') ? normalized.TrimStart('/') : "xl/" + normalized;
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (parts.Count == 0) throw new InvalidDataException("Invalid worksheet target."); parts.RemoveAt(parts.Count - 1); }
            else parts.Add(part);
        }
        return string.Join('/', parts);
    }

    private static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var c in reference.TakeWhile(char.IsLetter)) index = checked(index * 26 + char.ToUpperInvariant(c) - 'A' + 1);
        if (index == 0) throw new InvalidDataException("Invalid cell reference.");
        return index - 1;
    }

    private static string? SharedString(string? indexText, IReadOnlyList<string> values)
        => int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < values.Count
            ? values[index]
            : throw new InvalidDataException("Invalid shared string reference.");
}

public static class ImportTableValidator
{
    public static readonly IReadOnlyList<string> ReferenceHeaders = Array.AsReadOnly(new[]
    {
        "ID_Operacion", "Fecha_Factura", "Codigo_Cliente", "Codigo_Producto", "Concepto", "Cantidad",
        "Precio_Unitario", "Tipo_Descuento", "Valor_Descuento", "Tipo_IVA", "Motivo_Exencion", "Codigo_Retencion"
    });

    private static readonly HashSet<string> RequiredHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "ID_Operacion", "Fecha_Factura", "Codigo_Cliente", "Concepto", "Cantidad", "Precio_Unitario", "Tipo_IVA"
    };
    private static readonly HashSet<string> KnownHeaders = new(ReferenceHeaders, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> CodeHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Codigo_Cliente", "Codigo_Producto", "Tipo_Descuento", "Tipo_IVA", "Codigo_Retencion"
    };

    public static ImportFileReadResult Validate(ImportTable table, string format)
    {
        if (table.Rows.Count > InvoiceImportFileReader.MaximumRows)
            throw new ImportStructuralException("row_limit_exceeded", "El archivo supera las 100.000 filas admitidas.");
        var headers = table.Headers.Select(x => x?.Trim() ?? string.Empty).ToArray();
        var emptyHeader = headers.Any(string.IsNullOrEmpty);
        var duplicates = headers.Where(x => x.Length != 0).GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        var unknown = headers.Where(x => x.Length != 0 && !KnownHeaders.Contains(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var missing = RequiredHeaders.Where(h => !headers.Contains(h, StringComparer.OrdinalIgnoreCase)).ToArray();
        var discountPairInvalid = headers.Contains("Tipo_Descuento", StringComparer.OrdinalIgnoreCase)
            != headers.Contains("Valor_Descuento", StringComparer.OrdinalIgnoreCase);
        if (emptyHeader || duplicates.Length != 0 || unknown.Length != 0 || missing.Length != 0 || discountPairInvalid)
        {
            var code = duplicates.Length != 0 ? "duplicate_headers" : unknown.Length != 0 ? "unknown_headers"
                : missing.Length != 0 ? "missing_headers" : discountPairInvalid ? "discount_headers_incomplete" : "empty_header";
            throw new ImportStructuralException(code, "La fila de encabezados no coincide con el esquema de importación v2.6.");
        }

        var index = headers.Select((header, i) => (header, i)).ToDictionary(x => x.header, x => x.i, StringComparer.OrdinalIgnoreCase);
        var rows = new List<ImportSourceRow>();
        var dataIssues = new List<ImportDataIssue>();
        foreach (var row in table.Rows)
        {
            if (row.Values.Count > headers.Length && row.Values.Skip(headers.Length).Any(x => !string.IsNullOrWhiteSpace(x)))
                throw new ImportStructuralException("row_column_count_mismatch", "Una fila contiene más columnas que el encabezado.");
            var cells = Enumerable.Range(0, headers.Length).Select(i => i < row.Values.Count ? row.Values[i] : null).ToArray();
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            var original = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var normalized = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < headers.Length; i++)
            {
                var value = cells[i];
                original[headers[i]] = value;
                var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                normalized[headers[i]] = trimmed is not null && CodeHeaders.Contains(headers[i])
                    ? trimmed.ToUpperInvariant() : trimmed;
            }
            if (!normalized.TryGetValue("ID_Operacion", out var operationId) || operationId is null)
                throw new ImportStructuralException("operation_id_missing", "Una fila no vacía carece de ID_Operacion.");

            var sourceRow = new ImportSourceRow(row.RowNumber,
                new ReadOnlyDictionary<string, string?>(original), new ReadOnlyDictionary<string, string?>(normalized));
            rows.Add(sourceRow);
            AddLexicalIssues(sourceRow, dataIssues);
        }

        if (rows.Count == 0)
            throw new ImportStructuralException("no_data_rows", "El archivo no contiene filas de datos.");
        return new ImportFileReadResult(format, Array.AsReadOnly(headers), rows.AsReadOnly(), dataIssues.AsReadOnly());
    }

    private static void AddLexicalIssues(ImportSourceRow row, List<ImportDataIssue> issues)
    {
        if (row.NormalizedValues.TryGetValue("Fecha_Factura", out var date)
            && date is not null && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            issues.Add(new(row.RowNumber, "Fecha_Factura", ImportDataIssueKind.InvalidDate, "invalid_invoice_date_format"));

        foreach (var column in new[] { "Cantidad", "Precio_Unitario", "Valor_Descuento" })
        {
            if (!row.NormalizedValues.TryGetValue(column, out var value) || value is null) continue;
            if (!Regex.IsMatch(value, @"^-?[0-9]+(?:\.[0-9]{1,2})?$", RegexOptions.CultureInvariant))
                issues.Add(new(row.RowNumber, column, ImportDataIssueKind.InvalidDecimal, "invalid_decimal_format"));
        }
    }
}
