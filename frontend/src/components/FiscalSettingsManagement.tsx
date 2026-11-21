import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import {
  createBillingRuleVersion,
  listBillingRuleVersions,
  updateBillingRuleVersion,
} from '../services/api'
import { fiscalVersionInput, removeNewFiscalRule } from './fiscalVersionForm'
import type {
  BillingRuleVersion,
  BillingRuleVersionInput,
  ExemptionReason,
  VatRule,
  WithholdingRule,
} from '../services/api'

const emptyForm: BillingRuleVersionInput = {
  effectiveFrom: null,
  effectiveTo: null,
  vatRules: [],
  exemptionReasons: [],
  withholdingRules: [],
}

export function FiscalSettingsManagement({ visible, onVersionSaved }: { visible: boolean; onVersionSaved: () => void }) {
  const [versions, setVersions] = useState<BillingRuleVersion[]>([])
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const selected = versions.find(version => version.id === selectedId)
  const [form, setForm] = useState<BillingRuleVersionInput>(emptyForm)
  const [creating, setCreating] = useState(false)
  const [sourceNumber, setSourceNumber] = useState<number | null>(null)
  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [loadError, setLoadError] = useState('')
  const busy = loading || saving
  const controlsDisabled = busy || Boolean(loadError)
  const initialized = useRef(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')

  useEffect(() => {
    if (!visible || saving) return
    let active = true
    listBillingRuleVersions().then(rows => {
      if (!active) return
      setVersions(rows)
      setLoadError('')
      if (!initialized.current) {
        initialized.current = true
        const next = rows[0]
        setSelectedId(next?.id ?? null)
        setForm(next ? fiscalVersionInput(next) : emptyForm)
      }
    }).catch(reason => {
      if (active) setLoadError(reason instanceof Error ? reason.message : 'No se pudieron cargar las reglas fiscales.')
    }).finally(() => {
      if (active) setLoading(false)
    })
    return () => { active = false }
  }, [visible, saving])

  function selectVersion(version: BillingRuleVersion) {
    setSelectedId(version.id)
    setCreating(false)
    setSourceNumber(null)
    setForm(fiscalVersionInput(version))
    setNotice('')
    setError('')
  }

  function startNew(source?: BillingRuleVersion) {
    setSelectedId(null)
    setCreating(true)
    setSourceNumber(source?.versionNumber ?? null)
    setForm(source ? fiscalVersionInput(source, true) : emptyForm)
    setNotice('')
    setError('')
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (controlsDisabled || selected?.isLocked || (!creating && !selected)) return
    setSaving(true)
    setError('')
    setNotice('')
    try {
      const saved = creating
        ? await createBillingRuleVersion(form)
        : selected
          ? await updateBillingRuleVersion(selected.id, form)
          : null
      if (saved) {
        setNotice(`Versión ${saved.versionNumber} guardada.`)
        setVersions(current => [saved, ...current.filter(row => row.id !== saved.id)]
          .sort((first, second) => second.versionNumber - first.versionNumber))
        setCreating(false)
        setSourceNumber(null)
        setSelectedId(saved.id)
        setForm(fiscalVersionInput(saved))
        onVersionSaved()
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo guardar la configuración fiscal.')
    } finally { setSaving(false) }
  }

  function updateVat(index: number, patch: Partial<VatRule>) {
    setForm(current => ({ ...current, vatRules: current.vatRules.map((item, i) => i === index ? { ...item, ...patch } : item) }))
  }

  function updateExemption(index: number, patch: Partial<ExemptionReason>) {
    setForm(current => ({ ...current, exemptionReasons: current.exemptionReasons.map((item, i) => i === index ? { ...item, ...patch } : item) }))
  }

  function updateWithholding(index: number, patch: Partial<WithholdingRule>) {
    setForm(current => ({ ...current, withholdingRules: current.withholdingRules.map((item, i) => i === index ? { ...item, ...patch } : item) }))
  }

  const readOnly = Boolean(selected?.isLocked)

  return <section className="customer-management">
    <div className="customer-heading">
      <div><p className="eyebrow">CONFIGURACIÓN</p><h2>Reglas fiscales</h2></div>
      <button type="button" className="button secondary" disabled={controlsDisabled} onClick={() => startNew()}>Nueva versión</button>
    </div>
    <p className="muted">Configura tus reglas. No se precargan tasas ni motivos fiscales. Las fechas se guardan como referencia: todavía no activan ni seleccionan una versión automáticamente.</p>
    {loading && <p className="muted">Cargando…</p>}
    {versions.length > 0 && <div className="customer-list" aria-label="Versiones fiscales">
      {versions.map(version => <button type="button" key={version.id} disabled={busy} className={selected?.id === version.id ? 'customer-row selected' : 'customer-row'} onClick={() => selectVersion(version)}>
        <strong>Versión {version.versionNumber}</strong>
        <span>{version.effectiveFrom ?? 'Sin fecha inicial'} · {version.isLocked ? 'Usada e inmutable' : 'Editable'}</span>
      </button>)}
    </div>}
    {!creating && !selected && !controlsDisabled && <p className="muted">No hay versiones fiscales configuradas.</p>}
    {selected && <button type="button" className="button secondary" disabled={controlsDisabled} onClick={() => startNew(selected)}>Duplicar versión</button>}
    {(creating || selected) && <form onSubmit={save} className="customer-form">
      <h3>{sourceNumber !== null ? `Nueva versión a partir de la versión ${sourceNumber}` : creating ? 'Nueva versión fiscal' : `Versión ${selected?.versionNumber}`}</h3>
      {readOnly && <p className="notice">Esta versión ya se utilizó y está bloqueada. Pulsa «Duplicar versión» para preparar una copia editable.</p>}
      {!readOnly && <p className="muted">Puedes quitar los bloques nuevos. Para retirar del uso una regla guardada, desmarca «Habilitado».</p>}
      <fieldset disabled={readOnly || controlsDisabled} className="form-grid">
        <legend>Fechas de referencia</legend>
        <label>Vigente desde<input type="date" value={form.effectiveFrom ?? ''} onChange={e => setForm({ ...form, effectiveFrom: e.target.value || null })} /></label>
        <label>Vigente hasta<input type="date" value={form.effectiveTo ?? ''} onChange={e => setForm({ ...form, effectiveTo: e.target.value || null })} /></label>
      </fieldset>
      <fieldset disabled={readOnly || controlsDisabled}><legend>Tipos de IVA habilitados</legend>
        {form.vatRules.map((rule, index) => <div className="form-grid" key={rule.id ?? `vat-${index}`}>
          <label>Código<input required maxLength={40} value={rule.code} onChange={e => updateVat(index, { code: e.target.value })} /></label>
          <label>Descripción<input required maxLength={200} value={rule.description} onChange={e => updateVat(index, { description: e.target.value })} /></label>
          <label>Porcentaje<input type="number" step="any" value={rule.ratePercent} onChange={e => updateVat(index, { ratePercent: Number(e.target.value) })} /></label>
          <label><input type="checkbox" checked={rule.isEnabled} onChange={e => updateVat(index, { isEnabled: e.target.checked })} /> Habilitado</label>
          {!readOnly && !rule.id && <button type="button" className="button secondary" aria-label={`Quitar tipo de IVA ${index + 1}`} onClick={() => setForm(current => ({ ...current, vatRules: removeNewFiscalRule(current.vatRules, index) }))}>Quitar</button>}
        </div>)}
        <button type="button" className="button secondary" onClick={() => setForm(current => ({ ...current, vatRules: [...current.vatRules, { code: '', description: '', ratePercent: 0, isEnabled: true }] }))}>Añadir tipo de IVA</button>
      </fieldset>
      <fieldset disabled={readOnly || controlsDisabled}><legend>Motivos de exención</legend>
        {form.exemptionReasons.map((reason, index) => <div className="form-grid" key={reason.id ?? `exemption-${index}`}>
          <label>Código<input required maxLength={40} value={reason.code} onChange={e => updateExemption(index, { code: e.target.value })} /></label>
          <label>Descripción<input required maxLength={200} value={reason.description} onChange={e => updateExemption(index, { description: e.target.value })} /></label>
          <label><input type="checkbox" checked={reason.isEnabled} onChange={e => updateExemption(index, { isEnabled: e.target.checked })} /> Habilitado</label>
          {!readOnly && !reason.id && <button type="button" className="button secondary" aria-label={`Quitar exención ${index + 1}`} onClick={() => setForm(current => ({ ...current, exemptionReasons: removeNewFiscalRule(current.exemptionReasons, index) }))}>Quitar</button>}
        </div>)}
        <button type="button" className="button secondary" onClick={() => setForm(current => ({ ...current, exemptionReasons: [...current.exemptionReasons, { code: '', description: '', isEnabled: true }] }))}>Añadir motivo</button>
      </fieldset>
      <fieldset disabled={readOnly || controlsDisabled}><legend>Retenciones</legend>
        {form.withholdingRules.map((rule, index) => <div className="form-grid" key={rule.id ?? `withholding-${index}`}>
          <label>Código<input required maxLength={40} value={rule.code} onChange={e => updateWithholding(index, { code: e.target.value })} /></label>
          <label>Descripción<input required maxLength={200} value={rule.description} onChange={e => updateWithholding(index, { description: e.target.value })} /></label>
          <label>Porcentaje<input type="number" step="any" value={rule.ratePercent} onChange={e => updateWithholding(index, { ratePercent: Number(e.target.value) })} /></label>
          <label>Clave de base de aplicación<input required maxLength={40} value={rule.applicationBaseCode} onChange={e => updateWithholding(index, { applicationBaseCode: e.target.value })} /></label>
          <label><input type="checkbox" checked={rule.isEnabled} onChange={e => updateWithholding(index, { isEnabled: e.target.checked })} /> Habilitada</label>
          {!readOnly && !rule.id && <button type="button" className="button secondary" aria-label={`Quitar retención ${index + 1}`} onClick={() => setForm(current => ({ ...current, withholdingRules: removeNewFiscalRule(current.withholdingRules, index) }))}>Quitar</button>}
        </div>)}
        <button type="button" className="button secondary" onClick={() => setForm(current => ({ ...current, withholdingRules: [...current.withholdingRules, { code: '', description: '', ratePercent: 0, applicationBaseCode: '', isEnabled: true }] }))}>Añadir retención</button>
      </fieldset>
      {!readOnly && <div className="customer-actions"><button className="button" disabled={controlsDisabled}>{saving ? 'Guardando…' : 'Guardar versión'}</button></div>}
    </form>}
    {loadError && <p className="error" role="alert">{loadError}</p>}
    {error && <p className="error" role="alert">{error}</p>}{notice && <p className="notice" role="status">{notice}</p>}
  </section>
}
