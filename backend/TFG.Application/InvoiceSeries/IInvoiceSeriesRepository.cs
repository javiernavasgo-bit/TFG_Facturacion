namespace TFG.Application.BillingSeries;

public interface IInvoiceSeriesRepository
{
    Task<IReadOnlyList<InvoiceSeriesView>> ListAsync(Guid organizationId, CancellationToken cancellationToken);
    Task<InvoiceSeriesView?> GetAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken);
    Task<InvoiceSeriesView> AddAsync(Guid organizationId, InvoiceSeriesData data, CancellationToken cancellationToken);
    Task<InvoiceSeriesView?> UpdateAsync(Guid organizationId, Guid seriesId, InvoiceSeriesUpdateData data, CancellationToken cancellationToken);
    Task<long?> ReserveNextNumberAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken);
}
