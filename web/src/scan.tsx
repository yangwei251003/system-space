import { useEffect, useRef, useState } from 'react'
import { isDemo } from './bridge'

function changedEntries(prev:Map<string, number>, now:Map<string, number>) {
  return [...now].filter(([k,v])=>prev.has(k)&&prev.get(k)!==v)
    .map(([k,v])=>({k,d:v-prev.get(k)!})).sort((a,b)=>Math.abs(b.d)-Math.abs(a.d)).slice(0,4)
    .map(({k,d})=>k+' · '+(d>0?'+':'')+d.toLocaleString()+' B')
}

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
  const baseline=useRef(new Map<string,Map<string,number>>())
  const [delta,setDelta]=useState<string[]>([])
  useEffect(()=>{
    if(scan?.status!=='complete'||scan.limited){setDelta([]);return}
    const key=JSON.stringify([scan.mode,scan.volumeId,scan.scopeLabel])
    const now=new Map(scan.volumes.flatMap(v=>v.entries.filter(e=>!e.isPartial).map(e=>[e.path,e.bytes] as const)))
    const prev=baseline.current.get(key)
    setDelta(prev?changedEntries(prev,now):[])
    baseline.current.set(key,now)
  },[scan])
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
      {scan && <details className="scan-priorities" id="changes">
        <summary>占用变化与跳过范围 · {scan.skipped} 项跳过</summary>
        <div className="priority-body">
          <p>本次打开期间，仅比较同一范围两次完整扫描中均有记录的非部分目录或文件。变化不等于可释放量。</p>
          {delta.length?delta.map(row=><p key={row} style={{overflowWrap:'anywhere'}}>{row}</p>):<p>暂无可比较的变化。请完成同范围扫描后再看。</p>}
          {isDemo && <details id="compare-sample">
            <summary>试读两次扫描 · 合成示例</summary>
            <p>仅演示排序。新增的“照片”没有可比基线，不推算增量。</p>
            {changedEntries(new Map([['下载',1048576],['临时缓存',8388608]]),
              new Map([['下载',5242880],['临时缓存',7340032],['照片',9437184]])).map(x=><p key={x}>{x}</p>)}
          </details>}
          <p>按扫描规则排除 {scan.excluded??'未细分'} 项，访问受限或不可用 {scan.unavailable??'未细分'} 项。跳过项大小未知。</p>
        </div></details>}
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
