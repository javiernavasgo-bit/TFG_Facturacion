namespace TFG.Domain.Entities;

public sealed class ImportedInvoiceFingerprint
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public short CanonicalizationVersion { get; set; }
    public string Sha256 { get; set; } = null!;
    public Guid OriginalImportResultId { get; set; }
    public Guid InvoiceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ImportResult OriginalImportResult { get; set; } = null!;
    public Invoice Invoice { get; set; } = null!;
}
