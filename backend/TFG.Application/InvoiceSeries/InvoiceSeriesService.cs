namespace TFG.Application.BillingSeries;

public sealed class InvoiceSeriesService(IInvoiceSeriesRepository repository)
{
    public Task<IReadOnlyList<InvoiceSeriesView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
        => repository.ListAsync(organizationId, cancellationToken);

    public Task<InvoiceSeriesView?> GetAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken)
        => repository.GetAsync(organizationId, seriesId, cancellationToken);

    public async Task<InvoiceSeriesView> CreateAsync(Guid organizationId, InvoiceSeriesData input, CancellationToken cancellationToken)
    {
        var code = NormalizeCode(input.Code);
        if (input.FiscalYear is < 2000 or > 9999 || input.DocumentType is null)
            throw new InvoiceSeriesValidationException(new Dictionary<string, string[]> { [nameof(input.FiscalYear)] = ["Debe indicar el año natural y tipo documental de la serie."] });
        return await repository.AddAsync(organizationId, input with { Code = code, InitialNumber = 1 }, cancellationToken);
    }

    public Task<InvoiceSeriesView?> UpdateAsync(Guid organizationId, Guid seriesId, InvoiceSeriesUpdateData input, CancellationToken cancellationToken)
        => repository.UpdateAsync(organizationId, seriesId, new InvoiceSeriesUpdateData(NormalizeCode(input.Code)), cancellationToken);

    // Se expone para el futuro caso de emisión, pero no hay una ruta HTTP que reserve números todavía.
    public Task<long?> ReserveNextNumberAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken)
        => repository.ReserveNextNumberAsync(organizationId, seriesId, cancellationToken);

    private static string NormalizeCode(string? value)
    {
        var code = value?.Trim().ToUpperInvariant() ?? string.Empty;
        var errors = new Dictionary<string, string[]>();
        if (code.Length == 0) errors[nameof(InvoiceSeriesData.Code)] = ["Este campo es obligatorio."];
        else if (code.Length > 40) errors[nameof(InvoiceSeriesData.Code)] = ["No puede superar 40 caracteres."];
        if (errors.Count != 0) throw new InvoiceSeriesValidationException(errors);
        return code;
    }
}
