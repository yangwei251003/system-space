import type { ActionRequest, Preview, Receipt, Recycle, Scan, ScanRequest, Snapshot, Entry } from './model'
import { demo } from './demo'

interface WebView {
  postMessage(message: { id: string; method: string; params: object }): void
  addEventListener(name: 'message', listener: (event: MessageEvent<unknown>) => void): void
}

const webview = (window as Window & { chrome?: { webview?: WebView } }).chrome?.webview
export const isDemo = !webview

type Reply = { id: string; ok: true; result: unknown } | { id: string; ok: false; error: string }
type Waiting = { resolve: (value: unknown) => void; reject: (reason: Error) => void; timeout: number }
const pending = new Map<string, Waiting>()
let nextId = 0
const visibilityListeners = new Set<(visible: boolean) => void>()

export function subscribeVisibility(listener: (visible: boolean) => void) {
  visibilityListeners.add(listener)
  return () => { visibilityListeners.delete(listener) }
}

webview?.addEventListener('message', ({ data }) => {
  if (data && typeof data === 'object' && 'eventName' in data && data.eventName === 'visibility' && 'visible' in data && typeof data.visible === 'boolean') {
    const visible = data.visible
    visibilityListeners.forEach(listener => listener(visible))
    return
  }
  if (!data || typeof data !== 'object' || !('id' in data) || typeof data.id !== 'string') return
  const reply = data as Reply
  const waiting = pending.get(reply.id)
  if (!waiting) return
  clearTimeout(waiting.timeout)
  pending.delete(reply.id)
  if (reply.ok) waiting.resolve(reply.result)
  else waiting.reject(new Error(reply.error || '本机操作失败'))
})

function call<T>(method: string, params: object = {}): Promise<T> {
  if (!webview) return demo(method, params) as Promise<T>
  const id = 'web-' + ++nextId
  return new Promise<unknown>((resolve, reject) => {
    const timeout = window.setTimeout(() => {
      pending.delete(id)
      reject(new Error(method === 'executeAction' ? '操作响应超时，请查看操作记录和最新状态后再处理。' : '本机响应较慢，请稍后刷新。'))
    }, method === 'executeAction' ? 900_000 : 12_000)
    pending.set(id, { resolve, reject, timeout })
    try {
      webview.postMessage({ id, method, params })
    } catch (error) {
      pending.delete(id)
      clearTimeout(timeout)
      reject(error)
    }
  }) as Promise<T>
}

export const api = {
  snapshot: () => call<Snapshot>('snapshot'),
  startScan: (request: ScanRequest) => call<object>('startScan', request),
  forgetScanHabits: () => call<object>('forgetScanHabits'),
  scanStatus: () => call<Scan>('scanStatus'),
  cancelScan: () => call<object>('cancelScan'),
  directory: (id: string) => call<{ entries: Entry[] }>('directory', { id }),
  recycleStatus: (volumeId: string) => call<Recycle>('recycleStatus', { volumeId }),
  prepareAction: (request: ActionRequest) => call<Preview>('prepareAction', request),
  executeAction: (token: string) => call<Receipt>('executeAction', { token }),
  openLocation: (id: string) => call<object>('openLocation', { id }),
  openRecycle: () => call<object>('openRecycle'),
  openStorageSettings: () => call<object>('openStorageSettings'),
  history: () => call<Receipt[]>('history'),
}
