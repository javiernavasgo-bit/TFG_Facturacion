export interface CurrentUser {
  id: string
  userName: string
  email: string | null
}

export interface RegisterAccount {
  email: string
  password: string
  businessName: string
  taxId: string
  fiscalAddress: string
  postalCode: string
  city: string
  province: string
  countryCode: string
  organizationEmail: string
  phone: string
}

export interface Customer {
  id: string
  code: string
  name: string
  taxId: string
  fiscalAddress: string | null
  postalCode: string | null
  city: string | null
  province: string | null
  countryCode: string | null
  email: string | null
  phone: string | null
  isActive: boolean
}

export type CustomerInput = Omit<Customer, 'id' | 'isActive'>

export interface Product {
  id: string
  code: string
  description: string
  isEnabled: boolean
}

export type ProductInput = Omit<Product, 'id'>

export interface VatRule {
  id?: string
  code: string
  description: string
  ratePercent: number
  isEnabled: boolean
}

export interface ExemptionReason {
  id?: string
  code: string
  description: string
  isEnabled: boolean
}

export interface WithholdingRule {
  id?: string
  code: string
  description: string
  ratePercent: number
  applicationBaseCode: string
  isEnabled: boolean
}

export interface BillingRuleVersion {
  id: string
  versionNumber: number
  effectiveFrom: string | null
  effectiveTo: string | null
  createdAt: string
  isLocked: boolean
  vatRules: VatRule[]
  exemptionReasons: ExemptionReason[]
  withholdingRules: WithholdingRule[]
}

export type BillingRuleVersionInput = Omit<BillingRuleVersion, 'id' | 'versionNumber' | 'createdAt' | 'isLocked'>

export interface ImportBillingRuleVersionOption {
  billingRuleVersionId: string
  versionNumber: number
  isLocked: boolean
  effectiveFrom: string | null
  effectiveTo: string | null
}

export interface ImportOperationIssue {
  operationId: string
  status: string
  code: string | null
  message: string | null
  sourceRows: number[]
}

export interface ImportBatchResponse {
  importBatchId: string
  status: string
  isComplete: boolean
  totalOperations: number
  processedCount: number
  rejectedCount: number
  duplicateCount: number
  failedCount: number
  errorCode: string | null
  messages: string[]
  issues: ImportOperationIssue[]
}

export interface ImportHistoryItem {
  id: string
  fileName: string
  receivedAt: string
  completedAt: string | null
  status: string
  initiatedBy: string | null
  totalOperations: number
  processedCount: number
  emittedCount: number
  rejectedCount: number
  duplicateCount: number
  failedCount: number
}

export interface ImportHistoryPage {
  items: ImportHistoryItem[]
  page: number
  pageSize: number
  totalCount: number
  totalPages: number
}

export interface ImportErrorDetail {
  code: string
  message: string
  rowNumber: number | null
  field: string | null
}

export interface ImportResultHistoryItem {
  id: string
  operationId: string
  status: string
  invoiceId: string | null
  errorCodes: string[]
  messages: string[]
  affectedFields: string[] | null
  errorDetails?: ImportErrorDetail[] | null
  sourceRows: number[]
}

export interface ImportHistoryDetail extends ImportHistoryItem {
  draftCreatedCount: number
  errorCode: string | null
  errorMessage: string | null
  results: ImportResultHistoryItem[]
}

export interface InvoiceSeries {
  id: string
  code: string
  fiscalYear: number | null
  documentType: number | null
  initialNumber: number
  nextNumber: number
  hasReservedNumbers: boolean
}

export interface InvoiceLineInput {
  productId?: string | null; description: string; quantity: number; unitPrice: number;
  discountPercent?: number | null; discountAmount?: number | null; vatRuleId: string;
  exemptionReasonId?: string | null; withholdingRuleId?: string | null
}
export interface InvoiceDraftInput {
  customerId: string; billingRuleVersionId: string; invoiceDate: string;
  globalDiscountAmount?: number | null; lines: InvoiceLineInput[]
}
export interface InvoiceSummary {
  id: string; invoiceDate: string; status: number; documentType: number; relatedInvoiceId: string | null;
  isCancelled: boolean; customerName: string; totalAmount: number; updatedAt: string
}
export interface InvoiceDraft extends InvoiceSummary {
  customerId: string; billingRuleVersionId: string; requestedGlobalDiscountAmount: number | null;
  issuerBusinessName: string; issuerTaxId: string; issuerFiscalAddress: string; issuerPostalCode: string;
  issuerCity: string; issuerProvince: string | null; issuerCountryCode: string; issuerEmail: string | null; issuerPhone: string | null;
  customerCodeSnapshot: string; customerTaxIdSnapshot: string; customerFiscalAddressSnapshot: string | null;
  customerPostalCodeSnapshot: string | null; customerCitySnapshot: string | null; customerProvinceSnapshot: string | null;
  customerCountryCodeSnapshot: string | null; customerEmailSnapshot: string | null; customerPhoneSnapshot: string | null;
  grossAmount: number; lineDiscountAmount: number; netBeforeGlobalDiscount: number; globalDiscountAmount: number;
  taxableBase: number; vatAmount: number; withholdingAmount: number; amountPayable: number;
  issuedAt: string | null; seriesCodeSnapshot: string | null; seriesFiscalYear: number | null;
  documentTypeSnapshot: string | null; number: number | null; formattedNumber: string | null;
  documentType: number; relatedInvoiceId: string | null; isCancelled: boolean;
  relations: Array<{ id: string; relationType: number; originalInvoiceId: string; correctiveInvoiceId: string | null; createdAt: string }>;
  lines: Array<InvoiceLineInput & { id: string; grossAmount: number; lineDiscountAmount: number; netAmount: number; vatRuleCodeSnapshot: string; vatRatePercentSnapshot: number; isExempt: boolean; discountType: number | null; discountValue: number | null; exemptionReasonCodeSnapshot: string | null; withholdingRuleCodeSnapshot: string | null }>
  taxBreakdowns: Array<{ vatRuleCodeSnapshot: string; vatRatePercentSnapshot: number; isExempt: boolean; exemptionReasonCodeSnapshot: string | null; baseBeforeGlobalDiscount: number; globalDiscountAllocated: number; taxableBase: number; vatAmount: number }>
  withholdingBreakdowns: Array<{ ruleCodeSnapshot: string; ruleDescriptionSnapshot: string; ruleVersionNumberSnapshot: number; applicationBaseCodeSnapshot: string; baseAmount: number; ratePercent: number; withholdingAmount: number }>
}

export interface BillingPlan { code: string; name: string; monthlyInvoiceLimit: number }
export interface OrganizationSubscription {
  id: string; planCode: string; planName: string; monthlyInvoiceLimit: number
  firstMonthInvoiceLimit: number | null; startedAt: string; endedAt: string | null
  quota: { period: string; used: number; limit: number }
}

interface AntiforgeryTokenResponse {
  requestToken: string
}

interface ApiError {
  title?: string
  detail?: string
  error?: string
  errors?: Record<string, string[]>
}

export class HttpRequestError extends Error {
  readonly status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

export interface OrganizationContact {
  fiscalAddress: string
  postalCode: string
  city: string
  province: string | null
  countryCode: string
  phone: string | null
  email: string | null
}

export interface OrganizationProfile extends OrganizationContact {
  businessName: string
  taxId: string
}

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const response = await fetch(url, { ...init, credentials: 'same-origin' })
  if (!response.ok) {
    throw new HttpRequestError(response.status, await getErrorMessage(response))
  }

  if (response.status === 204) return undefined as T
  return response.json() as Promise<T>
}

async function getErrorMessage(response: Response): Promise<string> {
  try {
    const body = (await response.json()) as ApiError
    const validationMessage = body.errors
      ? Object.values(body.errors).flat().join(' ')
      : undefined
    return validationMessage || body.detail || body.error || body.title || `Error ${response.status}`
  } catch {
    return `Error ${response.status}`
  }
}

async function post<T>(url: string, body: unknown): Promise<T> {
  return requestWithAntiforgery<T>(url, 'POST', body)
}

async function requestWithAntiforgery<T>(url: string, method: 'POST' | 'PUT' | 'PATCH', body: unknown): Promise<T> {
  const token = await request<AntiforgeryTokenResponse>('/api/account/antiforgery')
  return request<T>(url, {
    method,
    headers: {
      'Content-Type': 'application/json',
      'X-CSRF-TOKEN': token.requestToken,
    },
    body: JSON.stringify(body),
  })
}

export function listCustomers(): Promise<Customer[]> {
  return request('/api/customers')
}

export function getCustomer(id: string): Promise<Customer> {
  return request(`/api/customers/${id}`)
}

export function createCustomer(customer: CustomerInput): Promise<Customer> {
  return post('/api/customers', customer)
}

export function updateCustomer(id: string, customer: CustomerInput): Promise<Customer> {
  return requestWithAntiforgery(`/api/customers/${id}`, 'PUT', customer)
}

export function updateCustomerStatus(id: string, isActive: boolean): Promise<Customer> {
  return requestWithAntiforgery(`/api/customers/${id}/status`, 'PATCH', { isActive })
}

export function listProducts(): Promise<Product[]> {
  return request('/api/products')
}

export function getProduct(id: string): Promise<Product> {
  return request(`/api/products/${id}`)
}

export function createProduct(product: ProductInput): Promise<Product> {
  return post('/api/products', product)
}

export function updateProduct(id: string, product: ProductInput): Promise<Product> {
  return requestWithAntiforgery(`/api/products/${id}`, 'PUT', product)
}

export function listBillingRuleVersions(): Promise<BillingRuleVersion[]> {
  return request('/api/fiscal/rule-versions')
}

function importHttpErrorMessage(status: number): string {
  if (status === 401) return 'Tu sesión ya no está activa. Inicia sesión de nuevo.'
  if (status === 403) return 'No tienes permiso para consultar o iniciar importaciones.'
  if (status === 404) return 'No se encontró esta importación.'
  if (status === 413) return 'El archivo supera uno de los límites admitidos.'
  if (status === 415) return 'El formato del archivo no está admitido.'
  if (status === 400) return 'La solicitud de importación no tiene un formato válido.'
  return 'No se pudo completar la solicitud de importación. Inténtalo de nuevo.'
}

async function requestImport<T>(url: string): Promise<T> {
  const response = await fetch(url, { credentials: 'same-origin' })
  if (!response.ok) throw new Error(importHttpErrorMessage(response.status))
  return response.json() as Promise<T>
}

export function listImportBillingRuleVersions(): Promise<ImportBillingRuleVersionOption[]> {
  return requestImport('/api/imports/fiscal-rule-versions')
}

export function listImportHistory(page = 1, pageSize = 20): Promise<ImportHistoryPage> {
  const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
  return requestImport(`/api/imports?${query.toString()}`)
}

export function getImportHistoryDetail(id: string): Promise<ImportHistoryDetail> {
  return requestImport(`/api/imports/${encodeURIComponent(id)}`)
}

function isImportBatchResponse(value: unknown): value is ImportBatchResponse {
  if (!value || typeof value !== 'object') return false
  const batch = value as Partial<ImportBatchResponse>
  return typeof batch.importBatchId === 'string'
    && typeof batch.status === 'string'
    && typeof batch.isComplete === 'boolean'
    && typeof batch.totalOperations === 'number'
    && Array.isArray(batch.issues)
}

export async function uploadImport(file: File, billingRuleVersionId: string): Promise<ImportBatchResponse> {
  const token = await request<AntiforgeryTokenResponse>('/api/account/antiforgery')
  const body = new FormData()
  body.append('file', file, file.name)
  body.append('BillingRuleVersionId', billingRuleVersionId)

  const response = await fetch('/api/imports', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'X-CSRF-TOKEN': token.requestToken },
    body,
  })

  let payload: unknown
  try {
    payload = await response.json()
  } catch {
    payload = undefined
  }
  if (isImportBatchResponse(payload)) return payload
  if (!response.ok) throw new Error(importHttpErrorMessage(response.status))
  throw new Error('El servidor devolvió una respuesta de importación inesperada.')
}

export function getBillingRuleVersion(id: string): Promise<BillingRuleVersion> {
  return request(`/api/fiscal/rule-versions/${id}`)
}

export function createBillingRuleVersion(version: BillingRuleVersionInput): Promise<BillingRuleVersion> {
  return post('/api/fiscal/rule-versions', version)
}

export function updateBillingRuleVersion(id: string, version: BillingRuleVersionInput): Promise<BillingRuleVersion> {
  return requestWithAntiforgery(`/api/fiscal/rule-versions/${id}`, 'PUT', version)
}

export function listInvoiceSeries(): Promise<InvoiceSeries[]> {
  return request('/api/fiscal/series')
}

export function getInvoiceSeries(id: string): Promise<InvoiceSeries> {
  return request(`/api/fiscal/series/${id}`)
}

export function createInvoiceSeries(series: Pick<InvoiceSeries, 'code' | 'fiscalYear' | 'documentType'>): Promise<InvoiceSeries> {
  return post('/api/fiscal/series', series)
}

export function updateInvoiceSeries(id: string, series: Pick<InvoiceSeries, 'code'>): Promise<InvoiceSeries> {
  return requestWithAntiforgery(`/api/fiscal/series/${id}`, 'PUT', series)
}

export function listInvoices(): Promise<InvoiceSummary[]> { return request('/api/invoices') }
export function getInvoice(id: string): Promise<InvoiceDraft> { return request(`/api/invoices/${id}`) }
export async function getInvoicePdf(id: string): Promise<Blob> {
  const response = await fetch(`/api/invoices/${encodeURIComponent(id)}/pdf`, {
    credentials: 'same-origin',
    headers: { Accept: 'application/pdf' },
  })
  if (!response.ok) {
    if (response.status === 401) throw new Error('Tu sesión ya no está activa. Inicia sesión de nuevo.')
    if (response.status === 403) throw new Error('No tienes permiso para consultar facturas.')
    if (response.status === 404) throw new Error('No se encontró la factura solicitada.')
    if (response.status === 409) throw new Error('Solo se puede descargar el PDF de una factura emitida.')
    throw new Error(await getErrorMessage(response))
  }
  if (!response.headers.get('Content-Type')?.toLowerCase().startsWith('application/pdf'))
    throw new Error('La respuesta del servidor no contiene un PDF válido.')
  return response.blob()
}
export function createInvoice(input: InvoiceDraftInput): Promise<InvoiceDraft> { return post('/api/invoices', input) }
export function updateInvoice(id: string, input: InvoiceDraftInput): Promise<InvoiceDraft> { return requestWithAntiforgery(`/api/invoices/${id}`, 'PUT', input) }
export async function issueInvoice(id: string, seriesId: string, idempotencyKey: string): Promise<InvoiceDraft> {
  const token = await request<AntiforgeryTokenResponse>('/api/account/antiforgery')
  return request(`/api/invoices/${id}/issue`, { method: 'POST', headers: {
    'Content-Type': 'application/json', 'X-CSRF-TOKEN': token.requestToken, 'Idempotency-Key': idempotencyKey,
  }, body: JSON.stringify({ seriesId }) })
}
async function postIdempotentOperation<T>(url: string, idempotencyKey: string): Promise<T> {
  const token = await request<AntiforgeryTokenResponse>('/api/account/antiforgery')
  return request<T>(url, { method: 'POST', headers: {
    'Content-Type': 'application/json', 'X-CSRF-TOKEN': token.requestToken, 'Idempotency-Key': idempotencyKey,
  }, body: '{}' })
}
export function createRectification(id: string, idempotencyKey: string): Promise<InvoiceDraft> {
  return postIdempotentOperation(`/api/invoices/${id}/rectifications`, idempotencyKey)
}
export function cancelInvoice(id: string, idempotencyKey: string): Promise<{
  id: string; relationType: number; originalInvoiceId: string; correctiveInvoiceId: string | null; createdAt: string
}> {
  return postIdempotentOperation(`/api/invoices/${id}/cancellation`, idempotencyKey)
}
export function listBillingPlans(): Promise<BillingPlan[]> { return request('/api/subscription/plans') }
export async function getOrganizationSubscription(): Promise<OrganizationSubscription | null> {
  try { return await request('/api/subscription') }
  catch (error) {
    if (error instanceof HttpRequestError && error.status === 404) return null
    throw error
  }
}
export function changeOrganizationPlan(planCode: string): Promise<OrganizationSubscription> { return requestWithAntiforgery('/api/subscription', 'PUT', { planCode }) }
export function extendOrganizationQuota(idempotencyKey: string): Promise<{ period: string; added: number }> {
  return postIdempotentOperation('/api/subscription/quota-extensions', idempotencyKey)
}

export function getCurrentUser(): Promise<CurrentUser> {
  return request('/api/account/me')
}

export function getOrganizationProfile(): Promise<OrganizationProfile> {
  return request('/api/organization/profile')
}

export function updateOrganizationContact(contact: OrganizationContact): Promise<OrganizationProfile> {
  return requestWithAntiforgery('/api/organization/profile', 'PUT', contact)
}

export async function login(email: string, password: string): Promise<void> {
  await post('/api/account/login', { userName: email, password })
}

export function registerAccount(account: RegisterAccount): Promise<CurrentUser> {
  return post('/api/account/register', account)
}

export async function logout(): Promise<void> {
  await post('/api/account/logout', {})
}

export function requestPasswordRecovery(email: string): Promise<{
  message: string
  developmentResetToken: string | null
}> {
  return post('/api/account/password-recovery', { email })
}

export async function confirmPasswordRecovery(
  email: string,
  token: string,
  newPassword: string,
): Promise<void> {
  await post('/api/account/password-recovery/confirm', { email, token, newPassword })
}
