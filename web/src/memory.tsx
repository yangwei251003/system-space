import { useState } from 'react'
import { AppWindow, ChevronRight, CircleHelp, Gauge, Layers3, LogOut, MemoryStick, Monitor, Search } from 'lucide-react'
import type { ActionRequest, Application, ApplicationSample, MemorySample, Snapshot } from './model'
import { bytes, percent } from './model'
import { AlertPanel, MemoryCard } from './overview'

type Run = (request: ActionRequest) => void
const maxInitial = 12

function Diagnostics({ snapshot }: { snapshot?: Snapshot }) {
  const memory = snapshot?.memory
  const footprint = snapshot?.appFootprint
  const commitRate = memory?.commitBytes !== undefined && memory.commitLimitBytes !== undefined
    ? percent(memory.commitBytes, memory.commitLimitBytes) : undefined
  return (
    <article className="surface panel memory-diagnostics entrance">
      <div className="section-heading"><div className="card-identity"><span className="stat-icon azure"><Gauge size={21} aria-hidden /></span><div><h2>内存细项</h2><p>提交、读入与本工具自己的占用</p></div></div></div>
      <dl className="diagnostic-list">
        <div><dt>已提交 / 提交上限</dt><dd>{bytes(memory?.commitBytes)} <span>/</span> {bytes(memory?.commitLimitBytes)}</dd></div>
        {commitRate !== undefined && <div className="diagnostic-track"><div className="capacity-track" role="img" aria-label={'已提交占上限 ' + commitRate + '%'}><i style={{ width: commitRate + '%' }} className={commitRate >= 90 ? 'is-high' : ''} /></div></div>}
        <div><dt>空闲页</dt><dd>{bytes(memory?.freeBytes)}</dd></div>
        <div><dt>硬缺页读入</dt><dd>{memory?.pagesInPerSecond === undefined ? '—' : memory.pagesInPerSecond.toLocaleString('zh-CN', { maximumFractionDigits: 1 }) + ' 页/秒'}</dd></div>
      </dl>
      <div className="host-footprint">
        <span className="stat-icon mint"><Monitor size={18} aria-hidden /></span>
        <div><strong>余量自身占用</strong><p>{footprint ? footprint.processCount + ' 个进程 · 含界面运行时' : '暂未读到本工具进程数据'}</p></div>
        <dl><div><dt>私有驻留</dt><dd>{bytes(footprint?.privateResidentBytes)}</dd></div><div><dt>私有提交</dt><dd>{bytes(footprint?.privateCommitBytes)}</dd></div></dl>
      </div>
      <details className="memory-help">
        <summary><CircleHelp size={15} aria-hidden /> 这些数字怎么理解 <ChevronRight size={15} aria-hidden /></summary>
        <ul>
          <li>正在使用是物理内存总量减去可用量。待机缓存属于可用内存，Windows 可按需回收。</li>
          <li>提交量是 Windows 承诺提供后备存储的内存，上限与物理内存和分页文件有关。</li>
          <li>硬缺页读入反映从磁盘取回内存页的速度。采样不足时显示「—」。</li>
        </ul>
      </details>
    </article>
  )
}

function AppGroup({ application, open, toggle, rowMax, byPid, samples, run }: { application: Application; open: boolean; toggle: () => void; rowMax: number; byPid: Map<number, Snapshot['processes'][number]>; samples?: ApplicationSample[]; run: Run }) {
  const { id, name, processCount, privateResidentBytes, privateCommitBytes, processes } = application
  const self = id === 'system-space'
  const first = samples?.[0]
  const last = samples?.at(-1)
  const age = first && last ? Math.round((last.at - first.at) / 1000) : 0
  const change = first && last ? last.bytes - first.bytes : 0
  const trend = change === 0 ? '持平' : (change > 0 ? '+' : '−') + bytes(Math.abs(change))
  return (
    <article className={'app-group' + (open ? ' expanded' : '')}>
      <button type="button" className="app-group-summary" aria-expanded={open} onClick={toggle}>
        <span className="app-group-identity"><span className={'stat-icon ' + (self ? 'mint' : 'ash')}>{self ? <Monitor size={17} aria-hidden /> : <AppWindow size={17} aria-hidden />}</span>
          <span><strong title={name}>{name}</strong><small>{processCount} 个进程{self ? ' · 本工具' : ''}</small>{age >= 2 && <small title="私有驻留变化" className={'app-delta' + (change > 0 ? ' rising' : change < 0 ? ' falling' : '')}>近 {age} 秒 {trend}</small>}</span>
        </span>
        <span className="app-group-resident"><small>私有驻留</small><strong>{bytes(privateResidentBytes)}</strong>{privateResidentBytes !== undefined && <i style={{ width: percent(privateResidentBytes, rowMax) + '%' }} aria-hidden />}</span>
        <span className="app-group-commit"><small>私有提交</small><strong>{bytes(privateCommitBytes)}</strong></span>
        <ChevronRight size={18} className="app-chevron" aria-hidden />
      </button>
      {open && <div className="app-children">
        <div className="app-children-head"><span>进程及 PID</span><span>私有驻留</span><span>私有提交</span><span>工作集</span><span>操作</span></div>
        {processes.map(process => {
          const closable = byPid.get(process.pid)
          return (
            <div className="app-child" key={process.pid}>
              <span className="child-identity"><strong title={process.name}>{process.name}</strong><small>PID {process.pid}</small></span>
              <span><small>私有驻留</small>{bytes(process.privateResidentBytes)}</span>
              <span><small>私有提交</small>{bytes(process.privateCommitBytes)}</span>
              <span><small>工作集</small>{bytes(process.workingSetBytes)}</span>
              {closable?.canClose ? <button type="button" className="button secondary compact-button" onClick={() => run({ kind: 'closeApp', ids: [closable.id] })}><LogOut size={14} aria-hidden /> 请求关闭</button> : <span className="child-state">建议保留</span>}
            </div>
          )
        })}
        {!processes.length && <p className="quiet">暂时没有可读取的子进程。</p>}
      </div>}
    </article>
  )
}

function ProcessFallback({ snapshot, term, limit, run }: { snapshot?: Snapshot; term: string; limit: number; run: Run }) {
  const processes = (snapshot?.processes || []).filter(item => (item.name + ' ' + item.pid).toLowerCase().includes(term)).sort((a, b) => b.workingSetBytes - a.workingSetBytes)
  return (
    <>
      {snapshot && <AlertPanel text="当前无法读取应用分组，下面显示可读取进程的工作集。" />}
      <div className="process-cols"><span>进程</span><span>工作集</span><span>操作</span></div>
      <div className="row-list">
        {processes.slice(0, limit).map(process => (
          <div className="process-row" key={process.id}>
            <div className="item-identity"><span className="row-icon"><MemoryStick size={17} aria-hidden /></span><div><strong title={process.name}>{process.name}</strong><small>PID {process.pid}</small></div></div>
            <span className="numeric">{bytes(process.workingSetBytes)}</span>
            {process.canClose ? <button className="button secondary compact-button" onClick={() => run({ kind: 'closeApp', ids: [process.id] })}>请求关闭</button> : <span className="muted preserve">建议保留</span>}
          </div>
        ))}
        {!processes.length && <div className="quiet row-empty">{snapshot ? '没有符合条件的进程。' : '正在读取应用与进程…'}</div>}
      </div>
    </>
  )
}

export function MemoryPanel({ snapshot, trend, appSamples, run }: { snapshot?: Snapshot; trend: MemorySample[]; appSamples: Map<string, ApplicationSample[]>; run: Run }) {
  const [query, setQuery] = useState('')
  const [limit, setLimit] = useState(maxInitial)
  const [opened, setOpened] = useState<Record<string, boolean>>({})
  const term = query.trim().toLowerCase()
  const byPid = new Map((snapshot?.processes || []).map(process => [process.pid, process]))
  const applications = snapshot?.applications?.filter(application =>
    (application.name.toLowerCase().includes(term) || application.processes.some(process => (process.name + ' ' + process.pid).toLowerCase().includes(term)))
  ).sort((a, b) => (b.privateResidentBytes ?? -1) - (a.privateResidentBytes ?? -1))
  const max = applications?.[0]?.privateResidentBytes ?? 1

  return (
    <section className="memory-page">
      <MemoryCard snapshot={snapshot} trend={trend} />
      <Diagnostics snapshot={snapshot} />
      <article className="surface panel process-panel entrance">
        <div className="section-heading"><div className="card-identity"><span className="stat-icon mint"><Layers3 size={21} aria-hidden /></span><div><h2>应用内存占用</h2><p>按应用归组，依私有驻留排序。最近变化以最多 60 秒内的实测为准。</p></div></div>{applications && <span className="counter-label">{applications.length} 组应用与进程</span>}</div>
        <label className="search-field"><Search size={17} aria-hidden /><input value={query} onChange={event => { setQuery(event.target.value); setLimit(maxInitial); setOpened({}) }} placeholder="搜索应用、进程或 PID" aria-label="搜索应用、进程或 PID" /></label>
        {applications ? (
          <div className="app-groups">
            {applications.slice(0, limit).map(application => {
              const open = opened[application.id] ?? !!term
              return <AppGroup key={application.id} application={application} open={open} toggle={() => setOpened(previous => ({ ...previous, [application.id]: !open }))} rowMax={max} byPid={byPid} samples={appSamples.get(application.id)} run={run} />
            })}
            {!applications.length && <p className="quiet row-empty">没有符合条件的应用。</p>}
          </div>
        ) : <ProcessFallback snapshot={snapshot} term={term} limit={limit} run={run} />}
        {(applications?.length ?? snapshot?.processes.length ?? 0) > limit && <button className="button secondary show-more" onClick={() => setLimit(prev => prev + maxInitial)}>查看更多</button>}
        <details className="memory-help app-metric-help"><summary><CircleHelp size={15} aria-hidden /> 指标与关闭应用的影响 <ChevronRight size={15} aria-hidden /></summary><ul>
          <li>私有驻留是进程独占且当前位于物理内存的部分，私有提交是该进程获承诺的私有内存。</li>
          <li>工作集含共享页。应用列表和系统物理内存有不同的统计范围，应用关闭后释放量以实时读数为准。</li>
          <li>请求关闭会通知有窗口的应用。请先保存工作，后台进程和该应用的其他窗口可能继续运行。</li>
        </ul></details>
      </article>
    </section>
  )
}
