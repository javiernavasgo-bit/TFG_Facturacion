using System.IO.Compression;
using System.Text;
using TFG.Application.Imports;

namespace TFG.Tests;

public sealed class InvoiceImportFileReaderTests
{
    private const string Headers = "ID_Operacion;Fecha_Factura;Codigo_Cliente;Codigo_Producto;Concepto;Cantidad;Precio_Unitario;Tipo_Descuento;Valor_Descuento;Tipo_IVA;Motivo_Exencion;Codigo_Retencion";
    private const string ValidRow = "op-1;2026-11-05;cli-1;prod-1;Café y servicio;2.5;10.25;;;IVA21;;";

    [Fact]
    public async Task ReadsCsvPreservingRowsOriginalsAndNormalizedValues()
    {
        var result = await ReadCsvAsync(Headers + "\r\n" + ValidRow + "\r\n" + "  ; ; ; ; ; ; ; ; ; ; ; ;\r\n" +
            "op-2;2026-11-06;cli-2;;Otro;1;3;;;;;;");

        Assert.Equal("CSV", result.Format);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(new[] { 2, 4 }, result.Rows.Select(r => r.RowNumber));
        Assert.Equal("cli-1", result.Rows[0].OriginalValues["Codigo_Cliente"]);
        Assert.Equal("CLI-1", result.Rows[0].NormalizedValues["Codigo_Cliente"]);
        Assert.Equal("Café y servicio", result.Rows[0].NormalizedValues["Concepto"]);
        Assert.Empty(result.DataIssues);
    }

    [Fact]
    public async Task ReadsValidXlsxSheet()
    {
        var result = await ReadXlsxAsync(CreateXlsx("Facturas", [Headers.Split(';'), ValidRow.Split(';')]));

        Assert.Equal("XLSX", result.Format);
        Assert.Single(result.Rows);
        Assert.Equal("Café y servicio", result.Rows[0].OriginalValues["Concepto"]);
    }

    [Fact]
    public async Task RejectsEmptyFileAndUnsupportedFormat()
    {
        await AssertStructural("empty_file", () => InvoiceImportFileReader.ReadAsync(new MemoryStream(), ".csv"));
        await AssertStructural("unsupported_format", () => InvoiceImportFileReader.ReadAsync(Bytes("data"), ".xls"));
    }

    [Fact]
    public async Task RequiresStrictUtf8AndSemicolonDelimiter()
    {
        var invalidUtf8 = new MemoryStream([0xFF, 0xFE, 0x41]);
        await AssertStructural("invalid_encoding", () => InvoiceImportFileReader.ReadAsync(invalidUtf8, ".csv"));
        await AssertStructural("invalid_separator", () => ReadCsvAsync(Headers.Replace(';', ',') + "\n" + ValidRow.Replace(';', ',')));
    }

    [Fact]
    public async Task RejectsUnknownDuplicateAndMissingRequiredHeaders()
    {
        await AssertStructural("unknown_headers", () => ReadCsvAsync(Headers.Replace("Codigo_Retencion", "Extra") + "\n" + ValidRow));
        await AssertStructural("duplicate_headers", () => ReadCsvAsync(Headers.Replace("Codigo_Producto", " id_operacion ") + "\n" + ValidRow));
        await AssertStructural("missing_headers", () => ReadCsvAsync(
            string.Join(';', Headers.Split(';').Where(h => h != "Fecha_Factura")) + "\n" + ValidRow));
    }

    [Fact]
    public async Task OptionalDiscountHeadersMustAppearAsPair()
    {
        await AssertStructural("discount_headers_incomplete", () => ReadCsvAsync(
            Headers.Replace(";Valor_Descuento", string.Empty) + "\n" + ValidRow));
    }

    [Fact]
    public async Task RejectsBadHeadersAndRowsWithoutOperationIdButIgnoresBlankRows()
    {
        await AssertStructural("missing_headers", () => ReadCsvAsync("\n"));
        await AssertStructural("operation_id_missing", () => ReadCsvAsync(Headers + "\n" + ";2026-11-05;cli;;Concepto;1;2;;;;;;"));
        var result = await ReadCsvAsync(Headers + "\n" + string.Join(';', Enumerable.Repeat(" ", 12)) + "\n" + ValidRow);
        Assert.Single(result.Rows);
        await AssertStructural("no_data_rows", () => ReadCsvAsync(Headers + "\n" + string.Join(';', Enumerable.Repeat("", 12))));
    }

    [Fact]
    public async Task InvalidDateAndDecimalAreDataIssuesAndDoNotRejectWholeFile()
    {
        var result = await ReadCsvAsync(Headers + "\n" + "op-1;05/11/2026;cli-1;;Concepto;1,25;1,000.00;;;IVA21;;");

        Assert.Single(result.Rows);
        Assert.Equal(3, result.DataIssues.Count);
        Assert.Contains(result.DataIssues, e => e.Kind == ImportDataIssueKind.InvalidDate && e.Column == "Fecha_Factura");
        Assert.Contains(result.DataIssues, e => e.Kind == ImportDataIssueKind.InvalidDecimal && e.Column == "Cantidad");
        Assert.Contains(result.DataIssues, e => e.Kind == ImportDataIssueKind.InvalidDecimal && e.Column == "Precio_Unitario");
    }

    [Fact]
    public async Task RejectsMalformedCsvAndWrongOrCorruptXlsx()
    {
        await AssertStructural("malformed_csv", () => ReadCsvAsync(Headers + "\n\"unclosed"));
        await AssertStructural("worksheet_missing", () => ReadXlsxAsync(CreateXlsx("Datos", [Headers.Split(';'), ValidRow.Split(';')])));
        await AssertStructural("corrupt_xlsx", () => InvoiceImportFileReader.ReadAsync(Bytes("not a workbook"), ".xlsx"));
    }

    [Fact]
    public void RejectsMoreThanApprovedDataRowLimit()
    {
        var rows = Enumerable.Range(1, InvoiceImportFileReader.MaximumRows + 1)
            .Select(row => new ImportTableRow(row + 1, new string?[12]))
            .ToArray();
        var table = new ImportTable(ImportTableValidator.ReferenceHeaders, rows);

        var exception = Assert.Throws<ImportStructuralException>(() =>
            ImportTableValidator.Validate(table, "CSV"));

        Assert.Equal("row_limit_exceeded", exception.Code);
    }

    private static Task<ImportFileReadResult> ReadCsvAsync(string text)
        => InvoiceImportFileReader.ReadAsync(Bytes(text), ".csv");

    private static Task<ImportFileReadResult> ReadXlsxAsync(byte[] data)
        => InvoiceImportFileReader.ReadAsync(new MemoryStream(data), ".xlsx");

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static async Task AssertStructural(string code, Func<Task<ImportFileReadResult>> action)
    {
        var exception = await Assert.ThrowsAsync<ImportStructuralException>(action);
        Assert.Equal(code, exception.Code);
    }

    private static byte[] CreateXlsx(string sheetName, IReadOnlyList<string[]> rows)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(archive, "xl/workbook.xml", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="{sheetName}" sheetId="1" r:id="rId1"/></sheets></workbook>
                """);
            AddEntry(archive, "xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>
                """);
            var sheet = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            for (var r = 0; r < rows.Count; r++)
            {
                sheet.Append($"<row r=\"{r + 1}\">");
                for (var c = 0; c < rows[r].Length; c++)
                {
                    var col = ExcelColumn(c + 1);
                    sheet.Append($"<c r=\"{col}{r + 1}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(rows[r][c])}</t></is></c>");
                }
                sheet.Append("</row>");
            }
            sheet.Append("</sheetData></worksheet>");
            AddEntry(archive, "xl/worksheets/sheet1.xml", sheet.ToString());
        }
        return output.ToArray();
    }

    private static void AddEntry(ZipArchive archive, string path, string value)
    {
        using var writer = new StreamWriter(archive.CreateEntry(path).Open(), new UTF8Encoding(false));
        writer.Write(value);
    }

    private static string ExcelColumn(int n)
    {
        var result = string.Empty;
        while (n > 0) { n--; result = (char)('A' + n % 26) + result; n /= 26; }
        return result;
    }
}
