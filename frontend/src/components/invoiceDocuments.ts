import type { BillingRuleVersion, InvoiceDraft, InvoiceDraftInput, InvoiceSummary } from '../services/api'

export type InvoiceSection = 'drafts' | 'issued'
export type InvoiceOperation = 'issue' | 'rectify' | 'cancel'
export type InvoiceOperationKeys = Map<string, string>

export function invoiceOperationKey(keys: InvoiceOperationKeys, operation: InvoiceOperation, id: string): string {
  const scope = `${operation}:${id}`
  const existing = keys.get(scope)
  if (existing) return existing
  const key = crypto.randomUUID()
  keys.set(scope, key)
  return key
}

export function completeInvoiceOperation(keys: InvoiceOperationKeys, operation: InvoiceOperation, id: string) {
  keys.delete(`${operation}:${id}`)
}

export function invoiceSection(status: number): InvoiceSection | undefined {
  if (status === 0) return 'drafts'
  if (status === 1) return 'issued'
}

export function documentsForSection<T extends InvoiceSummary>(items: readonly T[], section: InvoiceSection): T[] {
  return items.filter(item => invoiceSection(item.status) === section)
}

export function upsertInvoice<T extends InvoiceSummary>(items: readonly T[], invoice: T): T[] {
  return [invoice, ...items.filter(item => item.id !== invoice.id)]
}

export function changeDraftFiscalVersion(draft: InvoiceDraftInput, billingRuleVersionId: string): InvoiceDraftInput {
  return {
    ...draft,
    billingRuleVersionId,
    lines: draft.lines.map(line => ({ ...line, vatRuleId: '', exemptionReasonId: null, withholdingRuleId: null })),
  }
}

export function draftInput(invoice: InvoiceDraft, versions: BillingRuleVersion[]): InvoiceDraftInput {
  const version = versions.find(item => item.id === invoice.billingRuleVersionId)
  return {
    customerId: invoice.customerId,
    billingRuleVersionId: invoice.billingRuleVersionId,
    invoiceDate: invoice.invoiceDate,
    globalDiscountAmount: invoice.requestedGlobalDiscountAmount,
    lines: invoice.lines.map(line => ({
      productId: line.productId, description: line.description, quantity: line.quantity, unitPrice: line.unitPrice,
      discountPercent: line.discountType === 0 ? line.discountValue : null,
      discountAmount: line.discountType === 1 ? line.discountValue : null,
      vatRuleId: version?.vatRules.find(rule => rule.code === line.vatRuleCodeSnapshot)?.id ?? '',
      exemptionReasonId: version?.exemptionReasons.find(rule => rule.code === line.exemptionReasonCodeSnapshot)?.id ?? null,
      withholdingRuleId: version?.withholdingRules.find(rule => rule.code === line.withholdingRuleCodeSnapshot)?.id ?? null,
    })),
  }
}
