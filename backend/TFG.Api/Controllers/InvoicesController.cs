using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TFG.Api.Authorization;
using TFG.Application.Authorization;
using TFG.Application.Invoices;
using TFG.Application.Integrity;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;
using TFG.Api.Subscriptions;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/invoices")]
public sealed class InvoicesController(ApplicationDbContext db, ICurrentOrganizationAccess access,
    TimeProvider? timeProvider = null) : ControllerBase
{
    private TimeProvider Clock => timeProvider ?? TimeProvider.System;

    [HttpGet, RequireOrganizationPermission(OrganizationPermission.ViewInvoices)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        return Ok(await db.Invoices.AsNoTracking().Where(x => x.OrganizationId == org)
            .OrderByDescending(x => x.UpdatedAt).Select(x => new InvoiceSummary(x.Id, x.InvoiceDate, x.Status,
                x.DocumentType, x.RelatedInvoiceId, db.InvoiceRelations.Any(r => r.OrganizationId == org
                    && r.OriginalInvoiceId == x.Id && r.RelationType == InvoiceRelationType.Cancellation),
                x.CustomerNameSnapshot, x.TotalAmount, x.UpdatedAt)).ToListAsync(ct));
    }

    [HttpGet("{id:guid}"), RequireOrganizationPermission(OrganizationPermission.ViewInvoices)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        var item = await db.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns).Include(x => x.WithholdingBreakdowns)
            .SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == id, ct);
        if (item is null) return NotFound();
        var relations = await db.InvoiceRelations.AsNoTracking().Where(x => x.OrganizationId == org
            && (x.OriginalInvoiceId == id || x.CorrectiveInvoiceId == id)).ToListAsync(ct);
        return Ok(ToDetail(item, relations));
    }

    [HttpPost, RequireOrganizationPermission(OrganizationPermission.CreateInvoices)]
    public async Task<IActionResult> Create(InvoiceDraftRequest request, CancellationToken ct)
        => await Save(null, request, ct);

    [HttpPut("{id:guid}"), RequireOrganizationPermission(OrganizationPermission.CreateInvoices)]
    public async Task<IActionResult> Update(Guid id, InvoiceDraftRequest request, CancellationToken ct)
        => await Save(id, request, ct);

    [HttpPost("{id:guid}/issue"), RequireOrganizationPermission(OrganizationPermission.IssueInvoices)]
    public async Task<IActionResult> Issue(Guid id, IssueInvoiceRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        var key = idempotencyKey?.Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 8 or > 100
            || key.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            return BadRequest(new { error = "valid_idempotency_key_required" });
        var transaction = db.Database.CurrentTransaction;
        if (transaction is null) throw new InvalidOperationException("La emisión requiere la transacción RLS de la petición.");

        await LockOrganizationAsync(org, ct);
        var previous = await db.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns).Include(x => x.WithholdingBreakdowns)
            .SingleOrDefaultAsync(x => x.OrganizationId == org && x.IdempotencyKey == key, ct);
        if (previous is not null)
            return previous.Id == id ? Ok(ToDetail(previous)) : Conflict(new { error = "idempotency_key_already_used" });

        await LockInvoiceAsync(org, id, transaction, ct);
        var invoice = await db.Invoices.Include(x => x.Lines).Include(x => x.TaxBreakdowns).Include(x => x.WithholdingBreakdowns)
            .SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == id, ct);
        if (invoice is null) return NotFound();
        if (invoice.Status != InvoiceStatus.Draft) return Conflict(new { error = "invoice_not_draft" });

        var customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == invoice.CustomerId && x.OrganizationId == org, ct);
        // El registro de la organización permanece bloqueado hasta que se confirma
        // la transacción de esta petición. Esto también evita modificaciones simultáneas
        // de los datos de contacto desde OrganizationProfileController.
        var issuer = await db.Organizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == org, ct);
        var version = await db.BillingRuleVersions.Include(x => x.VatRules).Include(x => x.ExemptionReasons).Include(x => x.WithholdingRules)
            .SingleOrDefaultAsync(x => x.Id == invoice.BillingRuleVersionId && x.OrganizationId == org, ct);
        if (customer is null || issuer is null || version is null || !version.IsLocked)
            return Conflict(new { error = "draft_references_unavailable" });

        if (invoice.DocumentType == InvoiceDocumentType.Ordinary && !customer.IsActive)
            return Conflict(new { error = "inactive_customer_cannot_issue" });

        if (invoice.DocumentType == InvoiceDocumentType.Ordinary && invoice.RelatedInvoiceId is not null)
            return Conflict(new { error = "ordinary_invoice_cannot_reference_another_invoice" });
        if (invoice.DocumentType == InvoiceDocumentType.Rectifying)
        {
            if (invoice.RelatedInvoiceId is not { } originalId) return Conflict(new { error = "rectification_original_required" });
            var original = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == originalId
                && x.OrganizationId == org && x.Status == InvoiceStatus.Issued, ct);
            var originalCancelled = original is not null && await db.InvoiceRelations.AnyAsync(x => x.OrganizationId == org
                && x.OriginalInvoiceId == originalId && x.RelationType == InvoiceRelationType.Cancellation, ct);
            var relation = await db.InvoiceRelations.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org
                && x.CorrectiveInvoiceId == invoice.Id && x.RelationType == InvoiceRelationType.Rectification, ct);
            if (original is null || originalCancelled || relation?.OriginalInvoiceId != originalId)
                return Conflict(new { error = "rectification_source_unavailable" });
        }

        if (!SnapshotsMatchVersion(invoice, version)) return Conflict(new { error = "draft_fiscal_snapshot_mismatch" });
        InvoiceCalculationResult calculation;
        try { calculation = Recalculate(invoice); }
        catch (InvoiceCalculationException ex) { return UnprocessableEntity(new { error = ex.Code, detail = ex.Message }); }
        catch (OverflowException) { return UnprocessableEntity(new { error = "amount_out_of_range" }); }
        if (!CalculationMatchesDraft(invoice, calculation)) return Conflict(new { error = "draft_calculation_mismatch" });

        var now = InvoiceIntegritySealer.ToUtcMicroseconds(Clock.GetUtcNow());
        var subscription = await db.OrganizationSubscriptions.SingleOrDefaultAsync(x => x.OrganizationId == org && x.EndedAt == null, ct);
        if (subscription is null) return Conflict(new { error = "subscription_required" });
        var quota = await SubscriptionQuota.ReadAsync(db, subscription, now, ct);
        if (quota.Used >= quota.Limit)
            return Conflict(new { error = "monthly_invoice_limit_reached", limit = quota.Limit, used = quota.Used });

        if (invoice.InvoiceDate.Year is < 2000 or > 9999) return UnprocessableEntity(new { error = "invoice_date_out_of_range" });
        if (request.SeriesId == Guid.Empty) return BadRequest(new { error = "series_required" });
        var series = await db.InvoiceSeries.SingleOrDefaultAsync(x => x.Id == request.SeriesId && x.OrganizationId == org, ct);
        if (series is null || series.FiscalYear != invoice.InvoiceDate.Year || series.DocumentType != invoice.DocumentType)
            return BadRequest(new { error = "matching_series_for_invoice_year_required" });
        var number = await ReserveNumberAsync(org, series.Id, transaction, ct);
        if (number is null) return Conflict(new { error = "series_unavailable" });

        ApplyIssuerSnapshot(invoice, issuer);
        if (invoice.DocumentType == InvoiceDocumentType.Ordinary)
        {
            invoice.CustomerCodeSnapshot = customer.Code; invoice.CustomerNameSnapshot = customer.Name;
            invoice.CustomerTaxIdSnapshot = customer.TaxId; invoice.CustomerFiscalAddressSnapshot = customer.FiscalAddress;
            invoice.CustomerPostalCodeSnapshot = customer.PostalCode; invoice.CustomerCitySnapshot = customer.City;
            invoice.CustomerProvinceSnapshot = customer.Province; invoice.CustomerCountryCodeSnapshot = customer.CountryCode;
            invoice.CustomerEmailSnapshot = customer.Email; invoice.CustomerPhoneSnapshot = customer.Phone;
        }
        invoice.InvoiceSeriesId = series.Id; invoice.SeriesFiscalYear = series.FiscalYear;
        invoice.SeriesCodeSnapshot = series.Code; invoice.DocumentTypeSnapshot = invoice.DocumentType.ToString();
        invoice.Number = number; invoice.IdempotencyKey = key; invoice.IssuedAt = now;
        invoice.WithholdingAmount = calculation.Withholdings.Sum(x => x.Amount);
        invoice.AmountPayable = calculation.Total - invoice.WithholdingAmount;
        invoice.Status = InvoiceStatus.Issued; invoice.UpdatedAt = now;
        version.IsLocked = true;
        InvoiceIntegritySealer.SealIssuedInvoice(invoice);
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(), OrganizationId = org, ActorUserId = access.UserId,
            EventType = "Invoice.Issued", EntityId = invoice.Id, OccurredAt = now,
            DataJson = System.Text.Json.JsonSerializer.Serialize(new { invoice.Id, invoice.DocumentType, invoice.RelatedInvoiceId, Series = series.Code, Year = series.FiscalYear, Number = number })
        });
        await db.SaveChangesAsync(ct);
        return Ok(ToDetail(invoice));
    }

    [HttpPost("{id:guid}/rectifications"), RequireOrganizationPermission(OrganizationPermission.RectifyInvoices)]
    public async Task<IActionResult> CreateRectification(Guid id,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        var key = NormalizeIdempotencyKey(idempotencyKey);
        if (key is null) return BadRequest(new { error = "valid_idempotency_key_required" });
        var transaction = db.Database.CurrentTransaction;
        if (transaction is null) throw new InvalidOperationException("La rectificación requiere la transacción RLS de la petición.");

        await LockOrganizationAsync(org, ct);
        var priorRequest = await db.InvoiceRelations.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org
            && x.IdempotencyKey == key, ct);
        if (priorRequest is not null)
        {
            if (priorRequest.RelationType != InvoiceRelationType.Rectification || priorRequest.OriginalInvoiceId != id
                || priorRequest.CorrectiveInvoiceId is not { } priorId)
                return Conflict(new { error = "idempotency_key_already_used" });
            var priorInvoice = await LoadInvoiceAsync(org, priorId, ct);
            if (priorInvoice is null) return Conflict(new { error = "rectification_request_unavailable" });
            var priorRelations = await LoadRelationsAsync(org, priorId, ct);
            return Ok(ToDetail(priorInvoice, priorRelations));
        }

        await LockInvoiceAsync(org, id, transaction, ct);
        var original = await db.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns)
            .Include(x => x.WithholdingBreakdowns).SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org, ct);
        if (original is null) return NotFound();
        if (original.Status != InvoiceStatus.Issued) return Conflict(new { error = "issued_invoice_required" });
        if (await IsCancelledAsync(org, id, ct)) return Conflict(new { error = "cancelled_invoice_cannot_be_rectified" });

        var now = InvoiceIntegritySealer.ToUtcMicroseconds(Clock.GetUtcNow());
        var corrective = CopyAsRectifyingDraft(original, now);
        db.Invoices.Add(corrective);
        var relation = new InvoiceRelation
        {
            Id = Guid.NewGuid(), OrganizationId = org, OriginalInvoiceId = original.Id,
            CorrectiveInvoiceId = corrective.Id, RelationType = InvoiceRelationType.Rectification,
            IdempotencyKey = key, CreatedAt = now, CreatedByUserId = access.UserId
        };
        InvoiceIntegritySealer.SealRelation(relation);
        db.InvoiceRelations.Add(relation);
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(), OrganizationId = org, ActorUserId = access.UserId,
            EventType = "Invoice.RectificationDraftCreated", EntityId = corrective.Id, OccurredAt = now,
            DataJson = System.Text.Json.JsonSerializer.Serialize(new { OriginalInvoiceId = original.Id, CorrectiveInvoiceId = corrective.Id })
        });
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = corrective.Id }, ToDetail(corrective));
    }

    [HttpPost("{id:guid}/cancellation"), RequireOrganizationPermission(OrganizationPermission.CancelInvoices)]
    public async Task<IActionResult> Cancel(Guid id,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        var key = NormalizeIdempotencyKey(idempotencyKey);
        if (key is null) return BadRequest(new { error = "valid_idempotency_key_required" });
        var transaction = db.Database.CurrentTransaction;
        if (transaction is null) throw new InvalidOperationException("La anulación requiere la transacción RLS de la petición.");

        await LockOrganizationAsync(org, ct);
        var priorRequest = await db.InvoiceRelations.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org
            && x.IdempotencyKey == key, ct);
        if (priorRequest is not null)
            return priorRequest.RelationType == InvoiceRelationType.Cancellation && priorRequest.OriginalInvoiceId == id
                ? Ok(ToRelationDetail(priorRequest)) : Conflict(new { error = "idempotency_key_already_used" });

        await LockInvoiceAsync(org, id, transaction, ct);
        var invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org, ct);
        if (invoice is null) return NotFound();
        if (invoice.Status != InvoiceStatus.Issued) return Conflict(new { error = "issued_invoice_required" });
        if (await IsCancelledAsync(org, id, ct)) return Conflict(new { error = "invoice_already_cancelled" });

        var now = InvoiceIntegritySealer.ToUtcMicroseconds(Clock.GetUtcNow());
        var relation = new InvoiceRelation
        {
            Id = Guid.NewGuid(), OrganizationId = org, OriginalInvoiceId = id,
            CorrectiveInvoiceId = null, RelationType = InvoiceRelationType.Cancellation,
            IdempotencyKey = key, CreatedAt = now, CreatedByUserId = access.UserId
        };
        InvoiceIntegritySealer.SealRelation(relation);
        db.InvoiceRelations.Add(relation);
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(), OrganizationId = org, ActorUserId = access.UserId,
            EventType = "Invoice.Cancelled", EntityId = id, OccurredAt = now,
            DataJson = System.Text.Json.JsonSerializer.Serialize(new { InvoiceId = id, relation.Id })
        });
        await db.SaveChangesAsync(ct);
        return Ok(ToRelationDetail(relation));
    }

    private async Task<IActionResult> Save(Guid? id, InvoiceDraftRequest request, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        if (request.Lines is null || request.Lines.Count == 0) return BadRequest(new { error = "lines_required" });

        Invoice? existingInvoice = null;
        if (id is { } existingId)
        {
            existingInvoice = await db.Invoices.Include(x => x.Lines).Include(x => x.TaxBreakdowns).Include(x => x.WithholdingBreakdowns)
                .SingleOrDefaultAsync(x => x.Id == existingId && x.OrganizationId == org, ct);
            if (existingInvoice is null) return NotFound();
            if (existingInvoice.Status != InvoiceStatus.Draft) return Conflict(new { error = "invoice_not_draft" });
            if (existingInvoice.DocumentType == InvoiceDocumentType.Rectifying
                && request.CustomerId != existingInvoice.CustomerId)
                return Conflict(new { error = "rectification_customer_immutable" });
        }

        var customer = await db.Customers.SingleOrDefaultAsync(x => x.Id == request.CustomerId && x.OrganizationId == org, ct);
        var version = await db.BillingRuleVersions.Include(x => x.VatRules).Include(x => x.ExemptionReasons).Include(x => x.WithholdingRules)
            .SingleOrDefaultAsync(x => x.Id == request.BillingRuleVersionId && x.OrganizationId == org, ct);
        var issuer = await db.Organizations.SingleOrDefaultAsync(x => x.Id == org, ct);
        if (customer is null || version is null || issuer is null) return BadRequest(new { error = "invalid_customer_or_rule_version" });
        if (!customer.IsActive && existingInvoice is null)
            return BadRequest(new { error = "inactive_customer_not_allowed" });
        if (!customer.IsActive && existingInvoice is { DocumentType: InvoiceDocumentType.Ordinary }
            && existingInvoice.CustomerId != customer.Id)
            return BadRequest(new { error = "inactive_customer_not_allowed" });

        var lines = new List<InvoiceLine>();
        var calcLines = new List<InvoiceCalculationLine>();
        for (var index = 0; index < request.Lines.Count; index++)
        {
            var input = request.Lines[index];
            var vat = version.VatRules.SingleOrDefault(x => x.Id == input.VatRuleId && x.IsEnabled);
            var reason = input.ExemptionReasonId is { } reasonId
                ? version.ExemptionReasons.SingleOrDefault(x => x.Id == reasonId && x.IsEnabled) : null;
            var withholding = input.WithholdingRuleId is { } withholdingId
                ? version.WithholdingRules.SingleOrDefault(x => x.Id == withholdingId && x.IsEnabled) : null;
            Product? product = input.ProductId is { } pid
                ? await db.Products.SingleOrDefaultAsync(x => x.Id == pid && x.OrganizationId == org, ct) : null;
            if (vat is null || (input.ExemptionReasonId is not null && reason is null) || (input.WithholdingRuleId is not null && withholding is null) || (input.ProductId is not null && product is null))
                return BadRequest(new { error = "invalid_line_reference", line = index });
            var isExempt = reason is not null;
            var description = input.Description?.Trim();
            if (string.IsNullOrWhiteSpace(description)) description = product?.Description;
            if (string.IsNullOrWhiteSpace(description) || description.Length > 250)
                return BadRequest(new { error = "invalid_line_description", line = index });
            var ruleVersionNumber = version.VersionNumber;
            calcLines.Add(new(input.Quantity, input.UnitPrice, input.DiscountPercent, input.DiscountAmount,
                vat.Code, vat.Description, vat.RatePercent, isExempt, reason?.Code, reason?.Description,
                ruleVersionNumber, withholding?.Code, withholding?.Description, withholding?.RatePercent,
                withholding?.ApplicationBaseCode));
            lines.Add(new InvoiceLine { Id = Guid.NewGuid(), OrganizationId = org, ProductId = product?.Id,
                LineOrder = index, DescriptionSnapshot = description, Quantity = input.Quantity, UnitPrice = input.UnitPrice,
                DiscountType = input.DiscountPercent is not null ? InvoiceLineDiscountType.Percentage : input.DiscountAmount is not null ? InvoiceLineDiscountType.Amount : null,
                DiscountValue = input.DiscountPercent ?? input.DiscountAmount, VatRuleCodeSnapshot = vat.Code,
                VatRuleDescriptionSnapshot = vat.Description, VatRatePercentSnapshot = vat.RatePercent, IsExempt = isExempt,
                ExemptionReasonCodeSnapshot = reason?.Code, ExemptionReasonDescriptionSnapshot = reason?.Description,
                BillingRuleVersionNumberSnapshot = ruleVersionNumber, WithholdingRuleCodeSnapshot = withholding?.Code,
                WithholdingRuleDescriptionSnapshot = withholding?.Description, WithholdingRatePercentSnapshot = withholding?.RatePercent,
                WithholdingApplicationBaseCodeSnapshot = withholding?.ApplicationBaseCode,
                WithholdingRuleVersionNumberSnapshot = withholding is null ? null : ruleVersionNumber });
        }
        InvoiceCalculationResult calculation;
        try { calculation = InvoiceCalculator.Calculate(new(calcLines, request.GlobalDiscountAmount)); }
        catch (InvoiceCalculationException ex) { return UnprocessableEntity(new { error = ex.Code, detail = ex.Message }); }
        catch (OverflowException) { return UnprocessableEntity(new { error = "amount_out_of_range" }); }

        Invoice invoice;
        if (id is { } invoiceId)
        {
            invoice = existingInvoice!;
            db.InvoiceLines.RemoveRange(invoice.Lines); db.InvoiceTaxBreakdowns.RemoveRange(invoice.TaxBreakdowns);
            db.InvoiceWithholdingBreakdowns.RemoveRange(invoice.WithholdingBreakdowns);
            invoice.Lines.Clear(); invoice.TaxBreakdowns.Clear(); invoice.WithholdingBreakdowns.Clear();
        }
        else invoice = new Invoice { Id = Guid.NewGuid(), OrganizationId = org, CreatedAt = DateTimeOffset.UtcNow };

        invoice.CustomerId = customer.Id; invoice.BillingRuleVersionId = version.Id; invoice.InvoiceDate = request.InvoiceDate;
        invoice.Status = InvoiceStatus.Draft;
        if (invoice.DocumentType != InvoiceDocumentType.Rectifying)
        {
            ApplyIssuerSnapshot(invoice, issuer);
            invoice.CustomerCodeSnapshot = customer.Code; invoice.CustomerNameSnapshot = customer.Name; invoice.CustomerTaxIdSnapshot = customer.TaxId;
            invoice.CustomerFiscalAddressSnapshot = customer.FiscalAddress; invoice.CustomerPostalCodeSnapshot = customer.PostalCode;
            invoice.CustomerCitySnapshot = customer.City; invoice.CustomerProvinceSnapshot = customer.Province;
            invoice.CustomerCountryCodeSnapshot = customer.CountryCode; invoice.CustomerEmailSnapshot = customer.Email; invoice.CustomerPhoneSnapshot = customer.Phone;
        }
        invoice.RequestedGlobalDiscountAmount = request.GlobalDiscountAmount; invoice.GrossAmount = calculation.Gross;
        invoice.LineDiscountAmount = calculation.LineDiscount; invoice.NetBeforeGlobalDiscount = calculation.NetBeforeGlobalDiscount;
        invoice.GlobalDiscountAmount = calculation.GlobalDiscount; invoice.TaxableBase = calculation.TaxableBase;
        invoice.VatAmount = calculation.Vat; invoice.WithholdingAmount = calculation.Withholdings.Sum(x => x.Amount);
        invoice.TotalAmount = calculation.Total; invoice.AmountPayable = calculation.Total - invoice.WithholdingAmount;
        invoice.UpdatedAt = DateTimeOffset.UtcNow;
        for (var i = 0; i < lines.Count; i++) { lines[i].InvoiceId = invoice.Id; lines[i].GrossAmount = calculation.Lines[i].Gross; lines[i].LineDiscountAmount = calculation.Lines[i].Discount; lines[i].NetAmount = calculation.Lines[i].Net; }
        foreach (var tax in calculation.Taxes) invoice.TaxBreakdowns.Add(new InvoiceTaxBreakdown { Id = Guid.NewGuid(), OrganizationId = org,
            InvoiceId = invoice.Id, VatRuleCodeSnapshot = tax.Code, VatRuleDescriptionSnapshot = tax.Description,
            VatRatePercentSnapshot = tax.RatePercent, IsExempt = tax.IsExempt, ExemptionReasonCodeSnapshot = tax.ExemptionCode,
            ExemptionReasonDescriptionSnapshot = tax.ExemptionDescription, BillingRuleVersionNumberSnapshot = tax.RuleVersion,
            BaseBeforeGlobalDiscount = tax.BaseBeforeDiscount, GlobalDiscountAllocated = tax.DiscountAllocated,
            TaxableBase = tax.TaxableBase, VatAmount = tax.Tax });
        foreach (var withholding in calculation.Withholdings) invoice.WithholdingBreakdowns.Add(new InvoiceWithholdingBreakdown
        {
            Id = Guid.NewGuid(), OrganizationId = org, InvoiceId = invoice.Id,
            RuleCodeSnapshot = withholding.Code, RuleDescriptionSnapshot = withholding.Description,
            RuleVersionNumberSnapshot = withholding.RuleVersion, ApplicationBaseCodeSnapshot = withholding.ApplicationBaseCode,
            BaseAmount = withholding.BaseAmount, RatePercent = withholding.RatePercent, WithholdingAmount = withholding.Amount
        });
        foreach (var line in lines) invoice.Lines.Add(line);
        if (id is null) db.Invoices.Add(invoice);
        version.IsLocked = true;
        await db.SaveChangesAsync(ct);
        return id is null ? CreatedAtAction(nameof(Get), new { id = invoice.Id }, ToDetail(invoice)) : Ok(ToDetail(invoice));
    }

    private static void ApplyIssuerSnapshot(Invoice invoice, Organization issuer)
    {
        invoice.IssuerBusinessName = issuer.BusinessName;
        invoice.IssuerTaxId = issuer.TaxId;
        invoice.IssuerFiscalAddress = issuer.FiscalAddress;
        invoice.IssuerPostalCode = issuer.PostalCode;
        invoice.IssuerCity = issuer.City;
        invoice.IssuerProvince = issuer.Province;
        invoice.IssuerCountryCode = issuer.CountryCode;
        invoice.IssuerEmail = issuer.Email;
        invoice.IssuerPhone = issuer.Phone;
    }

    private static string? NormalizeIdempotencyKey(string? value)
    {
        var key = value?.Trim();
        return string.IsNullOrWhiteSpace(key) || key.Length is < 8 or > 100
            || key.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) ? null : key;
    }

    private async Task<bool> IsCancelledAsync(Guid org, Guid invoiceId, CancellationToken ct)
        => await db.InvoiceRelations.AsNoTracking().AnyAsync(x => x.OrganizationId == org
            && x.OriginalInvoiceId == invoiceId && x.RelationType == InvoiceRelationType.Cancellation, ct);

    private async Task<Invoice?> LoadInvoiceAsync(Guid org, Guid invoiceId, CancellationToken ct)
        => await db.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxBreakdowns)
            .Include(x => x.WithholdingBreakdowns).SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == invoiceId, ct);

    private Task<List<InvoiceRelation>> LoadRelationsAsync(Guid org, Guid invoiceId, CancellationToken ct)
        => db.InvoiceRelations.AsNoTracking().Where(x => x.OrganizationId == org
            && (x.OriginalInvoiceId == invoiceId || x.CorrectiveInvoiceId == invoiceId)).ToListAsync(ct);

    private static Invoice CopyAsRectifyingDraft(Invoice source, DateTimeOffset now)
    {
        var copy = new Invoice
        {
            Id = Guid.NewGuid(), OrganizationId = source.OrganizationId, CustomerId = source.CustomerId,
            BillingRuleVersionId = source.BillingRuleVersionId, InvoiceDate = source.InvoiceDate,
            DocumentType = InvoiceDocumentType.Rectifying, RelatedInvoiceId = source.Id,
            IssuerBusinessName = source.IssuerBusinessName, IssuerTaxId = source.IssuerTaxId,
            IssuerFiscalAddress = source.IssuerFiscalAddress, IssuerPostalCode = source.IssuerPostalCode,
            IssuerCity = source.IssuerCity, IssuerProvince = source.IssuerProvince, IssuerCountryCode = source.IssuerCountryCode,
            IssuerEmail = source.IssuerEmail, IssuerPhone = source.IssuerPhone,
            CustomerCodeSnapshot = source.CustomerCodeSnapshot, CustomerNameSnapshot = source.CustomerNameSnapshot,
            CustomerTaxIdSnapshot = source.CustomerTaxIdSnapshot, CustomerFiscalAddressSnapshot = source.CustomerFiscalAddressSnapshot,
            CustomerPostalCodeSnapshot = source.CustomerPostalCodeSnapshot, CustomerCitySnapshot = source.CustomerCitySnapshot,
            CustomerProvinceSnapshot = source.CustomerProvinceSnapshot, CustomerCountryCodeSnapshot = source.CustomerCountryCodeSnapshot,
            CustomerEmailSnapshot = source.CustomerEmailSnapshot, CustomerPhoneSnapshot = source.CustomerPhoneSnapshot,
            RequestedGlobalDiscountAmount = source.RequestedGlobalDiscountAmount, GrossAmount = source.GrossAmount,
            LineDiscountAmount = source.LineDiscountAmount, NetBeforeGlobalDiscount = source.NetBeforeGlobalDiscount,
            GlobalDiscountAmount = source.GlobalDiscountAmount, TaxableBase = source.TaxableBase, VatAmount = source.VatAmount,
            WithholdingAmount = source.WithholdingAmount, TotalAmount = source.TotalAmount, AmountPayable = source.AmountPayable,
            CreatedAt = now, UpdatedAt = now
        };
        foreach (var line in source.Lines.OrderBy(x => x.LineOrder))
            copy.Lines.Add(new InvoiceLine
            {
                Id = Guid.NewGuid(), OrganizationId = source.OrganizationId, InvoiceId = copy.Id, ProductId = line.ProductId,
                LineOrder = line.LineOrder, DescriptionSnapshot = line.DescriptionSnapshot, Quantity = line.Quantity,
                UnitPrice = line.UnitPrice, DiscountType = line.DiscountType, DiscountValue = line.DiscountValue,
                GrossAmount = line.GrossAmount, LineDiscountAmount = line.LineDiscountAmount, NetAmount = line.NetAmount,
                VatRuleCodeSnapshot = line.VatRuleCodeSnapshot, VatRuleDescriptionSnapshot = line.VatRuleDescriptionSnapshot,
                VatRatePercentSnapshot = line.VatRatePercentSnapshot, IsExempt = line.IsExempt,
                ExemptionReasonCodeSnapshot = line.ExemptionReasonCodeSnapshot,
                ExemptionReasonDescriptionSnapshot = line.ExemptionReasonDescriptionSnapshot,
                BillingRuleVersionNumberSnapshot = line.BillingRuleVersionNumberSnapshot,
                WithholdingRuleCodeSnapshot = line.WithholdingRuleCodeSnapshot,
                WithholdingRuleDescriptionSnapshot = line.WithholdingRuleDescriptionSnapshot,
                WithholdingRatePercentSnapshot = line.WithholdingRatePercentSnapshot,
                WithholdingApplicationBaseCodeSnapshot = line.WithholdingApplicationBaseCodeSnapshot,
                WithholdingRuleVersionNumberSnapshot = line.WithholdingRuleVersionNumberSnapshot
            });
        foreach (var tax in source.TaxBreakdowns)
            copy.TaxBreakdowns.Add(new InvoiceTaxBreakdown
            {
                Id = Guid.NewGuid(), OrganizationId = source.OrganizationId, InvoiceId = copy.Id,
                VatRuleCodeSnapshot = tax.VatRuleCodeSnapshot, VatRuleDescriptionSnapshot = tax.VatRuleDescriptionSnapshot,
                VatRatePercentSnapshot = tax.VatRatePercentSnapshot, IsExempt = tax.IsExempt,
                ExemptionReasonCodeSnapshot = tax.ExemptionReasonCodeSnapshot,
                ExemptionReasonDescriptionSnapshot = tax.ExemptionReasonDescriptionSnapshot,
                BillingRuleVersionNumberSnapshot = tax.BillingRuleVersionNumberSnapshot,
                BaseBeforeGlobalDiscount = tax.BaseBeforeGlobalDiscount, GlobalDiscountAllocated = tax.GlobalDiscountAllocated,
                TaxableBase = tax.TaxableBase, VatAmount = tax.VatAmount
            });
        foreach (var withholding in source.WithholdingBreakdowns)
            copy.WithholdingBreakdowns.Add(new InvoiceWithholdingBreakdown
            {
                Id = Guid.NewGuid(), OrganizationId = source.OrganizationId, InvoiceId = copy.Id,
                RuleCodeSnapshot = withholding.RuleCodeSnapshot, RuleDescriptionSnapshot = withholding.RuleDescriptionSnapshot,
                RuleVersionNumberSnapshot = withholding.RuleVersionNumberSnapshot,
                ApplicationBaseCodeSnapshot = withholding.ApplicationBaseCodeSnapshot, BaseAmount = withholding.BaseAmount,
                RatePercent = withholding.RatePercent, WithholdingAmount = withholding.WithholdingAmount
            });
        return copy;
    }

    private async Task LockOrganizationAsync(Guid organizationId, CancellationToken ct)
    {
        if (!await SubscriptionQuota.LockOrganizationAsync(db, organizationId, ct))
            throw new InvalidOperationException("La organización autenticada ya no está disponible.");
    }

    private async Task LockInvoiceAsync(Guid organizationId, Guid invoiceId, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "SELECT \"Id\" FROM public.\"Invoice\" WHERE \"OrganizationId\" = @org AND \"Id\" = @invoice FOR UPDATE";
        AddParameter(command, "org", organizationId); AddParameter(command, "invoice", invoiceId);
        await command.ExecuteScalarAsync(ct);
    }

    private async Task<long?> ReserveNumberAsync(Guid organizationId, Guid seriesId,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "UPDATE public.\"InvoiceSeries\" SET \"NextNumber\" = \"NextNumber\" + 1 WHERE \"OrganizationId\" = @org AND \"Id\" = @series RETURNING \"NextNumber\" - 1";
        AddParameter(command, "org", organizationId); AddParameter(command, "series", seriesId);
        var value = await command.ExecuteScalarAsync(ct);
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter(); parameter.ParameterName = name; parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static InvoiceCalculationResult Recalculate(Invoice invoice)
        => InvoiceCalculator.Calculate(new(invoice.Lines.OrderBy(x => x.LineOrder).Select(line =>
            new InvoiceCalculationLine(line.Quantity, line.UnitPrice,
                line.DiscountType == InvoiceLineDiscountType.Percentage ? line.DiscountValue : null,
                line.DiscountType == InvoiceLineDiscountType.Amount ? line.DiscountValue : null,
                line.VatRuleCodeSnapshot, line.VatRuleDescriptionSnapshot, line.VatRatePercentSnapshot,
                line.IsExempt, line.ExemptionReasonCodeSnapshot, line.ExemptionReasonDescriptionSnapshot,
                line.BillingRuleVersionNumberSnapshot, line.WithholdingRuleCodeSnapshot,
                line.WithholdingRuleDescriptionSnapshot, line.WithholdingRatePercentSnapshot,
                line.WithholdingApplicationBaseCodeSnapshot)).ToArray(), invoice.RequestedGlobalDiscountAmount));

    private static bool SnapshotsMatchVersion(Invoice invoice, BillingRuleVersion version)
    {
        if (version.VersionNumber <= 0 || invoice.Lines.Count == 0) return false;
        foreach (var line in invoice.Lines)
        {
            if (line.BillingRuleVersionNumberSnapshot != version.VersionNumber) return false;
            var vat = version.VatRules.SingleOrDefault(x => x.Code == line.VatRuleCodeSnapshot && x.IsEnabled);
            if (vat is null || vat.Description != line.VatRuleDescriptionSnapshot || vat.RatePercent != line.VatRatePercentSnapshot) return false;
            if (line.IsExempt)
            {
                var reason = version.ExemptionReasons.SingleOrDefault(x => x.Code == line.ExemptionReasonCodeSnapshot && x.IsEnabled);
                if (reason is null || reason.Description != line.ExemptionReasonDescriptionSnapshot) return false;
            }
            if (line.WithholdingRuleCodeSnapshot is { } code)
            {
                var withholding = version.WithholdingRules.SingleOrDefault(x => x.Code == code && x.IsEnabled);
                if (withholding is null || withholding.Description != line.WithholdingRuleDescriptionSnapshot
                    || withholding.RatePercent != line.WithholdingRatePercentSnapshot
                    || withholding.ApplicationBaseCode != line.WithholdingApplicationBaseCodeSnapshot) return false;
            }
        }
        return true;
    }

    private static bool CalculationMatchesDraft(Invoice invoice, InvoiceCalculationResult calc)
    {
        if (calc.Lines.Count != invoice.Lines.Count || calc.Taxes.Count != invoice.TaxBreakdowns.Count
            || calc.Withholdings.Count != invoice.WithholdingBreakdowns.Count) return false;
        if (calc.Gross != invoice.GrossAmount || calc.LineDiscount != invoice.LineDiscountAmount
            || calc.NetBeforeGlobalDiscount != invoice.NetBeforeGlobalDiscount || calc.GlobalDiscount != invoice.GlobalDiscountAmount
            || calc.TaxableBase != invoice.TaxableBase || calc.Vat != invoice.VatAmount
            || calc.Total != invoice.TotalAmount) return false;
        var lines = invoice.Lines.OrderBy(x => x.LineOrder).ToArray();
        for (var i = 0; i < lines.Length; i++)
            if (calc.Lines[i].Gross != lines[i].GrossAmount || calc.Lines[i].Discount != lines[i].LineDiscountAmount
                || calc.Lines[i].Net != lines[i].NetAmount) return false;
        foreach (var tax in calc.Taxes)
        {
            var stored = invoice.TaxBreakdowns.SingleOrDefault(x => x.VatRuleCodeSnapshot == tax.Code
                && x.VatRatePercentSnapshot == tax.RatePercent && x.IsExempt == tax.IsExempt
                && x.ExemptionReasonCodeSnapshot == tax.ExemptionCode && x.BillingRuleVersionNumberSnapshot == tax.RuleVersion);
            if (stored is null || stored.BaseBeforeGlobalDiscount != tax.BaseBeforeDiscount
                || stored.GlobalDiscountAllocated != tax.DiscountAllocated || stored.TaxableBase != tax.TaxableBase
                || stored.VatAmount != tax.Tax) return false;
        }
        foreach (var withholding in calc.Withholdings)
        {
            var stored = invoice.WithholdingBreakdowns.SingleOrDefault(x => x.RuleCodeSnapshot == withholding.Code
                && x.RuleVersionNumberSnapshot == withholding.RuleVersion);
            if (stored is null || stored.BaseAmount != withholding.BaseAmount || stored.RatePercent != withholding.RatePercent
                || stored.ApplicationBaseCodeSnapshot != withholding.ApplicationBaseCode || stored.WithholdingAmount != withholding.Amount) return false;
        }
        return true;
    }

    private static InvoiceDetail ToDetail(Invoice x, IReadOnlyCollection<InvoiceRelation>? relations = null) => new(x.Id, x.CustomerId, x.BillingRuleVersionId,
        x.InvoiceDate, x.Status, x.CustomerNameSnapshot, x.IssuerBusinessName, x.IssuerTaxId,
        x.IssuerFiscalAddress, x.IssuerPostalCode, x.IssuerCity, x.IssuerProvince, x.IssuerCountryCode,
        x.IssuerEmail, x.IssuerPhone, x.CustomerCodeSnapshot, x.CustomerTaxIdSnapshot,
        x.CustomerFiscalAddressSnapshot, x.CustomerPostalCodeSnapshot, x.CustomerCitySnapshot,
        x.CustomerProvinceSnapshot, x.CustomerCountryCodeSnapshot, x.CustomerEmailSnapshot,
        x.CustomerPhoneSnapshot, x.RequestedGlobalDiscountAmount, x.GrossAmount,
        x.LineDiscountAmount, x.NetBeforeGlobalDiscount, x.GlobalDiscountAmount, x.TaxableBase,
        x.VatAmount, x.WithholdingAmount, x.TotalAmount, x.AmountPayable, x.IssuedAt,
        x.SeriesCodeSnapshot, x.SeriesFiscalYear, x.DocumentTypeSnapshot, x.Number, x.UpdatedAt,
        x.Lines.OrderBy(line => line.LineOrder).Select(line => new InvoiceLineDetail(line.Id, line.ProductId,
            line.DescriptionSnapshot, line.Quantity, line.UnitPrice, line.DiscountType, line.DiscountValue,
            line.GrossAmount, line.LineDiscountAmount, line.NetAmount, line.VatRuleCodeSnapshot,
            line.VatRatePercentSnapshot, line.IsExempt, line.ExemptionReasonCodeSnapshot,
            line.ExemptionReasonDescriptionSnapshot, line.BillingRuleVersionNumberSnapshot,
            line.WithholdingRuleCodeSnapshot, line.WithholdingRuleDescriptionSnapshot,
            line.WithholdingRatePercentSnapshot, line.WithholdingApplicationBaseCodeSnapshot)).ToList(),
        x.TaxBreakdowns.Select(tax => new InvoiceTaxDetail(tax.VatRuleCodeSnapshot, tax.VatRatePercentSnapshot,
            tax.IsExempt, tax.ExemptionReasonCodeSnapshot, tax.BaseBeforeGlobalDiscount,
            tax.GlobalDiscountAllocated, tax.TaxableBase, tax.VatAmount)).ToList(),
        x.WithholdingBreakdowns.Select(w => new InvoiceWithholdingDetail(w.RuleCodeSnapshot, w.RuleDescriptionSnapshot,
            w.RuleVersionNumberSnapshot, w.ApplicationBaseCodeSnapshot, w.BaseAmount, w.RatePercent, w.WithholdingAmount)).ToList(),
        x.DocumentType, x.RelatedInvoiceId,
        relations?.Any(r => r.RelationType == InvoiceRelationType.Cancellation && r.OriginalInvoiceId == x.Id) == true,
        relations?.Select(ToRelationDetail).ToList() ?? []);

    private static InvoiceRelationDetail ToRelationDetail(InvoiceRelation x)
        => new(x.Id, x.RelationType, x.OriginalInvoiceId, x.CorrectiveInvoiceId, x.CreatedAt, x.CreatedByUserId);
}

public sealed record InvoiceSummary(Guid Id, DateOnly InvoiceDate, InvoiceStatus Status, InvoiceDocumentType DocumentType,
    Guid? RelatedInvoiceId, bool IsCancelled, string CustomerName, decimal TotalAmount, DateTimeOffset UpdatedAt);
public sealed record InvoiceRelationDetail(Guid Id, InvoiceRelationType RelationType, Guid OriginalInvoiceId,
    Guid? CorrectiveInvoiceId, DateTimeOffset CreatedAt, Guid CreatedByUserId);
public sealed record InvoiceDetail(Guid Id, Guid CustomerId, Guid BillingRuleVersionId, DateOnly InvoiceDate,
    InvoiceStatus Status, string CustomerName, string IssuerBusinessName, string IssuerTaxId,
    string IssuerFiscalAddress, string IssuerPostalCode, string IssuerCity, string? IssuerProvince,
    string IssuerCountryCode, string? IssuerEmail, string? IssuerPhone, string CustomerCodeSnapshot,
    string CustomerTaxIdSnapshot, string? CustomerFiscalAddressSnapshot, string? CustomerPostalCodeSnapshot,
    string? CustomerCitySnapshot, string? CustomerProvinceSnapshot, string? CustomerCountryCodeSnapshot,
    string? CustomerEmailSnapshot, string? CustomerPhoneSnapshot,
    decimal? RequestedGlobalDiscountAmount, decimal GrossAmount,
    decimal LineDiscountAmount, decimal NetBeforeGlobalDiscount, decimal GlobalDiscountAmount,
    decimal TaxableBase, decimal VatAmount, decimal WithholdingAmount, decimal TotalAmount, decimal AmountPayable,
    DateTimeOffset? IssuedAt, string? SeriesCodeSnapshot, int? SeriesFiscalYear, string? DocumentTypeSnapshot,
    long? Number, DateTimeOffset UpdatedAt,
    IReadOnlyList<InvoiceLineDetail> Lines, IReadOnlyList<InvoiceTaxDetail> TaxBreakdowns,
    IReadOnlyList<InvoiceWithholdingDetail> WithholdingBreakdowns, InvoiceDocumentType DocumentType,
    Guid? RelatedInvoiceId, bool IsCancelled, IReadOnlyList<InvoiceRelationDetail> Relations)
{
    public string? FormattedNumber => Number is null ? null : $"{SeriesFiscalYear}-{(DocumentTypeSnapshot == "Rectifying" ? "REC" : "ORD")}-{SeriesCodeSnapshot}-{Number.Value:D6}";
}
public sealed record InvoiceLineDetail(Guid Id, Guid? ProductId, string Description, decimal Quantity,
    decimal UnitPrice, InvoiceLineDiscountType? DiscountType, decimal? DiscountValue, decimal GrossAmount,
    decimal LineDiscountAmount, decimal NetAmount, string VatRuleCodeSnapshot, decimal VatRatePercentSnapshot,
    bool IsExempt, string? ExemptionReasonCodeSnapshot, string? ExemptionReasonDescriptionSnapshot,
    int BillingRuleVersionNumberSnapshot, string? WithholdingRuleCodeSnapshot,
    string? WithholdingRuleDescriptionSnapshot, decimal? WithholdingRatePercentSnapshot,
    string? WithholdingApplicationBaseCodeSnapshot);
public sealed record InvoiceTaxDetail(string VatRuleCodeSnapshot, decimal VatRatePercentSnapshot, bool IsExempt,
    string? ExemptionReasonCodeSnapshot, decimal BaseBeforeGlobalDiscount, decimal GlobalDiscountAllocated,
    decimal TaxableBase, decimal VatAmount);
public sealed record InvoiceWithholdingDetail(string RuleCodeSnapshot, string RuleDescriptionSnapshot,
    int RuleVersionNumberSnapshot, string ApplicationBaseCodeSnapshot, decimal BaseAmount, decimal RatePercent,
    decimal WithholdingAmount);
public sealed class InvoiceDraftRequest
{
    public Guid CustomerId { get; init; }
    public Guid BillingRuleVersionId { get; init; }
    public DateOnly InvoiceDate { get; init; }
    public decimal? GlobalDiscountAmount { get; init; }
    public List<InvoiceDraftLineRequest> Lines { get; init; } = [];
}
public sealed class InvoiceDraftLineRequest
{
    public Guid? ProductId { get; init; }
    public string? Description { get; init; }
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal? DiscountPercent { get; init; }
    public decimal? DiscountAmount { get; init; }
    public Guid VatRuleId { get; init; }
    public Guid? ExemptionReasonId { get; init; }
    public Guid? WithholdingRuleId { get; init; }
}

public sealed class IssueInvoiceRequest { public Guid SeriesId { get; init; } }
