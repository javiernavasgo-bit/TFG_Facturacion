using System.Globalization;
using System.Text.RegularExpressions;
using TFG.Application.BillingRules;
using TFG.Application.Customers;
using TFG.Application.Invoices;
using TFG.Application.Products;
using TFG.Domain.Entities;

namespace TFG.Application.Imports;

public sealed record ImportInvoiceValidationIssue(
    string Code, string Message, string OperationId, int? RowNumber = null, string? Field = null);

public sealed record ImportValidatedInvoiceLine(
    int SourceRowNumber,
    Guid? ProductId,
    string? ProductCode,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    InvoiceLineDiscountType? DiscountType,
    decimal? DiscountValue,
    VatRuleData VatRule,
    bool IsExempt,
    ExemptionReasonData? ExemptionReason,
    WithholdingRuleData? WithholdingRule);

public sealed record ImportInvoiceValidationResult(
    string OperationId,
    IReadOnlyList<ImportSourceRow> SourceRows,
    Guid? CustomerId,
    DateOnly? InvoiceDate,
    Guid? BillingRuleVersionId,
    int? BillingRuleVersionNumber,
    IReadOnlyList<ImportValidatedInvoiceLine> Lines,
    InvoiceCalculationResult? Calculation,
    IReadOnlyList<ImportInvoiceValidationIssue> Issues)
{
    public bool IsValid => Issues.Count == 0 && Calculation is not null;
    public decimal? WithholdingTotal => Calculation?.Withholdings.Sum(x => x.Amount);
    public decimal? AmountPayable => Calculation is null ? null : Calculation.Total - Calculation.Withholdings.Sum(x => x.Amount);
}

/// <summary>
/// Valida las facturas importadas una a una, después de agrupar sus operaciones.
/// El identificador OrganizationId se proporciona siempre de forma explícita
/// a los servicios que consultan clientes, productos y versiones de las reglas
/// de facturación, para que las búsquedas se limiten a la organización correspondiente.
/// </summary>
public sealed class InvoiceImportValidator(
    CustomerService customers,
    ProductService products,
    BillingRuleVersionService billingRules)
{
    public async Task<IReadOnlyList<ImportInvoiceValidationResult>> ValidateAllAsync(
        Guid organizationId,
        Guid billingRuleVersionId,
        IReadOnlyList<ImportInvoiceGroup> groups,
        CancellationToken cancellationToken = default)
    {
        var results = new List<ImportInvoiceValidationResult>(groups.Count);
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await ValidateAsync(organizationId, billingRuleVersionId, group, cancellationToken));
        }
        return results;
    }

    public async Task<ImportInvoiceValidationResult> ValidateAsync(
        Guid organizationId,
        Guid billingRuleVersionId,
        ImportInvoiceGroup group,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        var issues = new List<ImportInvoiceValidationIssue>();
        var parsedLines = new List<ParsedImportLine>(group.Rows.Count);
        DateOnly? invoiceDate = null;
        string? customerCode = null;

        foreach (var row in group.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = row.NormalizedValues;
            var parsedDate = ParseDate(group.OperationId, row, values, issues);
            if (parsedDate is { } date)
            {
                if (invoiceDate is null) invoiceDate = date;
                else if (invoiceDate != date)
                    Add(issues, group, "invoice_date_mismatch", "La fecha debe coincidir en todas las líneas de la operación.", row.RowNumber, "Fecha_Factura");
            }

            var rowCustomerCode = RequiredText(group, row, values, "Codigo_Cliente", issues);
            if (rowCustomerCode is not null)
            {
                rowCustomerCode = NormalizeCode(rowCustomerCode);
                if (customerCode is null) customerCode = rowCustomerCode;
                else if (!string.Equals(customerCode, rowCustomerCode, StringComparison.Ordinal))
                    Add(issues, group, "invoice_customer_mismatch", "El cliente debe coincidir en todas las líneas de la operación.", row.RowNumber, "Codigo_Cliente");
            }

            parsedLines.Add(ParseLine(group, row, values, issues));
        }

        CustomerView? customer = null;
        if (organizationId == Guid.Empty)
            Add(issues, group, "organization_required", "Debe indicarse la organización autenticada.", null, null);

        if (organizationId != Guid.Empty && customerCode is not null)
        {
            customer = await customers.FindByCodeAsync(organizationId, customerCode, cancellationToken);
            if (customer is null)
                Add(issues, group, "customer_not_found", "No existe un cliente con ese código en la organización.", group.Rows[0].RowNumber, "Codigo_Cliente");
            else if (!customer.IsActive)
                Add(issues, group, "customer_inactive", "El cliente está inactivo y no puede utilizarse para crear una factura.", group.Rows[0].RowNumber, "Codigo_Cliente");
        }

        BillingRuleVersionView? version = null;
        if (billingRuleVersionId == Guid.Empty)
            Add(issues, group, "billing_rules_version_required", "Debe indicarse una versión de reglas fiscales.", null, null);
        else if (organizationId != Guid.Empty)
        {
            version = await billingRules.GetAsync(organizationId, billingRuleVersionId, cancellationToken);
            if (version is null)
                Add(issues, group, "billing_rules_version_not_found", "La versión de reglas fiscales no está disponible en la organización.", null, null);
        }

        var validatedLines = new List<ImportValidatedInvoiceLine>();
        if (version is not null)
        {
            foreach (var parsed in parsedLines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resolved = await ResolveLineAsync(organizationId, group, parsed, version, issues, cancellationToken);
                if (resolved is not null) validatedLines.Add(resolved);
            }
        }

        InvoiceCalculationResult? calculation = null;
        if (issues.Count == 0 && customer is not null && version is not null && invoiceDate is not null
            && validatedLines.Count == group.Rows.Count)
        {
            try
            {
                var calculationLines = validatedLines.Select(line => new InvoiceCalculationLine(
                    line.Quantity,
                    line.UnitPrice,
                    line.DiscountType == InvoiceLineDiscountType.Percentage ? line.DiscountValue : null,
                    line.DiscountType == InvoiceLineDiscountType.Amount ? line.DiscountValue : null,
                    line.VatRule.Code,
                    line.VatRule.Description,
                    line.VatRule.RatePercent,
                    line.IsExempt,
                    line.ExemptionReason?.Code,
                    line.ExemptionReason?.Description,
                    version.VersionNumber,
                    line.WithholdingRule?.Code,
                    line.WithholdingRule?.Description,
                    line.WithholdingRule?.RatePercent,
                    line.WithholdingRule?.ApplicationBaseCode)).ToArray();

                // El anexo A.3 de la versión 2.6 no contempla descuentos globales
                // en el esquema de importación.
                calculation = InvoiceCalculator.Calculate(new InvoiceCalculationRequest(calculationLines, null));
            }
            catch (InvoiceCalculationException ex)
            {
                var affectedLine = FindAffectedLine(group, validatedLines, ex.Code);
                Add(issues, group, ex.Code, ex.Message, affectedLine?.SourceRowNumber, affectedLine?.Field);
            }
            catch (OverflowException)
            {
                Add(issues, group, "amount_out_of_range", "Los importes exceden el rango admitido por el cálculo.", null, null);
            }
        }

        return new ImportInvoiceValidationResult(group.OperationId, group.Rows, customer?.Id, invoiceDate,
            version?.Id, version?.VersionNumber, validatedLines.AsReadOnly(), calculation, issues.AsReadOnly());
    }

    private async Task<ImportValidatedInvoiceLine?> ResolveLineAsync(
        Guid organizationId,
        ImportInvoiceGroup group,
        ParsedImportLine line,
        BillingRuleVersionView version,
        List<ImportInvoiceValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        if (line.HasBlockingParseError) return null;

        ProductView? product = null;
        if (line.ProductCode is not null)
        {
            product = await products.FindByCodeAsync(organizationId, line.ProductCode, cancellationToken);
            if (product is null)
                Add(issues, group, "product_not_found", "No existe un producto con ese código en la organización.", line.Row.RowNumber, "Codigo_Producto");
            else if (!product.IsEnabled)
                Add(issues, group, "product_disabled", "El producto indicado está deshabilitado.", line.Row.RowNumber, "Codigo_Producto");
        }

        var vat = ResolveVat(version, line.VatToken, group, line.Row, issues);
        var exemption = ResolveExemption(version, line.ExemptionCode, vat, group, line.Row, issues);
        var withholding = ResolveWithholding(version, line.WithholdingCode, group, line.Row, issues);
        if (line.Quantity == 0)
            Add(issues, group, "quantity_zero", "La cantidad no puede ser cero.", line.Row.RowNumber, "Cantidad");
        if (line.UnitPrice < 0)
            Add(issues, group, "negative_unit_price", "El precio unitario no puede ser negativo.", line.Row.RowNumber, "Precio_Unitario");
        if (line.DiscountType == InvoiceLineDiscountType.Percentage && line.DiscountValue is < 1 or > 100)
            Add(issues, group, "invalid_discount", "El descuento porcentual debe estar entre 1 % y 100 %.", line.Row.RowNumber, "Valor_Descuento");
        if (line.DiscountType == InvoiceLineDiscountType.Amount && line.DiscountValue < 0)
            Add(issues, group, "invalid_discount", "El descuento por importe no puede ser negativo.", line.Row.RowNumber, "Valor_Descuento");

        if (issues.Any(x => x.RowNumber == line.Row.RowNumber)) return null;
        return new ImportValidatedInvoiceLine(line.Row.RowNumber, product?.Id,
            line.ProductCode, line.Concept!, line.Quantity!.Value, line.UnitPrice!.Value, line.DiscountType, line.DiscountValue,
            vat!, exemption is not null, exemption, withholding);
    }

    private static VatRuleData? ResolveVat(
        BillingRuleVersionView version, string? token, ImportInvoiceGroup group, ImportSourceRow row,
        List<ImportInvoiceValidationIssue> issues)
    {
        if (token is null) return null;
        var code = NormalizeCode(token);
        var exact = version.VatRules.Where(x => NormalizeCode(x.Code) == code).ToArray();
        if (exact.Length == 1)
        {
            if (!exact[0].IsEnabled)
                Add(issues, group, "vat_disabled", "El tipo de IVA está deshabilitado.", row.RowNumber, "Tipo_IVA");
            else if (exact[0].RatePercent is < 0 or > 100)
                Add(issues, group, "vat_rate_unsupported", "El porcentaje de IVA está fuera del rango admitido por el cálculo.", row.RowNumber, "Tipo_IVA");
            else return exact[0];
            return null;
        }

        if (TryParseDecimal(token, out var rate))
        {
            var matches = version.VatRules.Where(x => x.RatePercent == rate).ToArray();
            if (matches.Length == 1 && matches[0].IsEnabled && matches[0].RatePercent is >= 0 and <= 100) return matches[0];
            if (matches.Length > 1)
                Add(issues, group, "vat_ambiguous", "El porcentaje coincide con más de un tipo de IVA configurado.", row.RowNumber, "Tipo_IVA");
            else if (matches.Length == 1)
            {
                if (!matches[0].IsEnabled)
                    Add(issues, group, "vat_disabled", "El tipo de IVA está deshabilitado.", row.RowNumber, "Tipo_IVA");
                else
                    Add(issues, group, "vat_rate_unsupported", "El porcentaje de IVA está fuera del rango admitido por el cálculo.", row.RowNumber, "Tipo_IVA");
            }
            else
                Add(issues, group, "vat_not_found", "El tipo o porcentaje de IVA no está habilitado en la versión fiscal.", row.RowNumber, "Tipo_IVA");
            return null;
        }

        Add(issues, group, "vat_not_found", "El tipo de IVA no está habilitado en la versión fiscal.", row.RowNumber, "Tipo_IVA");
        return null;
    }

    private static ExemptionReasonData? ResolveExemption(
        BillingRuleVersionView version, string? code, VatRuleData? vat, ImportInvoiceGroup group,
        ImportSourceRow row, List<ImportInvoiceValidationIssue> issues)
    {
        if (code is null) return null; // Una regla de IVA al 0 % no implica por sí sola una exención.
        var reason = version.ExemptionReasons.SingleOrDefault(x => NormalizeCode(x.Code) == NormalizeCode(code));
        if (reason is null)
            Add(issues, group, "exemption_reason_not_found", "El motivo de exención no existe en la versión fiscal.", row.RowNumber, "Motivo_Exencion");
        else if (!reason.IsEnabled)
        {
            Add(issues, group, "exemption_reason_disabled", "El motivo de exención está deshabilitado.", row.RowNumber, "Motivo_Exencion");
            reason = null;
        }
        if (vat is not null && vat.RatePercent != 0)
            Add(issues, group, "exemption_requires_zero_vat", "Una línea exenta debe utilizar un tipo de IVA del 0 %.", row.RowNumber, "Tipo_IVA");
        return reason;
    }

    private static WithholdingRuleData? ResolveWithholding(
        BillingRuleVersionView version, string? code, ImportInvoiceGroup group, ImportSourceRow row,
        List<ImportInvoiceValidationIssue> issues)
    {
        if (code is null) return null;
        var rule = version.WithholdingRules.SingleOrDefault(x => NormalizeCode(x.Code) == NormalizeCode(code));
        if (rule is null)
        {
            Add(issues, group, "withholding_not_found", "El código de retención no existe en la versión fiscal.", row.RowNumber, "Codigo_Retencion");
            return null;
        }
        if (!rule.IsEnabled)
        {
            Add(issues, group, "withholding_disabled", "La regla de retención está deshabilitada.", row.RowNumber, "Codigo_Retencion");
            return null;
        }
        if (!string.Equals(NormalizeCode(rule.ApplicationBaseCode), "PROFESSIONAL_IRPF_EXCLUDING_VAT", StringComparison.Ordinal))
        {
            Add(issues, group, "withholding_base_unsupported", "La base de retención configurada no está soportada.", row.RowNumber, "Codigo_Retencion");
            return null;
        }
        if (rule.RatePercent is < 0 or > 100)
        {
            Add(issues, group, "withholding_rate_invalid", "El porcentaje de retención está fuera del rango admitido por el cálculo.", row.RowNumber, "Codigo_Retencion");
            return null;
        }
        return rule;
    }

    private static ParsedImportLine ParseLine(
        ImportInvoiceGroup group, ImportSourceRow row, IReadOnlyDictionary<string, string?> values,
        List<ImportInvoiceValidationIssue> issues)
    {
        var concept = RequiredText(group, row, values, "Concepto", issues);
        if (concept is { Length: > 250 })
            Add(issues, group, "concept_too_long", "El concepto no puede superar 250 caracteres.", row.RowNumber, "Concepto");
        var quantity = ParseDecimal(group, row, values, "Cantidad", issues);
        var price = ParseDecimal(group, row, values, "Precio_Unitario", issues);
        var vat = RequiredText(group, row, values, "Tipo_IVA", issues);
        var product = OptionalCode(values, "Codigo_Producto");
        var withholding = OptionalCode(values, "Codigo_Retencion");
        var exemption = OptionalCode(values, "Motivo_Exencion");
        var discountTypeText = OptionalCode(values, "Tipo_Descuento");
        var discountValueText = OptionalText(values, "Valor_Descuento");
        InvoiceLineDiscountType? discountType = null;
        decimal? discountValue = null;
        var discountValid = true;
        if ((discountTypeText is null) != (discountValueText is null))
        {
            Add(issues, group, "discount_pair_incomplete", "Tipo_Descuento y Valor_Descuento deben informarse conjuntamente.", row.RowNumber,
                discountTypeText is null ? "Tipo_Descuento" : "Valor_Descuento");
            discountValid = false;
        }
        else if (discountTypeText is not null && discountValueText is not null)
        {
            discountType = discountTypeText switch
            {
                "PORCENTAJE" => InvoiceLineDiscountType.Percentage,
                "IMPORTE" => InvoiceLineDiscountType.Amount,
                _ => null
            };
            if (discountType is null)
            {
                Add(issues, group, "discount_type_invalid", "El tipo de descuento debe ser PORCENTAJE o IMPORTE.", row.RowNumber, "Tipo_Descuento");
                discountValid = false;
            }
            if (TryParseDecimal(discountValueText, out var parsed)) discountValue = parsed;
            else
            {
                Add(issues, group, "discount_value_invalid", "El valor del descuento debe ser un decimal con hasta dos decimales.", row.RowNumber, "Valor_Descuento");
                discountValid = false;
            }
        }

        return new ParsedImportLine(row, concept, quantity, price, vat, product, exemption, withholding,
            discountType, discountValue, !discountValid || concept is null || quantity is null || price is null || vat is null);
    }

    private static DateOnly? ParseDate(
        string operationId, ImportSourceRow row, IReadOnlyDictionary<string, string?> values,
        List<ImportInvoiceValidationIssue> issues)
    {
        var value = OptionalText(values, "Fecha_Factura");
        if (value is null)
        {
            Add(issues, operationId, "invoice_date_required", "La fecha de factura es obligatoria.", row.RowNumber, "Fecha_Factura");
            return null;
        }
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
        Add(issues, operationId, "invoice_date_invalid", "La fecha debe tener formato AAAA-MM-DD y ser válida.", row.RowNumber, "Fecha_Factura");
        return null;
    }

    private static decimal? ParseDecimal(
        ImportInvoiceGroup group, ImportSourceRow row, IReadOnlyDictionary<string, string?> values,
        string column, List<ImportInvoiceValidationIssue> issues)
    {
        var value = RequiredText(group, row, values, column, issues);
        if (value is null) return null;
        if (TryParseDecimal(value, out var parsed)) return parsed;
        Add(issues, group, "decimal_invalid", "El valor debe usar punto decimal y como máximo dos decimales, sin separadores de miles.", row.RowNumber, column);
        return null;
    }

    private static string? RequiredText(
        ImportInvoiceGroup group, ImportSourceRow row, IReadOnlyDictionary<string, string?> values,
        string column, List<ImportInvoiceValidationIssue> issues)
    {
        var value = OptionalText(values, column);
        if (value is not null) return value;
        Add(issues, group, "field_required", $"El campo {column} es obligatorio.", row.RowNumber, column);
        return null;
    }

    private static string? OptionalCode(IReadOnlyDictionary<string, string?> values, string column)
        => values.TryGetValue(column, out var value) && !string.IsNullOrWhiteSpace(value) ? NormalizeCode(value) : null;

    private static string? OptionalText(IReadOnlyDictionary<string, string?> values, string column)
        => values.TryGetValue(column, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static bool TryParseDecimal(string value, out decimal result)
    {
        result = 0m;
        return Regex.IsMatch(value, @"^-?[0-9]+(?:\.[0-9]{1,2})?$", RegexOptions.CultureInvariant)
            && decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out result);
    }

    private static string NormalizeCode(string value) => value.Trim().ToUpperInvariant();

    private static void Add(List<ImportInvoiceValidationIssue> issues, ImportInvoiceGroup group,
        string code, string message, int? rowNumber, string? field)
        => Add(issues, group.OperationId, code, message, rowNumber, field);

    private static void Add(List<ImportInvoiceValidationIssue> issues, string operationId,
        string code, string message, int? rowNumber, string? field)
        => issues.Add(new(code, message, operationId, rowNumber, field));

    private static (int SourceRowNumber, string? Field)? FindAffectedLine(
        ImportInvoiceGroup group, IReadOnlyList<ImportValidatedInvoiceLine> lines, string code)
    {
        var field = code switch
        {
            "invalid_discount" or "negative_line_discount_unresolved" => "Valor_Descuento",
            "invalid_exemption" => "Motivo_Exencion",
            "withholding_base_unsupported" or "invalid_withholding_rule" => "Codigo_Retencion",
            "invalid_line" => "Cantidad",
            _ => null
        };
        if (field is null) return null;
        var rowNumber = field switch
        {
            "Valor_Descuento" => lines.FirstOrDefault(x => x.DiscountType is not null)?.SourceRowNumber,
            "Motivo_Exencion" => lines.FirstOrDefault(x => x.IsExempt)?.SourceRowNumber,
            "Codigo_Retencion" => lines.FirstOrDefault(x => x.WithholdingRule is not null)?.SourceRowNumber,
            _ => group.Rows.FirstOrDefault()?.RowNumber
        };
        return rowNumber is null ? null : (rowNumber.Value, field);
    }

    private sealed record ParsedImportLine(
        ImportSourceRow Row, string? Concept, decimal? Quantity, decimal? UnitPrice, string? VatToken,
        string? ProductCode, string? ExemptionCode, string? WithholdingCode,
        InvoiceLineDiscountType? DiscountType, decimal? DiscountValue, bool HasBlockingParseError);
}
