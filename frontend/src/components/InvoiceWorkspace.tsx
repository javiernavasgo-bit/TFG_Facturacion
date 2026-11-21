import { useEffect, useRef, useState } from 'react'
import { getInvoice, listInvoices } from '../services/api'
import type { InvoiceDraft, InvoiceSummary } from '../services/api'
import { InvoiceDraftManagement } from './InvoiceDraftManagement'
import { IssuedInvoiceManagement } from './IssuedInvoiceManagement'
import { documentsForSection, invoiceSection, upsertInvoice } from './invoiceDocuments'
import type { InvoiceSection } from './invoiceDocuments'

type ListItem = InvoiceSummary & Partial<Pick<InvoiceDraft, 'formattedNumber' | 'issuedAt'>>

export function InvoiceDocumentList({ items, section, disabled, onOpen }: {
  items: ListItem[]; section: InvoiceSection; disabled: boolean; onOpen: (id: string) => void
}) {
  const documents = documentsForSection(items, section)
  if (!documents.length) return <p className="muted">{section === 'drafts' ? 'No hay borradores.' : 'No hay facturas emitidas.'}</p>
  return <div className="customer-list" aria-label={section === 'drafts' ? 'Borradores' : 'Facturas emitidas'}>
    {documents.map(item => {
      const issued = section === 'issued'
      const date = issued && item.issuedAt
        ? `Emisión: ${new Date(item.issuedAt).toLocaleDateString('es-ES', { timeZone: 'Europe/Madrid' })}`
        : `Fecha de factura: ${item.invoiceDate}`
      return <button className="customer-row" type="button" key={item.id} disabled={disabled} onClick={() => onOpen(item.id)}>
        <strong>{issued && item.formattedNumber ? `${item.formattedNumber} · ${item.customerName}` : item.customerName}</strong>
        <span>{date} · {item.documentType === 1 ? 'Rectificativa' : 'Ordinaria'} · {item.totalAmount.toFixed(2)} € · {issued ? (item.isCancelled ? 'Anulada' : 'Emitida') : 'Borrador'}</span>
      </button>
    })}
  </div>
}

export function InvoiceWorkspace({ section, visible = true, fiscalRevision = 0, onNavigate, onQuotaChanged }: {
  section: InvoiceSection; onNavigate: (section: InvoiceSection) => void; onQuotaChanged: () => void
  visible?: boolean; fiscalRevision?: number
}) {
  const [items, setItems] = useState<ListItem[] | null>(null)
  const [invoice, setInvoice] = useState<InvoiceDraft | null>(null)
  const [opening, setOpening] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState<{ section: InvoiceSection; text: string } | null>(null)
  const [operationKeys] = useState(() => new Map<string, string>())
  const activeSection = useRef<InvoiceSection | null>(section)
  useEffect(() => { activeSection.current = visible ? section : null }, [section, visible])

  useEffect(() => {
    if (!visible) return
    let active = true
    listInvoices().then(rows => { if (active) setItems(rows) })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'No se pudieron consultar las facturas.') })
    return () => { active = false }
  }, [visible])

  function show(document: InvoiceDraft, confirmation = '') {
    const destination = invoiceSection(document.status)
    if (!destination) {
      setError('El estado del documento no permite abrirlo en estas secciones.')
      return
    }
    setError('')
    setMessage(confirmation ? { section: destination, text: confirmation } : null)
    setItems(current => upsertInvoice(current ?? [], document))
    setInvoice(document)
    if (activeSection.current && destination !== activeSection.current) onNavigate(destination)
  }

  async function open(id: string) {
    if (opening) return
    const origin = activeSection.current
    setOpening(true); setError(''); setMessage(null)
    try {
      const document = await getInvoice(id)
      if (activeSection.current === origin) show(document)
    } catch (reason) {
      if (activeSection.current === origin)
        setError(reason instanceof Error ? reason.message : 'No se pudo abrir el documento.')
    } finally { setOpening(false) }
  }

  const selected = invoice && invoiceSection(invoice.status) === section ? invoice : null
  // La API concede a Admin y Standard activos la consulta y las operaciones de facturación de esta vista.
  return <section className="customer-management">
    <div className="customer-heading"><div><p className="eyebrow">FACTURACIÓN</p>
      <h2>{section === 'drafts' ? 'Borradores' : 'Facturas emitidas'}</h2>
    </div></div>
    {error && <p role="alert" className="error-message">{error}</p>}
    {message?.section === section && <p role="status">{message.text}</p>}
    {items === null && !error && <p role="status">Cargando documentos…</p>}
    {items !== null && <InvoiceDocumentList items={items} section={section} disabled={opening} onOpen={id => void open(id)} />}
    {opening && <p role="status">Abriendo documento…</p>}
    {items !== null && section === 'drafts' && <InvoiceDraftManagement invoice={selected} operationKeys={operationKeys}
      visible={visible} fiscalRevision={fiscalRevision}
      onSaved={document => show(document, 'Borrador guardado.')}
      onIssued={document => show(document, `Factura emitida: ${document.formattedNumber ?? document.number}.`)}
      onNew={() => { setInvoice(null); setMessage(null) }} onOpenRelated={id => void open(id)} onQuotaChanged={onQuotaChanged} />}
    {section === 'issued' && selected && <IssuedInvoiceManagement key={selected.id} invoice={selected} operationKeys={operationKeys}
      onUpdated={document => show(document)} onOpenRelated={id => void open(id)}
      onRectificationCreated={document => show(document, 'Borrador rectificativo creado. Puedes editarlo antes de emitir.')} />}
  </section>
}
