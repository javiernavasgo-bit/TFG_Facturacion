import { useEffect, useReducer, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { getOrganizationProfile, HttpRequestError, updateOrganizationContact } from '../services/api'
import { organizationContactReducer } from './organizationContactForm'

const fields = [
  { field: 'fiscalAddress', label: 'Dirección', maxLength: 250, required: true },
  { field: 'postalCode', label: 'Código postal', maxLength: 10, required: true },
  { field: 'city', label: 'Localidad', maxLength: 100, required: true },
  { field: 'province', label: 'Provincia', maxLength: 100 },
  { field: 'countryCode', label: 'País (dos letras)', maxLength: 2, required: true, pattern: '[A-Za-z]{2}' },
  { field: 'phone', label: 'Teléfono', maxLength: 30, type: 'tel' },
  { field: 'email', label: 'Correo de contacto de la empresa', maxLength: 150, type: 'email' },
] as const

export function OrganizationProfileManagement() {
  const [form, dispatch] = useReducer(organizationContactReducer, null)
  const [loading, setLoading] = useState(true)
  const [forbidden, setForbidden] = useState(false)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const saveInFlight = useRef(false)

  useEffect(() => {
    let active = true
    getOrganizationProfile().then(profile => {
      if (active) dispatch({ type: 'loaded', profile })
    }).catch(reason => {
      if (!active) return
      if (reason instanceof HttpRequestError && reason.status === 403) setForbidden(true)
      else setError('No se pudieron consultar los datos de empresa.')
    }).finally(() => { if (active) setLoading(false) })
    return () => { active = false }
  }, [])

  const dirty = form !== null && fields.some(({ field }) => form.draft[field] !== form.saved[field])

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!form || !dirty || saveInFlight.current) return
    const { draft } = form
    setMessage('')
    if (!draft.fiscalAddress.trim() || !draft.postalCode.trim() || !draft.city.trim()) {
      setError('Completa la dirección, el código postal y la localidad.')
      return
    }
    saveInFlight.current = true
    setSaving(true)
    setError('')
    try {
      const saved = await updateOrganizationContact({
        ...draft, province: draft.province?.trim() || null,
        phone: draft.phone?.trim() || null, email: draft.email?.trim() || null,
      })
      dispatch({ type: 'loaded', profile: saved })
      setMessage('Datos de empresa guardados.')
    } catch (reason) {
      const detail = reason instanceof HttpRequestError && reason.status === 400
        ? reason.message : 'No se pudieron guardar los datos de empresa.'
      setError(detail)
    } finally {
      saveInFlight.current = false
      setSaving(false)
    }
  }

  if (forbidden) return null

  return <section className="customer-management">
    <div className="customer-heading"><h2>Datos de empresa</h2></div>
    {loading && <p role="status">Cargando datos de empresa…</p>}
    {form && <form className="customer-form" onSubmit={event => void save(event)}>
      <fieldset className="form-grid" disabled={saving}>
        <legend>Domicilio y contacto</legend>
        <label>Razón social<input value={form.saved.businessName} readOnly /></label>
        <label>NIF<input value={form.saved.taxId} readOnly /></label>
        {fields.map(({ field, label, maxLength, ...attributes }) => <label key={field}>{label}
          <input {...attributes} maxLength={maxLength} value={form.draft[field] ?? ''}
            onChange={event => dispatch({ type: 'edit', field, value: event.target.value })} />
        </label>)}
      </fieldset>
      <div className="customer-actions">
        <button className="button" disabled={saving || !dirty}>{saving ? 'Guardando…' : 'Guardar cambios'}</button>
        <button type="button" className="button secondary" disabled={saving || !dirty} onClick={() => {
          dispatch({ type: 'cancel' })
          setError('')
          setMessage('')
        }}>Cancelar</button>
      </div>
    </form>}
    {error && <p className="error" role="alert">{error}</p>}
    {message && <p className="notice" role="status">{message}</p>}
  </section>
}
