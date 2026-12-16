using TFG.Domain.Entities;

namespace TFG.Application.Integrity;

public static class InvoiceIntegritySealer
{
    public static DateTimeOffset ToUtcMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
    }

    public static void SealIssuedInvoice(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        RequireUnsealed(invoice.IntegrityVersion, invoice.IntegrityHash);
        var fingerprint = IntegrityCanonicalizer.Compute(IntegrityProjections.Invoice(invoice));
        invoice.IntegrityVersion = fingerprint.Version;
        invoice.IntegrityHash = fingerprint.Sha256;
    }

    public static void SealRelation(InvoiceRelation relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        RequireUnsealed(relation.IntegrityVersion, relation.IntegrityHash);
        var projection = relation.RelationType switch
        {
            InvoiceRelationType.Rectification => IntegrityProjections.RectificationRelation(relation),
            InvoiceRelationType.Cancellation => IntegrityProjections.Cancellation(relation),
            _ => throw new ArgumentException("Tipo de relación no admitido.", nameof(relation))
        };
        var fingerprint = IntegrityCanonicalizer.Compute(projection);
        relation.IntegrityVersion = fingerprint.Version;
        relation.IntegrityHash = fingerprint.Sha256;
    }

    private static void RequireUnsealed(short? version, string? hash)
    {
        if (version is not null || hash is not null)
            throw new InvalidOperationException("No se puede sobrescribir un sello de integridad.");
    }
}
