namespace TFG.Domain.Entities;

/// <summary>Safe, row-level validation information persisted with an import result.</summary>
public sealed record ImportErrorDetail(
    string Code,
    string Message,
    int? RowNumber,
    string? Field);
