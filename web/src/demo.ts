import type { ActionKind, Application, AppProcess, Candidate, Entry, Process, Receipt, Scan, ScanPriority, ScanRequest, Volume } from './model'

const GB = 1024 ** 3
const MB = 1024 ** 2
const exampleVolumes: Volume[] = [
  { id: 'C:', label: 'Windows', totalBytes: 476.8 * GB, freeBytes: 74.6 * GB },
  { id: 'D:', label: '资料盘', totalBytes: 953.9 * GB, freeBytes: 514.2 * GB },
]
const processes: Process[] = [
  { id: 'demo-app-1', name: 'Microsoft Edge', pid: 4312, workingSetBytes: 2.38 * GB, canClose: true },
  { id: 'demo-app-2', name: 'Visual Studio Code', pid: 7296, workingSetBytes: 1.42 * GB, canClose: true },
  { id: 'demo-app-3', name: '视频编辑器', pid: 8260, workingSetBytes: 1.18 * GB, canClose: true },
  { id: 'demo-app-4', name: '文件资源管理器', pid: 1240, workingSetBytes: 386 * MB, canClose: false },
  { id: 'demo-app-5', name: '桌面窗口管理器', pid: 990, workingSetBytes: 215 * MB, canClose: false },
]
const folders = (volume: string, names: [string, number][], parent = volume + '\\'): Entry[] =>
  names.map(([name, size]) => ({ id: 'dir:' + parent + name, name, path: parent + name, bytes: size * GB, kind: 'folder' }))

const cRoot = folders('C:', [['Users', 163.2], ['Program Files', 89.4], ['Windows', 65.4], ['ProgramData', 42.8], ['Program Files (x86)', 35.2], ['其他可读目录', 6.2]])
const dRoot = folders('D:', [['项目', 165.1], ['媒体素材', 109.8], ['归档', 98.1], ['软件安装包', 50.2], ['文档', 16.5]])
const directoryEntries = new Map<string, Entry[]>([
  [cRoot[0].id, folders('C:', [['演示用户', 162.7], ['Public', 0.5]], 'C:\\Users\\')],
  [cRoot[1].id, folders('C:', [['应用程序', 69.8], ['公共组件', 19.6]], 'C:\\Program Files\\')],
  ['dir:C:\\Users\\演示用户', folders('C:', [['AppData', 68.7], ['Downloads', 52.1], ['Documents', 26.8], ['Desktop', 15.1]], 'C:\\Users\\演示用户\\')],
  [dRoot[0].id, folders('D:', [['网站开发', 102.7], ['视频制作', 46.4], ['归档项目', 16]], 'D:\\项目\\')],
])
const temporary: Candidate[] = [
  { id: 'demo-temp-1', name: 'render-chunks.tmp', path: 'C:\\Users\\演示用户\\AppData\\Local\\Temp\\render-chunks.tmp', bytes: 1.28 * GB, volumeId: 'C:' },
  { id: 'demo-temp-2', name: 'setup-download.tmp', path: 'C:\\Users\\演示用户\\AppData\\Local\\Temp\\setup-download.tmp', bytes: 870 * MB, volumeId: 'C:' },
  { id: 'demo-temp-3', name: 'editor-preview.tmp', path: 'C:\\Users\\演示用户\\AppData\\Local\\Temp\\editor-preview.tmp', bytes: 680 * MB, volumeId: 'C:' },
  { id: 'demo-temp-4', name: 'app-extract.tmp', path: 'C:\\Users\\演示用户\\AppData\\Local\\Temp\\app-extract.tmp', bytes: 439 * MB, volumeId: 'C:' },
  { id: 'demo-temp-5', name: 'image-cache.tmp', path: 'C:\\Users\\演示用户\\AppData\\Local\\Temp\\image-cache.tmp', bytes: 182 * MB, volumeId: 'C:' },
]
const largeFiles: Scan['largeFiles'] = [
  { id: 'demo-large-1', name: '多机位素材归档.zip', path: 'D:\\归档\\多机位素材归档.zip', bytes: 18.4 * GB, volumeId: 'D:', canRecycle: true },
  { id: 'demo-large-2', name: '旅行视频原片.mp4', path: 'D:\\媒体素材\\旅行视频原片.mp4', bytes: 12.1 * GB, volumeId: 'D:', canRecycle: true },
  { id: 'demo-large-3', name: '旧版系统镜像.iso', path: 'C:\\Users\\演示用户\\Downloads\\旧版系统镜像.iso', bytes: 5.8 * GB, volumeId: 'C:', canRecycle: true },
  { id: 'demo-large-4', name: '项目备份.7z', path: 'C:\\Users\\演示用户\\Downloads\\项目备份.7z', bytes: 2.42 * GB, volumeId: 'C:', canRecycle: true },
]
const bucket = new Map([['C:', { itemCount: 8, bytes: 1.18 * GB, available: true }], ['D:', { itemCount: 3, bytes: 447 * MB, available: true }]])
const history: Receipt[] = []
const usedValues = [57, 57, 56, 59, 58, 60, 61, 58, 58, 60, 62, 60, 61, 61, 62, 63, 62, 61, 62, 63, 62, 64, 63, 64, 64, 63, 64, 62, 63, 63]
export const demoTrend = usedValues.map((usedPercent, index) => ({ at: Date.now() - (usedValues.length - index) * 2000, usedPercent }))
let sample = 0
let memoryUse = 0
let scanStartedAt = Date.now()
let stoppedAt: number | null = null
let activeScan: ScanRequest = { mode: 'quick' }
const defaultPriorities: ScanPriority[] = [
  { name: '临时文件', path: 'C:\\Users\\演示用户\\AppData\\Local\\Temp', reason: '默认检查 · 可清理临时文件' },
  { name: '下载', path: 'C:\\Users\\演示用户\\Downloads', reason: '默认检查 · 大文件核实' },
]
const remembered = new Map<string, ScanPriority>([['D:\\项目', { name: '项目', path: 'D:\\项目', reason: '最近手动查看' }]])
let activePriorities = [...defaultPriorities, ...remembered.values()]
let hasChanges = false

function appGroup(id: string, name: string, children: AppProcess[]): Application {
  return {
    id, name,
    processCount: children.length,
    privateResidentBytes: children.reduce((sum, child) => sum + (child.privateResidentBytes ?? 0), 0),
    privateCommitBytes: children.reduce((sum, child) => sum + (child.privateCommitBytes ?? 0), 0),
    processes: children,
  }
}

const selfGroup = appGroup('system-space', '余量', [
  { pid: 9906, name: '余量', privateResidentBytes: 38 * MB, privateCommitBytes: 55 * MB, workingSetBytes: 85 * MB },
  { pid: 9907, name: '界面运行时', privateResidentBytes: 130 * MB, privateCommitBytes: 151 * MB, workingSetBytes: 213 * MB },
  { pid: 9908, name: '图形服务', privateResidentBytes: 56 * MB, privateCommitBytes: 73 * MB, workingSetBytes: 111 * MB },
])
let nextId = 0
const previews = new Map<string, { kind: ActionKind; ids: string[]; volumeId?: string }>()

function erase<T extends { id: string }>(array: T[], id: string): T | undefined {
  const index = array.findIndex(item => item.id === id)
  return index >= 0 ? array.splice(index, 1)[0] : undefined
}

function recordActionHabit(path: string) {
  const parent = path.slice(0, path.lastIndexOf('\\'))
  if (parent) remembered.set(parent, { name: parent.split('\\').at(-1) || parent, path: parent, reason: '曾在此成功处理候选' })
}

export async function demo(method: string, params: object): Promise<unknown> {
  const request = params as { id?: string; kind?: ActionKind; ids?: string[]; token?: string; volumeId?: string; mode?: ScanRequest['mode'] }
  switch (method) {
    case 'snapshot': {
      const elapsedSamples = sample++
      const jitter = Math.sin(elapsedSamples / 3)
      const used = (20.1 + jitter * .35) * GB + memoryUse
      const available = 32 * GB - Math.max(0, used)
      const apps = processes.map(process => {
        const children: AppProcess[] = [{
          pid: process.pid, name: process.name, workingSetBytes: process.workingSetBytes,
          privateResidentBytes: process.workingSetBytes * (.77 + jitter * .025), privateCommitBytes: process.workingSetBytes * 1.24,
        }]
        if (process.pid === 4312) children.push(
          { pid: 4336, name: '浏览器渲染器', privateResidentBytes: (265 + jitter * 55) * MB, privateCommitBytes: 512 * MB, workingSetBytes: 303 * MB },
          { pid: 4355, name: '浏览器图形进程', privateResidentBytes: 223 * MB, privateCommitBytes: 358 * MB, workingSetBytes: 285 * MB },
        )
        return appGroup(process.id, process.name, children)
      })
      const { processCount, privateResidentBytes, privateCommitBytes } = selfGroup
      return {
        at: new Date().toISOString(),
        memory: {
          totalBytes: 32 * GB, availableBytes: available, standbyBytes: 7.3 * GB, freeBytes: available - 7.3 * GB,
          commitBytes: (24.4 + jitter * .12) * GB + memoryUse, commitLimitBytes: 42.5 * GB, pagesInPerSecond: Math.max(0, 1.2 + jitter * 1.2),
        },
        volumes: exampleVolumes.slice(), processes: processes.slice(), applications: [...apps, selfGroup],
        appFootprint: { processCount, privateResidentBytes, privateCommitBytes },
      }
    }
    case 'startScan':
      scanStartedAt = Date.now()
      stoppedAt = null
      hasChanges = false
      activeScan = request.mode === 'deep' ? { mode: 'deep', volumeId: request.volumeId } : { mode: 'quick' }
      activePriorities = activeScan.mode === 'quick' ? [...defaultPriorities, ...remembered.values()].slice(0, 6) : []
      return {}
    case 'forgetScanHabits':
      remembered.clear()
      return {}
    case 'cancelScan':
      stoppedAt ??= Date.now()
      return {}
    case 'scanStatus': {
      const cancelled = stoppedAt !== null
      const elapsed = (stoppedAt ?? Date.now()) - scanStartedAt
      const deep = activeScan.mode === 'deep'
      const duration = deep ? 3500 : 2100
      const running = elapsed < duration && !cancelled
      const progress = Math.min(elapsed / duration, 1)
      const included = (id: string) => !deep || activeScan.volumeId === id
      return {
        status: cancelled ? 'cancelled' : running ? 'running' : 'complete',
        mode: activeScan.mode,
        volumeId: activeScan.volumeId,
        scopeLabel: deep ? '检查 ' + activeScan.volumeId + ' 的可读目录' : '常见清理位置与最近查看的目录',
        priorities: activePriorities,
        limited: !deep,
        hasChanges,
        phase: progress < .33 ? 'preparing' : progress < .65 ? 'priority' : 'volumes',
        files: Math.round(progress * (deep ? 128361 : 21308)),
        folders: Math.round(progress * (deep ? 18352 : 972)),
        skipped: Math.round(progress * 29),
        currentPath: running ? (deep ? activeScan.volumeId + '\\' : progress < .6 ? 'C:\\Users\\演示用户' : 'D:\\项目') : '',
        volumes: [{ id: 'C:', entries: cRoot }, { id: 'D:', entries: dRoot }].filter(volume => included(volume.id)),
        temporary: temporary.filter(item => included(item.volumeId)),
        largeFiles: largeFiles.filter(item => included(item.volumeId)),
      } satisfies Scan
    }
    case 'directory': {
      const path = request.id?.slice('dir:'.length)
      const entries = directoryEntries.get(request.id || '')
      if (request.id?.startsWith('dir:') && path && entries) {
        remembered.set(path, { name: path.split('\\').at(-1) || path, path, reason: '最近手动查看' })
      }
      return { entries: entries || [] }
    }
    case 'recycleStatus':
      return bucket.get(request.volumeId || '') || { itemCount: 0, bytes: 0, available: false }
    case 'history':
      return history.slice()
    case 'openRecycle':
    case 'openStorageSettings':
    case 'openLocation':
      return {}
    case 'prepareAction': {
      const { kind, ids = [], volumeId } = request
      if (!kind) throw new Error('请选择演示操作。')
      const token = 'demo-preview-' + ++nextId
      previews.set(token, { kind, ids, volumeId })
      const candidates = kind === 'closeApp' ? processes : kind === 'recycle' ? largeFiles : temporary
      const items = kind === 'emptyRecycle' ? [{ id: volumeId || 'C:', label: '回收站内容', bytes: bucket.get(volumeId || 'C:')?.bytes || 0 }] :
        candidates.filter(item => ids.includes(item.id)).map(item => ({
          id: item.id, label: item.name,
          bytes: 'bytes' in item ? item.bytes : undefined,
          path: 'path' in item ? item.path : undefined,
        }))
      const details = {
        deleteTemp: '直接删除已选临时文件。应用下次使用时可能需要重新生成这些内容。',
        recycle: '将已选文件移入回收站，可在清空前还原。此步骤不会增加磁盘可用空间。',
        emptyRecycle: '永久删除所选磁盘当前回收站中的内容。请先查看并还原仍需要的文件。',
        closeApp: '向应用发送关闭请求。请先保存工作，应用可能询问是否保存或暂时保持打开。',
      }
      return { token, kind, items, estimatedBytes: kind === 'recycle' ? 0 : items.reduce((sum, item) => sum + (item.bytes || 0), 0), detail: details[kind] }
    }
    case 'executeAction': {
      const payload = previews.get(request.token || '')
      previews.delete(request.token || '')
      if (!payload) throw new Error('演示预览已失效，请重新选择。')
      const { kind, ids, volumeId } = payload
      const volume = exampleVolumes.find(item => item.id === volumeId)
      const beforeBytes = kind === 'closeApp' ? undefined : volume?.freeBytes
      const items: Receipt['items'] = []
      if (kind === 'emptyRecycle' && volume) {
        const contents = bucket.get(volume.id)
        if (contents) {
          volume.freeBytes += contents.bytes
          bucket.set(volume.id, { itemCount: 0, bytes: 0, available: true })
        }
        items.push({ id: volume.id, label: volume.id + ' 回收站', status: 'success', detail: '演示中已清空' })
      }
      for (const id of ids) {
        let label: string | undefined
        if (kind === 'closeApp') {
          const removed = erase(processes, id)
          label = removed?.name
          memoryUse -= removed?.workingSetBytes || 0
        } else if (kind === 'deleteTemp') {
          const removed = erase(temporary, id)
          label = removed?.name
          if (volume && removed) volume.freeBytes += removed.bytes
          if (removed) recordActionHabit(removed.path)
        } else if (kind === 'recycle') {
          const removed = erase(largeFiles, id)
          label = removed?.name
          const contents = removed && bucket.get(removed.volumeId)
          if (removed) recordActionHabit(removed.path)
          if (contents && removed) {
            contents.itemCount++
            contents.bytes += removed.bytes
          }
        }
        items.push({ id, label: label || id, status: label ? 'success' : 'skipped', detail: label ? '演示中已处理' : '该项目已变化' })
      }
      const receipt: Receipt = { kind, at: new Date().toISOString(), items, volumeId, beforeBytes, afterBytes: volume?.freeBytes }
      if (kind !== 'closeApp' && items.some(item => item.status === 'success')) hasChanges = true
      history.unshift(receipt)
      return receipt
    }
    default:
      throw new Error('演示中没有此操作。')
  }
}
