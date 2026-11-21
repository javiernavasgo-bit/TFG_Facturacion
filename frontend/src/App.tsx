import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import {
  confirmPasswordRecovery,
  createCustomer,
  createProduct,
  listProducts,
  getCurrentUser,
  listCustomers,
  login,
  logout,
  registerAccount,
  requestPasswordRecovery,
  updateCustomer,
  updateCustomerStatus,
  updateProduct,
} from './services/api'
import type { CurrentUser, Customer, CustomerInput, Product, ProductInput, RegisterAccount } from './services/api'
import { FiscalSettingsManagement } from './components/FiscalSettingsManagement'
import { InvoiceSeriesManagement } from './components/InvoiceSeriesManagement'
import { InvoiceWorkspace } from './components/InvoiceWorkspace'
import { OrganizationProfileManagement } from './components/OrganizationProfileManagement'
import { SubscriptionManagement } from './components/SubscriptionManagement'
import { DetailScreen, HistoryScreen, ImportScreen } from './components/ImportManagement'
import { DemoControlPanel } from './components/DemoControlPanel'
import './App.css'

type View = 'login' | 'register' | 'recovery'
type WorkspaceView = 'workspace' | 'drafts' | 'issued' | 'import' | 'history' | 'detail'
const initialWorkspaceView = __DEMO_MODE__ ? 'import' : 'workspace'

const emptyRegistration: RegisterAccount = {
  email: '', password: '', businessName: '', taxId: '', fiscalAddress: '',
  postalCode: '', city: '', province: '', countryCode: 'ES',
  organizationEmail: '', phone: '',
}

const emptyCustomer: CustomerInput = {
  code: '', name: '', taxId: '', fiscalAddress: '', postalCode: '', city: '',
  province: '', countryCode: '', email: '', phone: '',
}

function toCustomerInput(customer: Customer): CustomerInput {
  return {
    code: customer.code, name: customer.name, taxId: customer.taxId,
    fiscalAddress: customer.fiscalAddress, postalCode: customer.postalCode,
    city: customer.city, province: customer.province, countryCode: customer.countryCode,
    email: customer.email, phone: customer.phone,
  }
}

const emptyProduct: ProductInput = { code: '', description: '', isEnabled: true }

function ProductManagement() {
  const [products, setProducts] = useState<Product[]>([])
  const [selected, setSelected] = useState<Product | null>(null)
  const [form, setForm] = useState<ProductInput>(emptyProduct)
  const [editing, setEditing] = useState(false)
  const [busy, setBusy] = useState(true)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  async function refresh() {
    setBusy(true)
    try {
      setProducts(await listProducts())
      setError('')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudieron cargar los productos.')
    } finally {
      setBusy(false)
    }
  }

  useEffect(() => {
    let active = true
    listProducts().then(items => { if (active) setProducts(items) })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'No se pudieron cargar los productos.') })
      .finally(() => { if (active) setBusy(false) })
    return () => { active = false }
  }, [])

  async function saveProduct(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError('')
    setMessage('')
    try {
      const saved = selected ? await updateProduct(selected.id, form) : await createProduct(form)
      await refresh()
      setSelected(saved)
      setForm({ ...saved })
      setEditing(false)
      setMessage('Producto guardado.')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo guardar el producto.')
      setBusy(false)
    }
  }

  async function toggleEnabled(product: Product) {
    setBusy(true)
    setError('')
    try {
      const updated = await updateProduct(product.id, { ...product, isEnabled: !product.isEnabled })
      setSelected(updated)
      setForm({ ...updated })
      await refresh()
      setMessage(updated.isEnabled ? 'Producto activado.' : 'Producto desactivado.')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo cambiar el estado del producto.')
      setBusy(false)
    }
  }

  return <section className="customer-management">
    <div className="customer-heading"><div><p className="eyebrow">DATOS MAESTROS</p><h2>Productos y conceptos</h2></div><button type="button" className="button secondary" onClick={() => { setSelected(null); setForm(emptyProduct); setEditing(true); setMessage('') }}>Nuevo producto</button></div>
    {busy && <p className="muted">Cargando…</p>}
    {!busy && products.length === 0 && <p className="muted">Todavía no hay productos.</p>}
    {products.length > 0 && <div className="customer-list" aria-label="Productos">
      {products.map(product => <button type="button" key={product.id} className={selected?.id === product.id ? 'customer-row selected' : 'customer-row'} onClick={() => { setSelected(product); setForm({ ...product }); setEditing(false) }}>
        <strong>{product.description}</strong><span>{product.code} · {product.isEnabled ? 'Habilitado' : 'Deshabilitado'}</span>
      </button>)}
    </div>}
    {selected && !editing && <div className="customer-detail"><h3>{selected.description}</h3><p><strong>Código:</strong> {selected.code}</p><p><strong>Estado:</strong> {selected.isEnabled ? 'Habilitado' : 'Deshabilitado'}</p>
      <button type="button" className="button secondary" onClick={() => setEditing(true)}>Editar</button>{' '}
      <button type="button" className="button secondary" disabled={busy} onClick={() => toggleEnabled(selected)}>{selected.isEnabled ? 'Desactivar' : 'Activar'}</button>
    </div>}
    {editing && <form onSubmit={saveProduct} className="customer-form"><h3>{selected ? 'Editar producto' : 'Nuevo producto'}</h3><div className="form-grid">
      <label>Código<input required maxLength={40} value={form.code} onChange={e => setForm({ ...form, code: e.target.value })} /></label>
      <label className="wide">Descripción<input required maxLength={250} value={form.description} onChange={e => setForm({ ...form, description: e.target.value })} /></label>
      <label className="wide"><input type="checkbox" checked={form.isEnabled} onChange={e => setForm({ ...form, isEnabled: e.target.checked })} /> Habilitado para nuevas operaciones</label>
    </div><div className="customer-actions"><button className="button" disabled={busy}>{busy ? 'Guardando…' : 'Guardar producto'}</button><button type="button" className="button secondary" onClick={() => setEditing(false)}>Cancelar</button></div></form>}
    {error && <p className="error" role="alert">{error}</p>}{message && <p className="notice" role="status">{message}</p>}
  </section>
}

function CustomerManagement() {
  const [customers, setCustomers] = useState<Customer[]>([])
  const [selected, setSelected] = useState<Customer | null>(null)
  const [form, setForm] = useState<CustomerInput>(emptyCustomer)
  const [editing, setEditing] = useState(false)
  const [busy, setBusy] = useState(true)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  async function refresh() {
    setBusy(true)
    try {
      setCustomers(await listCustomers())
      setError('')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudieron cargar los clientes.')
    } finally {
      setBusy(false)
    }
  }

  useEffect(() => {
    let active = true
    listCustomers().then(items => {
      if (active) setCustomers(items)
    }).catch(reason => {
      if (active) setError(reason instanceof Error ? reason.message : 'No se pudieron cargar los clientes.')
    }).finally(() => {
      if (active) setBusy(false)
    })
    return () => { active = false }
  }, [])

  function startCreate() {
    setSelected(null)
    setForm(emptyCustomer)
    setEditing(true)
    setMessage('')
  }

  function startEdit(customer: Customer) {
    setSelected(customer)
    setForm(toCustomerInput(customer))
    setEditing(true)
    setMessage('')
  }

  async function saveCustomer(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError('')
    setMessage('')
    try {
      const saved = selected
        ? await updateCustomer(selected.id, form)
        : await createCustomer(form)
      await refresh()
      setSelected(saved)
      setForm(toCustomerInput(saved))
      setEditing(false)
      setMessage('Cliente guardado.')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo guardar el cliente.')
      setBusy(false)
    }
  }

  async function changeCustomerStatus(customer: Customer) {
    setBusy(true)
    setError('')
    setMessage('')
    try {
      const updated = await updateCustomerStatus(customer.id, !customer.isActive)
      setCustomers(items => items.map(item => item.id === updated.id ? updated : item))
      setSelected(current => current?.id === updated.id ? updated : current)
      setMessage(updated.isActive ? 'Cliente reactivado.' : 'Cliente desactivado. Sus facturas y datos históricos se conservan.')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo cambiar el estado del cliente.')
    } finally {
      setBusy(false)
    }
  }

  return <section className="customer-management">
    <div className="customer-heading"><div><p className="eyebrow">DATOS MAESTROS</p><h2>Clientes</h2></div><button type="button" className="button secondary" onClick={startCreate}>Nuevo cliente</button></div>
    {busy && <p className="muted">Cargando…</p>}
    {!busy && customers.length === 0 && <p className="muted">Todavía no hay clientes.</p>}
    {customers.length > 0 && <div className="customer-list" aria-label="Clientes">
      {customers.map(customer => <button type="button" key={customer.id} className={selected?.id === customer.id ? 'customer-row selected' : 'customer-row'} onClick={() => { setSelected(customer); setForm({ ...customer }); setEditing(false) }}>
        <strong>{customer.name}<span className={`customer-state ${customer.isActive ? 'active' : 'inactive'}`}>{customer.isActive ? 'Activo' : 'Inactivo'}</span></strong><span>{customer.code} · {customer.taxId}</span>
      </button>)}
    </div>}
    {selected && !editing && <div className="customer-detail"><h3>{selected.name}</h3><p><strong>Código:</strong> {selected.code}</p><p><strong>NIF:</strong> {selected.taxId}</p>
      <p><strong>Estado:</strong> {selected.isActive ? 'Activo' : 'Inactivo'}</p>
      {selected.fiscalAddress && <p><strong>Dirección:</strong> {[selected.fiscalAddress, selected.postalCode, selected.city, selected.province, selected.countryCode].filter(Boolean).join(', ')}</p>}
      {selected.email && <p><strong>Correo:</strong> {selected.email}</p>}{selected.phone && <p><strong>Teléfono:</strong> {selected.phone}</p>}
      <div className="customer-actions"><button type="button" className="button secondary" disabled={busy} onClick={() => startEdit(selected)}>Editar</button>
        <button type="button" className={selected.isActive ? 'button secondary' : 'button'} disabled={busy} onClick={() => void changeCustomerStatus(selected)}>{selected.isActive ? 'Desactivar cliente' : 'Reactivar cliente'}</button></div>
    </div>}
    {editing && <form onSubmit={saveCustomer} className="customer-form"><h3>{selected ? 'Editar cliente' : 'Nuevo cliente'}</h3><div className="form-grid">
      <label>Código<input required maxLength={40} value={form.code} onChange={e => setForm({ ...form, code: e.target.value })} /></label>
      <label>Nombre o razón social<input required maxLength={200} value={form.name} onChange={e => setForm({ ...form, name: e.target.value })} /></label>
      <label>NIF<input required maxLength={50} value={form.taxId} onChange={e => setForm({ ...form, taxId: e.target.value })} /></label>
      <label>Correo de contacto<input type="email" maxLength={254} value={form.email ?? ''} onChange={e => setForm({ ...form, email: e.target.value })} /></label>
      <label className="wide">Dirección fiscal<input maxLength={250} value={form.fiscalAddress ?? ''} onChange={e => setForm({ ...form, fiscalAddress: e.target.value })} /></label>
      <label>Código postal<input maxLength={20} value={form.postalCode ?? ''} onChange={e => setForm({ ...form, postalCode: e.target.value })} /></label>
      <label>Localidad<input maxLength={100} value={form.city ?? ''} onChange={e => setForm({ ...form, city: e.target.value })} /></label>
      <label>Provincia<input maxLength={100} value={form.province ?? ''} onChange={e => setForm({ ...form, province: e.target.value })} /></label>
      <label>País (código ISO de 2 letras)<input minLength={2} maxLength={2} value={form.countryCode ?? ''} onChange={e => setForm({ ...form, countryCode: e.target.value.toUpperCase() })} /></label>
      <label>Teléfono<input type="tel" maxLength={30} value={form.phone ?? ''} onChange={e => setForm({ ...form, phone: e.target.value })} /></label>
    </div><div className="customer-actions"><button className="button" disabled={busy}>{busy ? 'Guardando…' : 'Guardar cliente'}</button><button type="button" className="button secondary" onClick={() => setEditing(false)}>Cancelar</button></div></form>}
    {error && <p className="error" role="alert">{error}</p>}{message && <p className="notice" role="status">{message}</p>}
  </section>
}

function App() {
  const [user, setUser] = useState<CurrentUser | null>(null)
  const [view, setView] = useState<View>('login')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [registration, setRegistration] = useState(emptyRegistration)
  const [resetToken, setResetToken] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [workspaceView, setViewInWorkspace] = useState<WorkspaceView>(initialWorkspaceView)
  const [visitedViews, setVisitedViews] = useState<WorkspaceView[]>([initialWorkspaceView])
  const [invoiceView, setInvoiceView] = useState<'drafts' | 'issued'>('drafts')
  const [fiscalRevision, setFiscalRevision] = useState(0)
  const [selectedImportId, setSelectedImportId] = useState('')
  const [historyReloadKey, setHistoryReloadKey] = useState(0)
  const [quotaVersion, setQuotaVersion] = useState(0)

  useEffect(() => {
    getCurrentUser().then(setUser).catch(() => setUser(null))
  }, [])

  function setWorkspaceView(next: WorkspaceView) {
    setViewInWorkspace(next)
    setVisitedViews(current => current.includes(next) ? current : [...current, next])
    if (next === 'drafts' || next === 'issued') setInvoiceView(next)
  }

  function start(viewToShow: View) {
    if (viewToShow !== view) {
      setPassword('')
      setRegistration(current => ({ ...current, password: '' }))
      setResetToken('')
      setNewPassword('')
    }
    setView(viewToShow)
    setMessage('')
    setError('')
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>, action: () => Promise<void>) {
    event.preventDefault()
    setBusy(true)
    setError('')
    setMessage('')
    try {
      await action()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo completar la operación.')
    } finally {
      setBusy(false)
    }
  }

  async function handleLogin(event: FormEvent<HTMLFormElement>) {
    await handleSubmit(event, async () => {
      await login(email, password)
      setUser(await getCurrentUser())
      setWorkspaceView('workspace')
      setPassword('')
    })
  }

  async function handleRegistration(event: FormEvent<HTMLFormElement>) {
    await handleSubmit(event, async () => {
      setUser(await registerAccount(registration))
      setWorkspaceView('workspace')
      setRegistration(emptyRegistration)
    })
  }

  async function handleRecovery(event: FormEvent<HTMLFormElement>) {
    await handleSubmit(event, async () => {
      const result = await requestPasswordRecovery(email)
      setMessage(result.message)
      setResetToken(result.developmentResetToken ?? '')
    })
  }

  async function handleReset(event: FormEvent<HTMLFormElement>) {
    await handleSubmit(event, async () => {
      await confirmPasswordRecovery(email, resetToken, newPassword)
      setMessage('Contraseña actualizada. Ya puedes iniciar sesión.')
      setPassword('')
      setResetToken('')
      setNewPassword('')
      setView('login')
    })
  }

  async function handleLogout() {
    setBusy(true)
    setError('')
    try {
      await logout()
      setUser(null)
      setViewInWorkspace('workspace')
      setVisitedViews(['workspace'])
      setInvoiceView('drafts')
      setFiscalRevision(0)
      setSelectedImportId('')
      setPassword('')
      setRegistration(emptyRegistration)
      setResetToken('')
      setNewPassword('')
      setMessage('Sesión cerrada.')
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'No se pudo cerrar la sesión.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <main className="page-shell">
      <header className="brand"><span className="brand-mark">TF</span><span>Factura Clara</span></header>
      <section className="hero">
        <p className="eyebrow">GESTIÓN PARA TU NEGOCIO</p>
        <h1>Facturar con claridad.<br /><span>Crecer con confianza.</span></h1>
        <p className="intro">Un espacio sencillo para organizar la facturación de tu empresa.</p>
      </section>

      <section className={user ? 'panel app-panel' : 'panel'} aria-live="polite">
        {user ? (
          <div className="account-view">
            <p className="eyebrow">SESIÓN ACTIVA</p>
            <h2>Hola, {user.userName}</h2>
            {__DEMO_MODE__ && <DemoControlPanel />}
            <nav className="workspace-nav" aria-label="Navegación principal">
              <button type="button" className={workspaceView === 'workspace' ? 'workspace-link active' : 'workspace-link'} onClick={() => setWorkspaceView('workspace')}>Mi espacio</button>
              <button type="button" className={workspaceView === 'drafts' ? 'workspace-link active' : 'workspace-link'} onClick={() => setWorkspaceView('drafts')}>Borradores</button>
              <button type="button" className={workspaceView === 'issued' ? 'workspace-link active' : 'workspace-link'} onClick={() => setWorkspaceView('issued')}>Facturas emitidas</button>
              <button type="button" className={workspaceView === 'import' ? 'workspace-link active' : 'workspace-link'} onClick={() => setWorkspaceView('import')}>Importar facturas</button>
              <button type="button" className={workspaceView === 'history' || workspaceView === 'detail' ? 'workspace-link active' : 'workspace-link'} onClick={() => setWorkspaceView('history')}>Historial</button>
            </nav>
            {visitedViews.includes('workspace') && <div hidden={workspaceView !== 'workspace'}>
              <p className="muted">Administra los datos de facturación de tu empresa.</p>
              <OrganizationProfileManagement />
              <CustomerManagement />
              <ProductManagement />
              <FiscalSettingsManagement visible={workspaceView === 'workspace'}
                onVersionSaved={() => setFiscalRevision(value => value + 1)} />
              <InvoiceSeriesManagement />
              <SubscriptionManagement quotaVersion={quotaVersion} />
            </div>}
            {(visitedViews.includes('drafts') || visitedViews.includes('issued')) && <div hidden={workspaceView !== invoiceView}>
              <InvoiceWorkspace section={invoiceView} visible={workspaceView === invoiceView} fiscalRevision={fiscalRevision}
                onNavigate={setWorkspaceView} onQuotaChanged={() => setQuotaVersion(value => value + 1)} />
            </div>}
            {visitedViews.includes('import') && <div hidden={workspaceView !== 'import'}><ImportScreen
              visible={workspaceView === 'import'} fiscalRevision={fiscalRevision}
              onImported={() => setHistoryReloadKey(current => current + 1)}
              onOpenHistory={() => setWorkspaceView('history')}
              onOpenDetail={id => { setSelectedImportId(id); setWorkspaceView('detail') }} /></div>}
            {workspaceView === 'history' && <HistoryScreen
              refreshKey={historyReloadKey}
              onImport={() => setWorkspaceView('import')}
              onOpenDetail={id => { setSelectedImportId(id); setWorkspaceView('detail') }} />}
            {workspaceView === 'detail' && selectedImportId && <DetailScreen
              id={selectedImportId}
              onBack={() => setWorkspaceView('history')} />}
            <button type="button" className="button secondary" onClick={handleLogout} disabled={busy}>Cerrar sesión</button>
          </div>
        ) : (
          <>
            <nav className="tabs" aria-label="Acceso a la cuenta">
              <button className={view === 'login' ? 'tab active' : 'tab'} onClick={() => start('login')}>Iniciar sesión</button>
              <button className={view === 'register' ? 'tab active' : 'tab'} onClick={() => start('register')}>Crear cuenta</button>
              <button className={view === 'recovery' ? 'tab active' : 'tab'} onClick={() => start('recovery')}>Recuperar acceso</button>
            </nav>

            {view === 'login' && <form onSubmit={handleLogin}>
              <h2>Bienvenido</h2><p className="muted">Accede a tu cuenta para continuar.</p>
              <label>Correo electrónico<input type="email" autoComplete="email" required value={email} onChange={e => setEmail(e.target.value)} /></label>
              <label>Contraseña<input type="password" autoComplete="current-password" required value={password} onChange={e => setPassword(e.target.value)} /></label>
              <button className="button" disabled={busy}>{busy ? 'Un momento…' : 'Iniciar sesión'}</button>
            </form>}

            {view === 'register' && <form onSubmit={handleRegistration}>
              <h2>Crea tu espacio</h2><p className="muted">La primera cuenta será administradora de la empresa.</p>
              <div className="form-grid">
                <label>Nombre de la empresa<input required maxLength={200} value={registration.businessName} onChange={e => setRegistration({ ...registration, businessName: e.target.value })} /></label>
                <label>NIF / identificador fiscal<input required maxLength={20} value={registration.taxId} onChange={e => setRegistration({ ...registration, taxId: e.target.value })} /></label>
                <label>Correo de acceso<input type="email" autoComplete="email" required value={registration.email} onChange={e => setRegistration({ ...registration, email: e.target.value })} /></label>
                <label>Contraseña<input type="password" autoComplete="new-password" required value={registration.password} onChange={e => setRegistration({ ...registration, password: e.target.value })} /></label>
                <label className="wide">Dirección fiscal<input required maxLength={250} value={registration.fiscalAddress} onChange={e => setRegistration({ ...registration, fiscalAddress: e.target.value })} /></label>
                <label>Código postal<input required maxLength={10} value={registration.postalCode} onChange={e => setRegistration({ ...registration, postalCode: e.target.value })} /></label>
                <label>Localidad<input required maxLength={100} value={registration.city} onChange={e => setRegistration({ ...registration, city: e.target.value })} /></label>
                <label>Provincia<input maxLength={100} value={registration.province} onChange={e => setRegistration({ ...registration, province: e.target.value })} /></label>
                <label>País (ISO 3166-1 alpha-2)<input required minLength={2} maxLength={2} value={registration.countryCode} onChange={e => setRegistration({ ...registration, countryCode: e.target.value.toUpperCase() })} /></label>
                <label>Correo de empresa (opcional)<input type="email" value={registration.organizationEmail} onChange={e => setRegistration({ ...registration, organizationEmail: e.target.value })} /></label>
                <label>Teléfono (opcional)<input type="tel" maxLength={30} value={registration.phone} onChange={e => setRegistration({ ...registration, phone: e.target.value })} /></label>
              </div>
              <button className="button" disabled={busy}>{busy ? 'Creando cuenta…' : 'Crear cuenta y empresa'}</button>
            </form>}

            {view === 'recovery' && <>
              <form onSubmit={handleRecovery}>
                <h2>Recupera tu acceso</h2><p className="muted">En la demostración local se mostrará un token para cambiar la contraseña.</p>
                <label>Correo electrónico<input type="email" autoComplete="email" required value={email} onChange={e => setEmail(e.target.value)} /></label>
                <button className="button" disabled={busy}>Preparar recuperación local</button>
              </form>
              {resetToken && <form className="reset-form" onSubmit={handleReset}>
                <label>Token de recuperación<input required value={resetToken} onChange={e => setResetToken(e.target.value)} /></label>
                <label>Nueva contraseña<input type="password" autoComplete="new-password" required value={newPassword} onChange={e => setNewPassword(e.target.value)} /></label>
                <button className="button" disabled={busy}>Guardar contraseña nueva</button>
              </form>}
            </>}
          </>
        )}
        {message && <p className="notice" role="status">{message}</p>}
        {error && <p className="error" role="alert">{error}</p>}
      </section>
      <footer>Prototipo académico · Aplicación en desarrollo</footer>
    </main>
  )
}

export default App
