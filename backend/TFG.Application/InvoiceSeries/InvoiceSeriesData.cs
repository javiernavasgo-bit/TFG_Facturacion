namespace TFG.Application.BillingSeries;

public sealed record InvoiceSeriesData(string Code, long InitialNumber, int FiscalYear = 0, TFG.Domain.Entities.InvoiceDocumentType? DocumentType = null);
public sealed record InvoiceSeriesUpdateData(string Code);
public sealed record InvoiceSeriesView(Guid Id, string Code, long InitialNumber, long NextNumber, bool HasReservedNumbers,
    int? FiscalYear = null, TFG.Domain.Entities.InvoiceDocumentType? DocumentType = null);

public sealed class InvoiceSeriesValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("La serie de facturación no es válida.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

public sealed class InvoiceSeriesConflictException(string message) : Exception(message);
