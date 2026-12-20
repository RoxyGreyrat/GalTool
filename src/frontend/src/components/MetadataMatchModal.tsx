import { useState } from 'react'
import { Search, Star } from 'lucide-react'
import { api } from '../api'
import type { GameItem, ScrapeGameResponse, SearchResponse } from '../types'
import { message } from '../utils'
import { Empty, Spinner } from './Controls'
import { MetadataImage, MetadataOverlay, sourceName } from './MetadataControls'

const filters = { all: '全部', vndb: 'VNDB', bangumi: 'Bangumi', ymgal: '月幕 YMGal', cngal: 'CnGal' }

interface Props {
  game: GameItem
  close: () => void
  busy: boolean
  apply: (request: () => Promise<ScrapeGameResponse>) => void
}

export function MetadataMatchModal({ game, close, busy, apply }: Props) {
  const [query, setQuery] = useState(game.originalTitle || game.title)
  const [source, setSource] = useState('all')
  const [result, setResult] = useState<SearchResponse>()
  const [error, setError] = useState('')
  const [searching, setSearching] = useState(false)
  const locked = searching || busy

  async function search() {
    if (!query.trim() || locked) return
    setSearching(true)
    setError('')
    setResult(undefined)
    try { setResult(await api.searchMetadata(query.trim(), source)) }
    catch (err) { setError(message(err)) }
    finally { setSearching(false) }
  }

  return <MetadataOverlay title="修正条目 / 多源搜索" busy={busy} close={close}>
    <form className="flex gap-2" onSubmit={e => { e.preventDefault(); void search() }}>
      <input autoFocus type="search" className="field" aria-label="搜索条目" placeholder="输入游戏名称、编号或链接"
        value={query} disabled={locked} onChange={e => { setQuery(e.target.value); setResult(undefined); setError('') }} />
      <button className="btn primary" disabled={locked || !query.trim()}>{searching ? <Spinner /> : <Search size={15} />}搜索</button>
    </form>
    <p className="caption rounded-lg bg-accent-soft px-3 py-1.5 text-violet-200">
      支持关键词，或直接粘贴 v1377 / r135342 / bgm.tv/subject/... / ymgal / cngal 链接
    </p>
    <div className="segments flex-wrap self-start">
      {Object.entries(filters).map(([key, label]) => <button key={key} className="pill" aria-pressed={source === key}
        disabled={locked} onClick={() => { setSource(key); setResult(undefined); setError('') }}>{label}</button>)}
    </div>
    <div className="min-h-0 flex-1 space-y-2 overflow-y-auto pr-1">
      {searching ? <Empty><Spinner />正在搜索条目…</Empty> : error ? <Empty>{error}</Empty> : !result ?
        <Empty><Search />搜索后选择匹配的作品，后续刮削将优先使用该条目。</Empty> : <>
        <div className="caption flex flex-wrap items-center gap-2">
          {result.candidates.length} 个结果
          {result.byId && <span className="badge text-emerald-300">ID / 链接直查</span>}
          {result.proxyFallback && <span className="badge text-amber-200">代理失败，已回退直连</span>}
          {result.results.map(group => group.error && <span key={group.source} className="text-amber-200">
            {sourceName(group.source)} · {group.error}
          </span>)}
        </div>
        {!result.candidates.length && <Empty>没有匹配的作品，请更换关键词或数据源。</Empty>}
        {result.candidates.map(c => <article key={c.source + '-' + c.id} className="panel flex items-center gap-4 rounded-xl p-3">
          <div className="h-24 w-[72px] shrink-0 overflow-hidden rounded-lg"><MetadataImage url={c.coverUrl} initial={c.title} /></div>
          <div className="min-w-0 flex-1 space-y-1">
            <div className="flex items-center gap-2">
              <span className="badge bg-accent-soft text-violet-200">{sourceName(c.source)}</span>
              <span className="badge select-text">{c.id}</span>
              {c.rating != null && <span className="flex items-center gap-1 text-xs text-amber-200">
                <Star size={12} fill="currentColor" />{(c.rating > 10 ? c.rating / 10 : c.rating).toFixed(1)}
              </span>}
            </div>
            <h3 className="truncate font-semibold" title={c.title}>{c.title}</h3>
            {c.originalTitle && <p className="truncate text-xs text-slate-300" title={c.originalTitle}>{c.originalTitle}</p>}
            <p className="caption truncate">{[c.developers.join(' / '), c.released].filter(Boolean).join(' · ')}</p>
          </div>
          <button className="btn" disabled={busy} onClick={() => apply(() => api.matchGame(game.id, c.source, c.id))}>选择并应用</button>
        </article>)}
      </>}
    </div>
    <p className="caption flex items-center gap-2">{busy && <Spinner />}手动匹配会更新已锁定的名称、开发商和封面。</p>
  </MetadataOverlay>
}
