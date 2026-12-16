using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TFG.Application.Authorization;
using TFG.Application.BillingRules;
using TFG.Application.Imports;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Imports;

public sealed record ImportBatchIssue(string OperationId, ImportResultStatus Status, string? ErrorCode,
    string? Message, IReadOnlyList<int> SourceRows);

public sealed record ImportBatchOutcome(Guid BatchId, ImportBatchStatus Status, int TotalOperations,
    int Processed, int Rejected, int Duplicates, int Failed, string? ErrorCode = null,
    IReadOnlyList<ImportBatchIssue>? Issues = null);

public interface IInvoiceImportOrchestrator
{
    Task<ImportBatchOutcome> ProcessAsync(Stream file, string fileName, string extension,
        Guid billingRuleVersionId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordina la importación RF-07. Cada unidad de trabajo autorizada por el middleware
/// establece el contexto RLS en su propia transacción.
/// </summary>
public sealed class InvoiceImportOrchestrator(
    IOrganizationUnitOfWorkRunner unitOfWork,
    ICurrentOrganizationAccess access,
    TimeProvider clock) : IInvoiceImportOrchestrator
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ImportBatchOutcome> ProcessAsync(Stream file, string fileName, string extension,
        Guid billingRuleVersionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (access.UserId == Guid.Empty || access.OrganizationId is not { } organizationId
            || access.MembershipId is not { } membershipId)
            throw new UnauthorizedAccessException("La importación requiere una membresía validada por el middleware.");

        var normalizedExtension = extension?.Trim().ToLowerInvariant();
        var format = normalizedExtension switch
        {
            ".csv" => "CSV",
            ".xlsx" => "XLSX",
            _ => "OTHER"
        };
        var safeName = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "import" + (normalizedExtension ?? ".bin");
        safeName = safeName.Length > 255 ? safeName[^255..] : safeName;
        var batchId = Guid.NewGuid();
        var receivedAt = clock.GetUtcNow();
        await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, (_, db, ct) =>
        {
            db.ImportBatches.Add(new ImportBatch
            {
                Id = batchId, OrganizationId = organizationId, InitiatedByMembershipId = membershipId,
                InitiatedByUserId = access.UserId,
                ReceivedAt = receivedAt, FileName = safeName, FileFormat = format,
                Status = ImportBatchStatus.Received
            });
            return Task.FromResult(true);
        }, cancellationToken);

        ImportFileReadResult fileData;
        try
        {
            fileData = await InvoiceImportFileReader.ReadAsync(file, normalizedExtension!, cancellationToken);
        }
        catch (ImportStructuralException ex)
        {
            await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (_, db, ct) =>
            {
                var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId && x.OrganizationId == organizationId, ct);
                batch.Status = ImportBatchStatus.StructuralRejected;
                batch.CompletedAt = clock.GetUtcNow();
                batch.ErrorCode = ex.Code;
                batch.ErrorMessage = ex.Message;
                return true;
            }, cancellationToken);
            return new(batchId, ImportBatchStatus.StructuralRejected, 0, 0, 0, 0, 0, ex.Code, []);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (_, db, ct) =>
            {
                var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId && x.OrganizationId == organizationId, ct);
                batch.Status = ImportBatchStatus.Failed;
                batch.CompletedAt = clock.GetUtcNow();
                batch.ErrorCode = "file_processing_failed";
                batch.ErrorMessage = "Se produjo un error técnico al leer el archivo.";
                return true;
            }, cancellationToken);
            return new(batchId, ImportBatchStatus.Failed, 0, 0, 0, 0, 0, "file_processing_failed", []);
        }

        var groups = InvoiceImportGrouper.Group(fileData);
        var now = clock.GetUtcNow();
        await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (_, db, ct) =>
        {
            var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId && x.OrganizationId == organizationId, ct);
            batch.Status = ImportBatchStatus.Processing;
            batch.DetectedCount = groups.Count;
            foreach (var group in groups)
                db.ImportResults.Add(new ImportResult
                {
                    Id = Guid.NewGuid(), OrganizationId = organizationId, ImportBatchId = batchId,
                    OperationId = group.OperationId,
                    SourceRowsJson = JsonSerializer.Serialize(group.Rows.Select(x => x.RowNumber), JsonOptions),
                    Status = ImportResultStatus.Pending, CreatedAt = now, UpdatedAt = now
                });
            return Task.FromResult(true);
        }, cancellationToken);

        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resultId = await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (_, db, ct) =>
            {
                var result = await db.ImportResults.SingleAsync(x => x.OrganizationId == organizationId
                    && x.ImportBatchId == batchId && x.OperationId == group.OperationId, ct);
                result.Status = ImportResultStatus.Processing;
                result.UpdatedAt = clock.GetUtcNow();
                return result.Id;
            }, cancellationToken);

            try
            {
                await ProcessGroupAsync(organizationId, batchId, resultId, group, billingRuleVersionId, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (DbUpdateException ex) when (IsFingerprintUniqueViolation(ex))
            {
                try
                {
                    await RecordConcurrentDuplicateAsync(organizationId, batchId, resultId, group, billingRuleVersionId, cancellationToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception)
                {
                    await MarkFailedAsync(organizationId, batchId, resultId, "processing_failed",
                        "Se produjo un error técnico durante el procesamiento de esta factura.", cancellationToken);
                }
            }
            catch (Exception)
            {
                // Tras el rollback, registramos el fallo técnico en una transacción nueva.
                await MarkFailedAsync(organizationId, batchId, resultId, "processing_failed",
                    "Se produjo un error técnico durante el procesamiento de esta factura.", cancellationToken);
            }
        }

        return await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (_, db, ct) =>
        {
            var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId && x.OrganizationId == organizationId, ct);
            var statuses = await db.ImportResults.Where(x => x.OrganizationId == organizationId && x.ImportBatchId == batchId)
                .Select(x => x.Status).ToListAsync(ct);
            var counts = ImportBatchCounts.From(statuses);
            counts.Apply(batch);
            if (counts.TerminalStatus is null) batch.Status = ImportBatchStatus.Processing;
            var issueRows = await db.ImportResults.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && x.ImportBatchId == batchId
                    && (x.Status == ImportResultStatus.Rejected || x.Status == ImportResultStatus.Failed))
                .OrderBy(x => x.CreatedAt)
                .Select(x => new { x.OperationId, x.Status, x.ErrorCode, x.ErrorMessage, x.SourceRowsJson })
                .ToListAsync(ct);
            var issues = issueRows.Select(x => new ImportBatchIssue(x.OperationId, x.Status, x.ErrorCode,
                x.ErrorMessage, ParseSourceRows(x.SourceRowsJson))).ToArray();
            return new ImportBatchOutcome(batch.Id, batch.Status, batch.DetectedCount, batch.ProcessedCount,
                batch.RejectedCount, batch.DuplicateCount, batch.FailedCount, batch.ErrorCode, issues);
        }, cancellationToken);
    }

    private async Task ProcessGroupAsync(Guid organizationId, Guid batchId, Guid resultId,
        ImportInvoiceGroup group, Guid billingRuleVersionId, CancellationToken cancellationToken)
    {
        await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (services, db, ct) =>
        {
            var validator = services.GetRequiredService<InvoiceImportValidator>();
            var result = await db.ImportResults.SingleAsync(x => x.Id == resultId && x.OrganizationId == organizationId, ct);
            var validated = await validator.ValidateAsync(organizationId, billingRuleVersionId, group, ct);
            if (!validated.IsValid)
            {
                var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId
                    && x.OrganizationId == organizationId, ct);
                await TryTransitionToTerminalAsync(db, result, batch, ImportResultStatus.Rejected,
                    errorCode: validated.Issues.FirstOrDefault()?.Code ?? "invoice_validation_failed",
                    errorMessage: string.Join("; ", validated.Issues.Select(x => x.Code).Distinct().Take(6)),
                    errorDetails: validated.Issues.Select(x => new ImportErrorDetail(
                        x.Code, x.Message, x.RowNumber, x.Field)).ToList(),
                    cancellationToken: ct);
                return true;
            }

            var customer = await db.Customers.SingleAsync(x => x.Id == validated.CustomerId && x.OrganizationId == organizationId, ct);
            var fingerprint = InvoiceCanonicalizer.Compute(BuildCanonicalInvoice(customer.Code, validated));
            var prior = await db.ImportedInvoiceFingerprints.SingleOrDefaultAsync(x => x.OrganizationId == organizationId
                && x.CanonicalizationVersion == fingerprint.CanonicalizationVersion && x.Sha256 == fingerprint.Sha256, ct);
            if (prior is not null)
            {
                var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId
                    && x.OrganizationId == organizationId, ct);
                await TryTransitionToTerminalAsync(db, result, batch, ImportResultStatus.Duplicate,
                    duplicateOfFingerprintId: prior.Id, cancellationToken: ct);
                return true;
            }

            var issuer = await db.Organizations.SingleAsync(x => x.Id == organizationId, ct);
            var ruleVersions = db.BillingRuleVersions.Where(x => x.Id == validated.BillingRuleVersionId
                && x.OrganizationId == organizationId);
            var ruleVersion = await (db.Database.IsRelational() ? ruleVersions.AsNoTracking() : ruleVersions).SingleAsync(ct);
            var calculation = validated.Calculation!;
            var invoice = BuildDraft(organizationId, customer, issuer, validated, calculation, clock.GetUtcNow());
            // Guarda primero la factura para que el UPDATE del resultado cumpla la clave foránea.
            // La factura, el resultado y el contador se revierten juntos si falla la transacción.
            db.Invoices.Add(invoice);
            await db.SaveChangesAsync(ct);
            var importBatch = await db.ImportBatches.SingleAsync(x => x.Id == batchId
                && x.OrganizationId == organizationId, ct);
            if (!await TryTransitionToTerminalAsync(db, result, importBatch, ImportResultStatus.Processed,
                    invoiceId: invoice.Id, cancellationToken: ct))
                throw new InvalidOperationException("El resultado ya alcanzó un estado terminal.");
            if (db.Database.IsRelational())
            {
                // El repositorio comparte este contexto y actualiza solo versiones aún no bloqueadas.
                var marked = await services.GetRequiredService<IBillingRuleVersionRepository>()
                    .MarkUsedAsync(organizationId, ruleVersion.Id, ct);
                if (!marked && !await db.BillingRuleVersions.AsNoTracking().AnyAsync(x =>
                    x.OrganizationId == organizationId && x.Id == ruleVersion.Id && x.IsLocked, ct))
                    throw new InvalidOperationException("No se pudo confirmar la versión fiscal utilizada.");
            }
            else
            {
                // InMemory no admite ExecuteUpdate; conserva el guardado mediante seguimiento.
                ruleVersion.IsLocked = true;
            }
            db.ImportedInvoiceFingerprints.Add(new ImportedInvoiceFingerprint
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId,
                CanonicalizationVersion = fingerprint.CanonicalizationVersion, Sha256 = fingerprint.Sha256,
                OriginalImportResultId = result.Id, InvoiceId = invoice.Id, CreatedAt = clock.GetUtcNow()
            });
            return true;
        }, cancellationToken);
    }

    private async Task RecordConcurrentDuplicateAsync(Guid organizationId, Guid batchId, Guid resultId,
        ImportInvoiceGroup group, Guid billingRuleVersionId, CancellationToken cancellationToken)
    {
        // Tras un conflicto de unicidad, buscamos la huella confirmada en otra transacción con RLS.
        // Si no existe una coincidencia, tratamos el caso como fallo técnico.
        await unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (services, db, ct) =>
        {
            var validator = services.GetRequiredService<InvoiceImportValidator>();
            var validated = await validator.ValidateAsync(organizationId, billingRuleVersionId, group, ct);
            if (!validated.IsValid) throw new InvalidOperationException("La factura cambió de resultado durante la deduplicación concurrente.");
            var customer = await db.Customers.SingleAsync(x => x.Id == validated.CustomerId && x.OrganizationId == organizationId, ct);
            var fingerprint = InvoiceCanonicalizer.Compute(BuildCanonicalInvoice(customer.Code, validated));
            var prior = await db.ImportedInvoiceFingerprints.SingleOrDefaultAsync(x => x.OrganizationId == organizationId
                && x.CanonicalizationVersion == fingerprint.CanonicalizationVersion && x.Sha256 == fingerprint.Sha256, ct);
            if (prior is null) throw new InvalidOperationException("No se encontró la huella concurrente esperada.");
            var result = await db.ImportResults.SingleAsync(x => x.Id == resultId && x.ImportBatchId == batchId
                && x.OrganizationId == organizationId, ct);
            var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId
                && x.OrganizationId == organizationId, ct);
            return await TryTransitionToTerminalAsync(db, result, batch, ImportResultStatus.Duplicate,
                duplicateOfFingerprintId: prior.Id, cancellationToken: ct);
        }, cancellationToken);
    }

    private Task MarkFailedAsync(Guid organizationId, Guid batchId, Guid resultId, string code, string message,
        CancellationToken cancellationToken)
        => unitOfWork.ExecuteAsync(OrganizationPermission.ImportInvoices, async (_, db, ct) =>
        {
            var result = await db.ImportResults.SingleAsync(x => x.Id == resultId && x.ImportBatchId == batchId
                && x.OrganizationId == organizationId, ct);
            var batch = await db.ImportBatches.SingleAsync(x => x.Id == batchId && x.OrganizationId == organizationId, ct);
            return await TryTransitionToTerminalAsync(db, result, batch, ImportResultStatus.Failed,
                errorCode: code, errorMessage: message, cancellationToken: ct);
        }, cancellationToken);

    private async Task<bool> TryTransitionToTerminalAsync(ApplicationDbContext db, ImportResult result,
        ImportBatch batch, ImportResultStatus terminalStatus, Guid? invoiceId = null,
        Guid? duplicateOfFingerprintId = null, string? errorCode = null, string? errorMessage = null,
        List<ImportErrorDetail>? errorDetails = null,
        CancellationToken cancellationToken = default)
    {
        if (terminalStatus is not (ImportResultStatus.Processed or ImportResultStatus.Rejected
            or ImportResultStatus.Duplicate or ImportResultStatus.Failed))
            throw new ArgumentOutOfRangeException(nameof(terminalStatus), "El estado debe ser terminal.");

        var updatedAt = clock.GetUtcNow();
        if (string.Equals(db.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal))
        {
            // InMemory no admite ExecuteUpdate. Esta rama permite ejecutar las pruebas no relacionales.
            if (!ImportBatchCounts.TryApplyTerminalTransition(batch, result, terminalStatus)) return false;
            result.InvoiceId = invoiceId;
            result.DuplicateOfFingerprintId = duplicateOfFingerprintId;
            result.ErrorCode = errorCode;
            result.ErrorMessage = errorMessage;
            result.ErrorDetails = errorDetails;
            result.UpdatedAt = updatedAt;
        }
        else
        {
            // El UPDATE condicional permite que una sola transacción cierre un resultado pendiente
            // o en proceso. El contador del lote se actualiza en esa misma transacción.
            var affected = await db.ImportResults
                .Where(x => x.Id == result.Id && x.OrganizationId == result.OrganizationId
                    && x.ImportBatchId == result.ImportBatchId
                    && (x.Status == ImportResultStatus.Pending || x.Status == ImportResultStatus.Processing))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, terminalStatus)
                    .SetProperty(x => x.InvoiceId, invoiceId)
                    .SetProperty(x => x.DuplicateOfFingerprintId, duplicateOfFingerprintId)
                    .SetProperty(x => x.ErrorCode, errorCode)
                    .SetProperty(x => x.ErrorMessage, errorMessage)
                    .SetProperty(x => x.ErrorDetails, errorDetails)
                    .SetProperty(x => x.UpdatedAt, updatedAt), cancellationToken);
            if (affected == 0) return false;
            if (!ImportBatchCounts.TryApplyTerminalTransition(batch, result, terminalStatus))
                throw new InvalidOperationException("El resultado cambió durante la transición terminal.");
            result.InvoiceId = invoiceId;
            result.DuplicateOfFingerprintId = duplicateOfFingerprintId;
            result.ErrorCode = errorCode;
            result.ErrorMessage = errorMessage;
            result.ErrorDetails = errorDetails;
            result.UpdatedAt = updatedAt;
            db.Entry(result).State = EntityState.Detached;
        }
        return true;
    }

    private static Invoice BuildDraft(Guid organizationId, Customer customer, Organization issuer,
        ImportInvoiceValidationResult validated, TFG.Application.Invoices.InvoiceCalculationResult calculation,
        DateTimeOffset now)
    {
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, CustomerId = customer.Id,
            BillingRuleVersionId = validated.BillingRuleVersionId!.Value, InvoiceDate = validated.InvoiceDate!.Value,
            Status = InvoiceStatus.Draft, DocumentType = InvoiceDocumentType.Ordinary,
            IssuerBusinessName = issuer.BusinessName, IssuerTaxId = issuer.TaxId,
            IssuerFiscalAddress = issuer.FiscalAddress, IssuerPostalCode = issuer.PostalCode,
            IssuerCity = issuer.City, IssuerProvince = issuer.Province, IssuerCountryCode = issuer.CountryCode,
            IssuerEmail = issuer.Email, IssuerPhone = issuer.Phone,
            CustomerCodeSnapshot = customer.Code, CustomerNameSnapshot = customer.Name, CustomerTaxIdSnapshot = customer.TaxId,
            CustomerFiscalAddressSnapshot = customer.FiscalAddress, CustomerPostalCodeSnapshot = customer.PostalCode,
            CustomerCitySnapshot = customer.City, CustomerProvinceSnapshot = customer.Province,
            CustomerCountryCodeSnapshot = customer.CountryCode, CustomerEmailSnapshot = customer.Email, CustomerPhoneSnapshot = customer.Phone,
            RequestedGlobalDiscountAmount = null, GrossAmount = calculation.Gross, LineDiscountAmount = calculation.LineDiscount,
            NetBeforeGlobalDiscount = calculation.NetBeforeGlobalDiscount, GlobalDiscountAmount = 0,
            TaxableBase = calculation.TaxableBase, VatAmount = calculation.Vat,
            WithholdingAmount = calculation.Withholdings.Sum(x => x.Amount), TotalAmount = calculation.Total,
            AmountPayable = calculation.Total - calculation.Withholdings.Sum(x => x.Amount), CreatedAt = now, UpdatedAt = now
        };
        for (var i = 0; i < validated.Lines.Count; i++)
        {
            var line = validated.Lines[i];
            var result = calculation.Lines[i];
            invoice.Lines.Add(new InvoiceLine
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, InvoiceId = invoice.Id,
                ProductId = line.ProductId, LineOrder = i, DescriptionSnapshot = line.Description,
                Quantity = line.Quantity, UnitPrice = line.UnitPrice, DiscountType = line.DiscountType,
                DiscountValue = line.DiscountValue, GrossAmount = result.Gross, LineDiscountAmount = result.Discount,
                NetAmount = result.Net, VatRuleCodeSnapshot = line.VatRule.Code,
                VatRuleDescriptionSnapshot = line.VatRule.Description, VatRatePercentSnapshot = line.VatRule.RatePercent,
                IsExempt = line.IsExempt, ExemptionReasonCodeSnapshot = line.ExemptionReason?.Code,
                ExemptionReasonDescriptionSnapshot = line.ExemptionReason?.Description,
                BillingRuleVersionNumberSnapshot = validated.BillingRuleVersionNumber!.Value,
                WithholdingRuleCodeSnapshot = line.WithholdingRule?.Code,
                WithholdingRuleDescriptionSnapshot = line.WithholdingRule?.Description,
                WithholdingRatePercentSnapshot = line.WithholdingRule?.RatePercent,
                WithholdingApplicationBaseCodeSnapshot = line.WithholdingRule?.ApplicationBaseCode,
                WithholdingRuleVersionNumberSnapshot = line.WithholdingRule is null ? null : validated.BillingRuleVersionNumber!.Value
            });
        }
        foreach (var tax in calculation.Taxes)
            invoice.TaxBreakdowns.Add(new InvoiceTaxBreakdown
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, InvoiceId = invoice.Id,
                VatRuleCodeSnapshot = tax.Code, VatRuleDescriptionSnapshot = tax.Description,
                VatRatePercentSnapshot = tax.RatePercent, IsExempt = tax.IsExempt,
                ExemptionReasonCodeSnapshot = tax.ExemptionCode, ExemptionReasonDescriptionSnapshot = tax.ExemptionDescription,
                BillingRuleVersionNumberSnapshot = tax.RuleVersion, BaseBeforeGlobalDiscount = tax.BaseBeforeDiscount,
                GlobalDiscountAllocated = tax.DiscountAllocated, TaxableBase = tax.TaxableBase, VatAmount = tax.Tax
            });
        foreach (var withholding in calculation.Withholdings)
            invoice.WithholdingBreakdowns.Add(new InvoiceWithholdingBreakdown
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, InvoiceId = invoice.Id,
                RuleCodeSnapshot = withholding.Code, RuleDescriptionSnapshot = withholding.Description,
                RuleVersionNumberSnapshot = withholding.RuleVersion, ApplicationBaseCodeSnapshot = withholding.ApplicationBaseCode,
                BaseAmount = withholding.BaseAmount, RatePercent = withholding.RatePercent, WithholdingAmount = withholding.Amount
            });
        return invoice;
    }

    private static CanonicalInvoice BuildCanonicalInvoice(string customerCode, ImportInvoiceValidationResult validated)
        => new(customerCode, validated.InvoiceDate!.Value, validated.Lines.Select(line => new CanonicalInvoiceLine(
            line.ProductCode, line.Description, line.Quantity, line.UnitPrice, line.DiscountType switch
            {
                InvoiceLineDiscountType.Percentage => "PORCENTAJE",
                InvoiceLineDiscountType.Amount => "IMPORTE",
                _ => null
            }, line.DiscountValue, line.VatRule.Code, line.VatRule.Description, line.VatRule.RatePercent,
            line.IsExempt, line.ExemptionReason?.Code, line.ExemptionReason?.Description,
            validated.BillingRuleVersionNumber!.Value, line.WithholdingRule?.Code,
            line.WithholdingRule?.Description, line.WithholdingRule?.RatePercent,
            line.WithholdingRule?.ApplicationBaseCode,
            line.WithholdingRule is null ? null : validated.BillingRuleVersionNumber.Value)).ToArray());

    private static bool IsFingerprintUniqueViolation(DbUpdateException exception)
        => exception.GetBaseException() is PostgresException postgres
            && postgres.SqlState == PostgresErrorCodes.UniqueViolation
            && postgres.ConstraintName == "UX_ImportedInvoiceFingerprint_Organization_Version_Hash";

    private static IReadOnlyList<int> ParseSourceRows(string json)
    {
        try { return JsonSerializer.Deserialize<int[]>(json, JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }
}
