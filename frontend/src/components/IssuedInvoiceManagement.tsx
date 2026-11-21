import { useRef, useState } from 'react'
import { cancelInvoice, createRectification, getInvoice, getInvoicePdf } from '../services/api'
import type { InvoiceDraft } from '../services/api'
import { InvoiceDocumentDetail } from './InvoiceDocumentDetail'
import { completeInvoiceOperation, invoiceOperationKey } from './invoiceDocuments'
import type { InvoiceOperationKeys } from './invoiceDocuments'

export function InvoicePdfButton({ show, disabled, label, onClick }: {
  show: boolean; disabled: boolean; label: string; onClick: () => void
}) {
  if (!show) return null
  return <button type="button" className="button secondary" disabled={disabled} onClick={onClick}>{label}</button>
}

export function IssuedInvoiceManagement({ invoice: selectedDetails, operationKeys, onUpdated, onRectificationCreated, onOpenRelated }: {
  invoice: InvoiceDraft
  operationKeys: InvoiceOperationKeys
  onUpdated: (invoice: InvoiceDraft) => void
  onRectificationCreated: (invoice: InvoiceDraft) => void
  onOpenRelated: (id: string) => void
}) {
  const selectedId = selectedDetails.id
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [pdfBusy, setPdfBusy] = useState(false)
  const pdfRequestInFlight = useRef(false)

  async function createRectificationSelected() {
    if (busy || selectedDetails.status !== 1 || selectedDetails.isCancelled) return
    const key = invoiceOperationKey(operationKeys, 'rectify', selectedId)
    setBusy(true); setError(''); setMessage('')
    try {
      const corrective = await createRectification(selectedId, key)
      completeInvoiceOperation(operationKeys, 'rectify', selectedId)
      onRectificationCreated(corrective)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'No se pudo crear el borrador rectificativo.') }
    finally { setBusy(false) }
  }

  async function cancelSelected() {
    if (busy || selectedDetails.status !== 1 || selectedDetails.isCancelled) return
    if (!window.confirm('¿Anular esta factura? La operación es irreversible y el número emitido no se reutilizará.')) return
    const key = invoiceOperationKey(operationKeys, 'cancel', selectedId)
    setBusy(true); setError(''); setMessage('')
    try {
      await cancelInvoice(selectedId, key)
      const updated = await getInvoice(selectedId)
      completeInvoiceOperation(operationKeys, 'cancel', selectedId)
      onUpdated(updated)
      setMessage('Factura anulada. El documento y su número original se han conservado.')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'No se pudo anular la factura.') }
    finally { setBusy(false) }
  }

  async function downloadSelectedPdf() {
    if (!selectedId || !selectedDetails || selectedDetails.status !== 1 || pdfRequestInFlight.current) return
    const invoiceId = selectedId
    const documentNumber = selectedDetails.formattedNumber
    pdfRequestInFlight.current = true
    setPdfBusy(true); setError('')
    let objectUrl: string | undefined
    try {
      const blob = await getInvoicePdf(invoiceId)
      objectUrl = URL.createObjectURL(blob)
      const anchor = document.createElement('a')
      const safeNumber = (documentNumber ?? 'factura').replace(/[^A-Za-z0-9_-]/g, '_')
      anchor.href = objectUrl
      anchor.download = `${safeNumber}.pdf`
      document.body.appendChild(anchor)
      try { anchor.click() } finally { anchor.remove() }
    } catch (reason) {
      const detail = reason instanceof Error ? reason.message : ''
      setError(detail || 'No se pudo descargar el PDF de la factura.')
    } finally {
      if (objectUrl) window.setTimeout(() => URL.revokeObjectURL(objectUrl!), 1000)
      pdfRequestInFlight.current = false
      setPdfBusy(false)
    }
  }

  if (selectedDetails.status !== 1) return null
  return <>
    <InvoiceDocumentDetail invoice={selectedDetails} onOpenRelated={onOpenRelated} />
    <p>Fecha de emisión: {selectedDetails.issuedAt ? new Date(selectedDetails.issuedAt).toLocaleDateString('es-ES', { timeZone: 'Europe/Madrid' }) : 'Sin fecha disponible'}</p>
    <div className="customer-form">
      <InvoicePdfButton show disabled={busy || pdfBusy} label={pdfBusy ? 'Preparando PDF…' : 'Descargar PDF'} onClick={() => void downloadSelectedPdf()} />
      {!selectedDetails.isCancelled && <>
        <button type="button" className="button primary" disabled={busy || pdfBusy} onClick={() => void createRectificationSelected()}>Crear rectificativa sustitutiva completa</button>
        <button type="button" className="button secondary" disabled={busy || pdfBusy} onClick={() => void cancelSelected()}>Anular factura</button>
      </>}
    </div>
    {error && <p role="alert" className="error-message">{error}</p>}
    {message && <p role="status">{message}</p>}
  </>
}
