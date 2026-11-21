namespace TFG.Application.BillingRules;

public sealed class BillingRuleVersionService(IBillingRuleVersionRepository repository)
{
    public Task<IReadOnlyList<BillingRuleVersionView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
        => repository.ListAsync(organizationId, cancellationToken);

    public Task<BillingRuleVersionView?> GetAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
        => repository.GetAsync(organizationId, versionId, cancellationToken);

    public Task<BillingRuleVersionView> CreateAsync(Guid organizationId, BillingRuleVersionData input, CancellationToken cancellationToken)
        => repository.AddAsync(organizationId, NormalizeAndValidate(input), cancellationToken);

    public Task<BillingRuleVersionView?> UpdateAsync(Guid organizationId, Guid versionId, BillingRuleVersionData input, CancellationToken cancellationToken)
        => repository.UpdateAsync(organizationId, versionId, NormalizeAndValidate(input), cancellationToken);

    public Task<bool> MarkUsedAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
        => repository.MarkUsedAsync(organizationId, versionId, cancellationToken);

    private static BillingRuleVersionData NormalizeAndValidate(BillingRuleVersionData input)
    {
        var errors = new Dictionary<string, string[]>();
        var vat = Normalize(input.VatRules, nameof(input.VatRules), errors,
            x => x.Code, x => x.Description, (x, code, description) => x with { Code = code, Description = description });
        var exemptions = Normalize(input.ExemptionReasons, nameof(input.ExemptionReasons), errors,
            x => x.Code, x => x.Description, (x, code, description) => x with { Code = code, Description = description });
        var withholdings = Normalize(input.WithholdingRules, nameof(input.WithholdingRules), errors,
            x => x.Code, x => x.Description, (x, code, description) => x with { Code = code, Description = description });

        foreach (var (index, rule) in input.VatRules.Select((rule, index) => (index, rule)))
            ValidateRate(rule.RatePercent, $"VatRules[{index}].RatePercent", errors);
        foreach (var (index, rule) in input.WithholdingRules.Select((rule, index) => (index, rule)))
        {
            ValidateRate(rule.RatePercent, $"WithholdingRules[{index}].RatePercent", errors);
            ValidateRequired(rule.ApplicationBaseCode ?? string.Empty, $"WithholdingRules[{index}].ApplicationBaseCode", 40, errors);
        }

        if (errors.Count != 0) throw new BillingRuleValidationException(errors);
        return input with
        {
            VatRules = vat,
            ExemptionReasons = exemptions,
            WithholdingRules = withholdings.Select(x => x with { ApplicationBaseCode = x.ApplicationBaseCode?.Trim().ToUpperInvariant() ?? string.Empty }).ToArray()
        };
    }

    private static IReadOnlyList<T> Normalize<T>(IReadOnlyList<T> items, string prefix,
        Dictionary<string, string[]> errors, Func<T, string> codeSelector, Func<T, string> descriptionSelector,
        Func<T, string, string, T> update)
    {
        var result = new List<T>(items.Count);
        var seenIds = new HashSet<Guid>();
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var code = codeSelector(item)?.Trim().ToUpperInvariant() ?? string.Empty;
            var description = descriptionSelector(item)?.Trim() ?? string.Empty;
            var field = $"{prefix}[{index}]";
            ValidateRequired(code, $"{field}.Code", 40, errors);
            ValidateRequired(description, $"{field}.Description", 200, errors);
            if (!seenCodes.Add(code)) errors[$"{field}.Code"] = ["El código debe ser único dentro de esta versión."];
            var id = item switch
            {
                VatRuleData x => x.Id,
                ExemptionReasonData x => x.Id,
                WithholdingRuleData x => x.Id,
                _ => null
            };
            if (id.HasValue && !seenIds.Add(id.Value)) errors[$"{field}.Id"] = ["El identificador está repetido."];
            result.Add(update(item, code, description));
        }
        return result;
    }

    private static void ValidateRate(decimal rate, string field, Dictionary<string, string[]> errors)
    {
        if (decimal.Round(rate, 6) != rate || rate > 999999.999999m || rate < -999999.999999m)
            errors[field] = ["El porcentaje debe caber en la precisión técnica de seis decimales."];
    }

    private static void ValidateRequired(string value, string field, int max, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) errors[field] = ["Este campo es obligatorio."];
        else if (value.Trim().Length > max) errors[field] = [$"No puede superar {max} caracteres."];
    }
}
