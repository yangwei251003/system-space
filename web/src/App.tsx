import { useCallback, useEffect, useRef, useState } from 'react'
import { Check, ChevronRight, CircleAlert, Clock3, Gauge, HardDrive, History, LayoutGrid, LoaderCircle, MemoryStick, ShieldCheck, Sparkles, Square, X, Zap } from 'lucide-react'
import { api, isDemo, subscribeVisibility } from './bridge'
import { demoTrend } from './demo'
import type { ActionRequest, ApplicationSample, MemorySample, Preview, Receipt, Recycle, Scan, ScanRequest, Snapshot } from './model'
import { actionTitles, bytes, percent, timeLabel } from './model'
import { AlertPanel, Overview } from './overview'
import { CleanupPanel, DiskPanel, HistoryPanel, ReceiptDetails } from './panels'
import type { Category } from './panels'
import { MemoryPanel } from './memory'
import { ScanBoard } from './scan'

type Page = 'overview' | 'memory' | 'disk' | 'cleanup' | 'history'
const pages = [
  { id: 'overview', label: '系统总览', icon: LayoutGrid, detail: '查看可用内存、磁盘余量与可清理项目。' },
  { id: 'memory', label: '内存用量', icon: MemoryStick, detail: '区分当前可用、待机缓存和各应用实际驻留。' },
  { id: 'disk', label: '磁盘空间', icon: HardDrive, detail: '从磁盘全貌逐层查看目录和大文件。' },
  { id: 'cleanup', label: '清理建议', icon: Sparkles, detail: '了解每项操作的影响，再决定要释放什么。' },
  { id: 'history', label: '操作记录', icon: History, detail: '查看每次清理的处理明细与实测变化。' },
] as const

const confirmText = {
  deleteTemp: '永久删除所选文件',
  recycle: '移入回收站',
  emptyRecycle: '永久清空所选回收站',
  closeApp: '发送关闭请求',
}

type Sheet = { request: ActionRequest; preview?: Preview; receipt?: Receipt; error?: string; loading?: boolean; executing?: boolean }
type Notice = { text: string; warn?: boolean }

function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

function ActionSheet({ sheet, close, execute }: { sheet: Sheet; close: () => void; execute: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const element = dialog.current
    if (element && !element.open) element.showModal()
    return () => { if (element?.open) element.close() }
  }, [])
  const { preview, receipt, request, loading, executing, error } = sheet
  const irreversible = request.kind === 'deleteTemp' || request.kind === 'emptyRecycle'
  const canExecute = !!preview && !receipt && !error

  return (
    <dialog ref={dialog} className="action-sheet" aria-labelledby="action-title" onCancel={event => { event.preventDefault(); if (!executing) close() }} onClick={event => { if (event.target === dialog.current && !executing) close() }}>
      <div className="sheet-body">
        <header className="sheet-header">
          <span className="sheet-icon">{receipt ? <Check size={23} aria-hidden /> : <ShieldCheck size={23} aria-hidden />}</span>
          <button className="button-icon subtle" type="button" autoFocus onClick={close} disabled={executing} aria-label="关闭操作面板"><X size={20} aria-hidden /></button>
        </header>
        <div className="sheet-heading">
          <p>{receipt ? '操作结果' : '操作预览'}{isDemo ? ' · 演示' : ''}</p>
          <h2 id="action-title">{actionTitles[request.kind]}</h2>
        </div>
        {loading && <p className="sheet-pending" role="status"><LoaderCircle size={18} className="spinner" aria-hidden /> 正在读取所选项目…</p>}
        {error && <AlertPanel type="warn" text={error} />}
        {request.kind === 'closeApp' && preview && !receipt && <p className="quiet">其他窗口或后台进程可能继续运行。</p>}
        {receipt ? <ReceiptDetails receipt={receipt} /> : preview && <>
          <div className="preview-estimate"><span>{request.kind === 'closeApp' ? '应用关闭' : '预计可释放磁盘空间'}</span><strong>{request.kind === 'closeApp' ? '请先保存工作' : bytes(preview.estimatedBytes)}</strong></div>
          <AlertPanel type={irreversible ? 'warn' : 'info'} text={preview.detail} />
          <h3 className="selected-heading">所选项目 <small>{preview.items.length} 项</small></h3>
          <ul className="preview-items">{preview.items.map(item => <li key={item.id}><strong>{item.label}</strong>{item.bytes !== undefined && <span>{bytes(item.bytes)}</span>}{item.path && <small>{item.path}</small>}</li>)}</ul>
        </>}
        {executing && <p className="sheet-pending" role="status"><LoaderCircle size={18} className="spinner" aria-hidden /> 等待 Windows 完成操作。若出现系统对话框，请按提示处理。</p>}
        <footer className="sheet-footer">
          <button className="button secondary" disabled={executing} onClick={close}>{receipt || error ? '完成' : '取消'}</button>
          {canExecute && <button className={'button ' + (irreversible ? 'danger' : 'primary')} disabled={executing} onClick={execute}>{executing ? '正在处理…' : confirmText[request.kind]}</button>}
        </footer>
      </div>
    </dialog>
  )
}

export function App() {
  const [page, setPage] = useState<Page>('overview')
  const [snapshot, setSnapshot] = useState<Snapshot>()
  const [snapshotError, setSnapshotError] = useState('')
  const [scan, setScan] = useState<Scan>()
  const [scanError, setScanError] = useState('')
  const [updatedScan, setUpdatedScan] = useState(false)
  const [scanEpoch, setScanEpoch] = useState(0)
  const [scanBusy, setScanBusy] = useState(false)
  const [forgetBusy, setForgetBusy] = useState(false)
  const [trend, setTrend] = useState<MemorySample[]>(isDemo ? demoTrend : [])
  const [appSamples, setAppSamples] = useState<Map<string, ApplicationSample[]>>(new Map())
  const [volumeId, setVolumeId] = useState('')
  const [category, setCategory] = useState<Category>('recommended')
  const [recycle, setRecycle] = useState<{ id: string; data: Recycle }>()
  const [reviewedRecycle, setReviewedRecycle] = useState(false)
  const [receipts, setReceipts] = useState<Receipt[]>([])
  const [sheet, setSheet] = useState<Sheet>()
  const [notice, setNotice] = useState<Notice>()
  const [nativeVisible, setNativeVisible] = useState(true)
  const operation = useRef(0)
  const snapshotRequest = useRef(0)
  const scanRequest = useRef(0)
  const scanSettled = useRef(false)
  const pendingSnapshot = useRef(false)
  const pendingScan = useRef(false)
  const mainTitle = useRef<HTMLHeadingElement>(null)
  const hasNavigated = useRef(false)

  const volumes = snapshot?.volumes || []
  const volume = volumes.find(item => item.id === volumeId) || volumes[0]
  const currentPage = pages.find(item => item.id === page)!
  const progress = scan?.status === 'running' || (!scanError && scan === undefined)

  const refreshSnapshot = useCallback(async (force = false) => {
    if (!force && pendingSnapshot.current) return
    pendingSnapshot.current = true
    const sequence = ++snapshotRequest.current
    try {
      const next = await api.snapshot()
      if (snapshotRequest.current !== sequence) return
      setSnapshot(next)
      setSnapshotError('')
      const at = Date.parse(next.at)
      if (Number.isFinite(at)) {
        const usedPercent = percent(next.memory.totalBytes - next.memory.availableBytes, next.memory.totalBytes)
        setTrend(prev => [...prev.filter(sample => sample.at < at && sample.at >= at - 60_000).slice(-47), { at, usedPercent }])
        setAppSamples(previous => {
          const measured = new Map<string, ApplicationSample[]>()
          for (const application of next.applications || []) {
            const resident = application.privateResidentBytes
            if (resident === undefined) continue
            const recent = previous.get(application.id)?.filter(sample => sample.at < at && sample.at >= at - 60_000).slice(-29) || []
            measured.set(application.id, [...recent, { at, bytes: resident }])
          }
          return measured
        })
      }
    } catch (error) {
      if (snapshotRequest.current === sequence) setSnapshotError(errorText(error))
    } finally {
      if (snapshotRequest.current === sequence) pendingSnapshot.current = false
    }
  }, [])

  const refreshScan = useCallback(async (force = false) => {
    if (!force && (pendingScan.current || scanSettled.current)) return
    pendingScan.current = true
    const sequence = ++scanRequest.current
    try {
      const next = await api.scanStatus()
      if (scanRequest.current !== sequence) return
      scanSettled.current = !['running', 'idle'].includes(next.status)
      setScan(next)
      setScanError('')
    } catch (error) {
      if (scanRequest.current === sequence) setScanError(errorText(error))
    } finally {
      if (scanRequest.current === sequence) pendingScan.current = false
    }
  }, [])

  const refreshHistory = useCallback(async () => {
    try { setReceipts(await api.history()) }
    catch (error) { setNotice({ text: errorText(error), warn: true }) }
  }, [])

  const refreshRecycle = useCallback(async (id: string) => {
    try { setRecycle({ id, data: await api.recycleStatus(id) }) }
    catch { setRecycle({ id, data: { itemCount: 0, bytes: 0, available: false } }) }
  }, [])

  useEffect(() => subscribeVisibility(setNativeVisible), [])
  useEffect(() => {
    if (!nativeVisible) return
    const sample = () => {
      if (document.visibilityState !== 'hidden') {
        void refreshSnapshot()
        void refreshScan()
      }
    }
    sample()
    const sampler = window.setInterval(sample, 2000)
    const scanner = window.setInterval(() => { if (document.visibilityState !== 'hidden') void refreshScan() }, 1250)
    document.addEventListener('visibilitychange', sample)
    return () => {
      clearInterval(sampler)
      clearInterval(scanner)
      document.removeEventListener('visibilitychange', sample)
    }
  }, [nativeVisible, refreshSnapshot, refreshScan])

  useEffect(() => {
    if (page === 'cleanup' && volume?.id) void refreshRecycle(volume.id)
    if (page === 'history') void refreshHistory()
  }, [page, volume?.id, refreshRecycle, refreshHistory])

  useEffect(() => {
    if (!notice) return
    const timeout = window.setTimeout(() => setNotice(undefined), 6500)
    return () => clearTimeout(timeout)
  }, [notice])

  useEffect(() => {
    if (hasNavigated.current) {
      window.scrollTo({ top: 0, behavior: 'instant' })
      mainTitle.current?.focus({ preventScroll: true })
    }
  }, [page])

  function navigate(destination: Page) {
    if (page !== destination) {
      hasNavigated.current = true
      setPage(destination)
    }
  }

  async function scanAction(request?: ScanRequest) {
    if (scanBusy) return
    setScanBusy(true)
    try {
      if (!request) await api.cancelScan()
      else {
        await api.startScan(request)
        setUpdatedScan(false)
        setScanEpoch(prev => prev + 1)
      }
      await refreshScan(true)
      if (request) void refreshSnapshot(true)
    } catch (error) {
      setNotice({ text: errorText(error), warn: true })
    } finally {
      setScanBusy(false)
    }
  }

  async function forgetScanHabits() {
    if (forgetBusy) return
    setForgetBusy(true)
    try {
      await api.forgetScanHabits()
      await refreshScan(true)
      setNotice({ text: '已重置扫描习惯，下次快速扫描从默认范围开始。' })
    } catch (error) {
      setNotice({ text: errorText(error), warn: true })
    } finally {
      setForgetBusy(false)
    }
  }

  async function prepare(request: ActionRequest) {
    const current = ++operation.current
    setSheet({ request, loading: true })
    try {
      const preview = await api.prepareAction(request)
      if (current === operation.current) setSheet({ request, preview })
    } catch (error) {
      if (current === operation.current) setSheet({ request, error: errorText(error) })
    }
  }

  function closeSheet() {
    operation.current++
    setSheet(undefined)
  }

  async function execute() {
    if (!sheet?.preview || sheet.executing || sheet.error || sheet.receipt) return
    const { request, preview } = sheet
    setSheet({ request, preview, executing: true })
    try {
      const receipt = await api.executeAction(preview.token)
      setSheet({ request, receipt })
      if (request.kind !== 'closeApp' && receipt.items.some(item => item.status === 'success')) setUpdatedScan(true)
    } catch (error) {
      setSheet({ request, error: errorText(error) })
    } finally {
      void refreshSnapshot(true)
      void refreshScan(true)
      void refreshHistory()
      if (request.volumeId) void refreshRecycle(request.volumeId)
    }
  }

  async function action(perform: () => Promise<object>, description: string, completed?: () => void) {
    try {
      await perform()
      completed?.()
      setNotice({ text: description })
    } catch (error) {
      setNotice({ text: errorText(error), warn: true })
    }
  }
  const openLocation = (id: string) => void action(() => api.openLocation(id), isDemo ? '演示中已模拟定位。' : '已请求在资源管理器中定位。')
  const openRecycle = () => void action(api.openRecycle, isDemo ? '演示中已模拟查看，可继续预览清空。' : '请在 Windows 回收站核对仍需要的文件。', () => {
    setReviewedRecycle(true)
    if (volume) void refreshRecycle(volume.id)
  })

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <button className="brand" onClick={() => navigate('overview')} aria-label="余量系统总览">
          <span className="brand-mark"><Gauge size={24} strokeWidth={2.25} aria-hidden /></span>
          <span className="brand-name"><strong>余量</strong><small>电脑空间管理</small></span>
        </button>
        <nav className="navigation" aria-label="主要导航">
          {pages.map(({ id, label, icon: Icon }) => <button className={page === id ? 'active' : ''} type="button" key={id} data-page={id} onClick={() => navigate(id)} aria-current={page === id ? 'page' : undefined}>
            <span className="nav-icon"><Icon size={17} strokeWidth={1.8} aria-hidden /></span><span className="nav-label">{label}</span>{page === id && <i />}
          </button>)}
        </nav>
        <div className="sidebar-meta"><ShieldCheck size={18} aria-hidden /><div><strong>{isDemo ? '网页交互演示' : '本机运行'}</strong><span>{isDemo ? '使用样例数据' : '扫描数据只留本机'}</span></div></div>
      </aside>

      <main id="content">
        <div className="top-bar">
          <span className="location"><span>这台电脑</span><ChevronRight size={14} aria-hidden /><strong>{currentPage.label}</strong></span>
          <div className="top-activity"><span className={'live-dot' + (snapshotError ? ' stopped' : '')} /><span>{isDemo ? '示例环境' : snapshotError ? '读取受限' : snapshot ? '实时采样' : '连接本机'}</span>
            <span className="activity-divider" />
            <span className="updated-time"><Clock3 size={15} aria-hidden />{snapshot ? timeLabel(snapshot.at) : '—'}</span>
          </div>
        </div>
        <div className="dashboard">
          <header className="page-header">
            <div><h1 ref={mainTitle} tabIndex={-1}>{currentPage.label}</h1><p>{currentPage.detail}</p></div>
            {page !== 'history' && <div className="page-actions">
              {progress && scan && <button className="button secondary" type="button" disabled={scanBusy} onClick={() => void scanAction()}><Square size={14} aria-hidden /> 停止扫描</button>}
              <button className="button primary" type="button" disabled={scanBusy || progress} onClick={() => void scanAction({ mode: 'quick' })}>
                {progress ? <LoaderCircle className="spinner" size={17} aria-hidden /> : <Zap size={17} aria-hidden />}
                {progress ? '正在扫描' : '快速扫描'}
              </button>
            </div>}
          </header>

          {snapshotError && <AlertPanel type="warn" text={'本机指标未能更新。' + snapshotError} />}
          {page !== 'history' && <ScanBoard scan={scan} scanError={scanError} progress={progress} resultsChanged={updatedScan} forgetBusy={forgetBusy} onForget={() => void forgetScanHabits()} />}

          {page === 'overview' && <Overview snapshot={snapshot} scan={scan} trend={trend}
            onMemory={() => navigate('memory')}
            onDisk={id => { if (id) setVolumeId(id); navigate('disk') }}
            onCleanup={next => { setCategory(next); navigate('cleanup') }} />}
          {page === 'memory' && <MemoryPanel snapshot={snapshot} trend={trend} appSamples={appSamples} run={request => void prepare(request)} />}
          {page === 'disk' && <DiskPanel key={(volume?.id || '') + scanEpoch} volume={volume} volumes={volumes} scan={scan} setVolume={setVolumeId}
            deepDisabled={scanBusy || progress} onDeep={id => void scanAction({ mode: 'deep', volumeId: id })}
            openLocation={openLocation} openStorage={() => void action(api.openStorageSettings, isDemo ? '演示中已模拟打开存储设置。' : '已请求打开 Windows 存储设置。')} />}
          {page === 'cleanup' && <CleanupPanel volume={volume} volumes={volumes} scan={scan} recycle={recycle?.id === volume?.id ? recycle?.data : undefined}
            category={category} setCategory={setCategory} setVolume={setVolumeId} run={request => void prepare(request)} openRecycle={openRecycle}
            reviewedRecycle={reviewedRecycle} openLocation={openLocation} />}
          {page === 'history' && <HistoryPanel receipts={receipts} onOverview={() => navigate('overview')} />}
          <footer className="page-footer"><span>余量</span><span>{isDemo ? '样例交互 · 操作仅更改演示数据' : 'Windows · 本机诊断'}</span></footer>
        </div>
      </main>

      {notice && <div className={'toast' + (notice.warn ? ' warning' : '')} role="status">{notice.warn ? <CircleAlert size={18} aria-hidden /> : <Check size={18} aria-hidden />}<span>{notice.text}</span><button className="button-icon subtle" aria-label="关闭通知" onClick={() => setNotice(undefined)}><X size={16} aria-hidden /></button></div>}
      {sheet && <ActionSheet sheet={sheet} close={closeSheet} execute={() => void execute()} />}
    </div>
  )
}
