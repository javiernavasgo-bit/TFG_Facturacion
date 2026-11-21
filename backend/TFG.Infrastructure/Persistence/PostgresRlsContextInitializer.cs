using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace TFG.Infrastructure.Persistence;

public sealed class PostgresRlsContextInitializer : IRlsContextInitializer
{
    private readonly ApplicationDbContext _dbContext;

    public PostgresRlsContextInitializer(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task SetUserIdAsync(Guid userId, CancellationToken cancellationToken)
        => SetLocalSettingAsync("app.user_id", userId.ToString(), cancellationToken);

    public Task SetOrganizationIdAsync(
        Guid organizationId,
        CancellationToken cancellationToken)
        => SetLocalSettingAsync(
            "app.organization_id",
            organizationId.ToString(),
            cancellationToken);

    private async Task SetLocalSettingAsync(
        string settingName,
        string value,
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
        nameParameter.Value = settingName;
        command.Parameters.Add(nameParameter);

        var valueParameter = command.CreateParameter();
        valueParameter.ParameterName = "setting_value";
        valueParameter.Value = value;
        command.Parameters.Add(valueParameter);

        await command.ExecuteScalarAsync(cancellationToken);
    }
}
