import { useEffect, useState } from 'react'

interface DemoState {
  activeScenario: string
  scenarios: Array<{ id: string; label: string }>
}

const demoPanelCss = `
.demo-panel { margin: 14px 0 20px; padding: 12px 14px; border: 1px solid #c9ded1; border-radius: 10px; color: #21483c; background: #f2faf4; font-size: 12px; }
.demo-panel-heading { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 8px; }
.demo-panel-heading span, .demo-panel-note { color: #58726a; }
.demo-panel-controls { display: flex; align-items: end; flex-wrap: wrap; gap: 10px; margin-top: 8px; }
.demo-panel-controls label { min-width: min(280px, 100%); margin: 0; }
.demo-panel-controls select { width: 100%; min-height: 36px; box-sizing: border-box; padding: 7px 9px; border: 1px solid #d4e0d8; border-radius: 7px; background: #fff; color: #18333b; font: inherit; }
.demo-panel-controls .button { min-height: 36px; margin: 0; }
.demo-panel-controls .link-button { padding: 8px 3px; }
.demo-panel-note { margin: 8px 0 0; font-size: 11px; }
`

function DemoPanelStyles() {
  return <style>{demoPanelCss}</style>
}

export function DemoControlPanel() {
  const [state, setState] = useState<DemoState | null>(null)
  const [selected, setSelected] = useState('success')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true
    fetch('/__mock/state', { credentials: 'same-origin' })
      .then(response => {
        if (!response.ok) throw new Error('No se pudo consultar el estado de la demo.')
        return response.json() as Promise<DemoState>
      })
      .then(value => {
        if (active) { setState(value); setSelected(value.activeScenario) }
      })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'No se pudo consultar la demo.') })
    return () => { active = false }
  }, [])

  async function applyScenario(scenario: string) {
    setBusy(true)
    setError('')
    try {
      const response = await fetch('/__mock/scenario', {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ scenario }),
      })
      if (!response.ok) throw new Error('No se pudo cambiar el escenario de demostración.')
      window.location.reload()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo cambiar el escenario.')
      setBusy(false)
    }
  }

  if (!state) return <><DemoPanelStyles /><aside className="demo-panel" aria-label="Panel de demostración">
    <strong>Modo demostración · datos ficticios</strong>
    {error && <span role="alert">{error}</span>}
  </aside></>

  const activeLabel = state.scenarios.find(item => item.id === state.activeScenario)?.label ?? state.activeScenario

  return <><DemoPanelStyles /><aside className="demo-panel" aria-label="Panel de demostración">
    <div className="demo-panel-heading"><strong>Modo demostración · datos ficticios</strong><span>Activo: {activeLabel}</span></div>
    <div className="demo-panel-controls">
      <label htmlFor="demo-scenario">Escenario
        <select id="demo-scenario" value={selected} onChange={event => setSelected(event.target.value)} disabled={busy}>
          {state.scenarios.map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
        </select>
      </label>
      <button type="button" className="button secondary" onClick={() => applyScenario(selected)} disabled={busy || selected === state.activeScenario}>
        {busy ? 'Aplicando…' : 'Aplicar escenario'}
      </button>
      <button type="button" className="link-button" onClick={() => applyScenario('success')} disabled={busy || state.activeScenario === 'success'}>
        Restaurar escenario inicial
      </button>
    </div>
    {error && <p className="error" role="alert">{error}</p>}
    <p className="demo-panel-note">Usuario ficticio con membresía activa y permiso ImportInvoices. Ninguna llamada del modo mock llega al backend.</p>
  </aside></>
}
