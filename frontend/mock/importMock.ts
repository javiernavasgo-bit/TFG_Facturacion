export const DEMO_SCENARIOS = [
  { id: 'success', label: 'Importación correcta' },
  { id: 'partial', label: 'Importación parcial' },
  { id: 'structural', label: 'Rechazo estructural' },
  { id: 'processing', label: 'Lote en procesamiento' },
  { id: 'empty', label: 'Historial vacío' },
  { id: 'paginated', label: 'Historial paginado' },
  { id: 'not-found', label: 'Lote inexistente (404)' },
  { id: 'unauthorized', label: 'Error de autenticación (401)' },
  { id: 'forbidden', label: 'Error de autorización (403)' },
  { id: 'too-large', label: 'Archivo demasiado grande (413)' },
  { id: 'internal', label: 'Error interno (500)' },
] as const

export type DemoScenario = typeof DEMO_SCENARIOS[number]['id']

export interface MockHttpResponse {
  status: number
  body: unknown
}

const baseTime = Date.parse('2026-10-21T09:30:00.000Z')
const demoUser = { id: 'd0000000-0000-4000-8000-000000000001', userName: 'usuario-demo', email: 'demo@example.test' }
const fiscalVersions = [
  { billingRuleVersionId: 'd0000000-0000-4000-8000-000000000101', versionNumber: 1, isLocked: true, effectiveFrom: '2026-01-01', effectiveTo: null },
  { billingRuleVersionId: 'd0000000-0000-4000-8000-000000000102', versionNumber: 2, isLocked: false, effectiveFrom: '2026-10-01', effectiveTo: null },
]

function dateAt(daysAgo: number): string {
  return new Date(baseTime - daysAgo * 24 * 60 * 60 * 1000).toISOString()
}

function makeResult(index: number, status: string, sourceRows: number[], invoiceId: string | null = null,
  errorCode: string | null = null, message: string | null = null,
  errorDetails: Array<{ code: string; message: string; rowNumber: number | null; field: string | null }> | null = null) {
  return {
    id: `d0000000-0000-4000-8000-${String(200 + index).padStart(12, '0')}`,
    operationId: `DEMO-OP-${String(index).padStart(3, '0')}`,
    status,
    invoiceId,
    errorCodes: errorCode ? [errorCode] : [],
    messages: message ? [message] : [],
    affectedFields: null,
    errorDetails,
    sourceRows,
  }
}

type MockResult = ReturnType<typeof makeResult>
interface MockBatch {
  id: string
  fileName: string
  receivedAt: string
  completedAt: string | null
  status: string
  initiatedBy: string | null
  totalOperations: number
  processedCount: number
  draftCreatedCount: number
  emittedCount: number
  rejectedCount: number
  duplicateCount: number
  failedCount: number
  errorCode: string | null
  errorMessage: string | null
  results: MockResult[]
}

function makeBatch(id: string, index: number, status: string, results: MockResult[], overrides: Partial<MockBatch> = {}): MockBatch {
  const processedCount = results.filter(x => x.status === 'Processed').length
  const rejectedCount = results.filter(x => x.status === 'Rejected').length
  const duplicateCount = results.filter(x => x.status === 'Duplicate').length
  const failedCount = results.filter(x => x.status === 'Failed').length
  const complete = !['Received', 'Processing'].includes(status)
  return {
    id,
    fileName: `demo-lote-${String(index).padStart(2, '0')}.csv`,
    receivedAt: dateAt(index),
    completedAt: complete ? dateAt(index - 1) : null,
    status,
    initiatedBy: demoUser.email,
    totalOperations: results.length,
    processedCount,
    draftCreatedCount: processedCount,
    emittedCount: 0,
    rejectedCount,
    duplicateCount,
    failedCount,
    errorCode: null,
    errorMessage: null,
    results,
    ...overrides,
  }
}

function successBatch(id = 'd0000000-0000-4000-8000-000000000301', index = 1): MockBatch {
  return makeBatch(id, index, 'Completed', [
    makeResult(1, 'Processed', [2, 3], 'd0000000-0000-4000-8000-000000000401'),
    makeResult(2, 'Processed', [4, 5], 'd0000000-0000-4000-8000-000000000402'),
    makeResult(3, 'Processed', [6], 'd0000000-0000-4000-8000-000000000403'),
  ], { emittedCount: 2 })
}

function partialBatch(id = 'd0000000-0000-4000-8000-000000000302', index = 2): MockBatch {
  return makeBatch(id, index, 'CompletedWithErrors', [
    makeResult(1, 'Processed', [2, 3], 'd0000000-0000-4000-8000-000000000411'),
    makeResult(2, 'Rejected', [4], null, 'customer_not_found',
      'customer_not_found; quantity_zero; negative_unit_price', [
        { code: 'customer_not_found', message: 'No existe un cliente con ese código en la organización.', rowNumber: 4, field: 'Codigo_Cliente' },
        { code: 'quantity_zero', message: 'La cantidad no puede ser cero.', rowNumber: 4, field: 'Cantidad' },
        { code: 'negative_unit_price', message: 'El precio unitario no puede ser negativo.', rowNumber: null, field: null },
      ]),
    makeResult(3, 'Duplicate', [5, 6]),
    makeResult(4, 'Failed', [7], null, 'processing_failed', 'Error técnico simulado al guardar el borrador.'),
  ])
}

function structuralBatch(id = 'd0000000-0000-4000-8000-000000000303', index = 3): MockBatch {
  return makeBatch(id, index, 'StructuralRejected', [], {
    initiatedBy: null,
    errorCode: 'missing_required_headers',
    errorMessage: 'Faltan cabeceras obligatorias en el archivo ficticio.',
  })
}

function processingBatch(id = 'd0000000-0000-4000-8000-000000000304', index = 4): MockBatch {
  return makeBatch(id, index, 'Processing', [
    makeResult(1, 'Processed', [2], 'd0000000-0000-4000-8000-000000000421'),
    makeResult(2, 'Processing', [3, 4]),
  ])
}

function importResponse(batch: MockBatch, isComplete = batch.status !== 'Processing') {
  return {
    importBatchId: batch.id,
    status: batch.status,
    isComplete,
    totalOperations: batch.totalOperations,
    processedCount: batch.processedCount,
    rejectedCount: batch.rejectedCount,
    duplicateCount: batch.duplicateCount,
    failedCount: batch.failedCount,
    errorCode: batch.errorCode,
    messages: batch.errorMessage ? [batch.errorMessage] : [],
    issues: batch.results.map(result => ({
      operationId: result.operationId,
      status: result.status,
      code: result.errorCodes[0] ?? null,
      message: result.messages[0] ?? null,
      sourceRows: result.sourceRows,
    })),
  }
}

function historyItem(batch: MockBatch) {
  const { results: _results, draftCreatedCount: _draftCreatedCount, errorCode: _errorCode, errorMessage: _errorMessage, ...item } = batch
  return item
}

function paginatedBatch(index: number) {
  const id = `d0000000-0000-4000-8000-${String(1000 + index).padStart(12, '0')}`
  const statuses = ['Completed', 'CompletedWithErrors', 'Processing', 'StructuralRejected']
  const status = statuses[(index - 1) % statuses.length]
  const results = status === 'StructuralRejected' ? [] : [makeResult(index, status === 'Processing' ? 'Processing' : 'Processed', [index + 1])]
  const batch = makeBatch(id, index, status, results, status === 'StructuralRejected'
    ? { errorCode: 'missing_required_headers', errorMessage: 'Cabeceras incompletas en el lote ficticio.' }
    : {})
  return batch
}

export function createImportMockRuntime() {
  let scenario: DemoScenario = 'success'
  let sequence = 0
  let lastBatch: MockBatch | null = null

  function reset(nextScenario: DemoScenario = 'success') {
    scenario = nextScenario
    sequence = 0
    lastBatch = null
  }

  function getScenario() { return scenario }

  function pageItems(page: number, pageSize: number) {
    if (scenario === 'empty') return { items: [], page, pageSize, totalCount: 0, totalPages: 0 }
    if (scenario === 'paginated') {
      const totalCount = 47
      const totalPages = Math.ceil(totalCount / pageSize)
      const items = Array.from({ length: totalCount }, (_, i) => paginatedBatch(totalCount - i))
        .sort((a, b) => b.receivedAt.localeCompare(a.receivedAt))
        .slice((page - 1) * pageSize, page * pageSize)
        .map(historyItem)
      return { items, page, pageSize, totalCount, totalPages }
    }

    const batches = [
      ...(lastBatch ? [lastBatch] : []),
      partialBatch(),
      successBatch(),
    ]
    if (scenario === 'structural') batches.unshift(structuralBatch())
    if (scenario === 'processing') batches.unshift(processingBatch())
    return { items: batches.slice((page - 1) * pageSize, page * pageSize).map(historyItem), page, pageSize, totalCount: batches.length, totalPages: Math.ceil(batches.length / pageSize) }
  }

  function createUploadResult() {
    sequence++
    const id = `d0000000-0000-4000-8000-${String(5000 + sequence).padStart(12, '0')}`
    let batch: MockBatch
    let status = 200
    switch (scenario) {
      case 'partial': batch = partialBatch(id, sequence); break
      case 'structural': batch = structuralBatch(id, sequence); status = 400; break
      case 'processing': batch = processingBatch(id, sequence); break
      case 'too-large':
        batch = structuralBatch(id, sequence)
        batch.errorCode = 'file_too_large'
        batch.errorMessage = 'El archivo ficticio supera el límite permitido.'
        status = 413
        break
      case 'internal':
        batch = makeBatch(id, sequence, 'Failed', [makeResult(1, 'Failed', [2], null, 'invoice_import_failed', 'Error interno ficticio.')])
        batch.errorCode = 'invoice_import_failed'
        batch.errorMessage = 'No se pudo completar la importación ficticia.'
        status = 500
        break
      default: batch = successBatch(id, sequence)
    }
    lastBatch = batch
    return { status, body: importResponse(batch, batch.status !== 'Processing') }
  }

  function handle(method: string, pathname: string, search = ''): MockHttpResponse {
    const verb = method.toUpperCase()
    if (pathname === '/api/account/me' && verb === 'GET') return { status: 200, body: demoUser }
    if (pathname === '/api/account/antiforgery' && verb === 'GET') return { status: 200, body: { requestToken: 'fictitious-demo-token' } }
    if (pathname === '/api/imports/fiscal-rule-versions' && verb === 'GET') return { status: 200, body: fiscalVersions }

    if (pathname.startsWith('/api/imports')) {
      if (scenario === 'unauthorized') return { status: 401, body: { title: 'Sesión ficticia no válida.' } }
      if (scenario === 'forbidden') return { status: 403, body: { title: 'Permiso ficticio denegado.' } }
    }

    if (pathname === '/api/imports' && verb === 'POST') return createUploadResult()
    if (pathname === '/api/imports' && verb === 'GET') {
      const params = new URLSearchParams(search)
      const page = Math.max(1, Number(params.get('page')) || 1)
      const pageSize = Math.min(100, Math.max(1, Number(params.get('pageSize')) || 20))
      return { status: 200, body: pageItems(page, pageSize) }
    }

    const detailMatch = pathname.match(/^\/api\/imports\/([\da-f-]+)$/i)
    if (detailMatch && verb === 'GET') {
      const id = detailMatch[1]
      if (scenario === 'not-found') return { status: 404, body: { title: 'No se encontró el lote ficticio.' } }
      const pageIndex = scenario === 'paginated' ? Number(id.split('-').at(-1)) - 1000 : Number.NaN
      const pagedBatch = Number.isInteger(pageIndex) && pageIndex >= 1 && pageIndex <= 47
        ? paginatedBatch(pageIndex)
        : null
      const batch = lastBatch?.id === id
        ? lastBatch
        : pagedBatch ?? [partialBatch(), successBatch(), structuralBatch(), processingBatch()].find(item => item.id === id)
      return batch ? { status: 200, body: batch } : { status: 404, body: { title: 'No se encontró el lote ficticio.' } }
    }
    return { status: 404, body: { title: 'Endpoint no incluido en el entorno mock.' } }
  }

  return { getScenario, reset, pageItems, createUploadResult, handle }
}
