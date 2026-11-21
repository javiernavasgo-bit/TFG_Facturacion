using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using TFG.Application.BillingRules;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Infrastructure.BillingRules;

public sealed class EfBillingRuleVersionRepository(ApplicationDbContext dbContext) : IBillingRuleVersionRepository
{
    public async Task<IReadOnlyList<BillingRuleVersionView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var versions = await Query(dbContext.BillingRuleVersions.AsNoTracking(), organizationId)
            .OrderByDescending(x => x.VersionNumber).ToListAsync(cancellationToken);
        return versions.Select(ToView).ToArray();
    }

    public async Task<BillingRuleVersionView?> GetAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
    {
        var version = await Query(dbContext.BillingRuleVersions.AsNoTracking(), organizationId)
            .SingleOrDefaultAsync(x => x.Id == versionId, cancellationToken);
        return version is null ? null : ToView(version);
    }

    public async Task<BillingRuleVersionView> AddAsync(Guid organizationId, BillingRuleVersionData data, CancellationToken cancellationToken)
    {
        await LockOrganizationAsync(organizationId, cancellationToken);
        var versionNumber = await dbContext.BillingRuleVersions
            .Where(x => x.OrganizationId == organizationId)
            .Select(x => (int?)x.VersionNumber)
            .MaxAsync(cancellationToken) ?? 0;
        var version = new BillingRuleVersion
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            VersionNumber = checked(versionNumber + 1),
            EffectiveFrom = data.EffectiveFrom,
            EffectiveTo = data.EffectiveTo,
            CreatedAt = DateTimeOffset.UtcNow,
            IsLocked = false
        };
        ApplyNewChildren(version, data);
        dbContext.BillingRuleVersions.Add(version);
        await SaveAsync(cancellationToken);
        return ToView(version);
    }

    public async Task<BillingRuleVersionView?> UpdateAsync(Guid organizationId, Guid versionId, BillingRuleVersionData data, CancellationToken cancellationToken)
    {
        var version = await Query(dbContext.BillingRuleVersions, organizationId)
            .SingleOrDefaultAsync(x => x.Id == versionId, cancellationToken);
        if (version is null) return null;
        if (version.IsLocked)
            throw new BillingRuleConflictException("La versión ya se ha utilizado y es inmutable. Cree una versión nueva.");

        version.EffectiveFrom = data.EffectiveFrom;
        version.EffectiveTo = data.EffectiveTo;
        UpdateChildren(version, data);
        await SaveAsync(cancellationToken);
        return ToView(version);
    }

    public async Task<bool> MarkUsedAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
        => await dbContext.BillingRuleVersions
            .Where(x => x.OrganizationId == organizationId && x.Id == versionId && !x.IsLocked)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsLocked, true), cancellationToken) == 1;

    private async Task LockOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational() || dbContext.Database.CurrentTransaction is null) return;
        var connection = dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = dbContext.Database.CurrentTransaction.GetDbTransaction();
        command.CommandText = "SELECT \"Id\" FROM public.\"Organization\" WHERE \"Id\" = @organization_id FOR UPDATE";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "organization_id";
        parameter.Value = organizationId;
        command.Parameters.Add(parameter);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres
            && postgres.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new BillingRuleConflictException("Hay códigos repetidos o la versión fiscal entró en conflicto con otra solicitud.");
        }
    }

    private static IQueryable<BillingRuleVersion> Query(IQueryable<BillingRuleVersion> query, Guid organizationId)
        => query.Where(x => x.OrganizationId == organizationId)
            .Include(x => x.VatRules)
            .Include(x => x.ExemptionReasons)
            .Include(x => x.WithholdingRules);

    private static void ApplyNewChildren(BillingRuleVersion version, BillingRuleVersionData data)
    {
        foreach (var rule in data.VatRules)
            version.VatRules.Add(new VatRule { Id = Guid.NewGuid(), OrganizationId = version.OrganizationId, BillingRuleVersionId = version.Id, Code = rule.Code, Description = rule.Description, RatePercent = rule.RatePercent, IsEnabled = rule.IsEnabled });
        foreach (var reason in data.ExemptionReasons)
            version.ExemptionReasons.Add(new ExemptionReason { Id = Guid.NewGuid(), OrganizationId = version.OrganizationId, BillingRuleVersionId = version.Id, Code = reason.Code, Description = reason.Description, IsEnabled = reason.IsEnabled });
        foreach (var rule in data.WithholdingRules)
            version.WithholdingRules.Add(new WithholdingRule { Id = Guid.NewGuid(), OrganizationId = version.OrganizationId, BillingRuleVersionId = version.Id, Code = rule.Code, Description = rule.Description, RatePercent = rule.RatePercent, ApplicationBaseCode = rule.ApplicationBaseCode, IsEnabled = rule.IsEnabled });
    }

    private static void UpdateChildren(BillingRuleVersion version, BillingRuleVersionData data)
    {
        foreach (var item in data.VatRules)
        {
            var rule = item.Id is { } id ? version.VatRules.SingleOrDefault(x => x.Id == id)
                ?? throw new BillingRuleValidationException(new Dictionary<string, string[]> { ["VatRules"] = ["Una regla no pertenece a esta versión."] })
                : new VatRule { Id = Guid.NewGuid(), OrganizationId = version.OrganizationId, BillingRuleVersionId = version.Id };
            rule.Code = item.Code; rule.Description = item.Description; rule.RatePercent = item.RatePercent; rule.IsEnabled = item.IsEnabled;
            if (item.Id is null) version.VatRules.Add(rule);
        }
        foreach (var item in data.ExemptionReasons)
        {
            var reason = item.Id is { } id ? version.ExemptionReasons.SingleOrDefault(x => x.Id == id)
                ?? throw new BillingRuleValidationException(new Dictionary<string, string[]> { ["ExemptionReasons"] = ["Un motivo no pertenece a esta versión."] })
                : new ExemptionReason { Id = Guid.NewGuid(), OrganizationId = version.OrganizationId, BillingRuleVersionId = version.Id };
            reason.Code = item.Code; reason.Description = item.Description; reason.IsEnabled = item.IsEnabled;
            if (item.Id is null) version.ExemptionReasons.Add(reason);
        }
        foreach (var item in data.WithholdingRules)
        {
            var rule = item.Id is { } id ? version.WithholdingRules.SingleOrDefault(x => x.Id == id)
                ?? throw new BillingRuleValidationException(new Dictionary<string, string[]> { ["WithholdingRules"] = ["Una regla no pertenece a esta versión."] })
                : new WithholdingRule { Id = Guid.NewGuid(), OrganizationId = version.OrganizationId, BillingRuleVersionId = version.Id };
            rule.Code = item.Code; rule.Description = item.Description; rule.RatePercent = item.RatePercent; rule.ApplicationBaseCode = item.ApplicationBaseCode; rule.IsEnabled = item.IsEnabled;
            if (item.Id is null) version.WithholdingRules.Add(rule);
        }
    }

    private static BillingRuleVersionView ToView(BillingRuleVersion version)
        => new(version.Id, version.VersionNumber, version.EffectiveFrom, version.EffectiveTo,
            version.CreatedAt, version.IsLocked,
            version.VatRules.OrderBy(x => x.Code).Select(x => new VatRuleData(x.Id, x.Code, x.Description, x.RatePercent, x.IsEnabled)).ToArray(),
            version.ExemptionReasons.OrderBy(x => x.Code).Select(x => new ExemptionReasonData(x.Id, x.Code, x.Description, x.IsEnabled)).ToArray(),
            version.WithholdingRules.OrderBy(x => x.Code).Select(x => new WithholdingRuleData(x.Id, x.Code, x.Description, x.RatePercent, x.ApplicationBaseCode, x.IsEnabled)).ToArray());
}
