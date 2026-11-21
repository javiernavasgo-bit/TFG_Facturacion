import type { InvoiceDraft } from '../services/api'

export function InvoiceDocumentDetail({ invoice, onOpenRelated }: {
  invoice: InvoiceDraft; onOpenRelated: (id: string) => void
}) {
  const originalId = invoice.relatedInvoiceId
  return <article className="customer-detail" aria-label="Detalle de factura">
    <h3>
      {invoice.documentType === 1 ? 'Factura rectificativa sustitutiva' : 'Factura ordinaria'}
      {invoice.status === 1 ? ` emitida ${invoice.formattedNumber ?? ''}` : ' · borrador'}
      {invoice.isCancelled ? ' · anulada' : ''}
    </h3>
    {originalId && <p>Rectifica la factura <button type="button" className="button secondary"
      onClick={() => onOpenRelated(originalId)}>{originalId}</button></p>}
    {invoice.relations?.map(relation => {
      const correctiveId = relation.correctiveInvoiceId
      if (relation.originalInvoiceId !== invoice.id || !correctiveId) return null
      return <p key={relation.id}>Documento rectificativo: <button type="button" className="button secondary"
        onClick={() => onOpenRelated(correctiveId)}>{correctiveId}</button></p>
    })}
    {invoice.isCancelled && <p role="status">Anulación registrada; se conserva la factura original y su numeración.</p>}
    <p><strong>Emisor:</strong> {invoice.issuerBusinessName} · {invoice.issuerTaxId} · {invoice.issuerFiscalAddress}, {invoice.issuerPostalCode} {invoice.issuerCity}</p>
    <p><strong>Cliente:</strong> {invoice.customerCodeSnapshot} · {invoice.customerName} · {invoice.customerTaxIdSnapshot}</p>
    <p><strong>Importes:</strong> base {invoice.taxableBase.toFixed(2)} € · IVA {invoice.vatAmount.toFixed(2)} € · retención {invoice.withholdingAmount.toFixed(2)} € · a pagar {invoice.amountPayable.toFixed(2)} €</p>
    <ul>{invoice.lines.map(line => <li key={line.id}>{line.description}: bruto {line.grossAmount.toFixed(2)} € · descuento de línea {line.lineDiscountAmount.toFixed(2)} € · neto {line.netAmount.toFixed(2)} €</li>)}</ul>
    <ul>{invoice.taxBreakdowns.map((tax, index) => <li key={`${tax.vatRuleCodeSnapshot}-${index}`}>{tax.vatRuleCodeSnapshot}{tax.isExempt ? ` · exento (${tax.exemptionReasonCodeSnapshot ?? 'motivo'})` : ` · ${tax.vatRatePercentSnapshot}%`} · base {tax.taxableBase.toFixed(2)} € · IVA {tax.vatAmount.toFixed(2)} €</li>)}</ul>
    <ul>{invoice.withholdingBreakdowns.map(w => <li key={w.ruleCodeSnapshot}>Retención {w.ruleCodeSnapshot}: base {w.baseAmount.toFixed(2)} € · {w.ratePercent}% · {w.withholdingAmount.toFixed(2)} €</li>)}</ul>
  </article>
}
