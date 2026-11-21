using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using TFG.Application.BillingSeries;
using TFG.Infrastructure.Persistence;

namespace TFG.Infrastructure.BillingSeries;

public sealed class EfInvoiceSeriesRepository(ApplicationDbContext dbContext) : IInvoiceSeriesRepository
{
    public async Task<IReadOnlyList<InvoiceSeriesView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
        => (await dbContext.InvoiceSeries.AsNoTracking().Where(x => x.OrganizationId == organizationId)
            .OrderBy(x => x.Code).ToListAsync(cancellationToken)).Select(ToView).ToArray();

    public async Task<InvoiceSeriesView?> GetAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken)
    {
        var series = await dbContext.InvoiceSeries.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.Id == seriesId, cancellationToken);
        return series is null ? null : ToView(series);
    }

    public async Task<InvoiceSeriesView> AddAsync(Guid organizationId, InvoiceSeriesData data, CancellationToken cancellationToken)
    {
        var entity = new Domain.Entities.InvoiceSeries
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, Code = data.Code,
            FiscalYear = data.FiscalYear, DocumentType = data.DocumentType,
            InitialNumber = 1, NextNumber = 1
        };
        dbContext.InvoiceSeries.Add(entity);
        await SaveAsync(cancellationToken);
        return ToView(entity);
    }

    public async Task<InvoiceSeriesView?> UpdateAsync(Guid organizationId, Guid seriesId, InvoiceSeriesUpdateData data, CancellationToken cancellationToken)
    {
        var entity = await dbContext.InvoiceSeries.SingleOrDefaultAsync(
            x => x.OrganizationId == organizationId && x.Id == seriesId, cancellationToken);
        if (entity is null) return null;
        if (entity.NextNumber != entity.InitialNumber)
            throw new InvoiceSeriesConflictException("El código no se puede cambiar después de reservar un número.");
        entity.Code = data.Code;
        await SaveAsync(cancellationToken);
        return ToView(entity);
    }

    public async Task<long?> ReserveNextNumberAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("La reserva del número requiere la transacción de emisión.");
        await using var command = dbContext.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "UPDATE public.\"InvoiceSeries\" SET \"NextNumber\" = \"NextNumber\" + 1 WHERE \"OrganizationId\" = @organization_id AND \"Id\" = @series_id RETURNING \"NextNumber\" - 1";
        AddParameter(command, "organization_id", organizationId);
        AddParameter(command, "series_id", seriesId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres
            && postgres.ConstraintName == "UX_InvoiceSeries_Organization_Code")
        {
            throw new InvoiceSeriesConflictException("Ya existe una serie con ese código en la empresa.");
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static InvoiceSeriesView ToView(Domain.Entities.InvoiceSeries series)
        => new(series.Id, series.Code, series.InitialNumber, series.NextNumber, series.NextNumber != series.InitialNumber,
            series.FiscalYear, series.DocumentType);
}
