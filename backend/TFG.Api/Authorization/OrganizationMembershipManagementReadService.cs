using System.Security.Claims;
using System.Data.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TFG.Application.Authorization;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Authorization;

public interface IOrganizationMembershipManagementReadService
{
    Task<bool> TryEnableAsync(ClaimsPrincipal user, CancellationToken cancellationToken);
}

public sealed class OrganizationMembershipManagementReadService :
    IOrganizationMembershipManagementReadService
{
    private readonly IAuthorizationService _authorizationService;
    private readonly ApplicationDbContext _dbContext;

    public OrganizationMembershipManagementReadService(
        IAuthorizationService authorizationService,
        ApplicationDbContext dbContext)
    {
        _authorizationService = authorizationService;
        _dbContext = dbContext;
    }

    public async Task<bool> TryEnableAsync(
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var authorization = await _authorizationService.AuthorizeAsync(
            user,
            resource: null,
            OrganizationPermissionPolicyNames.For(OrganizationPermission.ManagePermissions));
        if (!authorization.Succeeded)
        {
            return false;
        }

        await EnableMembershipManagementReadContextAsync(cancellationToken);
        return true;
    }

    private async Task EnableMembershipManagementReadContextAsync(
        CancellationToken cancellationToken)
    {
        var transaction = _dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException(
                "El contexto RLS solo puede establecerse dentro de una transacción.");

        var connection = _dbContext.Database.GetDbConnection();
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "SELECT set_config(@setting_name, @setting_value, true)";

        var nameParameter = command.CreateParameter();
        nameParameter.ParameterName = "setting_name";
        nameParameter.Value = "app.organization_membership_management";
        command.Parameters.Add(nameParameter);

        var valueParameter = command.CreateParameter();
        valueParameter.ParameterName = "setting_value";
        valueParameter.Value = "true";
        command.Parameters.Add(valueParameter);

        await command.ExecuteScalarAsync(cancellationToken);
    }
}
