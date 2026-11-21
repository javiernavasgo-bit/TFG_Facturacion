import { useEffect, useRef, useState } from 'react'
import type { ChangeEvent, FormEvent } from 'react'
import {
  getImportHistoryDetail,
  listImportBillingRuleVersions,
  listImportHistory,
  uploadImport,
} from '../services/api'
import type {
  ImportBatchResponse,
  ImportBillingRuleVersionOption,
  ImportHistoryDetail,
  ImportHistoryItem,
  ImportHistoryPage,
  ImportResultHistoryItem,
} from '../services/api'
import {
  createSubmitGate,
  formatFileSize,
  formatImportDate,
  getImportStatus,
  validateImportFile,
} from '../imports/importUi.mjs'

interface ImportScreenProps {
  onImported: () => void
  onOpenHistory: () => void
  onOpenDetail: (id: string) => void
}

interface HistoryScreenProps {
  refreshKey: number
  onImport: () => void
  onOpenDetail: (id: string) => void
}

interface DetailScreenProps {
  id: string
  onBack: () => void
}

export function ImportStatusBadge({ status }: { status: string }) {
  const detail = getImportStatus(status)
  return <span className={`import-status tone-${detail.tone}`}>{detail.label}</span>
}

export function ImportSummary({ result, onOpenDetail, onOpenHistory }: {
  result: ImportBatchResponse
  onOpenDetail: (id: string) => void
  onOpenHistory: () => void
}) {
  return <section className="import-result" aria-label="Resultado de la importación">
    <div className="import-heading-row">
      <div><p className="eyebrow">RESULTADO</p><h3>Importación {result.importBatchId}</h3></div>
      <ImportStatusBadge status={result.status} />
    </div>
    {!result.isComplete && <p className="import-progress" role="status">El lote sigue en procesamiento. Consulta el detalle para revisar su estado.</p>}
    <div className="import-counts">
      <Count label="Operaciones" value={result.totalOperations} />
      <Count label="Procesadas" value={result.processedCount} />
      <Count label="Rechazadas" value={result.rejectedCount} />
      <Count label="Duplicadas" value={result.duplicateCount} />
      <Count label="Fallidas" value={result.failedCount} />
    </div>
    {result.messages.length > 0 && <ul className="import-messages">{result.messages.map((message, index) => <li key={`${message}-${index}`}>{message}</li>)}</ul>}
    {result.issues.length > 0 && <div className="import-issues">
      <h4>Incidencias por operación</h4>
      {result.issues.map((issue, index) => <article className="import-issue" key={`${issue.operationId}-${index}`}>
        <div className="import-heading-row"><strong>{issue.operationId}</strong><ImportStatusBadge status={issue.status} /></div>
        {issue.code && <p><span className="detail-label">Código:</span> {issue.code}</p>}
        {issue.message && <p>{issue.message}</p>}
        {issue.sourceRows.length > 0 && <p><span className="detail-label">Filas:</span> {issue.sourceRows.join(', ')}</p>}
      </article>)}
    </div>}
    <div className="import-actions">
      <button type="button" className="button secondary" onClick={() => onOpenDetail(result.importBatchId)}>Ver detalle</button>
      <button type="button" className="button secondary" onClick={onOpenHistory}>Ir al historial</button>
    </div>
  </section>
}

export function ImportScreen({ onImported, onOpenHistory, onOpenDetail, visible = true, fiscalRevision = 0 }: ImportScreenProps & {
  visible?: boolean; fiscalRevision?: number
}) {
  const [versions, setVersions] = useState<ImportBillingRuleVersionOption[]>([])
  const [loadedFiscalRevision, setLoadedFiscalRevision] = useState(-1)
  const versionsLoading = loadedFiscalRevision !== fiscalRevision
  const [versionsError, setVersionsError] = useState('')
  const [versionId, setVersionId] = useState('')
  const [file, setFile] = useState<File | null>(null)
  const [fileError, setFileError] = useState('')
  const [uploadError, setUploadError] = useState('')
  const [result, setResult] = useState<ImportBatchResponse | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const submitGate = useRef(createSubmitGate())

  useEffect(() => {
    if (!visible) return
    let active = true
    listImportBillingRuleVersions().then(options => {
      if (active) { setVersions(options); setVersionsError('') }
    }).catch(reason => {
      if (active) {
        setVersions([])
        setVersionsError(reason instanceof Error ? reason.message : 'No se pudieron consultar las versiones fiscales.')
      }
    }).finally(() => {
      if (active) setLoadedFiscalRevision(fiscalRevision)
    })
    return () => { active = false }
  }, [visible, fiscalRevision])

  function selectFile(event: ChangeEvent<HTMLInputElement>) {
    const selected = event.currentTarget.files?.[0] ?? null
    event.currentTarget.value = ''
    setResult(null)
    setUploadError('')
    if (!selected) return
    const validation = validateImportFile(selected.name, selected.size)
    if (!validation.valid) {
      setFile(null)
      setFileError(validation.message)
      return
    }
    setFile(selected)
    setFileError('')
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!file || !versionId || versionsLoading || versionsError || submitting) return

    await submitGate.current(async () => {
      setSubmitting(true)
      setUploadError('')
      setResult(null)
      try {
        const outcome = await uploadImport(file, versionId)
        setResult(outcome)
        onImported()
      } catch (reason) {
        setUploadError(reason instanceof Error ? reason.message : 'No se pudo completar la importación.')
      } finally {
        setSubmitting(false)
      }
    })
  }

  return <section className="import-view" aria-labelledby="import-title">
    <div className="customer-heading"><div><p className="eyebrow">IMPORTACIÓN</p><h2 id="import-title">Importar facturas</h2></div>
      <button type="button" className="button secondary" onClick={onOpenHistory}>Ver historial</button></div>
    <p className="muted">El archivo crea borradores. Podrás revisarlos y emitirlos después desde el flujo habitual.</p>
    <div className="import-limits"><strong>Formatos CSV y XLSX</strong><span>Máximo 10 MiB por archivo, 50 MiB expandidos para XLSX y 100.000 filas.</span></div>

    <form onSubmit={submit} className="import-form">
      <label>Archivo CSV o XLSX
        <input type="file" accept=".csv,.xlsx,text/csv,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
          onChange={selectFile} disabled={submitting} aria-describedby="import-file-help" />
      </label>
      <p id="import-file-help" className="muted">Se conservará el nombre para identificar el lote; el archivo no se almacena para descargarlo desde el historial.</p>
      {file && <div className="selected-file"><div><strong>{file.name}</strong><span>{formatFileSize(file.size)}</span></div>
        <button type="button" className="button secondary" onClick={() => { setFile(null); setFileError(''); setResult(null) }} disabled={submitting}>Retirar</button></div>}
      {fileError && <p className="error" role="alert">{fileError}</p>}

      <label>Versión de reglas fiscales
        <select value={versionId} onChange={event => setVersionId(event.target.value)} disabled={versionsLoading || versionsError !== '' || submitting} required>
          <option value="">Selecciona una versión</option>
          {versions.map(version => <option key={version.billingRuleVersionId} value={version.billingRuleVersionId}>
            {versionLabel(version)}
          </option>)}
        </select>
      </label>
      {versionsLoading && <p className="muted" role="status">Cargando versiones fiscales…</p>}
      {versionsError && <p className="error" role="alert">{versionsError}</p>}
      {!versionsLoading && !versionsError && versions.length === 0 && <p className="muted">No hay versiones fiscales disponibles para importar.</p>}
      {uploadError && <p className="error" role="alert">{uploadError}</p>}

      <button className="button" disabled={!file || !versionId || submitting || versionsLoading || versionsError !== ''}>
        {submitting ? 'Procesando archivo…' : 'Importar como borradores'}
      </button>
    </form>
    {result && <ImportSummary result={result} onOpenDetail={onOpenDetail} onOpenHistory={onOpenHistory} />}
  </section>
}

function versionLabel(version: ImportBillingRuleVersionOption) {
  const dates = [
    version.effectiveFrom ? `desde ${version.effectiveFrom}` : '',
    version.effectiveTo ? `hasta ${version.effectiveTo}` : '',
  ].filter(Boolean).join(' · ')
  const lockState = version.isLocked ? 'Bloqueada' : 'Editable'
  return [`Versión ${version.versionNumber}`, dates, lockState].filter(Boolean).join(' — ')
}

function Count({ label, value }: { label: string; value: number }) {
  return <div className="import-count"><span>{label}</span><strong>{value}</strong></div>
}

function displayInitiator(initiatedBy: string | null | undefined) {
  return initiatedBy?.trim() || 'No disponible'
}

export function HistoryScreen({ refreshKey, onImport, onOpenDetail }: HistoryScreenProps) {
  const [page, setPage] = useState(1)
  const [data, setData] = useState<ImportHistoryPage | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true
    listImportHistory(page, 20).then(result => {
      if (active) { setData(result); setError('') }
    }).catch(reason => {
      if (active) setError(reason instanceof Error ? reason.message : 'No se pudo cargar el historial.')
    }).finally(() => { if (active) setLoading(false) })
    return () => { active = false }
  }, [page, refreshKey])

  return <section className="import-view" aria-labelledby="history-title">
    <div className="customer-heading"><div><p className="eyebrow">IMPORTACIÓN</p><h2 id="history-title">Historial de importaciones</h2></div>
      <button type="button" className="button secondary" onClick={onImport}>Nueva importación</button></div>
    {loading && <p className="muted" role="status">Cargando historial…</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {!loading && !error && data && data.totalCount === 0 && <div className="empty-state"><h3>Aún no hay importaciones</h3><p className="muted">Cuando cargues un archivo, aparecerá aquí.</p><button className="button" onClick={onImport}>Importar un archivo</button></div>}
    {!loading && !error && data && data.totalCount > 0 && <>
      <p className="muted">{data.totalCount} lotes · Página {data.page} de {data.totalPages}</p>
      <ImportHistoryTable items={data.items} onOpenDetail={onOpenDetail} />
      <div className="pagination" aria-label="Paginación del historial">
        <button type="button" className="button secondary" onClick={() => { setLoading(true); setPage(current => Math.max(1, current - 1)) }} disabled={data.page <= 1 || loading}>Anterior</button>
        <span>Página {data.page} de {data.totalPages}</span>
        <button type="button" className="button secondary" onClick={() => { setLoading(true); setPage(current => Math.min(data.totalPages, current + 1)) }} disabled={data.page >= data.totalPages || loading}>Siguiente</button>
      </div>
    </>}
  </section>
}

export function ImportHistoryTable({ items, onOpenDetail }: {
  items: ImportHistoryItem[]
  onOpenDetail: (id: string) => void
}) {
  return <div className="import-table-wrap"><table className="import-table"><thead><tr>
    <th>Fecha</th><th>Archivo</th><th>Estado</th><th>Operaciones</th><th>Procesadas</th><th>Rechazadas</th><th>Duplicadas</th><th>Fallidas</th><th>Emitidas posteriormente</th><th></th>
  </tr></thead><tbody>{items.map(item => <HistoryRow key={item.id} item={item} onOpenDetail={onOpenDetail} />)}</tbody></table></div>
}

export function HistoryRow({ item, onOpenDetail }: { item: ImportHistoryItem; onOpenDetail: (id: string) => void }) {
  return <tr>
    <td>{formatImportDate(item.receivedAt)}</td><td className="file-name-cell">
      <span className="history-file-name">{item.fileName}</span>
      <span className="history-initiator"><span>Iniciada por:</span> {displayInitiator(item.initiatedBy)}</span>
    </td>
    <td><ImportStatusBadge status={item.status} /></td><td>{item.totalOperations}</td><td>{item.processedCount}</td>
    <td>{item.rejectedCount}</td><td>{item.duplicateCount}</td><td>{item.failedCount}</td>
    <td aria-label={`Emitidas posteriormente: ${item.emittedCount}`}>{item.emittedCount}</td>
    <td><button type="button" className="link-button" onClick={() => onOpenDetail(item.id)}>Detalle</button></td>
  </tr>
}

export function ImportBatchHistorySummary({ detail }: { detail: ImportHistoryDetail }) {
  return <>
    <div className="customer-heading"><div><p className="eyebrow">LOTE DE IMPORTACIÓN</p><h2 id="detail-title">{detail.fileName}</h2></div><ImportStatusBadge status={detail.status} /></div>
    <dl className="import-meta">
      <div><dt>Identificador</dt><dd>{detail.id}</dd></div>
      <div><dt>Fecha de importación</dt><dd>{formatImportDate(detail.receivedAt)}</dd></div>
      <div><dt>Finalización</dt><dd>{formatImportDate(detail.completedAt)}</dd></div>
      <div><dt>Iniciada por</dt><dd>{displayInitiator(detail.initiatedBy)}</dd></div>
    </dl>
    {detail.errorMessage && <p className="error">{detail.errorMessage}</p>}
    <div className="import-counts">
      <Count label="Operaciones" value={detail.totalOperations} /><Count label="Procesadas" value={detail.processedCount} />
      <Count label="Rechazadas" value={detail.rejectedCount} /><Count label="Duplicadas" value={detail.duplicateCount} />
      <Count label="Fallidas" value={detail.failedCount} /><Count label="Emitidas posteriormente" value={detail.emittedCount} />
    </div>
  </>
}

export function DetailScreen({ id, onBack }: DetailScreenProps) {
  const [detail, setDetail] = useState<ImportHistoryDetail | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true
    getImportHistoryDetail(id).then(value => { if (active) setDetail(value) })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'No se pudo cargar el detalle.') })
      .finally(() => { if (active) setLoading(false) })
    return () => { active = false }
  }, [id])

  return <section className="import-view" aria-labelledby="detail-title">
    <button type="button" className="link-button back-link" onClick={onBack}>← Volver al historial</button>
    {loading && <p className="muted" role="status">Cargando detalle…</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {detail && <>
      <ImportBatchHistorySummary detail={detail} />
      {detail.results.length === 0 ? <p className="muted">Este lote no tiene resultados individuales.</p> : <div className="import-result-list">
        <h3>Resultados por operación</h3>
        {detail.results.map(item => <ImportResultHistoryRow key={item.id} item={item} />)}
      </div>}
    </>}
  </section>
}

export function ImportResultHistoryRow({ item }: { item: ImportResultHistoryItem }) {
  const structuredErrors = item.errorDetails?.length ? item.errorDetails : null
  const legacy = structuredErrors ? null : getLegacyErrorPresentation(item)

  return <article className="import-issue">
    <div className="import-heading-row"><div><p className="eyebrow">ID_OPERACION</p><strong>{item.operationId}</strong></div><ImportStatusBadge status={item.status} /></div>
    {item.invoiceId && <p><span className="detail-label">Factura:</span> {item.invoiceId}</p>}
    {structuredErrors && <section className="import-structured-errors" aria-label="Errores de validación">
      <h4>Errores de validación</h4>
      <ol>{structuredErrors.map((error, index) => <li key={`${error.code}-${error.rowNumber ?? 'sin-fila'}-${index}`}>
        <p className="import-error-message">{error.message}</p>
        <p className="import-error-meta"><span><span className="detail-label">Código:</span> {error.code}</span>
          {error.rowNumber != null && <span><span className="detail-label">Fila:</span> {error.rowNumber}</span>}
          {error.field && <span><span className="detail-label">Campo:</span> {error.field}</span>}
        </p>
      </li>)}</ol>
    </section>}
    {legacy && legacy.codes.length > 0 &&
      <p><span className="detail-label">{item.status === 'Failed' ? 'Código técnico:' : 'Código:'}</span> {legacy.codes.join(', ')}</p>}
    {legacy?.messages.map((message, index) => <p key={`${message}-${index}`}>
      <span className="detail-label">{item.status === 'Failed' ? 'Detalle técnico:' : 'Detalle disponible:'}</span> {message}
    </p>)}
    {!structuredErrors && item.affectedFields && item.affectedFields.length > 0 &&
      <p><span className="detail-label">Campos:</span> {item.affectedFields.join(', ')}</p>}
    {item.sourceRows.length > 0 && <p><span className="detail-label">Filas de origen:</span> {item.sourceRows.join(', ')}</p>}
    {!structuredErrors && !legacy?.codes.length && !legacy?.messages.length && item.sourceRows.length === 0 &&
      <p className="muted">Sin incidencias adicionales disponibles.</p>}
  </article>
}

function getLegacyErrorPresentation(item: ImportResultHistoryItem) {
  const messages = item.messages.filter(message => message.trim().length > 0)
  const codeLike = /^[a-z][a-z0-9]*(?:_[a-z0-9]+)+$/
  const codesFromMessages = messages.flatMap(message => {
    const parts = message.split(/\s*;\s*/).filter(Boolean)
    return parts.length > 0 && parts.every(part => codeLike.test(part)) ? parts : []
  })
  const codes = [...new Set([...item.errorCodes, ...codesFromMessages])]
  const explanatoryMessages = messages.filter(message => {
    const parts = message.split(/\s*;\s*/).filter(Boolean)
    return !(parts.length > 0 && parts.every(part => codeLike.test(part)))
  })

  return { codes, messages: explanatoryMessages }
}
