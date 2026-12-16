namespace TFG.Application.Invoices;

public sealed record InvoiceCalculationLine(
    decimal Quantity, decimal UnitPrice, decimal? DiscountPercent, decimal? DiscountAmount,
    string TaxCode, string TaxDescription, decimal TaxRatePercent, bool IsExempt,
    string? ExemptionCode, string? ExemptionDescription, int RuleVersion,
    string? WithholdingCode = null, string? WithholdingDescription = null,
    decimal? WithholdingRatePercent = null, string? WithholdingApplicationBaseCode = null);

public sealed record InvoiceCalculationRequest(IReadOnlyList<InvoiceCalculationLine> Lines, decimal? GlobalDiscountAmount);
public sealed record InvoiceCalculationLineResult(decimal Gross, decimal Discount, decimal Net, decimal GlobalDiscountAllocated = 0m);
public sealed record InvoiceCalculationTaxResult(
    string Code, string Description, decimal RatePercent, bool IsExempt, string? ExemptionCode,
    string? ExemptionDescription, int RuleVersion, decimal BaseBeforeDiscount,
    decimal DiscountAllocated, decimal TaxableBase, decimal Tax);
public sealed record InvoiceCalculationWithholdingResult(string Code, string Description, int RuleVersion,
    string ApplicationBaseCode, decimal BaseAmount, decimal RatePercent, decimal Amount);
public sealed record InvoiceCalculationResult(
    IReadOnlyList<InvoiceCalculationLineResult> Lines, IReadOnlyList<InvoiceCalculationTaxResult> Taxes,
    IReadOnlyList<InvoiceCalculationWithholdingResult> Withholdings,
    decimal Gross, decimal LineDiscount, decimal NetBeforeGlobalDiscount,
    decimal GlobalDiscount, decimal TaxableBase, decimal Vat, decimal Total);

public sealed class InvoiceCalculationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Realiza los cálculos de los borradores sin fijar las reglas pendientes de redondeo en el punto medio ni de clave de tratamiento fiscal.</summary>
public static class InvoiceCalculator
{
    public static InvoiceCalculationResult Calculate(InvoiceCalculationRequest request)
    {
        if (request.Lines.Count == 0) throw Error("lines_required", "Debe existir al menos una línea.");
        var lineResults = new List<InvoiceCalculationLineResult>();
        var groups = new Dictionary<TaxKey, long>();
        var groupLines = new Dictionary<TaxKey, List<int>>();
        long grossTotal = 0, lineDiscountTotal = 0;
        foreach (var line in request.Lines)
        {
            if (line.Quantity == 0 || line.UnitPrice < 0 || line.TaxRatePercent < 0 || line.TaxRatePercent > 100)
                throw Error("invalid_line", "Cantidad, precio o tipo impositivo fuera de los límites admitidos.");
            if (line.IsExempt && (line.TaxRatePercent != 0 || string.IsNullOrWhiteSpace(line.ExemptionCode)))
                throw Error("invalid_exemption", "La exención requiere tipo 0 % y motivo habilitado.");
            if (!line.IsExempt && (!string.IsNullOrWhiteSpace(line.ExemptionCode) || !string.IsNullOrWhiteSpace(line.ExemptionDescription)))
                throw Error("invalid_exemption", "Un tratamiento no exento no puede incluir motivo de exención.");
            if (line.DiscountPercent is not null && line.DiscountAmount is not null)
                throw Error("multiple_discounts", "La línea no puede combinar descuento porcentual y por importe.");

            var gross = ToCents(line.Quantity * line.UnitPrice);
            var discount = 0L;
            if (line.DiscountPercent is { } percent)
            {
                if (gross < 0) throw Error("negative_line_discount_unresolved", "No está definida la aplicación de descuentos a líneas negativas.");
                if (percent is < 1 or > 100) throw Error("invalid_discount", "El descuento porcentual debe estar entre 1 % y 100 %.");
                discount = ToCents(FromCents(gross) * percent / 100m);
            }
            else if (line.DiscountAmount is { } amount)
            {
                if (gross < 0) throw Error("negative_line_discount_unresolved", "No está definida la aplicación de descuentos a líneas negativas.");
                discount = ToCents(amount);
                if (discount < 0 || discount > gross) throw Error("invalid_discount", "El descuento no puede crear una base negativa.");
            }
            var net = checked(gross - discount);
            grossTotal = checked(grossTotal + gross);
            lineDiscountTotal = checked(lineDiscountTotal + discount);
            lineResults.Add(new(FromCents(gross), FromCents(discount), FromCents(net)));
            var key = new TaxKey(line.TaxCode, line.TaxDescription, line.TaxRatePercent, line.IsExempt,
                line.ExemptionCode, line.ExemptionDescription, line.RuleVersion);
            groups[key] = checked(groups.GetValueOrDefault(key) + net);
            if (!groupLines.TryGetValue(key, out var lineIndexes)) groupLines[key] = lineIndexes = [];
            lineIndexes.Add(lineResults.Count - 1);
        }

        if (groups.Values.Any(x => x < 0)) throw Error("negative_treatment_base", "Una agrupación fiscal tiene base negativa.");
        var netTotal = groups.Values.Sum();
        var globalDiscount = 0L;
        if (request.GlobalDiscountAmount is { } requestedDiscount)
        {
            if (requestedDiscount < 0) throw Error("invalid_global_discount", "El descuento global no puede ser negativo.");
            globalDiscount = ToCents(requestedDiscount);
            if (globalDiscount > netTotal) throw Error("global_discount_exceeds_base", "El descuento supera la base admisible.");
        }

        var allocations = Allocate(groups, globalDiscount);
        var taxes = new List<InvoiceCalculationTaxResult>();
        var withholdings = new List<InvoiceCalculationWithholdingResult>();
        long totalVat = 0, totalBase = 0;
        foreach (var (key, baseBefore) in groups)
        {
            var taxable = checked(baseBefore - allocations[key]);
            if (taxable < 0) throw Error("negative_treatment_base", "El descuento produciría una base fiscal negativa.");
            var vat = ToCents(FromCents(taxable) * key.Rate / 100m);
            totalBase = checked(totalBase + taxable); totalVat = checked(totalVat + vat);
            taxes.Add(new(key.Code, key.Description, key.Rate, key.Exempt, key.ReasonCode,
                key.ReasonDescription, key.Version, FromCents(baseBefore), FromCents(allocations[key]),
                FromCents(taxable), FromCents(vat)));

            var indexes = groupLines[key];
            var selectedRules = indexes.Select(index => request.Lines[index])
                .Select(x => (Code: x.WithholdingCode?.Trim().ToUpperInvariant(), Description: x.WithholdingDescription,
                    Rate: x.WithholdingRatePercent, Base: x.WithholdingApplicationBaseCode?.Trim().ToUpperInvariant(), Version: x.RuleVersion))
                .Distinct().ToArray();
            var mixedRules = selectedRules.Length > 1 && selectedRules.Any(x => x.Code is not null);
            if (mixedRules && allocations[key] > 0)
                throw Error("withholding_group_mismatch", "Un mismo tratamiento de IVA no puede combinar bases de retención distintas con descuento global.");
            var withholdingRules = indexes.Select(index => (Index: index, Line: request.Lines[index]))
                .Where(x => !string.IsNullOrWhiteSpace(x.Line.WithholdingCode))
                .GroupBy(x => (Code: x.Line.WithholdingCode!.Trim().ToUpperInvariant(),
                    Description: x.Line.WithholdingDescription, Rate: x.Line.WithholdingRatePercent,
                    Base: x.Line.WithholdingApplicationBaseCode?.Trim().ToUpperInvariant(), Version: x.Line.RuleVersion));
            foreach (var withholdingGroup in withholdingRules)
            {
                var withholdingRule = withholdingGroup.Key;
                if (withholdingRule.Base != "PROFESSIONAL_IRPF_EXCLUDING_VAT")
                    throw Error("withholding_base_unsupported", "La base de retención configurada no está soportada para emisión.");
                if (withholdingRule.Rate is null or < 0 or > 100 || string.IsNullOrWhiteSpace(withholdingRule.Description))
                    throw Error("invalid_withholding_rule", "La regla de retención no contiene una base, descripción o porcentaje válido.");
                var lineNet = withholdingGroup.Select(x => (Index: x.Index, Cents: ToCents(lineResults[x.Index].Net))).ToArray();
                var lineAllocations = mixedRules ? lineNet.ToDictionary(x => x.Index, _ => 0L) : AllocateLines(lineNet, allocations[key]);
                var baseCents = lineNet.Sum(x => checked(x.Cents - lineAllocations[x.Index]));
                var amountCents = ToCents(FromCents(baseCents) * withholdingRule.Rate.Value / 100m);
                if (baseCents < 0 || amountCents < 0 || amountCents > baseCents)
                    throw Error("invalid_withholding_amount", "El importe de retención queda fuera de la base admitida.");
                withholdings.Add(new(withholdingRule.Code, withholdingRule.Description!, withholdingRule.Version,
                    withholdingRule.Base!, FromCents(baseCents), withholdingRule.Rate.Value, FromCents(amountCents)));
                foreach (var index in withholdingGroup.Select(x => x.Index))
                    lineResults[index] = lineResults[index] with { GlobalDiscountAllocated = FromCents(lineAllocations[index]) };
            }
        }
        return new(lineResults, taxes, withholdings, FromCents(grossTotal), FromCents(lineDiscountTotal), FromCents(netTotal),
            FromCents(globalDiscount), FromCents(totalBase), FromCents(totalVat), FromCents(checked(totalBase + totalVat)));
    }

    private static Dictionary<int, long> AllocateLines((int Index, long Cents)[] lines, long discount)
    {
        var result = lines.ToDictionary(x => x.Index, _ => 0L);
        var total = lines.Sum(x => x.Cents);
        if (discount == 0 || total == 0) return result;
        var ranked = lines.Select(line =>
        {
            var product = (System.Numerics.BigInteger)discount * line.Cents;
            var quotient = (long)(product / total);
            result[line.Index] = quotient;
            return (line.Index, Remainder: product % total);
        }).ToArray();
        var remaining = discount - result.Values.Sum();
        var ordered = ranked.OrderByDescending(x => x.Remainder).ToArray();
        if (remaining > 0 && remaining < ordered.Length
            && ordered[(int)remaining - 1].Remainder == ordered[(int)remaining].Remainder)
            throw Error("discount_tie_key_unresolved", "El reparto del descuento entre líneas retenidas requiere una clave estable aún pendiente.");
        foreach (var item in ordered.Take((int)remaining)) result[item.Index]++;
        return result;
    }

    private static Dictionary<TaxKey, long> Allocate(Dictionary<TaxKey, long> groups, long discount)
    {
        var result = groups.Keys.ToDictionary(x => x, _ => 0L);
        var total = groups.Values.Sum();
        if (discount == 0 || total == 0) return result;
        var ranked = groups.Select(pair =>
        {
            var product = (System.Numerics.BigInteger)discount * pair.Value;
            var quotient = (long)(product / total);
            var remainder = product % total;
            result[pair.Key] = quotient;
            return (pair.Key, Remainder: remainder);
        }).ToList();
        var remaining = discount - result.Values.Sum();
        var ordered = ranked.OrderByDescending(x => x.Remainder).ToList();
        if (remaining > 0 && remaining < ordered.Count && ordered[(int)remaining - 1].Remainder == ordered[(int)remaining].Remainder)
            throw Error("discount_tie_key_unresolved", "La asignación proporcional requiere una clave estable aún pendiente.");
        foreach (var item in ordered.Take((int)remaining)) result[item.Key]++;
        return result;
    }

    private static long ToCents(decimal value)
    {
        var cents = value * 100m;
        var floor = decimal.Floor(cents);
        if (cents - floor == 0.5m) throw Error("rounding_midpoint_unresolved", "El redondeo de medio céntimo está pendiente de aprobación.");
        return checked((long)decimal.Round(cents, 0, MidpointRounding.ToEven));
    }

    private static decimal FromCents(long value) => value / 100m;
    private static InvoiceCalculationException Error(string code, string message) => new(code, message);
    private sealed record TaxKey(string Code, string Description, decimal Rate, bool Exempt, string? ReasonCode,
        string? ReasonDescription, int Version);
}
