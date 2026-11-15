import { useRef, useState } from 'react'
import { ArrowLeft, ArrowRight, ArrowUpRight, ChevronRight, File, Folder, HardDrive, History, MemoryStick, Search, ShieldCheck, Trash2 } from 'lucide-react'
import { api } from './bridge'
import { Treemap } from './charts'
import type { ActionRequest, Candidate, Entry, Receipt, Recycle, Scan, Snapshot, Volume } from './model'
import { actionTitles, bytes, timeLabel } from './model'
import { AlertPanel, Empty, MemoryCard, VolumeBar } from './overview'

export type Category = 'recommended' | 'review' | 'keep'
type Run = (request: ActionRequest) => void

export function MemoryPanel({ snapshot, trend, run }: { snapshot?: Snapshot; trend: number[]; run: Run }) {
  const [query, setQuery] = useState('')
  const [limit, setLimit] = useState(18)
  const processes = (snapshot?.processes || []).filter(item => (item.name + ' ' + item.pid).toLowerCase().includes(query.trim().toLowerCase())).sort((a, b) => b.workingSetBytes - a.workingSetBytes)
  return (
    <section className="memory-page">
      <MemoryCard snapshot={snapshot} trend={trend} />
      <article className="surface panel process-panel entrance">
        <div className="section-heading"><div><h2>进程占用排行</h2><p>按当前物理内存工作集排序</p></div><span className="counter-label">{processes.length} 个进程</span></div>
        <label className="search-field"><Search size={17} aria-hidden /><input value={query} onChange={event => { setQuery(event.target.value); setLimit(18) }} placeholder="搜索进程名称或 PID" aria-label="搜索进程名称或 PID" /></label>
        <div className="process-cols"><span>进程</span><span>工作集</span><span>操作</span></div>
        <div className="row-list">
          {processes.slice(0, limit).map(process => (
            <div className="process-row" key={process.id}>
              <div className="item-identity"><span className="row-icon"><MemoryStick size={17} aria-hidden /></span><div><strong title={process.name}>{process.name}</strong><small>PID {process.pid}</small></div></div>
              <span className="numeric">{bytes(process.workingSetBytes)}</span>
              {process.canClose ? <button className="button secondary compact-button" onClick={() => run({ kind: 'closeApp', ids: [process.id] })}>请求关闭</button> : <span className="muted preserve">建议保留</span>}
            </div>
          ))}
          {!processes.length && <div className="quiet row-empty">{snapshot ? '没有符合条件的进程。' : '正在读取进程…'}</div>}
        </div>
        {processes.length > limit && <button className="button secondary show-more" onClick={() => setLimit(prev => prev + 18)}>查看更多进程</button>}
        <AlertPanel text="工作集包含可能被进程共享的物理内存页。实际释放量取决于 Windows 和其他进程。关闭前请保存工作。应用可能弹出保存窗口，其他窗口或后台进程也可能继续运行。" />
      </article>
    </section>
  )
}

type DiskProps = {
  volume?: Volume
  volumes: Volume[]
  scan?: Scan
  setVolume: (id: string) => void
  openLocation: (id: string) => void
  openStorage: () => void
}
export function DiskPanel({ volume, volumes, scan, setVolume, openLocation, openStorage }: DiskProps) {
  const [trail, setTrail] = useState<{ entry: Entry; entries: Entry[] }[]>([])
  const [loadingId, setLoadingId] = useState('')
  const [error, setError] = useState('')
  const [limit, setLimit] = useState(16)
  const sequence = useRef(0)
  const rootEntries = scan?.volumes.find(item => item.id === volume?.id)?.entries || []
  const entries = [...(trail.at(-1)?.entries || rootEntries)].sort((a, b) => b.bytes - a.bytes)

  async function open(entry: Entry) {
    if (entry.kind === 'file') { openLocation(entry.id); return }
    const current = ++sequence.current
    setLoadingId(entry.id)
    setError('')
    try {
      const result = await api.directory(entry.id)
      if (current !== sequence.current) return
      setTrail(prev => [...prev, { entry, entries: result.entries }])
      setLimit(16)
    } catch (error) {
      if (current === sequence.current) setError(error instanceof Error ? error.message : String(error))
    } finally {
      if (current === sequence.current) setLoadingId('')
    }
  }

  function goBack(level: number) {
    sequence.current++
    setLoadingId('')
    setError('')
    setTrail(prev => prev.slice(0, level))
    setLimit(16)
  }

  return (
    <section className="disk-page">
      <article className="surface panel entrance">
        <div className="section-heading">
          <div><h2>已扫描目录</h2><p>色块面积对应当前层中较大的可读项目</p></div>
          <label className="select-wrap"><HardDrive size={16} aria-hidden /><select aria-label="选择磁盘" value={volume?.id || ''} onChange={event => setVolume(event.target.value)}>
            {!volumes.length && <option value="">暂无磁盘</option>}
            {volumes.map(item => <option key={item.id} value={item.id}>{item.id} {item.label}</option>)}
          </select></label>
        </div>
        {volume && <div className="selected-volume"><VolumeBar volume={volume} /></div>}
        <nav className="directory-trail" aria-label="当前目录">
          <button type="button" className="text-button" onClick={() => goBack(0)} disabled={!trail.length}><HardDrive size={15} aria-hidden />{volume?.id || '磁盘'}</button>
          {trail.map(({ entry }, index) => <span key={entry.id}><ChevronRight size={14} aria-hidden /><button className="text-button" type="button" onClick={() => goBack(index + 1)} disabled={index === trail.length - 1}>{entry.name}</button></span>)}
        </nav>
        {error && <AlertPanel type="warn" text={error} />}
        {loadingId && <p className="quiet" role="status">读取此目录…</p>}
        <Treemap entries={entries} onOpen={open} />
        {entries.length ? (
          <>
            <div className="file-list" aria-label="目录占用明细">
              {entries.slice(0, limit).map(entry => <div className="file-row" key={entry.id}>
                <button className="file-main" type="button" onClick={() => open(entry)} disabled={!!loadingId}>
                  <span className="row-icon">{entry.kind === 'folder' ? <Folder size={17} aria-hidden /> : <File size={17} aria-hidden />}</span><span className="file-name" title={entry.path}>{entry.name}</span><span className="numeric">{entry.isPartial ? '≥ ' : ''}{bytes(entry.bytes)}</span>
                </button>
                <button className="button-icon subtle" type="button" onClick={() => openLocation(entry.id)} title="在资源管理器中定位" aria-label={'在资源管理器中定位 ' + entry.name}><ArrowUpRight size={16} aria-hidden /></button>
              </div>)}
            </div>
            {entries.length > limit && <button className="button secondary show-more" onClick={() => setLimit(prev => prev + 16)}>查看更多项目</button>}
          </>
        ) : <Empty title={scan?.status === 'running' ? '正在收集目录大小' : '暂无已扫描的子项目'} detail={scan?.status === 'running' ? '读到可用结果后，此处会逐步显示。' : '此目录可能为空、尚未扫描，或当前账号无法访问。'} disk />}
      </article>
      <article className="surface panel entrance disk-side">
        <h2>扫描范围</h2>
        <dl className="count-stats"><div><dt>已检查文件</dt><dd>{(scan?.files || 0).toLocaleString('zh-CN')}</dd></div><div><dt>已检查目录</dt><dd>{(scan?.folders || 0).toLocaleString('zh-CN')}</dd></div><div><dt>跳过项目</dt><dd>{(scan?.skipped || 0).toLocaleString('zh-CN')}</dd></div>{scan?.excluded !== undefined && <div><dt>保护或排除</dt><dd>{scan.excluded.toLocaleString('zh-CN')}</dd></div>}{scan?.unavailable !== undefined && <div><dt>无法访问</dt><dd>{scan.unavailable.toLocaleString('zh-CN')}</dd></div>}{scan?.scannedBytes !== undefined && <div><dt>已测量文件大小</dt><dd>{bytes(scan.scannedBytes)}</dd></div>}</dl>
        <p className="quiet">磁盘占用来自 Windows。目录图使用可读取文件的逻辑大小。带 ≥ 的目录仍在统计；目录大小可能与磁盘实际占用不同。</p>
        <button className="button secondary compact-button" onClick={openStorage}>Windows 存储设置 <ArrowUpRight size={15} aria-hidden /></button>
      </article>
    </section>
  )
}

const categories: { id: Category; label: string }[] = [{ id: 'recommended', label: '建议清理' }, { id: 'review', label: '先核实' }, { id: 'keep', label: '建议保留' }]

type CleanupProps = {
  volume?: Volume
  volumes: Volume[]
  scan?: Scan
  recycle?: Recycle
  category: Category
  setCategory: (category: Category) => void
  setVolume: (volume: string) => void
  run: Run
  openRecycle: () => void
  reviewedRecycle: boolean
  openLocation: (id: string) => void
}

type Selectable = Candidate & { canRecycle?: boolean }
function CandidateList({ entries, review, volume, run, openLocation }: { entries: Selectable[]; review?: boolean; volume: Volume; run: Run; openLocation: (id: string) => void }) {
  const [selection, setSelection] = useState<string[]>([])
  const [limit, setLimit] = useState(14)
  const active = entries.filter(item => selection.includes(item.id) && (!review || item.canRecycle !== false))
  const activeIds = new Set(active.map(item => item.id))
  const estimated = active.reduce((sum, item) => sum + item.bytes, 0)
  const visible = entries.slice(0, limit).filter(item => !review || item.canRecycle !== false)
  const allVisibleSelected = visible.length > 0 && visible.every(item => activeIds.has(item.id))

  function toggleVisible() {
    const next = allVisibleSelected ? [...activeIds].filter(id => !visible.some(item => item.id === id))
      : [...new Set([...activeIds, ...visible.map(item => item.id)])].slice(0, 100)
    setSelection(next)
  }

  function toggle(id: string) {
    if (activeIds.has(id)) setSelection(active.map(item => item.id).filter(item => item !== id))
    else if (active.length < 100) setSelection([...activeIds, id])
  }

  if (!entries.length) return <Empty title={review ? '当前没有大文件候选' : '当前没有临时文件候选'} detail="可以切换盘符或重新运行分析。" />
  const actionLabel = review ? '预览移入回收站' : '预览删除'
  return (
    <>
      <div className="selection-toolbar"><div><button className="text-button" type="button" disabled={!visible.length} onClick={toggleVisible}>{allVisibleSelected ? '取消选择已显示项' : '选择已显示项'}</button><span>{active.length ? '选择 ' + active.length + ' 项 · ' + bytes(estimated) : '请选择要处理的项目'}</span></div><button className="button primary compact-button" disabled={!active.length} onClick={() => run({ kind: review ? 'recycle' : 'deleteTemp', volumeId: volume.id, ids: [...activeIds] })}>{actionLabel} <ArrowRight size={15} aria-hidden /></button></div>
      {active.length === 100 && <p className="quiet">每次最多处理 100 项。</p>}
      <div className="row-list candidate-list">
        {entries.slice(0, limit).map(item => <div className="candidate-row" key={item.id}>
          <input type="checkbox" checked={activeIds.has(item.id)} disabled={(review && item.canRecycle === false) || (!activeIds.has(item.id) && active.length >= 100)} aria-label={'选择 ' + item.name} onChange={() => toggle(item.id)} />
          <button className="candidate-name" type="button" onClick={() => openLocation(item.id)} title={'在资源管理器中定位 ' + item.path}>
            <strong>{item.name}</strong><small>{item.path}</small>
          </button>
          <span className="numeric">{bytes(item.bytes)}</span>
          <button className="button-icon subtle" type="button" onClick={() => openLocation(item.id)} title="在资源管理器中定位" aria-label={'在资源管理器中定位 ' + item.name}><ArrowUpRight size={16} aria-hidden /></button>
        </div>)}
      </div>
      {entries.length > limit && <button className="button secondary show-more" onClick={() => setLimit(prev => prev + 14)}>查看更多 · {Math.min(limit, entries.length)} / {entries.length}</button>}
    </>
  )
}

export function CleanupPanel({ volume, volumes, scan, recycle, category, setCategory, setVolume, run, openRecycle, reviewedRecycle, openLocation }: CleanupProps) {
  const list = category === 'review' ? scan?.largeFiles : scan?.temporary
  const entries = list?.filter(candidate => candidate.volumeId === volume?.id).sort((a, b) => b.bytes - a.bytes) || []
  return (
    <section className="surface panel entrance cleanup-panel">
      <div className="cleanup-head">
        <div className="filter-buttons" aria-label="清理建议分类">{categories.map(item => <button className={item.id === category ? 'active' : ''} type="button" key={item.id} aria-pressed={item.id === category} onClick={() => setCategory(item.id)}>{item.label}</button>)}</div>
        {category !== 'keep' && <label className="select-wrap"><HardDrive size={16} aria-hidden /><select aria-label="清理目标磁盘" value={volume?.id || ''} onChange={event => setVolume(event.target.value)}>
          {!volumes.length && <option value="">暂无磁盘</option>}
          {volumes.map(item => <option key={item.id} value={item.id}>{item.id} {item.label}</option>)}
        </select></label>}
      </div>
      {category === 'keep'
        ? <div className="keep-grid">
            <div><ShieldCheck size={22} aria-hidden /><h2>系统文件与软件组件</h2><p>保留 Windows、Program Files、用户应用数据和依赖。移除其中的内容可能使系统或软件无法正常运行。</p></div>
            <div><Folder size={22} aria-hidden /><h2>仍在使用的工作文件</h2><p>保留项目、原片和需要的备份。文件体积仅用于排序，处理之前请定位原文件并确认用途。</p></div>
          </div>
        : <>
            {category === 'recommended' && <div className="recycle-card">
              <span className="row-icon"><Trash2 size={19} aria-hidden /></span>
              <div><h2>回收站{volume ? ' · ' + volume.id : ''}</h2><p>{recycle?.available ? bytes(recycle.bytes) + ' · ' + recycle.itemCount + ' 项' : '回收站数据暂不可用'}</p></div>
              <div className="recycle-actions"><button className="button secondary compact-button" onClick={openRecycle}>先查看 <ArrowUpRight size={14} aria-hidden /></button><button className="button secondary compact-button" disabled={!reviewedRecycle || !volume || !recycle?.available || !recycle.itemCount} onClick={() => volume && run({ kind: 'emptyRecycle', ids: [], volumeId: volume.id })}>预览清空</button></div>
            </div>}
            <div className="section-heading cleanup-section-heading"><div><h2>{category === 'review' ? '大文件与备份' : '可清理临时文件'}</h2><p>{category === 'review' ? '处理前请核对用途。文件在清空回收站后才释放空间。' : '删除后应用可能重新生成缓存，下一次打开可能稍慢。'}</p></div></div>
            {volume && <CandidateList key={category + volume.id} entries={entries} volume={volume} review={category === 'review'} run={run} openLocation={openLocation} />}
          </>}
    </section>
  )
}

export function ReceiptDetails({ receipt }: { receipt: Receipt }) {
  const difference = receipt.beforeBytes !== undefined && receipt.afterBytes !== undefined ? receipt.afterBytes - receipt.beforeBytes : undefined
  const summary = [
    { key: 'success', label: '成功' },
    { key: 'skipped', label: '跳过' },
    { key: 'failed', label: '失败' },
  ]
  return (
    <>
      {difference !== undefined && <div className="receipt-metrics"><div><span>{receipt.volumeId} 操作前可用</span><strong>{bytes(receipt.beforeBytes!)}</strong></div><div><span>操作后可用</span><strong>{bytes(receipt.afterBytes!)}</strong></div><div><span>实测变化</span><strong>{difference === 0 ? '0 B' : (difference > 0 ? '+' : '−') + bytes(Math.abs(difference))}</strong></div></div>}
      {receipt.kind === 'closeApp' && <AlertPanel text="成功表示已发送关闭请求。请在进程列表中查看应用是否退出和实际占用变化。" />}
      <div className="receipt-summary">{summary.map(item => <span key={item.key} className={item.key}>{item.label} {receipt.items.filter(result => result.status === item.key).length}</span>)}</div>
      <ul className="receipt-items">{receipt.items.map((item, index) => <li key={item.id + index}><strong>{item.label}</strong><span className={item.status}>{summary.find(status => status.key === item.status)?.label}</span>{item.detail && <small>{item.detail}</small>}</li>)}</ul>
    </>
  )
}

export function HistoryPanel({ receipts, onOverview }: { receipts: Receipt[]; onOverview: () => void }) {
  if (!receipts.length) return <article className="surface panel entrance history-empty"><span className="empty-icon"><History size={27} aria-hidden /></span><h2>还没有操作记录</h2><p>执行清理或请求关闭应用后，这里会按时间显示结果。</p><button className="button secondary" onClick={onOverview}><ArrowLeft size={16} aria-hidden /> 返回总览</button></article>
  return <section className="history-list">{receipts.map((receipt, index) => <details key={receipt.at + index} className="surface panel entrance history-card" open={index === 0 ? true : undefined}>
    <summary><span className="row-icon"><History size={17} aria-hidden /></span><strong>{actionTitles[receipt.kind]}</strong><span>{new Date(receipt.at).toLocaleDateString('zh-CN')} {timeLabel(receipt.at)}</span><ChevronRight size={18} aria-hidden /></summary><ReceiptDetails receipt={receipt} />
  </details>)}</section>
}
