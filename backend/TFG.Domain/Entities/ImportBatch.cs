namespace TFG.Domain.Entities;

public enum ImportBatchStatus
{
    Received = 0,
    StructuralRejected = 1,
    Processing = 2,
    Completed = 3,
    CompletedWithErrors = 4,
    Failed = 5
}

public sealed class ImportBatch
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InitiatedByMembershipId { get; set; }
    public Guid InitiatedByUserId { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string FileName { get; set; } = null!;
    public string FileFormat { get; set; } = null!;
    public ImportBatchStatus Status { get; set; } = ImportBatchStatus.Received;
    public int DetectedCount { get; set; }
    public int ProcessedCount { get; set; }
    public int DraftCreatedCount { get; set; }
    public int RejectedCount { get; set; }
    public int DuplicateCount { get; set; }
    public int FailedCount { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }

    public ICollection<ImportResult> Results { get; set; } = new List<ImportResult>();
}
