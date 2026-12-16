import { Check, ChevronRight, CircleAlert, Crosshair, FolderSearch, HardDrive, Route, ScanLine, Zap } from 'lucide-react'
import type { Scan } from './model'
import { scanText } from './model'

export function ScanBoard({ scan, scanError, progress, resultsChanged, onForget, forgetBusy }: {
  scan?: Scan
  scanError: string
  progress: boolean
  resultsChanged: boolean
  onForget: () => void
  forgetBusy: boolean
}) {
  const deep = scan?.mode === 'deep'
  const modeLabel = deep ? '深度扫描' : '快速扫描'
  const status = scanError ? '状态暂不可用' : scan ? scanText(scan) : '正在连接分析'
  const scope = scan?.scopeLabel || (deep ? '检查所选磁盘的可读目录' : '检查常见清理位置与本机常看目录')
  const priorities = scan?.priorities || []
  const note = scanError || scan?.error ||
    ((resultsChanged || scan?.hasChanges) ? '已更新磁盘余量。重新扫描可刷新目录统计。'
      : scan?.status === 'cancelled' ? '已保留停止前读取的部分结果。'
        : scan?.limited && !progress ? '覆盖本次已读取的范围。' : '')
  return (
    <section className={'scan-board' + (deep ? ' deep' : '')} aria-label="扫描状态与范围">
      <div className={'scan-band' + (progress ? ' scanning' : '')}>
        <div className="scan-identity">
          <span className="scan-icon">{scanError || scan?.status === 'error' ? <CircleAlert size={19} aria-hidden /> : deep ? <FolderSearch size={19} aria-hidden /> : <ScanLine size={19} aria-hidden />}</span>
          <div><span className="scan-mode">{deep ? <HardDrive size={12} aria-hidden /> : <Zap size={12} aria-hidden />}{modeLabel}</span><strong role="status" aria-label={modeLabel + ' · ' + status}> · {status}</strong><p>{scope}</p></div>
        </div>
        {scan && <div className="scan-counts"><span><b>{scan.files.toLocaleString('zh-CN')}</b> 个文件</span><span><b>{scan.folders.toLocaleString('zh-CN')}</b> 个目录</span><span><b>{scan.skipped.toLocaleString('zh-CN')}</b> 项跳过</span></div>}
        {progress && scan?.currentPath && <span className="current-path" title={scan.currentPath}>{scan.currentPath}</span>}
        {progress && <div className="scan-progress"><i /></div>}
      </div>
      {note && <p className="scan-note">{scan?.status === 'complete' ? <Check size={14} aria-hidden /> : <CircleAlert size={14} aria-hidden />}{note}</p>}
      {scan && <details className="scan-priorities">
        <summary><span><Crosshair size={16} aria-hidden /> {priorities.length ? '本次优先位置 · ' + priorities.length : '扫描依据与习惯'}</span><ChevronRight size={15} aria-hidden /></summary>
        <div className="priority-body">
          <p>快速扫描会参考在余量里手动查看的目录与成功处理的记录。习惯保存在本机，重置后将从默认范围重新积累。</p>
          {priorities.length > 0 && <ul>{priorities.map((item, index) => <li key={item.path + index}><span className="priority-icon"><Route size={17} aria-hidden /></span><div><strong>{item.name}</strong><small>{item.path}</small></div><span className="priority-reason">{item.reason}</span></li>)}</ul>}
          <button type="button" className="button secondary compact-button" onClick={onForget} disabled={forgetBusy}>{forgetBusy ? '正在清除…' : '重置扫描习惯'}</button>
        </div>
      </details>}
    </section>
  )
}
