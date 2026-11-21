using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Identity;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Controllers;

public sealed record ImportBatchHistoryItem(
    Guid Id,
    string FileName,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? CompletedAt,
    string Status,
    string? InitiatedBy,
    int TotalOperations,
    int ProcessedCount,
    int EmittedCount,
    int RejectedCount,
    int DuplicateCount,
    int FailedCount);

public sealed record ImportBatchHistoryPage(
    IReadOnlyList<ImportBatchHistoryItem> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public sealed record ImportResultHistoryItem(
    Guid Id,
    string OperationId,
    string Status,
    Guid? InvoiceId,
    IReadOnlyList<string> ErrorCodes,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string>? AffectedFields,
    IReadOnlyList<ImportErrorDetail>? ErrorDetails,
    IReadOnlyList<int> SourceRows);

public sealed record ImportBatchHistoryDetail(
    Guid Id,
    string FileName,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? CompletedAt,
    string Status,
    string? InitiatedBy,
    int TotalOperations,
    int ProcessedCount,
    int DraftCreatedCount,
    int EmittedCount,
    int RejectedCount,
    int DuplicateCount,
    int FailedCount,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<ImportResultHistoryItem> Results);

[ApiController]
[Route("api/imports")]
public sealed class ImportHistoryController(
    ApplicationDbContext db,
    ICurrentOrganizationAccess organizationAccess) : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaximumPageSize = 100;

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        if (organizationAccess.OrganizationId is not { } organizationId)
            return Forbid();

        var currentPage = page ?? 1;
        if (currentPage < 1)
            return BadRequest(new { error = "page_must_be_positive" });

        var currentPageSize = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaximumPageSize);
        var batches = db.ImportBatches.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId);
        var totalCount = await batches.CountAsync(cancellationToken);

        var pageOffset = (long)(currentPage - 1) * currentPageSize;
        var safeOffset = pageOffset > int.MaxValue ? int.MaxValue : (int)pageOffset;
        var query =
            from batch in batches
            join membership in db.OrganizationMemberships.AsNoTracking()
                    .Where(x => x.OrganizationId == organizationId)
                on new { MembershipId = batch.InitiatedByMembershipId, batch.OrganizationId }
                equals new { MembershipId = membership.Id, membership.OrganizationId }
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            orderby batch.ReceivedAt descending, batch.Id descending
            select new ImportBatchHistoryItem(
                batch.Id,
                batch.FileName,
                batch.ReceivedAt,
                batch.CompletedAt,
                batch.Status.ToString(),
                user.Email,
                batch.DetectedCount,
                batch.ProcessedCount,
                db.ImportResults.AsNoTracking()
                    .Where(result => result.OrganizationId == organizationId
                        && result.ImportBatchId == batch.Id
                        && result.InvoiceId != null)
                    .Join(db.Invoices.AsNoTracking()
                            .Where(invoice => invoice.OrganizationId == organizationId
                                && invoice.Status == InvoiceStatus.Issued),
                        result => new { result.OrganizationId, InvoiceId = result.InvoiceId!.Value },
                        invoice => new { invoice.OrganizationId, InvoiceId = invoice.Id },
                        (_, _) => 1)
                    .Count(),
                batch.RejectedCount,
                batch.DuplicateCount,
                batch.FailedCount);

        var items = await query.Skip(safeOffset).Take(currentPageSize).ToListAsync(cancellationToken);
        var totalPages = totalCount == 0
            ? 0
            : (int)Math.Ceiling((double)totalCount / currentPageSize);

        return Ok(new ImportBatchHistoryPage(items, currentPage, currentPageSize, totalCount, totalPages));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (organizationAccess.OrganizationId is not { } organizationId)
            return Forbid();

        var batch = await (
            from item in db.ImportBatches.AsNoTracking()
            where item.OrganizationId == organizationId && item.Id == id
            join membership in db.OrganizationMemberships.AsNoTracking()
                    .Where(x => x.OrganizationId == organizationId)
                on new { MembershipId = item.InitiatedByMembershipId, item.OrganizationId }
                equals new { MembershipId = membership.Id, membership.OrganizationId }
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            select new
            {
                item.Id,
                item.FileName,
                item.ReceivedAt,
                item.CompletedAt,
                item.Status,
                InitiatedBy = user.Email,
                item.DetectedCount,
                item.ProcessedCount,
                item.DraftCreatedCount,
                item.RejectedCount,
                item.DuplicateCount,
                item.FailedCount,
                item.ErrorCode,
                item.ErrorMessage
            }).SingleOrDefaultAsync(cancellationToken);

        if (batch is null)
            return NotFound();

        var emittedCount = await db.ImportResults.AsNoTracking()
            .Where(result => result.OrganizationId == organizationId
                && result.ImportBatchId == batch.Id
                && result.InvoiceId != null)
            .Join(db.Invoices.AsNoTracking()
                    .Where(invoice => invoice.OrganizationId == organizationId
                        && invoice.Status == InvoiceStatus.Issued),
                result => new { result.OrganizationId, InvoiceId = result.InvoiceId!.Value },
                invoice => new { invoice.OrganizationId, InvoiceId = invoice.Id },
                (_, _) => 1)
            .CountAsync(cancellationToken);

        var storedResults = await db.ImportResults.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.ImportBatchId == batch.Id)
            .Select(x => new
            {
                x.Id,
                x.OperationId,
                x.Status,
                x.InvoiceId,
                x.ErrorCode,
                x.ErrorMessage,
                x.ErrorDetails,
                x.SourceRowsJson,
                x.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var results = storedResults
            .Select(x => new
            {
                Item = new ImportResultHistoryItem(
                    x.Id,
                    x.OperationId,
                    x.Status.ToString(),
                    x.InvoiceId,
                    x.ErrorCode is null ? [] : [x.ErrorCode],
                    x.ErrorMessage is null ? [] : [x.ErrorMessage],
                    AffectedFields: null,
                    x.ErrorDetails,
                    SourceRows: ParseSourceRows(x.SourceRowsJson)),
                x.CreatedAt
            })
            .OrderBy(x => x.Item.SourceRows.Count == 0 ? int.MaxValue : x.Item.SourceRows[0])
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.Item.Id)
            .Select(x => x.Item)
            .ToArray();

        return Ok(new ImportBatchHistoryDetail(
            batch.Id,
            batch.FileName,
            batch.ReceivedAt,
            batch.CompletedAt,
            batch.Status.ToString(),
            batch.InitiatedBy,
            batch.DetectedCount,
            batch.ProcessedCount,
            batch.DraftCreatedCount,
            emittedCount,
            batch.RejectedCount,
            batch.DuplicateCount,
            batch.FailedCount,
            batch.ErrorCode,
            batch.ErrorMessage,
            results));
    }

    private static IReadOnlyList<int> ParseSourceRows(string sourceRowsJson)
    {
        try
        {
            return JsonSerializer.Deserialize<int[]>(sourceRowsJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
