using Microsoft.AspNetCore.Mvc;
using TFG.Api.Authorization;
using TFG.Api.Imports;
using TFG.Application.Authorization;
using TFG.Application.Imports;
using TFG.Domain.Entities;

namespace TFG.Api.Controllers;

public sealed record ImportOperationIssueResponse(
    string OperationId,
    string Status,
    string? Code,
    string? Message,
    IReadOnlyList<int> SourceRows);

public sealed record ImportBatchResponse(
    Guid ImportBatchId,
    string Status,
    bool IsComplete,
    int TotalOperations,
    int ProcessedCount,
    int RejectedCount,
    int DuplicateCount,
    int FailedCount,
    string? ErrorCode,
    IReadOnlyList<string> Messages,
    IReadOnlyList<ImportOperationIssueResponse> Issues);

[ApiController]
[Route("api/imports")]
[RequireOrganizationPermission(OrganizationPermission.ImportInvoices)]
[IndependentOrganizationTransactions]
public sealed class ImportsController(
    IInvoiceImportOrchestrator orchestrator,
    ICurrentOrganizationAccess organizationAccess) : ControllerBase
{
    private const long RequestBodyLimit = InvoiceImportFileReader.MaximumFileBytes + 64 * 1024;

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(RequestBodyLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestBodyLimit)]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        if (organizationAccess.OrganizationId is null || organizationAccess.MembershipId is null)
            return Unauthorized(new { error = "active_organization_membership_required" });

        if (!Request.HasFormContentType)
            return StatusCode(StatusCodes.Status415UnsupportedMediaType, new { error = "multipart_form_data_required" });

        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            // No mostramos los mensajes internos del analizador de archivos.
            // Si una sección multipart supera el límite permitido, el procesamiento
            // puede fallar antes de que se cree el registro ImportBatch.
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "file_or_multipart_limit_exceeded" });
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "request_body_limit_exceeded" });
        }

        if (form.Keys.Any(x => string.Equals(x, "OrganizationId", StringComparison.OrdinalIgnoreCase)))
            return BadRequest(new { error = "organization_id_must_not_be_supplied" });

        var file = form.Files.GetFile("file");
        if (file is null)
            return BadRequest(new { error = "file_required" });

        if (!form.TryGetValue("BillingRuleVersionId", out var versionValues)
            || !Guid.TryParse(versionValues.FirstOrDefault(), out var billingRuleVersionId)
            || billingRuleVersionId == Guid.Empty)
            return BadRequest(new { error = "billing_rule_version_id_required" });

        if (form.ContainsKey("InitiatedByUserId"))
            return BadRequest(new { error = "initiator_field_not_allowed" });

        ImportBatchOutcome outcome;
        try
        {
            await using var stream = file.OpenReadStream();
            outcome = await orchestrator.ProcessAsync(stream, file.FileName,
                Path.GetExtension(file.FileName), billingRuleVersionId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (Exception)
        {
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = "invoice_import_failed", message = "No se pudo completar la importación." });
        }

        var response = ToResponse(outcome);
        if (outcome.Status == ImportBatchStatus.StructuralRejected)
        {
            if (outcome.ErrorCode == "unsupported_format")
                return StatusCode(StatusCodes.Status415UnsupportedMediaType, response);
            if (outcome.ErrorCode is "file_too_large" or "expanded_file_too_large" or "row_limit_exceeded")
                return StatusCode(StatusCodes.Status413PayloadTooLarge, response);
            return BadRequest(response);
        }
        if (outcome.Status == ImportBatchStatus.Failed)
            return StatusCode(StatusCodes.Status500InternalServerError, response);

        return Ok(response);
    }

    private static ImportBatchResponse ToResponse(ImportBatchOutcome outcome)
    {
        var issues = outcome.Issues ?? [];
        var messages = issues
            .Select(x => x.Status == ImportResultStatus.Rejected
                ? "Una operación fue rechazada por errores de validación."
                : "Una operación no pudo procesarse por un error técnico.")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (outcome.ErrorCode is { } errorCode)
            messages.Add(errorCode switch
            {
                "unsupported_format" => "El formato del archivo no está admitido.",
                "file_too_large" => "El archivo supera el límite de 10 MiB.",
                "expanded_file_too_large" => "El XLSX supera el límite de 50 MiB descomprimidos.",
                "row_limit_exceeded" => "El archivo supera las 100.000 filas admitidas.",
                "empty_file" => "El archivo está vacío.",
                _ => "El archivo no cumple la estructura de importación requerida."
            });

        return new ImportBatchResponse(outcome.BatchId, outcome.Status.ToString(),
            outcome.Status is not (ImportBatchStatus.Received or ImportBatchStatus.Processing),
            outcome.TotalOperations, outcome.Processed, outcome.Rejected, outcome.Duplicates, outcome.Failed,
            outcome.ErrorCode, messages,
            issues.Select(x => new ImportOperationIssueResponse(x.OperationId, x.Status.ToString(),
                x.ErrorCode, x.Message, x.SourceRows)).ToArray());
    }
}
