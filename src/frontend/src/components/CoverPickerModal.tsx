import { useEffect, useState } from 'react'
import { Check, ImagePlus } from 'lucide-react'
import { api } from '../api'
import type { CoverCandidate, GameItem } from '../types'
import { message } from '../utils'
import { Empty, Spinner } from './Controls'
import { MetadataImage, MetadataOverlay, sourceName } from './MetadataControls'

interface Props {
  game: GameItem
  coverVersion?: number
  close: () => void
  busy: boolean
  apply: (request: () => Promise<GameItem | undefined>) => void
}

export function CoverPickerModal({ game, coverVersion, close, busy, apply }: Props) {
  const [covers, setCovers] = useState<CoverCandidate[]>()
  const [error, setError] = useState('')
  useEffect(() => {
    let active = true
    api.covers(game.id).then(res => { if (active) setCovers(res.covers) })
      .catch(err => { if (active) setError(message(err)) })
    return () => { active = false }
  }, [game.id])

  async function pickLocal() {
    const picked = await api.file('选择封面图片', '图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|所有文件 (*.*)|*.*')
    if (picked) return api.patch(game.id, { coverPath: picked })
  }

  return <MetadataOverlay title="更换封面" close={close} busy={busy}>
    <div className="flex items-center justify-between gap-2">
      <p className="caption">选择后将锁定封面，自动刮削时保留。</p>
      <button autoFocus className="btn primary" disabled={busy} onClick={() => apply(pickLocal)}>
        {busy ? <Spinner /> : <ImagePlus size={16} />}从本地选择图片
      </button>
    </div>
    <div className="min-h-0 flex-1 overflow-y-auto">
      {error ? <Empty>{error}</Empty> : !covers ? <Empty><Spinner />正在查找封面…</Empty> : !covers.length ?
        <Empty>暂无候选封面，可从本地选择图片或先修正条目。</Empty> :
        <div className="grid grid-cols-[repeat(auto-fill,minmax(145px,1fr))] gap-3 p-1">
          {covers.map(c => <button key={c.url} disabled={busy || c.isCurrent} title={c.relTitle || game.title}
            onClick={() => apply(() => api.setCoverFromUrl(game.id, c.url))}
            className={'overflow-hidden rounded-xl border bg-surface-850 text-left transition ' +
              (c.isCurrent ? 'border-accent ring-1 ring-accent disabled:cursor-default disabled:opacity-100' : 'border-white/10 hover:border-violet-300')}>
            <div className="relative aspect-[3/4]">
              <MetadataImage url={c.url} initial={c.relTitle || game.title}
                localIcon={c.url === api.icon(game.id) ? api.icon(game.id, coverVersion) : undefined} />
              <span className="badge glass absolute left-2 top-2 text-white">{sourceName(c.source)}</span>
              {c.isCurrent && <span className="badge absolute bottom-2 left-2 bg-accent text-white"><Check size={12} />当前封面</span>}
            </div>
            <div className="p-2.5">
              <p className="truncate text-[13px] font-medium">{c.relTitle || game.title}</p>
              <p className="caption min-h-5 text-[11px] tabular-nums">{[c.released, c.width && c.height && c.width + ' × ' + c.height].filter(Boolean).join(' · ')}</p>
            </div>
          </button>)}
        </div>}
    </div>
  </MetadataOverlay>
}
