using TFG.Domain.Entities;
using static TFG.Application.Integrity.CanonicalJson;

namespace TFG.Application.Integrity;

/// <summary>Instantánea canónica independiente de las entidades utilizadas para construirla.</summary>
public sealed class IntegrityProjection
{
    public string Contract { get; }
    internal ObjectValue Data { get; }

    internal IntegrityProjection(string contract, ObjectValue data)
    {
        Contract = contract;
        Data = data;
    }
}

/// <summary>
/// ErrorDetailsJson debe proceder de la misma lectura persistida que Values.
/// Se recibe el JSON original para no perder propiedades durante una conversión EF tolerante.
/// </summary>
public sealed record ImportResultIntegritySource(ImportResult Values, string? ErrorDetailsJson);

public static class IntegrityProjections
{
    public static IntegrityProjection Audit(AuditEvent value, short integrityVersion = 1)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (integrityVersion != IntegrityCanonicalizer.CurrentVersion)
            throw new NotSupportedException("Solo está implementado el evento RF-09 v1.");
        return Create("Audit",
            ("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)),
            ("ActorUserId", Of(value.ActorUserId)), ("EntityId", Of(value.EntityId)),
            ("EventType", RequiredText(value.EventType)), ("OccurredAt", Of(value.OccurredAt)),
            ("DataJson", ParseObject(value.DataJson)), ("IntegrityVersion", Of(integrityVersion)));
    }

    public static IntegrityProjection Invoice(Invoice value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Status != InvoiceStatus.Issued || value.IssuedAt is null
            || value.InvoiceSeriesId is null || value.SeriesFiscalYear is null
            || value.SeriesCodeSnapshot is null || value.DocumentTypeSnapshot is null
            || value.Number is null or <= 0 || value.IdempotencyKey is null)
            throw new ArgumentException("El contrato requiere una factura emitida con referencias completas.");
        ArgumentNullException.ThrowIfNull(value.Lines);
        ArgumentNullException.ThrowIfNull(value.TaxBreakdowns);
        ArgumentNullException.ThrowIfNull(value.WithholdingBreakdowns);
        CheckInvoiceChildren(value, value.Lines, x => (x.Id, x.OrganizationId, x.InvoiceId));
        CheckInvoiceChildren(value, value.TaxBreakdowns, x => (x.Id, x.OrganizationId, x.InvoiceId));
        CheckInvoiceChildren(value, value.WithholdingBreakdowns, x => (x.Id, x.OrganizationId, x.InvoiceId));
        return Create("Invoice",
            ("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)),
            ("CustomerId", Of(value.CustomerId)), ("BillingRuleVersionId", Of(value.BillingRuleVersionId)),
            ("InvoiceDate", Of(value.InvoiceDate)), ("IssuedAt", Of(value.IssuedAt)),
            ("Status", Of(value.Status)), ("DocumentType", Of(value.DocumentType)),
            ("RelatedInvoiceId", Of(value.RelatedInvoiceId)), ("InvoiceSeriesId", Of(value.InvoiceSeriesId)),
            ("SeriesFiscalYear", Of(value.SeriesFiscalYear)), ("SeriesCodeSnapshot", Of(value.SeriesCodeSnapshot)),
            ("DocumentTypeSnapshot", Of(value.DocumentTypeSnapshot)), ("Number", Of(value.Number)),
            ("IdempotencyKey", Of(value.IdempotencyKey)),
            ("IssuerBusinessName", RequiredText(value.IssuerBusinessName)), ("IssuerTaxId", RequiredText(value.IssuerTaxId)),
            ("IssuerFiscalAddress", RequiredText(value.IssuerFiscalAddress)), ("IssuerPostalCode", RequiredText(value.IssuerPostalCode)),
            ("IssuerCity", RequiredText(value.IssuerCity)), ("IssuerProvince", Of(value.IssuerProvince)),
            ("IssuerCountryCode", RequiredText(value.IssuerCountryCode)), ("IssuerEmail", Of(value.IssuerEmail)), ("IssuerPhone", Of(value.IssuerPhone)),
            ("CustomerCodeSnapshot", RequiredText(value.CustomerCodeSnapshot)), ("CustomerNameSnapshot", RequiredText(value.CustomerNameSnapshot)),
            ("CustomerTaxIdSnapshot", RequiredText(value.CustomerTaxIdSnapshot)), ("CustomerFiscalAddressSnapshot", Of(value.CustomerFiscalAddressSnapshot)),
            ("CustomerPostalCodeSnapshot", Of(value.CustomerPostalCodeSnapshot)), ("CustomerCitySnapshot", Of(value.CustomerCitySnapshot)),
            ("CustomerProvinceSnapshot", Of(value.CustomerProvinceSnapshot)), ("CustomerCountryCodeSnapshot", Of(value.CustomerCountryCodeSnapshot)),
            ("CustomerEmailSnapshot", Of(value.CustomerEmailSnapshot)), ("CustomerPhoneSnapshot", Of(value.CustomerPhoneSnapshot)),
            ("RequestedGlobalDiscountAmount", Of(value.RequestedGlobalDiscountAmount)), ("GrossAmount", Of(value.GrossAmount)),
            ("LineDiscountAmount", Of(value.LineDiscountAmount)), ("NetBeforeGlobalDiscount", Of(value.NetBeforeGlobalDiscount)),
            ("GlobalDiscountAmount", Of(value.GlobalDiscountAmount)), ("TaxableBase", Of(value.TaxableBase)),
            ("VatAmount", Of(value.VatAmount)), ("WithholdingAmount", Of(value.WithholdingAmount)),
            ("TotalAmount", Of(value.TotalAmount)), ("AmountPayable", Of(value.AmountPayable)),
            ("CreatedAt", Of(value.CreatedAt)), ("UpdatedAt", Of(value.UpdatedAt)),
            ("Lines", Array(value.Lines.OrderBy(x => x.LineOrder).ThenBy(x => Key(x.Id), StringComparer.Ordinal).Select(Line))),
            ("TaxBreakdowns", Array(value.TaxBreakdowns.OrderBy(x => Key(x.Id), StringComparer.Ordinal).Select(Tax))),
            ("WithholdingBreakdowns", Array(value.WithholdingBreakdowns.OrderBy(x => Key(x.Id), StringComparer.Ordinal).Select(Withholding))));
    }

    public static IntegrityProjection RectificationRelation(InvoiceRelation value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.RelationType != InvoiceRelationType.Rectification || value.CorrectiveInvoiceId is null)
            throw new ArgumentException("La relación debe identificar una factura rectificativa.");
        return new("FacturaFlow.RF09.RectificationRelation", Relation(value));
    }

    public static IntegrityProjection Cancellation(InvoiceRelation value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.RelationType != InvoiceRelationType.Cancellation || value.CorrectiveInvoiceId is not null)
            throw new ArgumentException("La anulación no debe identificar una factura rectificativa.");
        return new("FacturaFlow.RF09.Cancellation", Relation(value));
    }

    public static IntegrityProjection ImportStart(ImportBatch value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new("FacturaFlow.RF09.ImportStart", Object(StartFields(value)));
    }

    public static IntegrityProjection ImportFinal(ImportBatch value, IEnumerable<ImportResultIntegritySource> results)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(results);
        if (value.CompletedAt is null || value.Status is not (ImportBatchStatus.Completed
            or ImportBatchStatus.CompletedWithErrors or ImportBatchStatus.StructuralRejected or ImportBatchStatus.Failed))
            throw new ArgumentException("El contrato requiere un lote finalizado.");
        var rows = results.ToArray();
        var identifiers = new HashSet<Guid>();
        foreach (var row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentNullException.ThrowIfNull(row.Values);
            if (row.Values.OrganizationId != value.OrganizationId || row.Values.ImportBatchId != value.Id
                || !identifiers.Add(row.Values.Id) || row.Values.Status is not (ImportResultStatus.Processed
                    or ImportResultStatus.Rejected or ImportResultStatus.Duplicate or ImportResultStatus.Failed))
                throw new ArgumentException("El resultado no pertenece al conjunto terminal del lote.");
        }
        var batch = Object([.. StartFields(value),
            ("CompletedAt", Of(value.CompletedAt)), ("Status", Of(value.Status)),
            ("DetectedCount", Of(value.DetectedCount)), ("ProcessedCount", Of(value.ProcessedCount)),
            ("DraftCreatedCount", Of(value.DraftCreatedCount)), ("RejectedCount", Of(value.RejectedCount)),
            ("DuplicateCount", Of(value.DuplicateCount)), ("FailedCount", Of(value.FailedCount)),
            ("ErrorCode", Of(value.ErrorCode)), ("ErrorMessage", Of(value.ErrorMessage))]);
        return Create("ImportFinal", ("Batch", batch), ("ResultCount", Of((long)rows.Length)),
            ("Results", Array(rows.OrderBy(x => Key(x.Values.Id), StringComparer.Ordinal).Select(Result))));
    }

    private static IntegrityProjection Create(string kind, params (string Name, Value Value)[] fields)
        => new("FacturaFlow.RF09." + kind, Object(fields));

    private static string Key(Guid id) => id.ToString("D");

    private static void CheckInvoiceChildren<T>(Invoice invoice, IEnumerable<T> children,
        Func<T, (Guid Id, Guid OrganizationId, Guid InvoiceId)> keys) where T : class
    {
        var identifiers = new HashSet<Guid>();
        foreach (var child in children)
        {
            ArgumentNullException.ThrowIfNull(child);
            var identity = keys(child);
            if (identity.OrganizationId != invoice.OrganizationId || identity.InvoiceId != invoice.Id
                || !identifiers.Add(identity.Id))
                throw new ArgumentException("La colección contiene referencias ajenas o identificadores duplicados.");
        }
    }

    private static ObjectValue Relation(InvoiceRelation value) => Object(
        ("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)),
        ("OriginalInvoiceId", Of(value.OriginalInvoiceId)), ("CorrectiveInvoiceId", Of(value.CorrectiveInvoiceId)),
        ("RelationType", Of(value.RelationType)), ("IdempotencyKey", RequiredText(value.IdempotencyKey)),
        ("CreatedAt", Of(value.CreatedAt)), ("CreatedByUserId", Of(value.CreatedByUserId)));

    private static (string, Value)[] StartFields(ImportBatch value) =>
    [
        ("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)),
        ("InitiatedByMembershipId", Of(value.InitiatedByMembershipId)), ("InitiatedByUserId", Of(value.InitiatedByUserId)),
        ("ReceivedAt", Of(value.ReceivedAt)), ("FileName", RequiredText(value.FileName)), ("FileFormat", RequiredText(value.FileFormat))
    ];

    private static Value Result(ImportResultIntegritySource source)
    {
        var value = source.Values;
        return Object(("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)),
            ("ImportBatchId", Of(value.ImportBatchId)), ("InvoiceId", Of(value.InvoiceId)),
            ("DuplicateOfFingerprintId", Of(value.DuplicateOfFingerprintId)), ("OperationId", RequiredText(value.OperationId)),
            ("SourceRowsJson", ParseRows(value.SourceRowsJson)), ("Status", Of(value.Status)),
            ("ErrorCode", Of(value.ErrorCode)), ("ErrorMessage", Of(value.ErrorMessage)),
            ("ErrorDetails", ParseErrors(source.ErrorDetailsJson)), ("CreatedAt", Of(value.CreatedAt)), ("UpdatedAt", Of(value.UpdatedAt)));
    }

    private static Value Line(InvoiceLine value) => Object(
        ("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)), ("InvoiceId", Of(value.InvoiceId)),
        ("ProductId", Of(value.ProductId)), ("LineOrder", Of(value.LineOrder)), ("DescriptionSnapshot", RequiredText(value.DescriptionSnapshot)),
        ("Quantity", Of(value.Quantity)), ("UnitPrice", Of(value.UnitPrice)), ("DiscountType", Of(value.DiscountType)),
        ("DiscountValue", Of(value.DiscountValue)), ("GrossAmount", Of(value.GrossAmount)),
        ("LineDiscountAmount", Of(value.LineDiscountAmount)), ("NetAmount", Of(value.NetAmount)),
        ("VatRuleCodeSnapshot", RequiredText(value.VatRuleCodeSnapshot)), ("VatRuleDescriptionSnapshot", RequiredText(value.VatRuleDescriptionSnapshot)),
        ("VatRatePercentSnapshot", Of(value.VatRatePercentSnapshot)), ("IsExempt", Of(value.IsExempt)),
        ("ExemptionReasonCodeSnapshot", Of(value.ExemptionReasonCodeSnapshot)), ("ExemptionReasonDescriptionSnapshot", Of(value.ExemptionReasonDescriptionSnapshot)),
        ("BillingRuleVersionNumberSnapshot", Of(value.BillingRuleVersionNumberSnapshot)),
        ("WithholdingRuleCodeSnapshot", Of(value.WithholdingRuleCodeSnapshot)), ("WithholdingRuleDescriptionSnapshot", Of(value.WithholdingRuleDescriptionSnapshot)),
        ("WithholdingRatePercentSnapshot", Of(value.WithholdingRatePercentSnapshot)), ("WithholdingApplicationBaseCodeSnapshot", Of(value.WithholdingApplicationBaseCodeSnapshot)),
        ("WithholdingRuleVersionNumberSnapshot", Of(value.WithholdingRuleVersionNumberSnapshot)));

    private static Value Tax(InvoiceTaxBreakdown value) => Object(
        ("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)), ("InvoiceId", Of(value.InvoiceId)),
        ("VatRuleCodeSnapshot", RequiredText(value.VatRuleCodeSnapshot)), ("VatRuleDescriptionSnapshot", RequiredText(value.VatRuleDescriptionSnapshot)),
        ("VatRatePercentSnapshot", Of(value.VatRatePercentSnapshot)), ("IsExempt", Of(value.IsExempt)),
        ("ExemptionReasonCodeSnapshot", Of(value.ExemptionReasonCodeSnapshot)), ("ExemptionReasonDescriptionSnapshot", Of(value.ExemptionReasonDescriptionSnapshot)),
        ("BillingRuleVersionNumberSnapshot", Of(value.BillingRuleVersionNumberSnapshot)), ("BaseBeforeGlobalDiscount", Of(value.BaseBeforeGlobalDiscount)),
        ("GlobalDiscountAllocated", Of(value.GlobalDiscountAllocated)), ("TaxableBase", Of(value.TaxableBase)), ("VatAmount", Of(value.VatAmount)));

    private static Value Withholding(InvoiceWithholdingBreakdown value) => Object(
        ("Id", Of(value.Id)), ("OrganizationId", Of(value.OrganizationId)), ("InvoiceId", Of(value.InvoiceId)),
        ("RuleCodeSnapshot", RequiredText(value.RuleCodeSnapshot)), ("RuleDescriptionSnapshot", RequiredText(value.RuleDescriptionSnapshot)),
        ("RuleVersionNumberSnapshot", Of(value.RuleVersionNumberSnapshot)), ("ApplicationBaseCodeSnapshot", RequiredText(value.ApplicationBaseCodeSnapshot)),
        ("BaseAmount", Of(value.BaseAmount)), ("RatePercent", Of(value.RatePercent)), ("WithholdingAmount", Of(value.WithholdingAmount)));
}
