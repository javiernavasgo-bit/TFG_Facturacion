import { useEffect, useRef, useState } from 'react'
import { changeOrganizationPlan, extendOrganizationQuota, getOrganizationSubscription, HttpRequestError, listBillingPlans } from '../services/api'
import type { BillingPlan, OrganizationSubscription } from '../services/api'

export function SubscriptionManagement({ quotaVersion }: { quotaVersion: number }) {
  const [plans, setPlans] = useState<BillingPlan[]>([])
  const [current, setCurrent] = useState<OrganizationSubscription | null>(null)
  const [planCode, setPlanCode] = useState('')
  const [busy, setBusy] = useState(true)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [forbidden, setForbidden] = useState(false)
  const extensionKey = useRef<string | null>(null)

  useEffect(() => {
    let active = true
    Promise.all([listBillingPlans(), getOrganizationSubscription()])
      .then(([available, subscription]) => {
        if (!active) return
        setPlans(available)
        setCurrent(subscription)
        setPlanCode(available.find(plan => plan.code.trim().toUpperCase() === subscription?.planCode)?.code
          ?? available[0]?.code ?? '')
        setForbidden(false)
      })
      .catch(reason => {
        if (!active) return
        if (reason instanceof HttpRequestError && reason.status === 403) setForbidden(true)
        else setError('No se pudo cargar la suscripción.')
      })
      .finally(() => { if (active) setBusy(false) })
    return () => { active = false }
  }, [quotaVersion])

  async function save() {
    setBusy(true); setError(''); setMessage('')
    try { const updated = await changeOrganizationPlan(planCode); setCurrent(updated); setMessage('Plan actualizado.') }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'No se pudo cambiar el plan.') }
    finally { setBusy(false) }
  }

  async function extend() {
    setBusy(true); setError(''); setMessage('')
    const key = extensionKey.current ?? crypto.randomUUID()
    extensionKey.current = key
    try {
      const result = await extendOrganizationQuota(key)
      extensionKey.current = null
      setMessage(`Ampliación de ${result.added} facturas registrada para ${result.period.slice(0, 7)}.`)
    } catch (reason) {
      const code = reason instanceof Error ? reason.message : ''
      setError(code === 'monthly_quota_not_exhausted'
        ? 'Todavía queda cuota en el periodo actual.'
        : code === 'subscription_required' ? 'Asigna un plan antes de ampliar la cuota.'
          : 'No se pudo confirmar la ampliación. Puedes volver a intentarlo.')
    }
    try { setCurrent(await getOrganizationSubscription()) }
    catch { setError('No se pudo actualizar la cuota mostrada.') }
    finally { setBusy(false) }
  }

  if (forbidden) return null

  return <section className="customer-management">
    <div className="customer-heading"><div><p className="eyebrow">CONFIGURACIÓN</p><h2>Suscripción y límite mensual</h2></div></div>
    {current && <p className="muted">Plan actual: {current.planName}. En {current.quota.period.slice(0, 7)} se han emitido {current.quota.used} de {current.quota.limit} facturas.</p>}
    {current && current.quota.used >= current.quota.limit &&
      <button type="button" className="button" onClick={() => void extend()} disabled={busy}>Ampliar cuota en 50 facturas</button>}
    {!current && !busy && !error && <p className="muted">La empresa todavía no tiene un plan asignado.</p>}
    {plans.length > 0 && <><label>Plan de demostración<select value={planCode} onChange={e => setPlanCode(e.target.value)}>{plans.map(plan => <option key={plan.code} value={plan.code}>{plan.name} · {plan.monthlyInvoiceLimit} facturas/mes</option>)}</select></label><button type="button" className="button" onClick={() => void save()} disabled={busy || !planCode}>{busy ? 'Guardando…' : 'Asignar/cambiar plan'}</button></>}
    {error && <p role="alert" className="error-message">{error}</p>}{message && <p role="status">{message}</p>}
  </section>
}
