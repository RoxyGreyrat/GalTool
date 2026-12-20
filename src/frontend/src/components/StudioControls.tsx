import { useContext, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { ImagePlus, Minus, Plus, X } from 'lucide-react'
import type { GameItem } from '../types'
import { Spinner } from './Controls'
import { ToastHost, useTask, useToast } from './Toast'

export interface CoverTarget {
  game?: GameItem
  onGameUpdated: (game: GameItem) => void
}

export function CoverButton({ game, onGameUpdated, save, disabled }: CoverTarget & {
  save: (id: string) => Promise<GameItem>, disabled?: boolean
}) {
  const { busy, run } = useTask()
  const toast = useToast()
  if (!game) return null
  return <button className="btn" title={'设为《' + game.title + '》的封面'} disabled={busy || disabled}
    onClick={() => run(async () => {
      onGameUpdated(await save(game.id))
      toast('已更新《' + game.title + '》的封面')
    })}>{busy ? <Spinner /> : <ImagePlus size={16} />}设为游戏封面</button>
}

export function StudioDialog({ title, busy, close, children }: {
  title: string, busy: boolean, close: () => void, children: ReactNode
}) {
  const ref = useRef<HTMLDialogElement>(null)
  const host = useContext(ToastHost)
  useEffect(() => {
    const dialog = ref.current!
    dialog.showModal()
    host(dialog)
    return () => { dialog.close(); host(null) }
  }, [host])
  return <dialog className="detail enter h-auto max-h-[90vh] max-w-[540px] overflow-y-auto" ref={ref} aria-label={title}
    onCancel={e => { e.preventDefault(); if (!busy) close() }}
    onClick={e => { if (e.target === ref.current && !busy) close() }}>
    <div className="space-y-5 p-6">
      <header className="flex items-center justify-between gap-4">
        <h2 className="text-lg font-semibold">{title}</h2>
        <button className="icon-btn" aria-label="关闭" disabled={busy} onClick={close}><X size={18} /></button>
      </header>
      {children}
    </div>
  </dialog>
}

function useViewport() {
  const ref = useRef<HTMLDivElement>(null)
  const [size, resize] = useState({ width: 0, height: 0 })
  useLayoutEffect(() => {
    const node = ref.current!
    const observer = new ResizeObserver(([entry]) => resize(entry.contentRect))
    observer.observe(node)
    return () => observer.disconnect()
  }, [])
  return { ref, width: size.width, height: size.height }
}

// Only mount visible rows plus a small buffer on either side.
export function WindowList<T>({ items, rowHeight, render, label, activeIndex = -1 }: {
  items: T[], rowHeight: number, render: (item: T) => ReactNode, label: string, activeIndex?: number
}) {
  const { ref, height } = useViewport()
  const [first, scroll] = useState(0)
  useLayoutEffect(() => {
    const list = ref.current
    if (!list || activeIndex < 0) return
    const y = activeIndex * rowHeight
    if (y < list.scrollTop) list.scrollTop = y
    else if (y + rowHeight > list.scrollTop + height) list.scrollTop = y + rowHeight - height
  }, [activeIndex, rowHeight, height, ref])
  const start = Math.max(0, first - 6)
  const end = first + Math.ceil(height / rowHeight) + 7
  return <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain" ref={ref}
    role="list" aria-label={label} onScroll={e => scroll(Math.floor(e.currentTarget.scrollTop / rowHeight))}>
    <div style={{ height: items.length * rowHeight, paddingTop: start * rowHeight }}>
      {items.slice(start, end).map((item, i) =>
        <div key={start + i} role="listitem" aria-posinset={start + i + 1} aria-setsize={items.length}
          style={{ height: rowHeight }}>{render(item)}</div>)}
    </div>
  </div>
}

const clamp = (n: number, limit: number) => Math.max(-limit, Math.min(limit, n))

export function ImageStage({ width, height, children, metadata }: {
  width: number, height: number, children: ReactNode, metadata: string
}) {
  const viewport = useViewport()
  const [zoom, setZoom] = useState<number | null>(null)
  const [offset, pan] = useState({ x: 0, y: 0 })
  const drag = useRef<{ id: number, x: number, y: number }>()
  const fit = Math.min(viewport.width / width, viewport.height / height, 16)
  const scale = zoom ?? fit
  const maxX = Math.max(0, (width * scale - viewport.width) / 2)
  const maxY = Math.max(0, (height * scale - viewport.height) / 2)
  const movable = maxX > 0.5 || maxY > 0.5
  // Store pan in source pixels to keep the same point centered during zoom.
  const x = clamp(offset.x * scale, maxX)
  const y = clamp(offset.y * scale, maxY)
  function reset(value: number | null) {
    setZoom(value)
    pan({ x: 0, y: 0 })
  }
  function step(factor: number) {
    setZoom(prev => Math.max(Math.min(fit, 0.01), Math.min(16, (prev ?? fit) * factor)))
  }
  useEffect(() => {
    const node = viewport.ref.current!
    function wheel(event: WheelEvent) {
      event.preventDefault()
      if (event.deltaY) step(event.deltaY < 0 ? 1.15 : 1 / 1.15)
    }
    node.addEventListener('wheel', wheel, { passive: false })
    return () => node.removeEventListener('wheel', wheel)
  }, [viewport.ref, fit])
  useLayoutEffect(() => {
    if (scale && (Math.abs(offset.x * scale) > maxX || Math.abs(offset.y * scale) > maxY)) {
      pan({ x: x / scale, y: y / scale })
    }
  }, [scale, maxX, maxY])

  return <div className="view relative">
    <div ref={viewport.ref} className={'checker relative min-h-0 flex-1 touch-none overflow-hidden ' +
      (movable ? 'cursor-grab active:cursor-grabbing' : '')}
      onPointerDown={event => {
        if (event.button !== 0 || !movable || !event.isPrimary) return
        event.currentTarget.setPointerCapture(event.pointerId)
        drag.current = { id: event.pointerId, x: event.clientX - x, y: event.clientY - y }
      }}
      onPointerMove={event => {
        const origin = drag.current
        if (origin?.id !== event.pointerId || !scale) return
        pan({ x: clamp(event.clientX - origin.x, maxX) / scale, y: clamp(event.clientY - origin.y, maxY) / scale })
      }}
      onLostPointerCapture={() => { drag.current = undefined }}>
      <div className="pointer-events-none absolute left-1/2 top-1/2 [&>*]:h-full [&>*]:w-full"
        style={{ width: width * scale, height: height * scale,
          transform: `translate(-50%, -50%) translate(${x}px, ${y}px)` }}>{children}</div>
    </div>
    <div className="glass absolute bottom-3 left-1/2 flex max-w-[96%] -translate-x-1/2 items-center rounded-full bg-slate-950/85 p-1 text-xs tabular-nums">
      <button className="icon-btn size-7 rounded-full text-slate-200" aria-label="缩小" onClick={() => step(0.8)}><Minus size={14} /></button>
      <span className="w-11 shrink-0 text-center">{Math.round(scale * 100)}%</span>
      <button className="icon-btn size-7 rounded-full text-slate-200" aria-label="放大" onClick={() => step(1.25)}><Plus size={14} /></button>
      <button className="pill rounded-full px-2 text-xs" title="适应窗口" aria-pressed={zoom === null} onClick={() => reset(null)}>适应</button>
      <button className="pill rounded-full px-2 text-xs" title="原始尺寸" aria-pressed={zoom === 1} onClick={() => reset(1)}>1:1</button>
      <span className="ml-1 truncate border-l border-white/15 px-2 text-[11px] text-slate-300" title={metadata}>{width} × {height}</span>
    </div>
  </div>
}
