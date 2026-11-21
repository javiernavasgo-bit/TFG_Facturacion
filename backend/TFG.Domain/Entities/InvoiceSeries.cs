namespace TFG.Domain.Entities;

public sealed class InvoiceSeries
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;
    public string Code { get; set; } = null!;
    public int? FiscalYear { get; set; }
    public InvoiceDocumentType? DocumentType { get; set; }
    public long InitialNumber { get; set; }
    public long NextNumber { get; set; }
}

public enum InvoiceDocumentType
{
    Ordinary = 0,
    Rectifying = 1
}
