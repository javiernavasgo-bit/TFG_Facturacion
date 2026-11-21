export const IMPORT_MAX_FILE_BYTES = 10 * 1024 * 1024

const ALLOWED_EXTENSIONS = new Set(['.csv', '.xlsx'])

const STATUS_DETAILS = {
  Received: { label: 'Recibida', tone: 'neutral' },
  StructuralRejected: { label: 'Archivo rechazado', tone: 'danger' },
  Processing: { label: 'En proceso', tone: 'working' },
  Completed: { label: 'Completada', tone: 'success' },
  CompletedWithErrors: { label: 'Completada con incidencias', tone: 'warning' },
  Failed: { label: 'Fallida', tone: 'danger' },
  Pending: { label: 'Pendiente', tone: 'neutral' },
  Processed: { label: 'Procesada · borrador creado', tone: 'success' },
  Rejected: { label: 'Rechazada', tone: 'warning' },
  Duplicate: { label: 'Duplicada', tone: 'neutral' },
}

export function validateImportFile(fileName, size) {
  const extension = fileName.slice(fileName.lastIndexOf('.')).toLowerCase()
  if (!ALLOWED_EXTENSIONS.has(extension)) {
    return { valid: false, message: 'Selecciona un archivo CSV o XLSX.' }
  }
  if (size <= 0) return { valid: false, message: 'El archivo está vacío.' }
  if (size > IMPORT_MAX_FILE_BYTES) {
    return { valid: false, message: 'El archivo supera el límite de 10 MiB.' }
  }
  return { valid: true, message: '' }
}

export function formatFileSize(bytes) {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toLocaleString('es-ES', { maximumFractionDigits: 1 })} KiB`
  }
  return `${(bytes / (1024 * 1024)).toLocaleString('es-ES', { maximumFractionDigits: 2 })} MiB`
}

export function getImportStatus(status) {
  if (status === 'Failed') return { label: 'Error técnico', tone: 'danger' }
  return STATUS_DETAILS[status] ?? { label: 'Estado desconocido', tone: 'neutral' }
}

export function formatImportDate(value) {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return '—'
  return new Intl.DateTimeFormat('es-ES', {
    dateStyle: 'medium',
    timeStyle: 'short',
    timeZone: 'Europe/Madrid',
  }).format(date)
}

export function createSubmitGate() {
  let pending = false
  return async function run(action) {
    if (pending) return false
    pending = true
    try {
      await action()
      return true
    } finally {
      pending = false
    }
  }
}
