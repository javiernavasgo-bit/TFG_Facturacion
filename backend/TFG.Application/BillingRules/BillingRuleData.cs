namespace TFG.Application.BillingRules;

public sealed record VatRuleData(Guid? Id, string Code, string Description, decimal RatePercent, bool IsEnabled);
public sealed record ExemptionReasonData(Guid? Id, string Code, string Description, bool IsEnabled);
public sealed record WithholdingRuleData(Guid? Id, string Code, string Description, decimal RatePercent, string ApplicationBaseCode, bool IsEnabled);

public sealed record BillingRuleVersionData(
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    IReadOnlyList<VatRuleData> VatRules,
    IReadOnlyList<ExemptionReasonData> ExemptionReasons,
    IReadOnlyList<WithholdingRuleData> WithholdingRules);

public sealed record BillingRuleVersionView(
    Guid Id,
    int VersionNumber,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    DateTimeOffset CreatedAt,
    bool IsLocked,
    IReadOnlyList<VatRuleData> VatRules,
    IReadOnlyList<ExemptionReasonData> ExemptionReasons,
    IReadOnlyList<WithholdingRuleData> WithholdingRules);

public sealed class BillingRuleValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("La configuración fiscal no es válida.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

public sealed class BillingRuleConflictException(string message) : Exception(message);
