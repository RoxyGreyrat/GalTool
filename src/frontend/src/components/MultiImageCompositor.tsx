import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { ArrowDown, ArrowLeft, ArrowUp, Download, Eye, EyeOff, Layers3, RotateCcw, Sliders } from 'lucide-react'
import { api } from '../api'
import type { UnpackEntry } from '../types'
import { fileSize, message } from '../utils'
import { Empty, SearchBox, Spinner } from './Controls'
import type { ArchiveSource } from './ExtractDialog'
import { CoverButton, ImageStage, type CoverTarget } from './StudioControls'
import { useTask, useToast } from './Toast'

interface LoadedLayer {
  img: HTMLImageElement
  width: number
  height: number
  offsetX: number
  offsetY: number
}

interface LayerState {
  entry: UnpackEntry
  visible: boolean
  offsetX: number
  offsetY: number
  opacity: number
}

function buildInitialLayers(entries: UnpackEntry[], focusName?: string): LayerState[] {
  const maxSize = Math.max(...entries.map(e => e.size), 1)
  const isBase = (e: UnpackEntry) => e.size >= maxSize * 0.4
  const focus = entries.find(e => e.name === focusName)
  const visibleNames = new Set<string>()

  if (focus) {
    visibleNames.add(focus.name)
    if (isBase(focus)) {
      // User clicked a faceless base CG -> automatically enable the first smaller face/expression overlay!
      const firstOverlay = entries.find(e => e.name !== focus.name && !isBase(e))
      if (firstOverlay) visibleNames.add(firstOverlay.name)
    } else {
      // User clicked a face/expression overlay -> automatically enable the first large base CG underneath!
      const firstBase = entries.find(e => e.name !== focus.name && isBase(e))
      if (firstBase) visibleNames.add(firstBase.name)
    }
  } else {
    // Multi-select mode: show all selected images immediately!
    for (const e of entries) visibleNames.add(e.name)
  }

  return entries.map(entry => ({
    entry,
    visible: visibleNames.has(entry.name),
    offsetX: 0,
    offsetY: 0,
    opacity: 255,
  }))
}

export function MultiImageCompositor({ entries, focusName, source, onBack, ...cover }: CoverTarget & {
  entries: UnpackEntry[]
  focusName?: string
  source: ArchiveSource
  onBack: () => void
}) {
  const [layers, setLayers] = useState<LayerState[]>(() => buildInitialLayers(entries, focusName))
  const [selectedName, setSelectedName] = useState<string>(focusName || entries[0]?.name || '')
  const [query, search] = useState('')
  const [loaded, setLoaded] = useState<Record<string, LoadedLayer>>({})
  const [loadingNames, setLoadingNames] = useState<Record<string, boolean>>({})
  const [failedNames, setFailedNames] = useState<Record<string, string>>({})
  const [showOffset, setShowOffset] = useState(false)
  const canvas = useRef<HTMLCanvasElement>(null)
  const inflight = useRef(new Set<string>())
  const loadedRef = useRef(loaded)
  loadedRef.current = loaded
  const mounted = useRef(true)
  const download = useTask()
  const toast = useToast()

  useEffect(() => {
    mounted.current = true
    return () => {
      mounted.current = false
      inflight.current.clear()
    }
  }, [source.archivePath, source.schemeName])

  // Lazy-load ONLY checked/visible layers on demand (do not abort in-flight loads when toggling another layer)
  useEffect(() => {
    const toLoad = layers.filter(l => l.visible && !loadedRef.current[l.entry.name] && !inflight.current.has(l.entry.name))
    for (const layer of toLoad) {
      const name = layer.entry.name
      inflight.current.add(name)
      setLoadingNames(prev => ({ ...prev, [name]: true }))
      api.previewEntry(source.archivePath, name, source.schemeName)
        .then(res => {
          if (!mounted.current || !res.fileUrl) throw new Error(res.error || '无法加载图层')
          return new Promise<LoadedLayer>((resolve, reject) => {
            const img = new Image()
            img.decoding = 'async'
            img.onload = () => resolve({
              img,
              width: res.width || img.naturalWidth,
              height: res.height || img.naturalHeight,
              offsetX: res.offsetX ?? 0,
              offsetY: res.offsetY ?? 0,
            })
            img.onerror = () => reject(new Error('图片解码失败'))
            img.src = res.fileUrl!
          })
        })
        .then(item => {
          if (!mounted.current) return
          setLoaded(prev => ({ ...prev, [name]: item }))
          if (item.offsetX !== 0 || item.offsetY !== 0) {
            setLayers(prev => prev.map(l => l.entry.name === name && l.offsetX === 0 && l.offsetY === 0
              ? { ...l, offsetX: item.offsetX, offsetY: item.offsetY } : l))
          }
        })
        .catch(err => {
          if (!mounted.current) return
          setFailedNames(prev => ({ ...prev, [name]: message(err) }))
        })
        .finally(() => {
          inflight.current.delete(name)
          if (mounted.current) setLoadingNames(prev => { const next = { ...prev }; delete next[name]; return next })
        })
    }
  }, [layers, source.archivePath, source.schemeName])

  const { width, height } = useMemo(() => {
    let w = 0, h = 0
    for (const l of layers) {
      if (!l.visible) continue
      const item = loaded[l.entry.name]
      if (!item) continue
      w = Math.max(w, item.width + Math.max(0, l.offsetX))
      h = Math.max(h, item.height + Math.max(0, l.offsetY))
    }
    return { width: w || 1, height: h || 1 }
  }, [layers, loaded])

  const anyLoading = Object.keys(loadingNames).length > 0
  const visibleLayers = useMemo(() => layers.filter(l => l.visible), [layers])
  const hasDrawable = visibleLayers.some(l => !!loaded[l.entry.name])

  useLayoutEffect(() => {
    const ctx = canvas.current?.getContext('2d')
    if (!ctx || !hasDrawable) return
    ctx.clearRect(0, 0, width, height)
    for (const l of layers) {
      if (!l.visible) continue
      const item = loaded[l.entry.name]
      if (!item) continue
      ctx.globalAlpha = l.opacity / 255
      ctx.drawImage(item.img, l.offsetX, l.offsetY)
    }
    ctx.globalAlpha = 1
  }, [layers, loaded, width, height, hasDrawable])

  function png() {
    const url = canvas.current!.toDataURL('image/png')
    if (url === 'data:,') throw new Error('画布尺寸超出限制，无法生成 PNG')
    return url
  }

  function toggleLayer(name: string) {
    setSelectedName(name)
    setLayers(prev => prev.map(l => l.entry.name === name ? { ...l, visible: !l.visible } : l))
  }

  function moveLayer(name: string, delta: -1 | 1) {
    setLayers(prev => {
      const idx = prev.findIndex(l => l.entry.name === name)
      const target = idx + delta
      if (idx < 0 || target < 0 || target >= prev.length) return prev
      const next = [...prev]
      const [item] = next.splice(idx, 1)
      next.splice(target, 0, item)
      return next
    })
  }

  function patchLayer(name: string, patch: Partial<LayerState>) {
    setLayers(prev => prev.map(l => l.entry.name === name ? { ...l, ...patch } : l))
  }

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase()
    return q ? layers.filter(l => l.entry.name.toLowerCase().includes(q)) : layers
  }, [layers, query])

  const activeLayer = layers.find(l => l.entry.name === selectedName)
  const baseStem = (focusName || entries[0]?.name || 'composed').split(/[\\/]/).pop()!.replace(/\.[^.]+$/, '')
  const maxSize = useMemo(() => Math.max(...entries.map(e => e.size), 1), [entries])

  return <div className="view">
    <header className="flex h-11 shrink-0 items-center gap-2 border-b border-white/[.06] px-4">
      <button className="studio-link" onClick={onBack}><ArrowLeft size={14} />返回预览</button>
      <span className="h-3.5 w-px bg-white/10" />
      <Layers3 size={16} className="text-accent-hover" />
      <h2 className="flex-1 truncate font-semibold" title={baseStem}>多图差分合成 · {baseStem}</h2>
      <span className="caption">{visibleLayers.length} / {layers.length} 层已启用</span>
    </header>
    <div className="studio-actions">
      <button className="btn primary" disabled={!hasDrawable || anyLoading || download.busy} onClick={() => download.run(async () => {
        const res = await api.saveComposedPng(png(), baseStem + '_composed.png')
        if (!res.cancelled && res.savedPath) toast('已导出合成图至 ' + res.savedPath)
      })}>{download.busy ? <Spinner /> : <Download size={16} />}导出合成 PNG</button>
      <CoverButton {...cover} disabled={!hasDrawable || anyLoading} save={id => api.setCoverFromDataUrl(id, png())} />
      <button className="btn ml-auto" aria-pressed={showOffset} onClick={() => setShowOffset(v => !v)}>
        <Sliders size={14} />偏移 / 透明度
      </button>
    </div>
    <div className="layer-layout">
      <div className="view relative">
        {hasDrawable ? (
          <ImageStage width={width} height={height} metadata={`${width} × ${height} · ${visibleLayers.length} 层叠加`}>
            <canvas ref={canvas} width={width} height={height} aria-label="多图差分合成预览" />
          </ImageStage>
        ) : (
          <Empty>{anyLoading ? <><Spinner />正在加载勾选的图层…</> : '请在右侧勾选至少一个底图与差分图层'}</Empty>
        )}
        {anyLoading && hasDrawable && (
          <div className="pointer-events-none absolute right-3 top-3 flex items-center gap-2 rounded-lg border border-white/10 bg-surface-950/85 px-3 py-1.5 text-xs text-slate-200 backdrop-blur">
            <Spinner />加载图层中…
          </div>
        )}
      </div>
      <section className="layer-panel">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="flex items-center gap-2 font-semibold"><Layers3 size={15} />图层顺序
            <span className="badge bg-accent-soft text-violet-200">{visibleLayers.length} / {layers.length}</span>
          </h3>
          <button className="studio-link" onClick={() => setLayers(buildInitialLayers(entries, focusName))}>
            <RotateCcw size={13} />重置
          </button>
        </div>
        <div className="flex items-center gap-2">
          <div className="min-w-24 flex-1"><SearchBox value={query} change={search} placeholder="搜索差分文件…" /></div>
          <button className="studio-link" onClick={() => setLayers(prev => prev.map(l => ({ ...l, visible: false })))}>全隐</button>
        </div>
        <p className="caption text-[11px]">列表从上到下依次叠放（靠下方的图层盖在上方之上）</p>
        <div className="min-h-0 flex-1 space-y-1 overflow-y-auto pr-0.5">
          {filtered.map(layer => {
            const name = layer.entry.name
            const shortName = name.split(/[\\/]/).pop() || name
            const idx = layers.findIndex(l => l.entry.name === name)
            const isBase = layer.entry.size >= maxSize * 0.4
            const isLoading = !!loadingNames[name]
            const err = failedNames[name]
            const Icon = layer.visible ? Eye : EyeOff
            return <div key={name}
              className={'group flex items-center gap-1 rounded-lg px-1.5 py-1 text-[12.5px] transition-colors ' +
                (selectedName === name ? 'bg-white/[.08] ring-1 ring-inset ring-accent/40' : 'hover:bg-white/[.04]')}>
              <button className="flex min-w-0 flex-1 items-center gap-2 text-left" title={name}
                onClick={() => toggleLayer(name)}>
                {isLoading ? <Spinner /> : <Icon size={14} className={layer.visible ? 'text-violet-300' : 'text-slate-500'} />}
                <span className={'truncate ' + (layer.visible ? 'text-slate-100' : 'text-slate-400')}>{shortName}</span>
              </button>
              <span className={'shrink-0 rounded px-1 py-0.5 text-[10px] ' +
                (isBase ? 'bg-sky-400/10 text-sky-300' : 'bg-violet-400/10 text-violet-300')}>
                {isBase ? '底图' : '差分'}
              </span>
              <span className="caption hidden shrink-0 text-[10px] tabular-nums xl:inline">{fileSize(layer.entry.size)}</span>
              {err && <span className="text-[10px] text-amber-300" title={err}>失败</span>}
              <div className="flex shrink-0 items-center opacity-50 transition-opacity group-hover:opacity-100">
                <button className="rounded p-0.5 hover:bg-white/10 hover:text-white disabled:opacity-25"
                  title="下移一层（置于更底层）" disabled={idx <= 0} onClick={() => moveLayer(name, -1)}>
                  <ArrowUp size={12} />
                </button>
                <button className="rounded p-0.5 hover:bg-white/10 hover:text-white disabled:opacity-25"
                  title="上移一层（盖在更上层）" disabled={idx >= layers.length - 1} onClick={() => moveLayer(name, 1)}>
                  <ArrowDown size={12} />
                </button>
              </div>
            </div>
          })}
        </div>
        {showOffset && activeLayer && (
          <div className="space-y-2 border-t border-white/10 pt-2.5 text-xs">
            <p className="truncate font-medium text-slate-200" title={activeLayer.entry.name}>
              微调：{activeLayer.entry.name.split(/[\\/]/).pop()}
            </p>
            <div className="grid grid-cols-2 gap-2">
              <label className="caption">X 偏移
                <input type="number" className="field mt-1 h-7 px-2 text-xs" value={activeLayer.offsetX}
                  onChange={e => patchLayer(activeLayer.entry.name, { offsetX: Number(e.target.value) || 0 })} />
              </label>
              <label className="caption">Y 偏移
                <input type="number" className="field mt-1 h-7 px-2 text-xs" value={activeLayer.offsetY}
                  onChange={e => patchLayer(activeLayer.entry.name, { offsetY: Number(e.target.value) || 0 })} />
              </label>
            </div>
            <label className="caption flex items-center justify-between gap-2">
              <span>不透明度 {Math.round(activeLayer.opacity / 255 * 100)}%</span>
              <input type="range" min={0} max={255} className="w-28 accent-accent" value={activeLayer.opacity}
                onChange={e => patchLayer(activeLayer.entry.name, { opacity: Number(e.target.value) })} />
            </label>
          </div>
        )}
      </section>
    </div>
  </div>
}
