import { useEffect, useRef, useState } from 'react'
import type { Entry, MemorySample } from './model'
import { bytes, timeLabel } from './model'

const windowMs = 60_000
const chartPad = 5

export function MemoryChart({ points }: { points: MemorySample[] }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const [activeIndex, setActiveIndex] = useState<number | null>(null)
  const [size, setSize] = useState({ width: 0, height: 0 })
  const selected = activeIndex === null ? points.length - 1 : Math.min(points.length - 1, activeIndex)
  const reading = points[selected]
  const latest = points.at(-1)

  useEffect(() => {
    const element = canvas.current
    if (!element) return
    const observer = new ResizeObserver(([entry]) => setSize({ width: entry.contentRect.width, height: entry.contentRect.height }))
    observer.observe(element)
    return () => observer.disconnect()
  }, [])

  useEffect(() => {
    const element = canvas.current
    const { width, height } = size
    if (!element || !width || !height) return
    const scale = Math.min(window.devicePixelRatio || 1, 2)
    element.width = Math.round(width * scale)
    element.height = Math.round(height * scale)
    const context = element.getContext('2d')
    if (!context) return
    context.scale(scale, scale)
    const x = (at: number) => chartPad + (width - chartPad * 2) * Math.max(0, (at - (latest?.at ?? 0) + windowMs) / windowMs)
    const y = (percent: number) => chartPad + (height - chartPad * 2) * (1 - percent / 100)

    context.strokeStyle = 'rgba(231, 255, 244, .22)'
    context.lineWidth = 1
    context.setLineDash([3, 5])
    for (const tick of [0, 25, 50, 75, 100]) {
      context.beginPath()
      context.moveTo(chartPad, y(tick))
      context.lineTo(width - chartPad, y(tick))
      context.stroke()
    }
    context.setLineDash([])
    if (!reading) return

    const gradient = context.createLinearGradient(0, chartPad, 0, height)
    gradient.addColorStop(0, 'rgba(119, 247, 179, .50)')
    gradient.addColorStop(1, 'rgba(119, 247, 179, .04)')
    const segments: MemorySample[][] = []
    for (const point of points) {
      const tail = segments.at(-1)
      if (tail && point.at - tail.at(-1)!.at <= 7000) tail.push(point)
      else segments.push([point])
    }

    for (const segment of segments) {
      if (segment.length < 2) continue
      const coordinates = segment.map(point => ({ x: x(point.at), y: y(point.usedPercent) }))
      const first = coordinates[0]
      const last = coordinates.at(-1)!
      context.beginPath()
      context.moveTo(first.x, first.y)
      coordinates.slice(1).forEach(point => context.lineTo(point.x, point.y))
      context.lineTo(last.x, y(0))
      context.lineTo(first.x, y(0))
      context.closePath()
      context.fillStyle = gradient
      context.fill()

      context.beginPath()
      context.moveTo(first.x, first.y)
      coordinates.slice(1).forEach(point => context.lineTo(point.x, point.y))
      context.lineWidth = 2.2
      context.lineJoin = 'round'
      context.strokeStyle = '#9af9bd'
      context.stroke()
    }

    const markerX = x(reading.at)
    const markerY = y(reading.usedPercent)
    if (activeIndex !== null) {
      context.beginPath()
      context.strokeStyle = 'rgba(234, 255, 243, .55)'
      context.lineWidth = 1
      context.moveTo(markerX, y(100))
      context.lineTo(markerX, y(0))
      context.stroke()
    }
    context.beginPath()
    context.fillStyle = '#9af9bd'
    context.arc(markerX, markerY, 3.7, 0, Math.PI * 2)
    context.fill()
  }, [points, size, activeIndex, reading, latest])

  return (
    <div className="memory-chart">
      <div className="chart-header"><span>物理内存使用率 · 最近 60 秒</span>{reading && <span aria-live={activeIndex === null ? 'off' : 'polite'}>{activeIndex === null ? '当前' : timeLabel(new Date(reading.at).toISOString())} {reading.usedPercent}%</span>}</div>
      <div className="chart-frame">
        <div className="chart-scale" aria-hidden><span>100%</span><span>50%</span><span>0%</span></div>
        <canvas ref={canvas} role="img" tabIndex={points.length > 1 ? 0 : undefined}
          aria-label={latest ? '物理内存使用率当前 ' + latest.usedPercent + '%。使用左右方向键查看采样点。' : '等待内存采样'}
          onKeyDown={event => {
            if (points.length < 2 || !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return
            event.preventDefault()
            const index = event.key === 'Home' ? 0 : event.key === 'End' ? points.length - 1 : selected + (event.key === 'ArrowLeft' ? -1 : 1)
            setActiveIndex(Math.max(0, Math.min(points.length - 1, index)))
          }}
          onPointerMove={event => {
            if (!latest) return
            const bounds = event.currentTarget.getBoundingClientRect()
            const offset = event.clientX - bounds.left - chartPad
            const at = latest.at - windowMs + windowMs * Math.max(0, Math.min(1, offset / (bounds.width - chartPad * 2)))
            const nearest = points.reduce((best, point, index) => Math.abs(point.at - at) < Math.abs(points[best].at - at) ? index : best, 0)
            setActiveIndex(nearest)
          }}
          onBlur={() => setActiveIndex(null)}
          onPointerLeave={() => setActiveIndex(null)} />
      </div>
      <div className="chart-time" aria-hidden><span>60 秒前</span><span>30 秒前</span><span>现在</span></div>
    </div>
  )
}



const colors = ['#9fcab6', '#c6d8e8', '#b9d1b3', '#eddcb3', '#d5dacb', '#e0d6ee', '#d0dfda', '#dce5ca']

type Tile = { entry: Entry; x: number; y: number; width: number; height: number; color: string }

function layOut(entries: Entry[], width: number, height: number): Tile[] {
  const sorted = entries.filter(entry => entry.bytes > 0).sort((a, b) => b.bytes - a.bytes).slice(0, 12)
  const painted = sorted.map((entry, index) => ({ entry, color: colors[index % colors.length] }))
  const sum = (items: typeof painted) => items.reduce((total, item) => total + item.entry.bytes, 0)

  function split(items: typeof painted, x: number, y: number, w: number, h: number): Tile[] {
    if (items.length === 0) return []
    if (items.length === 1) return [{ ...items[0], x, y, width: w, height: h }]

    const total = sum(items)
    let middle = 1
    let firstValue = items[0].entry.bytes
    while (middle < items.length - 1 && Math.abs(firstValue + items[middle].entry.bytes - total / 2) < Math.abs(firstValue - total / 2)) {
      firstValue += items[middle].entry.bytes
      middle++
    }
    const ratio = firstValue / total
    const first = items.slice(0, middle)
    const second = items.slice(middle)
    return w > h
      ? [...split(first, x, y, w * ratio, h), ...split(second, x + w * ratio, y, w * (1 - ratio), h)]
      : [...split(first, x, y, w, h * ratio), ...split(second, x, y + h * ratio, w, h * (1 - ratio))]
  }
  return split(painted, 0, 0, width, height)
}

export function Treemap({ entries, onOpen }: { entries: Entry[]; onOpen: (entry: Entry) => void }) {
  const frame = useRef<HTMLDivElement>(null)
  const [width, setWidth] = useState(660)
  const [height, setHeight] = useState(260)
  useEffect(() => {
    if (!frame.current) return
    const observer = new ResizeObserver(([entry]) => {
      setWidth(entry.contentRect.width)
      setHeight(entry.contentRect.height)
    })
    observer.observe(frame.current)
    return () => observer.disconnect()
  }, [])
  if (!entries.some(entry => entry.bytes > 0)) return null

  return (
    <div className="treemap" ref={frame} aria-label="体积最大的已扫描项目，可点选查看">
      {layOut(entries, width, height).map(tile => (
        <button key={tile.entry.id} className={tile.width > 115 && tile.height > 45 ? 'map-tile' : 'map-tile compact'}
          type="button" title={tile.entry.path} aria-label={tile.entry.name + (tile.entry.isPartial ? ' 至少 ' : ' ') + bytes(tile.entry.bytes)}
          onClick={() => onOpen(tile.entry)}
          style={{ left: tile.x, top: tile.y, width: tile.width, height: tile.height, '--tile': tile.color } as React.CSSProperties}>
          <span>{tile.entry.name}</span>
          <small>{tile.entry.isPartial ? '≥ ' : ''}{bytes(tile.entry.bytes)}</small>
        </button>
      ))}
    </div>
  )
}
