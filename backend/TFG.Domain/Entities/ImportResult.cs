namespace TFG.Domain.Entities;

public enum ImportResultStatus
{
    Pending = 0,
    Processing = 1,
    Processed = 2,
    Rejected = 3,
    Duplicate = 4,
    Failed = 5
}

public sealed class ImportResult
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ImportBatchId { get; set; }
    public Guid? InvoiceId { get; set; }
    public Guid? DuplicateOfFingerprintId { get; set; }
    public string OperationId { get; set; } = null!;
    public string SourceRowsJson { get; set; } = "[]";
    public ImportResultStatus Status { get; set; } = ImportResultStatus.Pending;
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public List<ImportErrorDetail>? ErrorDetails { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ImportBatch Batch { get; set; } = null!;
    public Invoice? Invoice { get; set; }
}
