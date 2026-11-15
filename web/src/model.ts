export type Volume = { id: string; label: string; totalBytes: number; freeBytes: number }
export type Process = { id: string; name: string; pid: number; workingSetBytes: number; canClose: boolean }
export type Memory = {
  totalBytes: number
  availableBytes: number
  standbyBytes?: number
  freeBytes?: number
  commitBytes?: number
  commitLimitBytes?: number
  pagesInPerSecond?: number
}
export type MemorySample = { at: number; usedPercent: number }
export type ApplicationSample = { at: number; bytes: number }
export type AppFootprint = { processCount: number; privateResidentBytes?: number; privateCommitBytes?: number }
export type AppProcess = { pid: number; name: string; privateResidentBytes?: number; privateCommitBytes?: number; workingSetBytes?: number }
export type Application = AppFootprint & { id: string; name: string; processes: AppProcess[] }
export type Snapshot = {
  at: string
  memory: Memory
  applications?: Application[]
  appFootprint?: AppFootprint
  volumes: Volume[]
  processes: Process[]
}
export type Entry = { id: string; name: string; path: string; bytes: number; kind: 'folder' | 'file'; isPartial?: boolean }
export type Candidate = { id: string; name: string; path: string; bytes: number; volumeId: string }
export type ScanRequest = { mode: 'quick' | 'deep'; volumeId?: string }
export type ScanPriority = { name: string; path: string; reason: string }
export type Scan = {
  mode?: ScanRequest['mode']
  scopeLabel?: string
  priorities?: ScanPriority[]
  limited?: boolean
  hasChanges?: boolean
  volumeId?: string
  status: 'idle' | 'running' | 'complete' | 'cancelled' | 'error'
  phase: string
  files: number
  folders: number
  skipped: number
  currentPath: string
  volumes: { id: string; entries: Entry[] }[]
  temporary: Candidate[]
  largeFiles: (Candidate & { canRecycle: boolean })[]
  excluded?: number
  unavailable?: number
  scannedBytes?: number
  temporaryCount?: number
  temporaryBytes?: number
  largeFileCount?: number
  largeFileBytes?: number
  error?: string
}
export type Recycle = { itemCount: number; bytes: number; available: boolean }
export type ActionKind = 'deleteTemp' | 'recycle' | 'emptyRecycle' | 'closeApp'
export type ActionRequest = { kind: ActionKind; ids: string[]; volumeId?: string }
export type Preview = {
  token: string
  kind: ActionKind
  estimatedBytes: number
  detail: string
  items: { id: string; label: string; bytes?: number; path?: string }[]
}
export type Receipt = {
  kind: ActionKind
  at: string
  items: { id: string; label: string; status: 'success' | 'skipped' | 'failed'; detail: string }[]
  beforeBytes?: number
  afterBytes?: number
  volumeId?: string
}
export const actionTitles: Record<ActionKind, string> = {
  deleteTemp: '删除临时文件', recycle: '移入回收站', emptyRecycle: '清空回收站', closeApp: '请求关闭应用',
}

export function bytes(value?: number): string {
  if (value === undefined || !Number.isFinite(value) || value < 0) return '—'
  if (value < 1024) return new Intl.NumberFormat('zh-CN').format(value) + ' B'
  const units = ['KB', 'MB', 'GB', 'TB', 'PB']
  const power = Math.min(Math.floor(Math.log(value) / Math.log(1024)), units.length)
  const scaled = value / 1024 ** power
  return new Intl.NumberFormat('zh-CN', {
    maximumFractionDigits: scaled >= 100 ? 0 : scaled >= 10 ? 1 : 2,
  }).format(scaled) + ' ' + units[power - 1]
}

export function percent(part: number, total: number): number {
  return total > 0 ? Math.round(Math.max(0, Math.min(1, part / total)) * 100) : 0
}

export function timeLabel(at: string): string {
  const date = new Date(at)
  return Number.isNaN(date.valueOf()) ? '—' : date.toLocaleTimeString('zh-CN', { hour12: false })
}

export function scanText(scan: Scan): string {
  switch (scan.status) {
    case 'running': return ({ preparing: '正在准备分析', priority: '正在检查旧临时文件', folders: '正在抽查优先文件夹', volumes: '正在统计磁盘目录' } as Record<string, string>)[scan.phase] || '正在分析磁盘'
    case 'complete': return '磁盘分析完成'
    case 'cancelled': return '扫描已停止'
    case 'error': return '扫描未完成'
    default: return '准备分析'
  }
}
