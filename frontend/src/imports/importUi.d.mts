export const IMPORT_MAX_FILE_BYTES: number

export function validateImportFile(fileName: string, size: number): {
  valid: boolean
  message: string
}

export function formatFileSize(bytes: number): string

export function getImportStatus(status: string): { label: string; tone: string }

export function formatImportDate(value: string | null): string

export function createSubmitGate(): (action: () => Promise<void>) => Promise<boolean>
