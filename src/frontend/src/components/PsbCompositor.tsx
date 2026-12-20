import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { Download, Eye, EyeOff, Layers3, RotateCcw } from 'lucide-react'
import { api } from '../api'
import type { PsbLayerInfo, PsbPreviewData } from '../types'
import { Empty, SearchBox, Spinner } from './Controls'
import { CoverButton, ImageStage, WindowList, type CoverTarget } from './StudioControls'
import { useTask, useToast } from './Toast'

function useLayerImages(layers: PsbLayerInfo[]) {
  const images = useRef(new Map<string, HTMLImageElement>())
  const [progress, setProgress] = useState({ done: 0, failed: 0 })
  useEffect(() => {
    const cache = images.current
    const pending = new Set<HTMLImageElement>()
    let next = 0, done = 0, failed = 0, frame = 0
    function load() {
      if (next >= layers.length) return
      const layer = layers[next++]
      const image = new Image()
      pending.add(image)
      image.decoding = 'async'
      function finish(success: boolean) {
        pending.delete(image)
        if (success) cache.set(layer.id, image)
        else failed++
        done++
        if (!frame) frame = requestAnimationFrame(() => {
          setProgress({ done, failed })
          frame = 0
        })
        load()
      }
      image.onload = () => finish(true)
      image.onerror = () => finish(false)
      image.src = layer.imageUrl!
    }
    for (let i = 0; i < 6; i++) load()
    return () => {
      cancelAnimationFrame(frame)
      for (const image of pending) {
        image.onload = image.onerror = null
        image.removeAttribute('src')
      }
      cache.clear()
    }
  }, [layers])
  return { images: images.current, ...progress }
}

export function PsbCompositor({ data, name, ...cover }: CoverTarget & { data: PsbPreviewData, name: string }) {
  const { width, height, sourceType } = data
  const layers = useMemo(() => data.layers.filter(layer => layer.imageUrl), [data])
  const groups = useMemo(() => new Map(data.layers.map(layer => [layer.id, layer.name])), [data])
  const defaults = () => new Set(layers.filter(layer => layer.visible).map(layer => layer.id))
  const [visible, show] = useState(defaults)
  const [query, search] = useState('')
  const canvas = useRef<HTMLCanvasElement>(null)
  const { images, done, failed } = useLayerImages(layers)
  const download = useTask()
  const toast = useToast()
  const loading = done < layers.length
  const group = (layer: PsbLayerInfo) => layer.groupId && (groups.get(layer.groupId) || `#${layer.groupId}`)
  const filtered = layers.filter(layer =>
    [layer.name, group(layer)].some(value => value?.toLowerCase().includes(query.trim().toLowerCase())))

  useLayoutEffect(() => {
    const ctx = canvas.current?.getContext('2d')
    if (!ctx || done < layers.length) return
    ctx.clearRect(0, 0, width, height)
    for (const layer of layers) {
      const image = images.get(layer.id)
      if (!image || !visible.has(layer.id)) continue
      ctx.globalAlpha = layer.opacity / 255
      ctx.drawImage(image, layer.left, layer.top)
    }
    ctx.globalAlpha = 1
  }, [images, done, layers, visible, width, height])

  function png() {
    const url = canvas.current!.toDataURL('image/png')
    if (url === 'data:,') throw new Error('画布尺寸超出限制，无法生成 PNG')
    return url
  }

  if (!layers.length || width <= 0 || height <= 0) return <Empty>未找到可合成的图层</Empty>
  const disabled = loading || !layers.some(layer => visible.has(layer.id) && images.has(layer.id))
  return <div className="view">
    <div className="studio-actions">
      <button className="btn primary" disabled={disabled || download.busy} onClick={() => download.run(async () => {
        const defaultName = name.split(/[\\/]/).pop()!.replace(/\.[^.]+$/, '') + '.png'
        const res = await api.saveComposedPng(png(), defaultName)
        if (!res.cancelled && res.savedPath) toast('已导出至 ' + res.savedPath)
      })}>{download.busy ? <Spinner /> : <Download size={16} />}导出合成 PNG</button>
      <CoverButton {...cover} disabled={disabled} save={id => api.setCoverFromDataUrl(id, png())} />
      <span className="caption ml-auto truncate">{sourceType}</span>
    </div>
    <div className="layer-layout">
      <div className="view relative">
        <ImageStage width={width} height={height} metadata={width + ' × ' + height + ' · ' + sourceType}>
          <canvas ref={canvas} width={width} height={height} aria-label="图层合成预览" />
        </ImageStage>
        {loading && <div role="status" className="absolute inset-0 flex items-center justify-center gap-2 bg-surface-950/75">
          <Spinner />正在加载图层 {done} / {layers.length}
        </div>}
      </div>
      <section className="layer-panel">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="flex items-center gap-2 font-semibold"><Layers3 size={15} />图层
            <span className="badge bg-accent-soft text-violet-200">{visible.size} / {layers.length}</span>
          </h3>
          <button className="studio-link" onClick={() => show(defaults())}><RotateCcw size={13} />重置</button>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <div className="min-w-28 flex-1"><SearchBox value={query} change={search} placeholder="搜索图层或分组" /></div>
          <button className="studio-link" onClick={() => show(new Set(layers.map(l => l.id)))}>全显</button>
          <button className="studio-link" onClick={() => show(new Set())}>全隐</button>
        </div>
        {!!failed && <p className="text-xs text-amber-300">有 {failed} 个图层加载失败，合成时将跳过</p>}
        {!filtered.length ? <p className="caption">没有匹配的图层</p> :
          <WindowList key={query} items={filtered} rowHeight={34} label="图层列表" render={layer => {
            const checked = visible.has(layer.id)
            const Icon = checked ? Eye : EyeOff
            return <button className="studio-row h-8" aria-pressed={checked} title={layer.name}
              onClick={() => {
                const next = new Set(visible)
                if (checked) next.delete(layer.id)
                else next.add(layer.id)
                show(next)
              }}>
              <Icon size={15} className={checked ? 'text-violet-300' : 'text-slate-500'} />
              <span className="flex-1 truncate">{layer.name || layer.id}</span>
              {group(layer) && <span className="max-w-[34%] truncate rounded bg-white/[.06] px-1.5 py-0.5 text-[11px] text-slate-400">{group(layer)}</span>}
              {!loading && !images.has(layer.id) ? <span className="text-xs text-amber-300">加载失败</span>
                : <span className="caption">{Math.round(layer.opacity / 255 * 100)}%</span>}
            </button>
          }} />}
      </section>
    </div>
  </div>
}
