import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { createInvoice, HttpRequestError, issueInvoice, listBillingRuleVersions, listCustomers, listInvoiceSeries, updateInvoice } from '../services/api'
import type { BillingRuleVersion, Customer, InvoiceDraft, InvoiceDraftInput, InvoiceLineInput, InvoiceSeries } from '../services/api'

import { InvoiceDocumentDetail } from './InvoiceDocumentDetail'
import { changeDraftFiscalVersion, completeInvoiceOperation, draftInput, invoiceOperationKey } from './invoiceDocuments'
import type { InvoiceOperationKeys } from './invoiceDocuments'

const newLine = (): InvoiceLineInput => ({ description: '', quantity: 1, unitPrice: 0, vatRuleId: '' })
const emptyDraft = (): InvoiceDraftInput => ({ customerId: '', billingRuleVersionId: '', invoiceDate: new Date().toISOString().slice(0, 10), globalDiscountAmount: null, lines: [newLine()] })

type DraftManagementProps = {
  invoice: InvoiceDraft | null
  operationKeys: InvoiceOperationKeys
  onSaved: (invoice: InvoiceDraft) => void
  onIssued: (invoice: InvoiceDraft) => void
  onNew: () => void
  onOpenRelated: (id: string) => void
  onQuotaChanged: () => void
  visible: boolean
  fiscalRevision: number
}

export function InvoiceDraftManagement(props: DraftManagementProps) {
  const [customers, setCustomers] = useState<Customer[]>([])
  const [versions, setVersions] = useState<BillingRuleVersion[]>([])
  const [series, setSeries] = useState<InvoiceSeries[]>([])
  const [loadingOptions, setLoadingOptions] = useState(true)
  const [optionsLoaded, setOptionsLoaded] = useState(false)
  const [optionsError, setOptionsError] = useState('')

  useEffect(() => {
    if (!props.visible) return
    let active = true
    Promise.all([listCustomers(), listBillingRuleVersions(), listInvoiceSeries()])
      .then(([clientList, ruleVersions, invoiceSeries]) => {
        if (active) {
          setCustomers(clientList); setVersions(ruleVersions); setSeries(invoiceSeries)
          setOptionsLoaded(true); setOptionsError('')
        }
      })
      .catch(reason => {
        if (active) setOptionsError(reason instanceof HttpRequestError && reason.status === 403
          ? 'Puedes consultar los borradores, pero tu cuenta no tiene acceso a los listados de clientes, reglas fiscales o series que necesita el editor.'
          : 'No se pudieron cargar las opciones para editar o emitir.')
      })
      .finally(() => { if (active) setLoadingOptions(false) })
    return () => { active = false }
  }, [props.visible, props.fiscalRevision])

  return <>
    {loadingOptions && <p className="muted">Cargando opciones de edición…</p>}
    {optionsError && <p role="status" className="notice">{optionsError}</p>}
    {props.invoice && <InvoiceDocumentDetail invoice={props.invoice} onOpenRelated={props.onOpenRelated} />}
    {optionsLoaded && <div hidden={Boolean(optionsError)}><DraftEditor key={props.invoice?.id ?? 'new'}
      {...props} customers={customers} versions={versions} series={series} /></div>}
  </>
}

function DraftEditor({
  invoice: selectedDetails, operationKeys, onSaved, onIssued, onNew, onQuotaChanged, customers, versions, series,
}: Omit<DraftManagementProps, 'onOpenRelated'> & {
  customers: Customer[]; versions: BillingRuleVersion[]; series: InvoiceSeries[]
}) {
  const selectedId = selectedDetails?.id
  const [draft, setDraft] = useState(() => selectedDetails ? draftInput(selectedDetails, versions) : emptyDraft())
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [seriesChoice, setSeriesChoice] = useState<string | null>(null)
  const version = versions.find(x => x.id === draft.billingRuleVersionId)
  const isRectificationDraft = selectedDetails?.documentType === 1
  const selectedCustomer = customers.find(x => x.id === draft.customerId)
  const customerChoices = customers.filter(x => x.isActive || x.id === draft.customerId)
  const inactiveOrdinaryCustomer = selectedDetails?.documentType === 0 && selectedCustomer?.isActive === false
  const compatibleSeries = selectedDetails ? series.filter(item =>
    item.fiscalYear === Number(selectedDetails.invoiceDate.slice(0, 4)) && item.documentType === selectedDetails.documentType) : []
  const seriesId = seriesChoice === '' ? ''
    : compatibleSeries.find(item => item.id === seriesChoice)?.id ?? compatibleSeries[0]?.id ?? ''

  async function save(event: FormEvent) {
    event.preventDefault()
    if (busy || (selectedDetails && selectedDetails.status !== 0)) return
    setBusy(true); setError('')
    try {
      const saved = selectedId ? await updateInvoice(selectedId, draft) : await createInvoice(draft)
      setDraft(draftInput(saved, versions))
      onSaved(saved)
    } catch (reason) {
      const detail = reason instanceof Error ? reason.message : ''
      setError(detail === 'inactive_customer_not_allowed'
        ? 'El cliente elegido está inactivo. Selecciona un cliente activo para guardar este borrador.'
        : detail || 'No se pudo guardar el borrador.')
    }
    finally { setBusy(false) }
  }

  async function issueSelected() {
    if (busy || !selectedId || !selectedDetails || selectedDetails.status !== 0 || !seriesId) return
    setBusy(true); setError('')
    const key = invoiceOperationKey(operationKeys, 'issue', selectedId)
    try {
      const issued = await issueInvoice(selectedId, seriesId, key)
      onQuotaChanged()
      completeInvoiceOperation(operationKeys, 'issue', selectedId)
      onIssued(issued)
    } catch (reason) {
      const detail = reason instanceof Error ? reason.message : ''
      if (detail === 'monthly_invoice_limit_reached') onQuotaChanged()
      setError(detail === 'inactive_customer_cannot_issue'
        ? 'No se puede emitir: el cliente está inactivo. Reactívalo o cambia el cliente del borrador por otro activo.'
        : detail === 'subscription_required'
          ? 'La empresa necesita un plan activo para emitir. Solicita al administrador que active un plan en Suscripción.'
          : detail === 'monthly_invoice_limit_reached'
            ? 'Se ha agotado la cuota mensual. El administrador puede ampliarla gratis en Suscripción.'
        : detail || 'No se pudo emitir la factura.')
    }
    finally { setBusy(false) }
  }

  function patchLine(index: number, patch: Partial<InvoiceLineInput>) {
    setDraft(value => ({ ...value, lines: value.lines.map((line, i) => i === index ? { ...line, ...patch } : line) }))
  }

  if (selectedDetails && selectedDetails.status !== 0) return null
  return <>
    {error && <p role="alert" className="error-message">{error}</p>}
    <button type="button" className="button secondary" disabled={busy} onClick={() => {
      onNew(); setDraft(emptyDraft()); setError('')
    }}>Nuevo borrador</button>
    {selectedDetails?.status === 0 && <div className="customer-form">{inactiveOrdinaryCustomer && <p className="notice" role="status">Este borrador se conserva, pero no puede emitirse mientras el cliente esté inactivo. Puedes reactivar el cliente o cambiarlo por uno activo.</p>}<label>Serie {selectedDetails.documentType === 1 ? 'rectificativa' : 'ordinaria'} · ejercicio {selectedDetails.invoiceDate.slice(0, 4)}<select value={seriesId} onChange={e => setSeriesChoice(e.target.value)}><option value="">Selecciona una serie</option>{compatibleSeries.map(x => <option key={x.id} value={x.id}>{x.code} · siguiente {x.nextNumber}</option>)}</select></label><button type="button" className="button primary" disabled={busy || !seriesId || Boolean(inactiveOrdinaryCustomer)} onClick={() => void issueSelected()}>{selectedDetails.documentType === 1 ? 'Emitir rectificativa' : 'Emitir factura'}</button></div>}
    <form className="customer-form" onSubmit={event => void save(event)}>
      {isRectificationDraft
        ? <p><strong>Cliente histórico:</strong> {selectedDetails.customerCodeSnapshot} · {selectedDetails.customerName} · no se puede cambiar en una rectificativa.</p>
        : <label>Cliente<select required value={draft.customerId} onChange={e => setDraft({ ...draft, customerId: e.target.value })}><option value="">Selecciona cliente</option>{customerChoices.map(x => <option key={x.id} value={x.id}>{x.code} · {x.name}{x.isActive ? '' : ' · inactivo (cliente actual del borrador)'}</option>)}</select></label>}
      <label>Versión de reglas fiscales<select required value={draft.billingRuleVersionId} onChange={e => {
        const billingRuleVersionId = e.target.value
        setDraft(current => changeDraftFiscalVersion(current, billingRuleVersionId))
      }}><option value="">Selecciona versión</option>{versions.map(x => <option key={x.id} value={x.id}>Versión {x.versionNumber}{x.isLocked ? ' · utilizada' : ''}</option>)}</select></label>
      <p className="muted">Si cambias de versión, vuelve a seleccionar las reglas fiscales de cada concepto antes de guardar.</p>
      <label>Fecha<input type="date" required value={draft.invoiceDate} onChange={e => setDraft({ ...draft, invoiceDate: e.target.value })}/></label>
      <label>Descuento global (€)<input type="number" min="0" step="0.01" value={draft.globalDiscountAmount ?? ''} onChange={e => setDraft({ ...draft, globalDiscountAmount: e.target.value === '' ? null : Number(e.target.value) })}/></label>
      {draft.lines.map((line, index) => <fieldset key={index}><legend>Concepto {index + 1}</legend>
        <label>Descripción<input required value={line.description} onChange={e => patchLine(index, { description: e.target.value })}/></label>
        <label>Cantidad<input type="number" step="any" required value={line.quantity} onChange={e => patchLine(index, { quantity: Number(e.target.value) })}/></label>
        <label>Precio unitario<input type="number" min="0" step="any" required value={line.unitPrice} onChange={e => patchLine(index, { unitPrice: Number(e.target.value) })}/></label>
        <label>Descuento por porcentaje (%)<input type="number" min="1" max="100" step="any" value={line.discountPercent ?? ''} onChange={e => patchLine(index, { discountPercent: e.target.value === '' ? null : Number(e.target.value), discountAmount: null })}/></label>
        <label>Descuento por importe (€)<input type="number" min="0" step="any" value={line.discountAmount ?? ''} onChange={e => patchLine(index, { discountAmount: e.target.value === '' ? null : Number(e.target.value), discountPercent: null })}/></label>
        <label>IVA<select required value={line.vatRuleId} onChange={e => patchLine(index, { vatRuleId: e.target.value, exemptionReasonId: null })}><option value="">Selecciona IVA</option>{version?.vatRules.filter(x => x.isEnabled).map(x => <option key={x.id} value={x.id}>{x.code} · {x.ratePercent}% · {x.description}</option>)}</select></label>
        <label>Motivo de exención<select value={line.exemptionReasonId ?? ''} onChange={e => patchLine(index, { exemptionReasonId: e.target.value || null })}><option value="">No exenta</option>{version?.exemptionReasons.filter(x => x.isEnabled).map(x => <option key={x.id} value={x.id}>{x.code} · {x.description}</option>)}</select></label>
        <label>Retención<select value={line.withholdingRuleId ?? ''} onChange={e => patchLine(index, { withholdingRuleId: e.target.value || null })}><option value="">Sin retención</option>{version?.withholdingRules.filter(x => x.isEnabled).map(x => <option key={x.id} value={x.id}>{x.code} · {x.ratePercent}%</option>)}</select></label>
        {draft.lines.length > 1 && <button type="button" className="button secondary" onClick={() => setDraft({ ...draft, lines: draft.lines.filter((_, i) => i !== index) })}>Quitar concepto</button>}
      </fieldset>)}
      <button type="button" className="button secondary" onClick={() => setDraft({ ...draft, lines: [...draft.lines, newLine()] })}>Añadir concepto</button>{' '}
      <button className="button primary" disabled={busy || versions.length === 0 || customers.length === 0}>Guardar borrador</button>
      <p className="muted">La emisión reserva el número y fija los datos fiscales en una transacción. El PDF se generará después de confirmar la emisión.</p>
    </form>
  </>
}
