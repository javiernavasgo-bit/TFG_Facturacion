namespace TFG.Api.Subscriptions;

public sealed class BillingPlanCatalogOptions
{
    public const string BasicCode = "BASIC";
    public const int BasicLimit = 50;

    public List<BillingPlanOptions> Plans { get; set; } = [];

    public bool IsValid()
        => Plans is { Count: > 0 }
           && Plans.All(plan => plan is not null
               && !string.IsNullOrWhiteSpace(plan.Code) && plan.Code.Trim().Length <= 40
               && !string.IsNullOrWhiteSpace(plan.Name) && plan.Name.Trim().Length <= 100
               && plan.MonthlyInvoiceLimit > 0)
           && Plans.Select(plan => plan.Code.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Plans.Count
           && Plans.Any(plan => string.Equals(plan.Code.Trim(), BasicCode, StringComparison.OrdinalIgnoreCase)
               && plan.MonthlyInvoiceLimit == BasicLimit);

    public BillingPlanOptions? Find(string? code)
        => Plans.SingleOrDefault(plan => string.Equals(plan.Code.Trim(), code?.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed class BillingPlanOptions
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int MonthlyInvoiceLimit { get; set; }
}
