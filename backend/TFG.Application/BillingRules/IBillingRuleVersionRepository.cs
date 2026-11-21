namespace TFG.Application.BillingRules;

public interface IBillingRuleVersionRepository
{
    Task<IReadOnlyList<BillingRuleVersionView>> ListAsync(Guid organizationId, CancellationToken cancellationToken);
    Task<BillingRuleVersionView?> GetAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken);
    Task<BillingRuleVersionView> AddAsync(Guid organizationId, BillingRuleVersionData data, CancellationToken cancellationToken);
    Task<BillingRuleVersionView?> UpdateAsync(Guid organizationId, Guid versionId, BillingRuleVersionData data, CancellationToken cancellationToken);
    Task<bool> MarkUsedAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken);
}
