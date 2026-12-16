namespace TFG.Domain.Entities;

public enum InvoiceRelationType
{
    Cancellation = 0,
    Rectification = 1
}

/// <summary>
/// Registro inmutable de anulación o vínculo entre una factura rectificativa
/// y la factura que sustituye. No altera el documento original.
/// </summary>
public sealed class InvoiceRelation
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid OriginalInvoiceId { get; set; }
    public Guid? CorrectiveInvoiceId { get; set; }
    public InvoiceRelationType RelationType { get; set; }
    public string IdempotencyKey { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedByUserId { get; set; }
    public short? IntegrityVersion { get; set; }
    public string? IntegrityHash { get; set; }
}
