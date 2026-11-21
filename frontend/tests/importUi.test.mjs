import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { after, before, test } from 'node:test'
import React from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { createServer } from 'vite'
import {
  createSubmitGate,
  formatFileSize,
  getImportStatus,
  validateImportFile,
} from '../src/imports/importUi.mjs'

let vite
let ui
let invoiceUi
let invoiceWorkspace
let invoiceDocuments
let organizationUi
let fiscalVersionForm
let api
let mockApi
let mockPlugin

before(async () => {
  vite = await createServer({ configFile: './vite.config.ts', server: { middlewareMode: true }, appType: 'custom' })
  ui = await vite.ssrLoadModule('/src/components/ImportManagement.tsx')
  invoiceUi = await vite.ssrLoadModule('/src/components/IssuedInvoiceManagement.tsx')
  invoiceWorkspace = await vite.ssrLoadModule('/src/components/InvoiceWorkspace.tsx')
  invoiceDocuments = await vite.ssrLoadModule('/src/components/invoiceDocuments.ts')
  organizationUi = await vite.ssrLoadModule('/src/components/organizationContactForm.ts')
  fiscalVersionForm = await vite.ssrLoadModule('/src/components/fiscalVersionForm.ts')
  api = await vite.ssrLoadModule('/src/services/api.ts')
  mockApi = await vite.ssrLoadModule('/mock/importMock.ts')
  mockPlugin = await vite.ssrLoadModule('/mock/viteMockPlugin.ts')
})

after(async () => { await vite?.close() })

const sourceFiscalVersion = {
  id: 'source', versionNumber: 2, createdAt: '2026-01-01', effectiveFrom: '2026-01-01', effectiveTo: null,
  vatRules: [{ id: 'vat', code: 'IVA21', description: 'IVA general 21 €', ratePercent: 21, isEnabled: true }],
  exemptionReasons: [{ id: 'exemption', code: 'EX1', description: 'Exención', isEnabled: false }],
  withholdingRules: [{ id: 'withholding', code: 'RET1', description: 'Retención', ratePercent: 15, applicationBaseCode: 'BASE1', isEnabled: true }],
}

for (const isLocked of [false, true]) {
  test(`la copia fiscal es independiente y editable con origen ${isLocked ? 'bloqueado' : 'editable'}`, () => {
    const source = { ...sourceFiscalVersion, isLocked }
    const copy = fiscalVersionForm.fiscalVersionInput(source, true)
    assert.deepEqual(Object.keys(copy), ['effectiveFrom', 'effectiveTo', 'vatRules', 'exemptionReasons', 'withholdingRules'])
    assert.equal(copy.effectiveFrom, source.effectiveFrom)
    for (const field of ['vatRules', 'exemptionReasons', 'withholdingRules']) {
      const { id, ...rule } = source[field][0]
      assert.deepEqual(copy[field], [rule])
      assert.equal(fiscalVersionForm.fiscalVersionInput(source)[field][0].id, id)
      assert.deepEqual(fiscalVersionForm.removeNewFiscalRule(copy[field], 0), [])
      assert.deepEqual(fiscalVersionForm.removeNewFiscalRule(source[field], 0), source[field])
    }
    copy.vatRules[0].description = 'IVA general 21 %'
    assert.equal(source.vatRules[0].description, 'IVA general 21 €')
    assert.equal(copy.vatRules[0].ratePercent, 21)
  })
}

test('cambiar expresamente la versión del borrador pide reelegir las reglas y conserva sus otros cambios', () => {
  const draft = { billingRuleVersionId: 'source', customerId: 'customer', globalDiscountAmount: 10, lines: [
    { description: 'Sin guardar', quantity: 2, unitPrice: 20, vatRuleId: 'vat', exemptionReasonId: 'exemption', withholdingRuleId: 'withholding' },
  ] }
  const changed = invoiceDocuments.changeDraftFiscalVersion(draft, 'copy')
  assert.deepEqual(changed, { ...draft, billingRuleVersionId: 'copy', lines: [
    { ...draft.lines[0], vatRuleId: '', exemptionReasonId: null, withholdingRuleId: null },
  ] })
  assert.equal(draft.lines[0].vatRuleId, 'vat')
})

test('guardar la copia usa el POST protegido y los selectores consultan sus rutas originales', async () => {
  const originalFetch = globalThis.fetch
  const calls = []
  const input = fiscalVersionForm.fiscalVersionInput(sourceFiscalVersion, true)
  const saved = { ...input, id: 'copy', versionNumber: 3, isLocked: false }
  globalThis.fetch = async (path, options) => {
    calls.push({ path, options })
    if (path.endsWith('/antiforgery')) return Response.json({ requestToken: 'test-token' })
    if (options.method === 'POST') return Response.json(saved)
    if (path === '/api/fiscal/rule-versions') return Response.json([saved, sourceFiscalVersion])
    return Response.json([{ billingRuleVersionId: saved.id, versionNumber: saved.versionNumber }])
  }
  try {
    assert.deepEqual(await api.createBillingRuleVersion(input), saved)
    assert.equal((await api.listBillingRuleVersions())[0].id, 'copy')
    assert.equal((await api.listImportBillingRuleVersions())[0].billingRuleVersionId, 'copy')
    assert.deepEqual(calls.map(call => call.path), [
      '/api/account/antiforgery', '/api/fiscal/rule-versions', '/api/fiscal/rule-versions', '/api/imports/fiscal-rule-versions',
    ])
    assert.equal(calls[1].options.headers['X-CSRF-TOKEN'], 'test-token')
    assert.deepEqual(JSON.parse(calls[1].options.body), input)
  } finally { globalThis.fetch = originalFetch }
})

test('cancelar los cambios de empresa recupera la última ficha guardada sin persistir', () => {
  const { organizationContactReducer: reduce } = organizationUi
  const original = {
    businessName: 'Empresa', taxId: 'FICTICIO', fiscalAddress: 'Calle 1', postalCode: '28850',
    city: 'tORREJÓN DE aRDOZ', province: 'Madrid', countryCode: 'ES', phone: null, email: null,
  }
  let state = reduce(null, { type: 'loaded', profile: original })
  state = reduce(state, { type: 'edit', field: 'city', value: 'Torrejón de Ardoz' })
  assert.equal(state.draft.city, 'Torrejón de Ardoz')
  const firstCancel = reduce(state, { type: 'cancel' })
  assert.equal(firstCancel.draft.city, original.city)
  assert.equal(firstCancel.draft.businessName, undefined)
  assert.equal(firstCancel.draft.taxId, undefined)
  const saved = { ...original, city: 'Torrejón de Ardoz' }
  state = reduce(state, { type: 'loaded', profile: saved })
  state = reduce(state, { type: 'edit', field: 'city', value: 'Otra localidad' })
  const originalFetch = globalThis.fetch
  globalThis.fetch = () => { throw new Error('Cancelar no debe llamar a la API') }
  try {
    assert.equal(reduce(state, { type: 'cancel' }).draft.city, saved.city)
  } finally { globalThis.fetch = originalFetch }
})

test('guardar el domicilio usa PUT y la cookie y el token antiforgery', async () => {
  const originalFetch = globalThis.fetch
  const calls = []
  const contact = { fiscalAddress: 'Calle 1', postalCode: '28850', city: 'Torrejón de Ardoz',
    province: null, countryCode: 'ES', email: null, phone: null }
  globalThis.fetch = async (url, init) => {
    calls.push({ url, init })
    return Response.json(url.endsWith('/antiforgery') ? { requestToken: 'test-token' }
      : { ...contact, businessName: 'Empresa', taxId: 'FICTICIO' })
  }
  try {
    const saved = await api.updateOrganizationContact(contact)
    assert.equal(saved.city, contact.city)
    assert.equal(calls[1].url, '/api/organization/profile')
    assert.equal(calls[1].init.method, 'PUT')
    assert.equal(calls[1].init.credentials, 'same-origin')
    assert.equal(calls[1].init.headers['X-CSRF-TOKEN'], 'test-token')
    assert.deepEqual(JSON.parse(calls[1].init.body), contact)
  } finally { globalThis.fetch = originalFetch }
})

test('acepta CSV/XLSX no vacíos hasta 10 MiB y rechaza extensiones o tamaños inválidos', () => {
  assert.equal(validateImportFile('facturas.CSV', 100).valid, true)
  assert.equal(validateImportFile('facturas.xlsx', 100).valid, true)
  assert.equal(validateImportFile('facturas.xls', 100).valid, false)
  assert.equal(validateImportFile('facturas.csv', 0).valid, false)
  assert.equal(validateImportFile('facturas.csv', 10 * 1024 * 1024 + 1).valid, false)
  assert.equal(formatFileSize(512), '512 B')
  assert.equal(formatFileSize(1536), '1,5 KiB')
})

test('presenta estados del lote, incluidos procesamiento y error técnico', () => {
  assert.equal(getImportStatus('Processing').label, 'En proceso')
  assert.equal(getImportStatus('StructuralRejected').label, 'Archivo rechazado')
  assert.equal(getImportStatus('Failed').label, 'Error técnico')
})

test('la vista de resultado muestra contadores y acceso a detalle e historial', () => {
  const result = {
    importBatchId: 'batch-1', status: 'CompletedWithErrors', isComplete: true,
    totalOperations: 4, processedCount: 1, rejectedCount: 1, duplicateCount: 1, failedCount: 1,
    messages: [], issues: [
      { operationId: 'op-2', status: 'Rejected', code: 'customer_not_found', message: 'Cliente no encontrado', sourceRows: [4] },
      { operationId: 'op-3', status: 'Duplicate', code: null, message: null, sourceRows: [5] },
      { operationId: 'op-4', status: 'Failed', code: 'processing_failed', message: 'Error técnico', sourceRows: [6] },
    ],
  }
  const html = renderToStaticMarkup(React.createElement(ui.ImportSummary, {
    result, onOpenDetail() {}, onOpenHistory() {},
  }))
  assert.match(html, /Procesadas/)
  assert.match(html, /Duplicadas/)
  assert.match(html, /Fallidas/)
  assert.match(html, /Cliente no encontrado/)
  assert.match(html, /Duplicada/)
  assert.match(html, /Error técnico/)
  assert.match(html, /Ver detalle/)
  assert.match(html, /Ir al historial/)
})

test('el resumen de un lote Processing avisa de que continúa en curso', () => {
  const html = renderToStaticMarkup(React.createElement(ui.ImportSummary, {
    result: { importBatchId: 'pending-batch', status: 'Processing', isComplete: false,
      totalOperations: 2, processedCount: 1, rejectedCount: 0, duplicateCount: 0, failedCount: 0,
      errorCode: null, messages: [], issues: [] },
    onOpenDetail() {}, onOpenHistory() {},
  }))
  assert.match(html, /En proceso/)
  assert.match(html, /sigue en procesamiento/)
})

test('el control de envío evita dos ejecuciones simultáneas y se libera tras terminar', async () => {
  const gate = createSubmitGate()
  let finish
  let count = 0
  const pending = gate(() => new Promise(resolve => { count++; finish = resolve }))
  assert.equal(await gate(async () => { count++ }), false)
  assert.equal(count, 1)
  finish()
  assert.equal(await pending, true)
  assert.equal(await gate(async () => { count++ }), true)
  assert.equal(count, 2)
})

test('la carga usa multipart y antiforgery sin fijar manualmente Content-Type', async () => {
  const originalFetch = globalThis.fetch
  const calls = []
  globalThis.fetch = async (url, init = {}) => {
    calls.push({ url, init })
    if (String(url).includes('/api/account/antiforgery'))
      return new Response(JSON.stringify({ requestToken: 'csrf-test' }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    return new Response(JSON.stringify({ importBatchId: 'batch-2', status: 'Processing', isComplete: false,
      totalOperations: 0, processedCount: 0, rejectedCount: 0, duplicateCount: 0, failedCount: 0, messages: [], issues: [] }),
    { status: 202, headers: { 'Content-Type': 'application/json' } })
  }
  try {
    const outcome = await api.uploadImport(new File(['csv'], 'batch.csv', { type: 'text/csv' }), 'version-1')
    assert.equal(outcome.importBatchId, 'batch-2')
    assert.equal(calls.length, 2)
    const upload = calls[1]
    assert.equal(upload.url, '/api/imports')
    assert.equal(upload.init.method, 'POST')
    assert.equal(upload.init.headers['X-CSRF-TOKEN'], 'csrf-test')
    assert.equal('Content-Type' in upload.init.headers, false)
    assert.equal(upload.init.body.get('BillingRuleVersionId'), 'version-1')
    assert.equal(upload.init.body.get('file').name, 'batch.csv')
  } finally {
    globalThis.fetch = originalFetch
  }
})

test('las consultas de versiones, listado y detalle usan los contratos y páginas esperados', async () => {
  const originalFetch = globalThis.fetch
  const calls = []
  globalThis.fetch = async (url, init = {}) => {
    calls.push({ url: String(url), init })
    return new Response(JSON.stringify({ items: [], page: 3, pageSize: 20, totalCount: 0, totalPages: 0 }),
      { status: 200, headers: { 'Content-Type': 'application/json' } })
  }
  try {
    await api.listImportBillingRuleVersions()
    await api.listImportHistory(3, 20)
    await api.getImportHistoryDetail('id with/slash')
    assert.equal(calls[0].url, '/api/imports/fiscal-rule-versions')
    assert.equal(calls[1].url, '/api/imports?page=3&pageSize=20')
    assert.equal(calls[2].url, '/api/imports/id%20with%2Fslash')
    assert.equal(calls.every(call => call.init.credentials === 'same-origin'), true)
  } finally {
    globalThis.fetch = originalFetch
  }
})

test('las respuestas de error HTTP se traducen a mensajes de sesión/permisos y límite', async () => {
  const originalFetch = globalThis.fetch
  try {
    for (const [status, expected] of [[401, 'sesión'], [403, 'permiso'], [413, 'límites'], [500, 'No se pudo']]) {
      globalThis.fetch = async () => new Response('', { status })
      await assert.rejects(api.listImportHistory(), new RegExp(expected))
    }
  } finally {
    globalThis.fetch = originalFetch
  }
})

test('historial y detalle muestran el estado de carga y navegación de retorno', () => {
  const history = renderToStaticMarkup(React.createElement(ui.HistoryScreen, {
    refreshKey: 0, onImport() {}, onOpenDetail() {},
  }))
  assert.match(history, /Historial de importaciones/)
  assert.match(history, /Cargando historial/)
  const detail = renderToStaticMarkup(React.createElement(ui.DetailScreen, { id: 'batch-1', onBack() {} }))
  assert.match(detail, /Volver al historial/)
  assert.match(detail, /Cargando detalle/)
})

test('la tabla del historial muestra iniciador y facturas emitidas con fallback neutro', () => {
  const items = [
    {
      id: 'batch-issued', fileName: 'emitidas.csv', receivedAt: '2026-11-08T10:00:00Z', completedAt: null,
      status: 'Processing', initiatedBy: 'facturacion@empresa.test', totalOperations: 20,
      processedCount: 15, emittedCount: 9, rejectedCount: 3, duplicateCount: 2, failedCount: 0,
    },
    {
      id: 'batch-legacy', fileName: 'historica.csv', receivedAt: '2026-11-07T10:00:00Z', completedAt: null,
      status: 'Processing', initiatedBy: null, totalOperations: 0,
      processedCount: 0, emittedCount: 0, rejectedCount: 0, duplicateCount: 0, failedCount: 0,
    },
  ]
  const html = renderToStaticMarkup(React.createElement(ui.ImportHistoryTable, {
    items, onOpenDetail() {},
  }))
  assert.match(html, /<th>Emitidas posteriormente<\/th>/)
  assert.match(html, /Iniciada por:<\/span> facturacion@empresa\.test/)
  assert.match(html, /Emitidas posteriormente: 9/)
  assert.match(html, /Iniciada por:<\/span> No disponible/)
  assert.match(html, /Emitidas posteriormente: 0/)
  assert.match(html, /<td>15<\/td>/)
})

test('el resumen del detalle conserva procesadas y muestra iniciador y emisión posterior', () => {
  const detail = {
    id: 'batch-detail', fileName: 'lote.csv', receivedAt: '2026-11-08T10:00:00Z',
    completedAt: '2026-11-08T10:01:00Z', status: 'CompletedWithErrors',
    initiatedBy: 'facturacion@empresa.test', totalOperations: 20, processedCount: 15,
    draftCreatedCount: 15, emittedCount: 9, rejectedCount: 3, duplicateCount: 2,
    failedCount: 0, errorCode: null, errorMessage: null, results: [],
  }
  const html = renderToStaticMarkup(React.createElement(ui.ImportBatchHistorySummary, { detail }))
  assert.match(html, /<dt>Iniciada por<\/dt><dd>facturacion@empresa\.test<\/dd>/)
  assert.match(html, /<dt>Fecha de importación<\/dt>/)
  assert.match(html, /Procesadas<\/span><strong>15<\/strong>/)
  assert.match(html, /Emitidas posteriormente<\/span><strong>9<\/strong>/)

  const processingDetail = { ...detail, id: 'batch-processing', status: 'Processing', initiatedBy: null, emittedCount: 0 }
  const processingHtml = renderToStaticMarkup(React.createElement(ui.ImportBatchHistorySummary, { detail: processingDetail }))
  assert.match(processingHtml, /<dt>Iniciada por<\/dt><dd>No disponible<\/dd>/)
  assert.match(processingHtml, /Emitidas posteriormente<\/span><strong>0<\/strong>/)
  assert.match(processingHtml, /En proceso/)
})

test('el detalle presenta todos los errores estructurados en orden y sin duplicar mensajes heredados', () => {
  const errors = [
    { code: 'customer_not_found', message: 'No existe el cliente.', rowNumber: 4, field: 'Codigo_Cliente' },
    { code: 'quantity_zero', message: 'La cantidad no puede ser cero.', rowNumber: 4, field: 'Cantidad' },
    { code: 'negative_unit_price', message: 'El precio unitario no puede ser negativo.', rowNumber: null, field: null },
  ]
  const html = renderToStaticMarkup(React.createElement(ui.ImportResultHistoryRow, {
    item: {
      id: 'result-structured', operationId: 'op-rejected', status: 'Rejected', invoiceId: null,
      errorCodes: ['customer_not_found'], messages: ['customer_not_found; quantity_zero; negative_unit_price'],
      affectedFields: ['legacy-field'], errorDetails: errors, sourceRows: [4],
    },
  }))

  assert.match(html, /Errores de validación/)
  let previousIndex = -1
  for (const error of errors) {
    const messageIndex = html.indexOf(error.message)
    assert.ok(messageIndex > previousIndex, `${error.code} debe conservar el orden recibido`)
    previousIndex = messageIndex
    assert.equal(html.split(error.message).length - 1, 1, `${error.code} no debe duplicarse`)
    assert.ok(html.includes(`Código:</span> ${error.code}`))
  }
  assert.ok(html.includes('Fila:</span> 4'))
  assert.ok(html.includes('Campo:</span> Codigo_Cliente'))
  assert.ok(html.includes('Campo:</span> Cantidad'))
  const locationlessErrorIndex = html.indexOf('negative_unit_price')
  const locationlessErrorMarkup = html.slice(html.lastIndexOf('<li>', locationlessErrorIndex), html.indexOf('</li>', locationlessErrorIndex))
  assert.doesNotMatch(locationlessErrorMarkup, /Fila:|Campo:/)
  assert.doesNotMatch(html, /legacy-field/)
  assert.match(html, /Filas de origen/)
})

test('el detalle mantiene una alternativa segura para null y ausencia de errores estructurados', () => {
  const legacyNull = renderToStaticMarkup(React.createElement(ui.ImportResultHistoryRow, {
    item: {
      id: 'result-legacy-null', operationId: 'legacy-null', status: 'Rejected', invoiceId: null,
      errorCodes: ['customer_not_found'], messages: ['customer_not_found; quantity_zero'],
      affectedFields: null, errorDetails: null, sourceRows: [4],
    },
  }))
  assert.ok(legacyNull.includes('Código:</span> customer_not_found, quantity_zero'))
  assert.doesNotMatch(legacyNull, /Detalle disponible:/)
  assert.doesNotMatch(legacyNull, /customer_not_found; quantity_zero/)

  const legacyAbsent = renderToStaticMarkup(React.createElement(ui.ImportResultHistoryRow, {
    item: {
      id: 'result-legacy-absent', operationId: 'legacy-absent', status: 'Rejected', invoiceId: null,
      errorCodes: ['customer_not_found'], messages: ['El cliente no existe en esta organización.'],
      affectedFields: null, sourceRows: [5],
    },
  }))
  assert.ok(legacyAbsent.includes('Código:</span> customer_not_found'))
  assert.ok(legacyAbsent.includes('Detalle disponible:</span> El cliente no existe en esta organización.'))

  const legacyEmpty = renderToStaticMarkup(React.createElement(ui.ImportResultHistoryRow, {
    item: {
      id: 'result-legacy-empty', operationId: 'legacy-empty', status: 'Rejected', invoiceId: null,
      errorCodes: ['customer_not_found'], messages: ['customer_not_found'],
      affectedFields: null, errorDetails: [], sourceRows: [6],
    },
  }))
  assert.ok(legacyEmpty.includes('Código:</span> customer_not_found'))
  assert.doesNotMatch(legacyEmpty, /Detalle disponible:/)
})

test('el fallo técnico sin ErrorDetails se distingue de la validación y no trata el código como mensaje', () => {
  const html = renderToStaticMarkup(React.createElement(ui.ImportResultHistoryRow, {
    item: {
      id: 'result-failed', operationId: 'op-failed', status: 'Failed', invoiceId: null,
      errorCodes: ['processing_failed'], messages: ['Se produjo un error técnico al guardar el borrador.'],
      affectedFields: null, errorDetails: null, sourceRows: [6],
    },
  }))

  assert.match(html, /Error técnico/)
  assert.ok(html.includes('Código técnico:</span> processing_failed'))
  assert.ok(html.includes('Detalle técnico:</span> Se produjo un error técnico'))
  assert.doesNotMatch(html, /Errores de validación/)
})

test('las operaciones procesadas y duplicadas conservan sus estados sin errores inventados', () => {
  for (const status of ['Processed', 'Duplicate']) {
    const html = renderToStaticMarkup(React.createElement(ui.ImportResultHistoryRow, {
      item: {
        id: `result-${status}`, operationId: `op-${status}`, status, invoiceId: null,
        errorCodes: [], messages: [], affectedFields: null, errorDetails: null, sourceRows: [2],
      },
    }))
    assert.match(html, new RegExp(status === 'Processed' ? 'Procesada' : 'Duplicada'))
    assert.doesNotMatch(html, /Errores de validación/)
    assert.doesNotMatch(html, /Código técnico:|Detalle técnico:|Código:<\/span>/)
  }
})

test('la demo solo se activa por el script/configuración dedicada y la config normal fija el modo apagado', async () => {
  const [packageJson, normalConfig, mockConfig] = await Promise.all([
    readFile(new URL('../package.json', import.meta.url), 'utf8'),
    readFile(new URL('../vite.config.ts', import.meta.url), 'utf8'),
    readFile(new URL('../vite.mock.config.ts', import.meta.url), 'utf8'),
  ])
  assert.match(JSON.parse(packageJson).scripts['dev:mock'], /vite\.mock\.config\.ts --mode mock/)
  assert.match(normalConfig, /__DEMO_MODE__.*JSON\.stringify\(false\)/)
  assert.match(mockConfig, /__DEMO_MODE__.*JSON\.stringify\(true\)/)
  assert.doesNotMatch(mockConfig, /proxy\s*:/)
})

test('la configuración mock rechaza cualquier build y cualquier modo distinto de mock', () => {
  const resolveConfig = mockPlugin.importMockPlugin().configResolved
  assert.throws(() => resolveConfig({ command: 'build', mode: 'mock' }), /solo puede ejecutarse/)
  assert.throws(() => resolveConfig({ command: 'serve', mode: 'development' }), /solo puede ejecutarse/)
  const previousLifecycle = process.env.npm_lifecycle_event
  process.env.npm_lifecycle_event = 'dev:mock'
  try {
    assert.doesNotThrow(() => resolveConfig({ command: 'serve', mode: 'mock' }))
  } finally {
    if (previousLifecycle === undefined) delete process.env.npm_lifecycle_event
    else process.env.npm_lifecycle_event = previousLifecycle
  }
})

test('autenticación simulada cumple el DTO real y usa una identidad ficticia', () => {
  const response = mockApi.createImportMockRuntime().handle('GET', '/api/account/me')
  assert.equal(response.status, 200)
  assert.deepEqual(Object.keys(response.body).sort(), ['email', 'id', 'userName'])
  assert.equal(response.body.email, 'demo@example.test')
})

test('antiforgery simulado respeta el contrato real requestToken', () => {
  const response = mockApi.createImportMockRuntime().handle('GET', '/api/account/antiforgery')
  assert.deepEqual(response, { status: 200, body: { requestToken: 'fictitious-demo-token' } })
})

test('versiones fiscales simuladas usan exclusivamente campos del DTO aprobado', () => {
  const versions = mockApi.createImportMockRuntime().handle('GET', '/api/imports/fiscal-rule-versions').body
  assert.equal(versions.length, 2)
  assert.deepEqual(Object.keys(versions[0]).sort(), ['billingRuleVersionId', 'effectiveFrom', 'effectiveTo', 'isLocked', 'versionNumber'])
})

test('escenario correcto devuelve varias operaciones Processed como borradores', () => {
  const runtime = mockApi.createImportMockRuntime()
  const response = runtime.createUploadResult()
  assert.equal(response.status, 200)
  assert.equal(response.body.status, 'Completed')
  assert.equal(response.body.processedCount, 3)
  assert.equal(response.body.issues.length, 3)
  assert.equal(response.body.issues.every(item => item.status === 'Processed'), true)
})

test('escenario parcial mantiene contadores coherentes para los cuatro resultados', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('partial')
  const result = runtime.createUploadResult().body
  assert.deepEqual([result.processedCount, result.rejectedCount, result.duplicateCount, result.failedCount], [1, 1, 1, 1])
  assert.deepEqual(result.issues.map(item => item.status), ['Processed', 'Rejected', 'Duplicate', 'Failed'])
})

test('rechazo estructural se representa con HTTP 400 y DTO StructuralRejected', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('structural')
  const result = runtime.createUploadResult()
  assert.equal(result.status, 400)
  assert.equal(result.body.status, 'StructuralRejected')
  assert.equal(result.body.totalOperations, 0)
})

test('lote Processing queda marcado incompleto', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('processing')
  const result = runtime.createUploadResult().body
  assert.equal(result.status, 'Processing')
  assert.equal(result.isComplete, false)
})

test('historial vacío usa el contrato paginado real', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('empty')
  assert.deepEqual(runtime.pageItems(1, 20), { items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 })
})

test('historial paginado respeta page/pageSize y devuelve páginas distintas', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('paginated')
  const first = runtime.pageItems(1, 20)
  const second = runtime.pageItems(2, 20)
  const third = runtime.pageItems(3, 20)
  assert.deepEqual([first.totalCount, first.totalPages, first.items.length], [47, 3, 20])
  assert.equal(second.items.length, 20)
  assert.equal(third.items.length, 7)
  assert.notEqual(first.items[0].id, second.items[0].id)
  assert.equal(runtime.handle('GET', `/api/imports/${second.items[0].id}`).status, 200)
})

test('el mock del historial usa iniciador nullable y conteo actual de emisión', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('structural')
  const { items } = runtime.pageItems(1, 20)
  const issuedBatch = items.find(item => item.fileName === 'demo-lote-01.csv')
  const batchWithoutInitiator = items.find(item => item.status === 'StructuralRejected')
  assert.equal(issuedBatch.initiatedBy, 'demo@example.test')
  assert.equal(issuedBatch.processedCount, 3)
  assert.equal(issuedBatch.emittedCount, 2)
  assert.equal(batchWithoutInitiator.initiatedBy, null)
  assert.equal(batchWithoutInitiator.emittedCount, 0)
})

test('detalle de lote devuelve errores estructurados y conserva null en registros sin detalle', () => {
  const runtime = mockApi.createImportMockRuntime()
  const response = runtime.handle('GET', '/api/imports/d0000000-0000-4000-8000-000000000302')
  assert.equal(response.status, 200)
  assert.equal(response.body.fileName, 'demo-lote-02.csv')
  const rejected = response.body.results.find(result => result.status === 'Rejected')
  assert.equal(rejected.affectedFields, null)
  assert.deepEqual(rejected.errorDetails.map(error => error.code), [
    'customer_not_found', 'quantity_zero', 'negative_unit_price',
  ])
  assert.deepEqual(rejected.errorDetails.map(error => error.rowNumber), [4, 4, null])
  assert.deepEqual(rejected.errorDetails.map(error => error.field), ['Codigo_Cliente', 'Cantidad', null])
  const technicalFailure = response.body.results.find(result => result.status === 'Failed')
  assert.equal(technicalFailure.errorDetails, null)
  assert.equal(response.body.emittedCount, 0)
})

test('lote desconocido devuelve 404', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('not-found')
  assert.equal(runtime.handle('GET', '/api/imports/d0000000-0000-4000-8000-000000009999').status, 404)
})

test('escenarios 401 y 403 afectan las rutas de importación', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('unauthorized')
  assert.equal(runtime.handle('GET', '/api/imports').status, 401)
  runtime.reset('forbidden')
  assert.equal(runtime.handle('POST', '/api/imports').status, 403)
})

test('archivo demasiado grande devuelve HTTP 413 con lote estructural', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('too-large')
  const result = runtime.createUploadResult()
  assert.equal(result.status, 413)
  assert.equal(result.body.status, 'StructuralRejected')
  assert.equal(result.body.errorCode, 'file_too_large')
})

test('error interno devuelve HTTP 500 y resultado Failed, no Rejected', () => {
  const runtime = mockApi.createImportMockRuntime()
  runtime.reset('internal')
  const result = runtime.createUploadResult()
  assert.equal(result.status, 500)
  assert.equal(result.body.status, 'Failed')
  assert.equal(result.body.failedCount, 1)
  assert.equal(result.body.rejectedCount, 0)
})

test('el simulador bloquea endpoints API no contemplados en vez de enviarlos a un backend', () => {
  const runtime = mockApi.createImportMockRuntime()
  assert.equal(runtime.handle('GET', '/api/customers').status, 404)
  assert.equal(runtime.handle('POST', '/api/invoices').status, 404)
})

test('descarga de factura solicita el PDF autenticado como blob y no como JSON', async () => {
  const originalFetch = globalThis.fetch
  const calls = []
  globalThis.fetch = async (url, init) => {
    calls.push({ url, init })
    return new Response('%PDF-test', { status: 200, headers: { 'Content-Type': 'application/pdf' } })
  }
  try {
    const blob = await api.getInvoicePdf('invoice-id')
    assert.equal(blob.type, 'application/pdf')
    assert.equal(await blob.text(), '%PDF-test')
    assert.equal(calls[0].url, '/api/invoices/invoice-id/pdf')
    assert.equal(calls[0].init.credentials, 'same-origin')
    assert.equal(calls[0].init.headers.Accept, 'application/pdf')
  } finally { globalThis.fetch = originalFetch }
})

test('la ampliación de cuota envía antiforgery y la misma clave en cada reintento', async () => {
  const originalFetch = globalThis.fetch
  const calls = []
  const key = '37979af7-ca19-46cd-b86b-790879a8526b'
  globalThis.fetch = async (url, init) => {
    calls.push({ url, init })
    return url === '/api/account/antiforgery'
      ? Response.json({ requestToken: 'test-token' })
      : Response.json({ period: '2026-11-01', added: 50 })
  }
  try {
    assert.deepEqual(await api.extendOrganizationQuota(key), { period: '2026-11-01', added: 50 })
    await api.extendOrganizationQuota(key)
    assert.equal(calls.length, 4)
    for (const call of [calls[1], calls[3]]) {
      assert.equal(call.url, '/api/subscription/quota-extensions')
      assert.equal(call.init.method, 'POST')
      assert.equal(call.init.credentials, 'same-origin')
      assert.equal(call.init.headers['Idempotency-Key'], key)
      assert.equal(call.init.headers['X-CSRF-TOKEN'], 'test-token')
      assert.equal(call.init.body, '{}')
    }
  } finally { globalThis.fetch = originalFetch }
})

test('consultar la suscripción distingue ausencia de plan y falta de autorización', async () => {
  const originalFetch = globalThis.fetch
  try {
    globalThis.fetch = async () => new Response(null, { status: 404 })
    assert.equal(await api.getOrganizationSubscription(), null)
    globalThis.fetch = async () => new Response(null, { status: 403 })
    await assert.rejects(api.getOrganizationSubscription(), error => error.status === 403)
  } finally { globalThis.fetch = originalFetch }
})

test('descarga PDF presenta errores HTTP y rechaza contenido de tipo distinto', async () => {
  const originalFetch = globalThis.fetch
  try {
    globalThis.fetch = async () => new Response(JSON.stringify({ error: 'forbidden' }), {
      status: 403, headers: { 'Content-Type': 'application/json' },
    })
    await assert.rejects(api.getInvoicePdf('invoice-id'), /No tienes permiso para consultar facturas/)
    globalThis.fetch = async () => new Response('not a pdf', {
      status: 200, headers: { 'Content-Type': 'application/json' },
    })
    await assert.rejects(api.getInvoicePdf('invoice-id'), /no contiene un PDF/)
  } finally { globalThis.fetch = originalFetch }
})

test('el botón de PDF solo se muestra para documentos emitidos y se deshabilita durante la descarga', () => {
  const click = () => {}
  const hidden = renderToStaticMarkup(React.createElement(invoiceUi.InvoicePdfButton, {
    show: false, disabled: false, label: 'Descargar PDF', onClick: click,
  }))
  assert.equal(hidden, '')
  const visible = renderToStaticMarkup(React.createElement(invoiceUi.InvoicePdfButton, {
    show: true, disabled: true, label: 'Preparando PDF…', onClick: click,
  }))
  assert.match(visible, /Preparando PDF/)
  assert.match(visible, /disabled/)
})

test('Borradores y Facturas emitidas muestran solo sus estados, también para rectificativas y anuladas', () => {
  const rows = [
    { id: 'draft', status: 0, documentType: 0, customerName: 'Cliente borrador' },
    { id: 'issued', status: 1, documentType: 0, customerName: 'Cliente emitida', formattedNumber: 'FAC-42' },
    { id: 'corrective-draft', status: 0, documentType: 1, customerName: 'Cliente rectificación pendiente' },
    { id: 'corrective-issued', status: 1, documentType: 1, customerName: 'Cliente rectificación emitida' },
    { id: 'cancelled', status: 1, documentType: 0, customerName: 'Cliente anulada', isCancelled: true },
  ].map(row => ({ invoiceDate: '2026-11-16', totalAmount: 544.50, ...row }))
  const render = section => renderToStaticMarkup(React.createElement(invoiceWorkspace.InvoiceDocumentList,
    { section, items: rows, disabled: false, onOpen: () => {} }))
  const drafts = render('drafts')
  assert.match(drafts, /Cliente borrador/)
  assert.match(drafts, /Cliente rectificación pendiente/)
  assert.doesNotMatch(drafts, /Cliente emitida|Cliente rectificación emitida|Cliente anulada/)
  const issued = render('issued')
  assert.match(issued, /FAC-42.*Cliente emitida/)
  assert.match(issued, /Cliente rectificación emitida/)
  assert.match(issued, /Cliente anulada/)
  assert.doesNotMatch(issued, /Cliente borrador|Cliente rectificación pendiente/)
  assert.match(issued, /544\.50/)
})

test('detallar, editar, emitir y rectificar usan los endpoints existentes y mueven el documento por estado', async () => {
  const saved = {
    id: 'invoice-1', status: 0, documentType: 0, invoiceDate: '2026-11-16', customerId: 'client',
    billingRuleVersionId: 'fiscal', requestedGlobalDiscountAmount: 4.50, totalAmount: 544.50,
    lines: [{ productId: 'catalog', description: 'Servicio', quantity: 2, unitPrice: 225,
      discountType: 0, discountValue: 5, vatRuleCodeSnapshot: 'IVA' }],
  }
  const issued = { ...saved, status: 1, formattedNumber: 'FAC-42', issuedAt: '2026-11-16T11:00:00Z' }
  const corrective = { ...saved, id: 'corrective', documentType: 1, relatedInvoiceId: saved.id }
  const originalFetch = globalThis.fetch
  const calls = []
  globalThis.fetch = async (url, init) => {
    calls.push({ url, init })
    if (url.endsWith('/antiforgery')) return Response.json({ requestToken: 'test-token' })
    if (url.endsWith('/issue')) return Response.json(issued)
    if (url.endsWith('/rectifications')) return Response.json(corrective)
    return Response.json(saved)
  }
  try {
    const document = await api.getInvoice(saved.id)
    assert.equal(document.totalAmount, 544.50)
    const input = invoiceDocuments.draftInput(document,
      [{ id: 'fiscal', vatRules: [{ id: 'vat-id', code: 'IVA' }], exemptionReasons: [], withholdingRules: [] }])
    assert.deepEqual(input.lines[0], {
      productId: 'catalog', description: 'Servicio', quantity: 2, unitPrice: 225, discountPercent: 5,
      discountAmount: null, vatRuleId: 'vat-id', exemptionReasonId: null, withholdingRuleId: null,
    })
    assert.equal(input.globalDiscountAmount, 4.50)
    await api.updateInvoice(saved.id, input)
    const result = await api.issueInvoice(saved.id, 'series-1', 'issue-key-123')
    let list = invoiceDocuments.upsertInvoice([saved], result)
    assert.deepEqual(invoiceDocuments.documentsForSection(list, 'drafts'), [])
    assert.deepEqual(invoiceDocuments.documentsForSection(list, 'issued'), [issued])
    assert.equal(result.totalAmount, 544.50)
    list = invoiceDocuments.upsertInvoice(list, await api.createRectification(result.id, 'rectify-key-123'))
    assert.deepEqual(invoiceDocuments.documentsForSection(list, 'drafts'), [corrective])
    assert.deepEqual(invoiceDocuments.documentsForSection(list, 'issued'), [issued])
    assert.equal(invoiceDocuments.invoiceSection(99), undefined)
    assert.ok(calls.some(call => call.url === '/api/invoices/invoice-1' && call.init.method === 'PUT'))
    const issue = calls.find(call => call.url.endsWith('/issue'))
    assert.equal(issue.init.headers['X-CSRF-TOKEN'], 'test-token')
    assert.equal(issue.init.headers['Idempotency-Key'], 'issue-key-123')
    assert.deepEqual(JSON.parse(issue.init.body), { seriesId: 'series-1' })
    assert.ok(calls.some(call => call.url.endsWith('/rectifications') && call.init.headers['Idempotency-Key'] === 'rectify-key-123'))
  } finally { globalThis.fetch = originalFetch }
})

test('el detalle emitido carece de editor y una factura anulada solo conserva la descarga', () => {
  const invoice = { id: 'issued', status: 1, documentType: 0, formattedNumber: 'FAC-42',
    issuerBusinessName: 'Emisor histórico', customerName: 'Cliente', lines: [], taxBreakdowns: [],
    withholdingBreakdowns: [], taxableBase: 450, vatAmount: 94.5, withholdingAmount: 0, amountPayable: 544.5 }
  const render = detail => renderToStaticMarkup(React.createElement(invoiceUi.IssuedInvoiceManagement,
    { invoice: detail, operationKeys: new Map(), onUpdated() {}, onRectificationCreated() {}, onOpenRelated() {} }))
  const issued = render(invoice)
  assert.match(issued, /Emisor histórico/)
  assert.match(issued, /Descargar PDF/)
  assert.match(issued, /Crear rectificativa/)
  assert.match(issued, /Anular factura/)
  assert.doesNotMatch(issued, /<form|Guardar borrador|Emitir factura/)
  const cancelled = render({ ...invoice, isCancelled: true })
  assert.match(cancelled, /Descargar PDF/)
  assert.doesNotMatch(cancelled, /Crear rectificativa|Anular factura/)
  assert.equal(render({ ...invoice, status: 0 }), '')
})

test('las operaciones de facturación conservan la clave por documento y acción hasta completarse', () => {
  const keys = new Map()
  const key = invoiceDocuments.invoiceOperationKey(keys, 'rectify', 'document-1')
  assert.equal(invoiceDocuments.invoiceOperationKey(keys, 'rectify', 'document-1'), key)
  assert.notEqual(invoiceDocuments.invoiceOperationKey(keys, 'cancel', 'document-1'), key)
  assert.notEqual(invoiceDocuments.invoiceOperationKey(keys, 'rectify', 'document-2'), key)
  invoiceDocuments.completeInvoiceOperation(keys, 'rectify', 'document-1')
  assert.notEqual(invoiceDocuments.invoiceOperationKey(keys, 'rectify', 'document-1'), key)
})
