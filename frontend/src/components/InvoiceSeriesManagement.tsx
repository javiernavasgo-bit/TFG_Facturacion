import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { createInvoiceSeries, listInvoiceSeries, updateInvoiceSeries } from '../services/api'
import type { InvoiceSeries } from '../services/api'

export function InvoiceSeriesManagement() {
  const [series, setSeries] = useState<InvoiceSeries[]>([])
  const [selected, setSelected] = useState<InvoiceSeries | null>(null)
  const [code, setCode] = useState('')
  const [fiscalYear, setFiscalYear] = useState('')
  const [documentType, setDocumentType] = useState(0)
  const [creating, setCreating] = useState(false)
  const [busy, setBusy] = useState(true)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')

  async function refresh(preferredId?: string) {
    setBusy(true)
    try {
      const rows = await listInvoiceSeries()
      setSeries(rows)
      const next = rows.find(row => row.id === preferredId) ?? rows[0] ?? null
      setSelected(next)
      setCode(next?.code ?? '')
      setFiscalYear(String(next?.fiscalYear ?? new Date().getFullYear()))
      setDocumentType(next?.documentType ?? 0)
      setError('')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudieron cargar las series.')
    } finally { setBusy(false) }
  }

  useEffect(() => {
    let active = true
    listInvoiceSeries().then(rows => {
      if (!active) return
      setSeries(rows)
      const next = rows[0] ?? null
      setSelected(next); setCode(next?.code ?? '')
      setFiscalYear(String(next?.fiscalYear ?? ''))
      setDocumentType(next?.documentType ?? 0)
    }).catch(reason => {
      if (active) setError(reason instanceof Error ? reason.message : 'No se pudieron cargar las series.')
    }).finally(() => { if (active) setBusy(false) })
    return () => { active = false }
  }, [])

  function startNew() {
    setSelected(null); setCreating(true); setCode('')
    setFiscalYear(String(new Date().getFullYear())); setDocumentType(0)
    setNotice(''); setError('')
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); setBusy(true); setError('')
    try {
      const saved = creating
        ? await createInvoiceSeries({ code, fiscalYear: Number(fiscalYear), documentType })
        : selected ? await updateInvoiceSeries(selected.id, { code }) : null
      if (saved) { setCreating(false); setNotice('Serie guardada.'); await refresh(saved.id) }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo guardar la serie.'); setBusy(false)
    }
  }

  return <section className="customer-management">
    <div className="customer-heading"><div><p className="eyebrow">CONFIGURACIÓN</p><h2>Series de facturación</h2></div><button type="button" className="button secondary" onClick={startNew}>Nueva serie</button></div>
    <p className="muted">Series independientes por empresa, año natural y tipo documental. Cada contador comienza en 1.</p>
    {busy && <p className="muted">Cargando…</p>}
    {series.length > 0 && <div className="customer-list" aria-label="Series de facturación">
      {series.map(item => <button type="button" key={item.id} className={selected?.id === item.id ? 'customer-row selected' : 'customer-row'} onClick={() => { setSelected(item); setCreating(false); setCode(item.code); setNotice(''); setError('') }}>
        <strong>{item.code}</strong><span>{item.fiscalYear ?? 'Sin ejercicio'} · {item.documentType === 1 ? 'Rectificativa' : 'Ordinaria'} · Siguiente: {item.nextNumber}{item.hasReservedNumbers ? ' · En uso' : ''}</span>
      </button>)}
    </div>}
    {!creating && !selected && !busy && <p className="muted">No hay series configuradas.</p>}
    {(creating || selected) && <form onSubmit={save} className="customer-form">
      <h3>{creating ? 'Nueva serie' : selected?.code}</h3>
      <label>Código de serie<input required maxLength={40} value={code} onChange={e => setCode(e.target.value)} disabled={Boolean(selected?.hasReservedNumbers)} /></label>
      {creating ? <>
        <label>Año natural<input type="number" min="2000" max="9999" step="1" required value={fiscalYear} onChange={e => setFiscalYear(e.target.value)} /></label>
        <label>Tipo documental<select value={documentType} onChange={e => setDocumentType(Number(e.target.value))}><option value={0}>Ordinaria</option><option value={1}>Rectificativa</option></select></label>
        <p className="muted">Numeración inicial: 1.</p>
      </> : <p className="muted">Contador inicial: {selected?.initialNumber}. Siguiente contador: {selected?.nextNumber}. La interfaz no reserva números.</p>}
      {!selected?.hasReservedNumbers && <div className="customer-actions"><button className="button" disabled={busy}>{busy ? 'Guardando…' : 'Guardar serie'}</button></div>}
    </form>}
    {error && <p className="error" role="alert">{error}</p>}{notice && <p className="notice" role="status">{notice}</p>}
  </section>
}
