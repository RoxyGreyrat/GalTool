import { useEffect, useRef, useState } from 'react'
import { Check, RefreshCw, UsersRound, X } from 'lucide-react'
import { api } from '../api'
import type { CharacterEntry, GameItem } from '../types'
import { Empty, Spinner } from './Controls'
import { MetadataImage } from './MetadataControls'
import { useTask, useToast } from './Toast'

export type UpdateCharacters = (game: GameItem, characters: CharacterEntry[], manual?: { name: string, cv: string }) => void

interface Props {
  game: GameItem
  active: boolean
  update: UpdateCharacters
}

export function CharacterGrid({ game, active, update }: Props) {
  const toast = useToast()
  const { busy, run } = useTask()
  const [editing, edit] = useState<number>()
  const [value, setValue] = useState('')
  const [incomplete, setIncomplete] = useState(false)
  const requested = useRef(false)

  function load(force: boolean) {
    requested.current = true
    edit(undefined)
    void run(async () => {
      const result = await api.characters(game.id, force)
      update(game, result.characters)
      setIncomplete(result.incomplete)
      if (force && !result.incomplete) toast('角色表已刷新')
    })
  }

  useEffect(() => {
    if (active && !requested.current && !game.characters.length && (game.vndbId || game.bangumiId || game.title)) load(false)
  }, [active, game])

  function save(name: string) {
    void run(async () => {
      const cv = value.trim()
      const result = await api.setManualCv(game.id, name, cv)
      update(game, result.characters, { name, cv })
      edit(undefined)
      toast(cv ? '声优已更新' : '已清除手动声优')
    })
  }

  if (!active) return null
  return <>
    <div className="flex flex-wrap items-center gap-3">
      <h3 className="section-title"><UsersRound />{game.characters.length} 位角色</h3>
      <span className="caption mr-auto">点击声优可手动修改（重刮不覆盖）</span>
      <button className="btn" disabled={busy} onClick={() => load(true)}>
        {busy && editing == null ? <Spinner /> : <RefreshCw size={14} />}刷新角色表
      </button>
    </div>
    {incomplete && <p className="caption text-amber-200">部分来源未返回完整信息，可稍后刷新角色表。</p>}
    {!game.characters.length ? <Empty>{busy ? <><Spinner />正在获取角色表…</> : '暂无角色信息，可刷新角色表或修正条目。'}</Empty> :
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-3">
        {game.characters.map((ch, index) => <article key={ch.name + index} className="overflow-hidden rounded-xl border border-white/[.07] bg-surface-850">
          <div className="relative aspect-[5/4]">
            <MetadataImage url={ch.imageUrl} initial={ch.name} />
            {ch.role && <span className="badge glass absolute bottom-2 left-2 text-white">{ch.role}</span>}
          </div>
          <div className="p-3">
            <h4 className="truncate font-semibold" title={[ch.name, ...ch.aliases].join(' / ')}>{ch.name}</h4>
            {editing === index ? <form className="mt-1 flex items-center gap-1" onSubmit={e => { e.preventDefault(); save(ch.name) }}>
              <input autoFocus className="field h-8 px-2" aria-label={ch.name + '的声优'} disabled={busy}
                placeholder="留空清除" value={value} onChange={e => setValue(e.target.value)}
                onKeyDown={e => { if (e.key === 'Escape' && !e.nativeEvent.isComposing) { e.preventDefault(); edit(undefined) } }} />
              <button className="icon-btn text-violet-300" disabled={busy} aria-label="保存声优">{busy ? <Spinner /> : <Check size={16} />}</button>
              <button type="button" className="icon-btn" disabled={busy} aria-label="取消编辑" onClick={() => edit(undefined)}><X size={15} /></button>
            </form> : <button className="mt-1 flex h-8 w-full items-center gap-2 text-xs text-violet-300 hover:text-violet-100"
              disabled={busy} title={ch.cv || '点击填写 CV'} onClick={() => { edit(index); setValue(ch.cv ?? '') }}>
              <span className="truncate">{ch.cv ? 'CV: ' + ch.cv : '点击填写 CV'}</span>
              {ch.cvSource === 'manual' && <span className="badge shrink-0 bg-accent-soft text-[10px] text-violet-200">手动</span>}
            </button>}
          </div>
        </article>)}
      </div>}
  </>
}
