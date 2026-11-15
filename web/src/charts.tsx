import { useEffect, useRef, useState } from 'react'
import type { Entry } from './model'
import { bytes } from './model'

export function MemoryChart({ points }: { points: number[] }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const [hover, setHover] = useState<number | null>(null)
  const [size, setSize] = useState({ width: 0, height: 0 })
  const selected = hover === null ? points.length - 1 : Math.min(points.length - 1, hover)
  const reading = points[selected]
  const low = Math.max(0, Math.floor((Math.min(...points, 75) - 9) / 20) * 20)
  const high = Math.min(100, Math.ceil((Math.max(...points, 25) + 9) / 20) * 20)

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
    element.width = width * scale
    element.height = height * scale
    const context = element.getContext('2d')
    if (!context) return
    context.scale(scale, scale)

    const pad = 5
    const position = (index: number, value: number) => ({
      x: pad + (width - pad * 2) * (points.length === 1 ? 1 : index / (points.length - 1)),
      y: pad + (height - pad * 2) * (1 - (value - low) / (high - low)),
    })
    context.strokeStyle = 'rgba(231, 255, 244, .17)'
    context.lineWidth = 1
    context.setLineDash([3, 5])
    for (let row = 0; row < 4; row++) {
      const y = pad + (height - pad * 2) * row / 3
      context.beginPath()
      context.moveTo(pad, y)
      context.lineTo(width - pad, y)
      context.stroke()
    }
    context.setLineDash([])
    if (!points.length) return

    const gradient = context.createLinearGradient(0, 0, 0, height)
    gradient.addColorStop(0, 'rgba(119, 247, 179, .46)')
    gradient.addColorStop(1, 'rgba(119, 247, 179, .02)')
    const coordinates = points.map((value, index) => position(index, value))
    const first = coordinates[0]
    const last = coordinates.at(-1)!
    context.beginPath()
    context.moveTo(first.x, first.y)
    coordinates.slice(1).forEach(point => context.lineTo(point.x, point.y))
    context.lineTo(last.x, height)
    context.lineTo(first.x, height)
    context.closePath()
    context.fillStyle = gradient
    context.fill()

    context.beginPath()
    context.moveTo(first.x, first.y)
    coordinates.slice(1).forEach(point => context.lineTo(point.x, point.y))
    context.lineWidth = 2.4
    context.lineJoin = 'round'
    context.strokeStyle = '#9af9bd'
    context.stroke()

    const marker = coordinates[selected]
    if (hover !== null) {
      context.beginPath()
      context.strokeStyle = 'rgba(234, 255, 243, .5)'
      context.lineWidth = 1
      context.moveTo(marker.x, 0)
      context.lineTo(marker.x, height)
      context.stroke()
    }
    context.beginPath()
    context.fillStyle = '#9af9bd'
    context.arc(marker.x, marker.y, 4.2, 0, Math.PI * 2)
    context.fill()
  }, [points, size, low, high, hover, selected])

  return (
    <div className="memory-chart">
      <div className="chart-header"><span>近期内存使用率</span>{reading !== undefined && <span>{hover === null ? '当前 ' : '采样 '}{reading}%</span>}</div>
      <canvas ref={canvas} role="img" aria-label={points.length ? '内存使用率，当前 ' + points.at(-1) + '%，' + points.length + ' 个采样点' : '等待内存采样'}
        onPointerMove={event => {
          if (points.length) {
            const bounds = event.currentTarget.getBoundingClientRect()
            setHover(Math.max(0, Math.min(points.length - 1, Math.round((event.clientX - bounds.left) / bounds.width * (points.length - 1)))))
          }
        }} onPointerLeave={() => setHover(null)} />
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
