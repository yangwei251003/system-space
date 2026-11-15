import { ArrowDownRight, ArrowRight, ArrowUpRight, CircleAlert, HardDrive, MemoryStick, SearchCheck, ShieldCheck, Sparkles, Trash2 } from 'lucide-react'
import type { MemorySample, Scan, Snapshot, Volume } from './model'
import { bytes, percent } from './model'
import { MemoryChart } from './charts'

function Size({ value }: { value?: number }) {
  if (value === undefined) return <span>—</span>
  const [amount, unit] = bytes(value).split(' ')
  return <><span>{amount}</span><small>{unit}</small></>
}

export function MemoryCard({ snapshot, trend, onView }: { snapshot?: Snapshot; trend: MemorySample[]; onView?: () => void }) {
  const memory = snapshot?.memory
  const available = memory?.availableBytes
  const used = memory && Math.max(0, memory.totalBytes - memory.availableBytes)
  const standby = memory?.standbyBytes
  const standbyInAvailable = memory && standby !== undefined ? Math.min(memory.availableBytes, standby) : undefined
  const rate = memory ? percent(used || 0, memory.totalBytes) : undefined
  const standbyRate = memory && standbyInAvailable !== undefined ? percent(standbyInAvailable, memory.totalBytes) : 0
  return (
    <article className="memory-card entrance">
      <div className="memory-head">
        <div className="card-identity"><span className="memory-icon"><MemoryStick size={23} aria-hidden /></span><div><p>物理内存</p><span>{memory ? '共 ' + bytes(memory.totalBytes) : '正在读取容量'}</span></div></div>
        {rate !== undefined && <span className={'memory-status' + (rate >= 90 ? ' is-high' : '')}><i />{rate >= 90 ? '可用空间偏低' : '正在监测'}</span>}
      </div>
      <div className="memory-numbers">
        <div><p>当前可用</p><div className="reading"><Size value={available} /></div></div>
        <div className="memory-totals">
          <div><span>正在使用</span><strong>{bytes(used)}</strong></div>
          <div><span>待机缓存（可用内）</span><strong>{bytes(standby)}</strong></div>
        </div>
      </div>
      {memory && <div className="memory-allocation">
        <div className="memory-track" role="img" aria-label={'正在使用 ' + bytes(used) + '，可用 ' + bytes(available) + (standby !== undefined ? '，可用中含待机缓存 ' + bytes(standby) : '')}>
          <i className="used" style={{ width: rate + '%' }} /><i className="standby" style={{ width: standbyRate + '%' }} />
        </div>
        <div className="memory-legend"><span><i className="used" />使用中</span>{standby !== undefined && <span><i className="standby" />待机缓存</span>}<span><i className="free" />{standby !== undefined ? '其余可用' : '可用'}</span></div>
      </div>}
      <MemoryChart points={trend} />
      {onView && <button className="memory-link" type="button" onClick={onView}>查看应用占用 <ArrowUpRight size={15} aria-hidden /></button>}
    </article>
  )
}



export function VolumeBar({ volume, onClick }: { volume: Volume; onClick?: () => void }) {
  const rate = percent(volume.totalBytes - volume.freeBytes, volume.totalBytes)
  const detail = (
    <>
      <span className="volume-name"><span><HardDrive size={16} aria-hidden /></span><span>{volume.id} <small>{volume.label}</small></span></span>
      <span className="volume-percent">{rate}<small>% 已用</small></span>
      <span className="capacity-track" role="img" aria-label={volume.id + ' 已用 ' + rate + '%'}><i style={{ width: rate + '%' }} className={rate >= 85 ? 'is-high' : ''} /></span>
      <span className="volume-detail"><span><b>{bytes(volume.freeBytes)}</b> 可用</span><span>共 {bytes(volume.totalBytes)}</span></span>
    </>
  )
  return onClick ? <button className="volume-row" onClick={onClick} type="button">{detail}</button> : <div className="volume-row">{detail}</div>
}

type Props = {
  snapshot?: Snapshot
  scan?: Scan
  trend: MemorySample[]
  onMemory: () => void
  onDisk: (volume?: string) => void
  onCleanup: (category: 'recommended' | 'review' | 'keep') => void
}
export function Overview({ snapshot, scan, trend, onMemory, onDisk, onCleanup }: Props) {
  const volumes = snapshot?.volumes || []
  const candidates = scan?.temporary || []
  const total = scan?.temporaryBytes ?? candidates.reduce((sum, item) => sum + item.bytes, 0)
  const large = scan?.largeFileCount ?? scan?.largeFiles.length ?? 0
  return (
    <>
      <section className="hero-grid" aria-label="内存和磁盘">
        <MemoryCard snapshot={snapshot} trend={trend} onView={onMemory} />
        <article className="surface disk-card entrance">
          <div className="card-heading"><div className="card-identity"><span className="disk-icon"><HardDrive size={21} aria-hidden /></span><div><p>磁盘空间</p><span>{volumes.length ? volumes.length + ' 个本地卷' : '读取磁盘容量'}</span></div></div><button className="button-icon subtle" onClick={() => onDisk()} title="打开磁盘空间" aria-label="打开磁盘空间"><ArrowUpRight size={19} aria-hidden /></button></div>
          <div className="volume-list">
            {volumes.map(volume => <VolumeBar key={volume.id} volume={volume} onClick={() => onDisk(volume.id)} />)}
            {!volumes.length && <p className="quiet">{snapshot ? '没有可显示的本地卷。' : '正在读取磁盘容量…'}</p>}
          </div>
          <div className="legend"><span><i />已用</span><span><i className="legend-free" />可用</span></div>
        </article>
      </section>

      <section className="advice-section entrance" aria-labelledby="advice-title">
        <div className="section-heading"><div><h2 id="advice-title">清理建议</h2><p>按适合采取的操作和可能影响来分类</p></div><button className="button secondary compact-button" onClick={() => onCleanup('recommended')}>查看清理清单 <ArrowRight size={15} aria-hidden /></button></div>
        <div className="advice-grid">
          <button className="advice-card clean" onClick={() => onCleanup('recommended')}>
            <span className="advice-top"><span className="advice-icon"><Sparkles size={20} aria-hidden /></span><ArrowDownRight size={19} className="advice-arrow" aria-hidden /></span>
            <strong>建议清理</strong><span>临时文件与回收站。清理前可查看范围。</span>
            <small>{total > 0 ? '临时文件约 ' + bytes(total) : scan?.status === 'complete' ? '查看当前可清理项' : '等待扫描结果'}</small>
          </button>
          <button className="advice-card review" onClick={() => onCleanup('review')}>
            <span className="advice-top"><span className="advice-icon"><SearchCheck size={20} aria-hidden /></span><ArrowDownRight size={19} className="advice-arrow" aria-hidden /></span>
            <strong>先核实</strong><span>大文件与备份。确认仍有副本或用途。</span>
            <small>{large ? '发现 ' + large + ' 个大文件' : '查看大文件与下载'}</small>
          </button>
          <button className="advice-card keep" onClick={() => onCleanup('keep')}>
            <span className="advice-top"><span className="advice-icon"><ShieldCheck size={20} aria-hidden /></span><ArrowDownRight size={19} className="advice-arrow" aria-hidden /></span>
            <strong>建议保留</strong><span>系统、软件组件与工作文件。</span>
            <small>查看保留原因</small>
          </button>
        </div>
      </section>
    </>
  )
}

export function AlertPanel({ text, type = 'info' }: { text: string; type?: 'info' | 'warn' }) {
  return <div className={'alert-panel ' + type}><CircleAlert size={17} aria-hidden /><p>{text}</p></div>
}

export function Empty({ title, detail, disk }: { title: string; detail: string; disk?: boolean }) {
  return <div className="empty"><span className="empty-icon">{disk ? <HardDrive size={24} aria-hidden /> : <Trash2 size={24} aria-hidden />}</span><strong>{title}</strong><p>{detail}</p></div>
}
