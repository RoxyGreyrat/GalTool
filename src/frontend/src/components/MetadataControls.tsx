import { useState, type ReactNode } from 'react'
import { X } from 'lucide-react'
import { api } from '../api'

const sources: Record<string, string> = { vndb: 'VNDB', bangumi: 'Bangumi', ymgal: 'YMGal', cngal: 'CnGal', current: '本机' }
export const sourceName = (source: string) => sources[source.toLowerCase()] ?? source

export function MetadataImage({ url, initial, localIcon }: { url?: string | null, initial: string, localIcon?: string }) {
  const [failed, setFailed] = useState('')
  const src = localIcon || (url && api.imageProxy(url))
  return src && src !== failed
    ? <img alt="" loading="lazy" src={src} className="size-full object-cover object-top" onError={() => setFailed(src)} />
    : <span className="grid size-full place-items-center bg-gradient-to-br from-violet-400/20 to-indigo-950/50 font-serif text-3xl text-violet-200">
      {Array.from(initial)[0] || '◇'}
    </span>
}

export function MetadataOverlay({ title, close, busy, children }: {
  title: string, close: () => void, busy: boolean, children: ReactNode
}) {
  return <div className="absolute inset-0 grid place-items-center bg-black/60 p-5 backdrop-blur-sm"
    onClick={e => { if (!busy && e.target === e.currentTarget) close() }}>
    <section role="dialog" aria-modal="true" aria-label={title}
      className="panel enter flex h-full min-h-0 w-full min-w-0 max-w-3xl flex-col gap-3 bg-surface-900">
      <header className="flex items-center justify-between">
        <h2 className="section-title">{title}</h2>
        <button className="icon-btn" aria-label="返回游戏详情" disabled={busy} onClick={close}><X size={18} /></button>
      </header>
      {children}
    </section>
  </div>
}
