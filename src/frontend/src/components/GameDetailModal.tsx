import { useContext, useEffect, useRef, useState } from 'react'
import { Boxes, Clock3, ChevronRight, Fingerprint, FolderOpen, LockKeyhole, LockKeyholeOpen, Pin, Play, Save, Search, Sparkles, Star, Trash2, X } from 'lucide-react'
import type { GameItem, LaunchMode, ScrapeGameResponse } from '../types'
import { api } from '../api'
import { playtime } from '../utils'
import { BannerArtwork } from './GameCard'
import { EngineBadge, PathField, Select, Spinner, StatusPills } from './Controls'
import { ToastHost, useTask, useToast } from './Toast'
import { CharacterGrid, type UpdateCharacters } from './CharacterGrid'
import { MetadataMatchModal } from './MetadataMatchModal'
import { CoverPickerModal } from './CoverPickerModal'
import { sourceName } from './MetadataControls'

const tabs = ['概览与笔记', '角色与声优', '启动与联动', '存档与封包']
const confidence = { high: '高', medium: '中', low: '低' }

function draftOf(game: GameItem) {
  const { title, playStatus, rating, notes, exePath, launchMode, launchArgs, runMagpie, runTranslator } = game
  return { title, playStatus, rating, notes, exePath, launchMode, launchArgs, runMagpie, runTranslator,
    originalTitle: game.originalTitle ?? '', developer: game.developer ?? '', releaseDate: game.releaseDate ?? '',
    description: game.description ?? '', titleLocked: game.titleLocked, developerLocked: game.developerLocked,
    tags: game.tags.join(', '), customSavePath: game.customSavePath ?? '' }
}

function LockButton({ label, locked, toggle }: { label: string, locked: boolean, toggle: () => void }) {
  const Icon = locked ? LockKeyhole : LockKeyholeOpen
  return <button className="icon-btn absolute bottom-px right-1 aria-pressed:text-violet-300"
    aria-label={'锁定' + label} aria-pressed={locked} title={locked ? '已锁定，自动刮削时保留' : '点击锁定，防止自动刮削覆盖'}
    onClick={toggle}><Icon size={14} /></button>
}

interface Props {
  game: GameItem
  coverVersion?: number
  close: () => void
  unpack: () => void
  launching: boolean
  launch: (game: GameItem) => void
  update: (item: GameItem, bumpCover?: boolean) => void
  updateCharacters: UpdateCharacters
  remove: () => void
}

export function GameDetailModal({ game, coverVersion, close, unpack, launching, launch, update, updateCharacters, remove }: Props) {
  const dialog = useRef<HTMLDialogElement>(null)
  const fieldsRef = useRef<HTMLFieldSetElement>(null)
  const setToastHost = useContext(ToastHost)
  const toast = useToast()
  const { busy, run } = useTask()
  const [tab, select] = useState(0)
  const [overlay, show] = useState<'cover' | 'match' | null>(null)
  const [scraping, setScraping] = useState(false)
  const [confirm, ask] = useState<'delete' | 'close' | 'unpack' | null>(null)
  // Only locally edited fields override live updates from the library or a scrape.
  const base = draftOf(game)
  const [edits, edit] = useState<Partial<typeof base>>({})
  const draft = { ...base, ...edits }
  const dirty = Object.keys(edits).length > 0
  function change(patch: Partial<typeof base>) {
    edit(prev => {
      const next = { ...prev, ...patch }
      for (const key of Object.keys(next) as (keyof typeof base)[]) {
        if (next[key] === base[key]) delete next[key]
      }
      return next
    })
  }
  const exes = [...new Set([draft.exePath, game.exePath, ...game.candidateExes].filter(Boolean))]
  const deleting = confirm === 'delete'

  useEffect(() => {
    const element = dialog.current!
    element.showModal()
    setToastHost(element)
    return () => { element.close(); setToastHost(null) }
  }, [setToastHost])

  useEffect(() => { fieldsRef.current?.scrollTo(0, 0) }, [tab])

  function leave(action: 'close' | 'unpack') {
    if (busy) return
    if (overlay) show(null)
    else if (dirty) ask(action)
    else if (action === 'close') close()
    else unpack()
  }
  function save() {
    if (!draft.title.trim()) {
      select(0)
      toast('请输入游戏名称', 'warning')
      return
    }
    void run(async () => {
      const { tags, customSavePath, ...fields } = edits
      const item = await api.patch(game.id, {
        ...fields,
        title: fields.title?.trim(),
        titleLocked: fields.title !== undefined ? draft.titleLocked : fields.titleLocked,
        developerLocked: fields.developer !== undefined ? draft.developerLocked : fields.developerLocked,
        customSavePath: customSavePath === undefined ? undefined : customSavePath.trim() || null,
        tags: tags === undefined ? undefined : [...new Set(tags.split(/[,，]/).map(s => s.trim()).filter(Boolean))],
      })
      update(item)
      edit({})
      toast('游戏信息已保存')
    })
  }

  function scrape(request: () => Promise<ScrapeGameResponse>) {
    void run(async () => {
      setScraping(true)
      try {
        const result = await request()
        if (!result.game) throw new Error(result.error || '未收到游戏信息')
        update(result.game, true)
        show(null)
        const summary = overlay === 'match' ? '已绑定条目' : '刮削完成'
        const warning = [result.warning, result.proxyFallback && '代理失败，已回退直连'].filter(Boolean).join(' · ')
        toast([summary, result.source && sourceName(result.source), warning].filter(Boolean).join(' · '), warning ? 'warning' : 'success')
      } finally { setScraping(false) }
    })
  }

  function applyCover(request: () => Promise<GameItem | undefined>) {
    void run(async () => {
      const item = await request()
      if (!item) return
      update(item, true)
      show(null)
      toast('封面已更新')
    })
  }

  function confirmAction() {
    if (!deleting) return confirm === 'close' ? close() : unpack()
    void run(async () => {
      await api.remove(game.id)
      remove()
      toast('已从游戏库移除《' + game.title + '》')
    })
  }

  const subtitle = [game.developer || game.peCompanyName, game.releaseDate, game.originalTitle || game.peProductName || game.peFileDescription].filter(Boolean).join(' · ')
  return <dialog ref={dialog} aria-label="游戏详情" className="detail enter"
    onCancel={e => { e.preventDefault(); confirm ? ask(null) : leave('close') }}
    onClick={e => { if (e.target === dialog.current && !confirm) leave('close') }}>
    <div className="flex h-full flex-col" {...(confirm || overlay ? { inert: '' } : {})}>
      <header className="cinema flex min-h-[166px] shrink-0 items-center gap-5 px-6 py-4">
        <BannerArtwork game={game} coverVersion={coverVersion} pickCover={() => { if (!busy) show('cover') }} />
        <div className="min-w-0 flex-1 pr-8">
          <div className="flex flex-wrap items-center gap-1.5">
            <EngineBadge engine={game.engine} />
            <span className="badge shrink-0"><Clock3 size={12} />{playtime(game.playtimeSeconds)}</span>
            <span className="badge shrink-0">启动 {game.launchCount} 次</span>
            {([['VNDB', game.vndbRating, game.vndbVotes], ['BGM', game.bangumiRating, game.bangumiVotes]] as const)
              .map(([name, rating, votes]) => rating != null && <span key={name} className="badge bg-amber-300/10 text-amber-200"
                title={votes != null ? votes + ' 人评分' : undefined}><Star size={11} fill="currentColor" />{name} {rating.toFixed(1)}</span>)}
            {game.manualMatchSource && <span className="badge bg-accent-soft text-violet-200">
              <Pin size={12} />已绑定 {sourceName(game.manualMatchSource)} · {game.manualMatchId}
            </span>}
          </div>
          <h2 className="mt-1 truncate text-[22px] font-semibold" title={game.title}>{game.title}</h2>
          <p className="select-text truncate text-xs text-slate-300" title={subtitle || game.folderPath}>{subtitle || game.folderPath}</p>
          <div className="mt-3 flex flex-wrap gap-2">
            <button className="btn primary" disabled={game.isRunning || launching || busy} onClick={() => launch(game)}>
              {launching ? <Spinner /> : <Play size={14} fill="currentColor" />}
              {game.isRunning ? '运行中' : launching ? '启动中…' : '启动游戏'}
            </button>
            <button className="btn" disabled={busy} onClick={() => scrape(() => api.scrapeGame(game.id, true))}>
              {scraping ? <Spinner /> : <Sparkles size={15} />}{scraping ? '刮削中…' : '自动刮削'}
            </button>
            <button className="btn" disabled={busy} onClick={() => show('match')}><Search size={15} />修正条目</button>
            <button className="btn" disabled={busy} title={game.folderPath}
              onClick={() => run(async () => { await api.open(game.id) })}><FolderOpen size={15} />打开目录</button>
            <button className="btn" onClick={() => leave('unpack')}><Boxes size={15} />前往解包中心</button>
          </div>
        </div>
        <button className="icon-btn glass absolute right-4 top-4 text-white" aria-label="关闭详情" onClick={() => leave('close')}><X size={18} /></button>
      </header>
      <div className="view">
        <div className="segments mx-6 mt-5 bg-surface-950">
          {tabs.map((label, i) => <button className="tab" key={label} aria-pressed={tab === i} onClick={() => select(i)}>{label}</button>)}
        </div>
        <fieldset ref={fieldsRef} disabled={busy} className="enter min-h-0 min-w-0 flex-1 space-y-5 overflow-y-auto p-6 text-[13px]">
          {tab === 0 && <>
            <div className="grid grid-cols-2 gap-4">
              <div className="relative">
                <label>游戏名称<input className="field mt-2 pr-10" value={draft.title} onChange={e => change({ title: e.target.value })} /></label>
                <LockButton label="游戏名称" locked={draft.titleLocked} toggle={() => change({ titleLocked: !draft.titleLocked })} />
              </div>
              <label>原名 / 外文名<input className="field mt-2" value={draft.originalTitle} onChange={e => change({ originalTitle: e.target.value })} /></label>
              <div className="relative">
                <label>开发商 / 社团<input className="field mt-2 pr-10" value={draft.developer} onChange={e => change({ developer: e.target.value })} /></label>
                <LockButton label="开发商" locked={draft.developerLocked} toggle={() => change({ developerLocked: !draft.developerLocked })} />
              </div>
              <label>发售日期<input className="field mt-2" placeholder="YYYY-MM-DD" value={draft.releaseDate} onChange={e => change({ releaseDate: e.target.value })} /></label>
            </div>
            <div className="flex select-text flex-wrap items-center gap-2 empty:hidden">
              {game.metadataSource && <span className="caption" title={game.sourceUrl ?? undefined}>来源 {sourceName(game.metadataSource)}</span>}
              {Object.entries({ VNDB: game.vndbId, Bangumi: game.bangumiId, YMGal: game.ymgalId, CnGal: game.cngalId })
                .map(([name, id]) => id && <span key={name} className="badge">{name}: {id}</span>)}
            </div>
            <div className="grid grid-cols-[1.2fr_1fr] gap-6"><div className="space-y-2"><p>游玩状态</p><StatusPills value={draft.playStatus} change={playStatus => change({ playStatus })} /></div>
            <label>个人评分 <span className="ml-2 font-semibold text-violet-300">{draft.rating} / 10</span>
              <input className="mt-3 block w-full cursor-pointer accent-accent" type="range" min={0} max={10} step={1}
                value={draft.rating} onChange={e => change({ rating: e.target.valueAsNumber })} /></label></div>
            <label>标签<input className="field mt-2" placeholder="用逗号分隔多个标签" value={draft.tags} onChange={e => change({ tags: e.target.value })} /></label>
            <label>作品简介<textarea className="field mt-2 min-h-32 resize-y py-3 leading-6" value={draft.description}
              placeholder="填写简介或通过刮削获取…" onChange={e => change({ description: e.target.value })} /></label>
            <label>游玩笔记<textarea className="field mt-2 min-h-36 resize-y py-3" value={draft.notes}
              placeholder="记录攻略进度、喜欢的台词或下一条路线…" onChange={e => change({ notes: e.target.value })} /></label>
          </>}
          <CharacterGrid key={[game.manualMatchSource, game.manualMatchId, game.vndbId, game.bangumiId, game.ymgalId, game.cngalId].join('/')}
            game={game} active={tab === 1} update={updateCharacters} />
          {tab === 2 && <>
            <PathField file label="主程序" value={draft.exePath} change={exePath => change({ exePath })}>
              <div className="min-w-0 flex-1"><Select aria-label="主程序" title={draft.exePath} value={draft.exePath}
                onChange={e => change({ exePath: e.target.value })}>
                {!draft.exePath && <option value="">选择可执行文件</option>}
                {exes.map(path => <option key={path}>{path}</option>)}
              </Select></div>
            </PathField>
            <div className="space-y-2"><p>启动方式</p>
              <Select aria-label="启动方式" value={draft.launchMode} onChange={e => change({ launchMode: e.target.value as LaunchMode })}>
                <option value="direct">直接启动</option>
                <option value="locale_remulator">Locale Remulator 转区</option>
                <option value="locale_emulator">Locale Emulator 转区</option>
              </Select>
            </div>
            <label>启动参数<input className="field mt-2" placeholder="可选" value={draft.launchArgs} onChange={e => change({ launchArgs: e.target.value })} /></label>
            {(['runMagpie', 'runTranslator'] as const).map(key =>
              <label key={key} className="flex cursor-pointer items-center justify-between">
                {key === 'runMagpie' ? '联动 Magpie' : '联动翻译工具'}
                <input type="checkbox" role="switch" className="toggle" checked={draft[key]} onChange={e => change({ [key]: e.target.checked })} />
              </label>)}
            <p className="caption">请先在设置中配置对应工具路径。启动游戏将使用已保存的配置。</p>
          </>}
          {tab === 3 && <>
            <section className="panel space-y-2 break-all text-xs leading-5">
              <h3 className="flex items-center gap-2 font-semibold"><Fingerprint size={15} />引擎指纹
                <EngineBadge engine={game.engine} /><span className="muted">置信度 {confidence[game.engineConfidence]}</span>
              </h3>
              <ul className="muted list-inside list-disc">{game.engineEvidence.map((s, i) => <li key={i}>{s}</li>)}</ul>
              <p>{game.unpackerHint || '暂无解包建议'}</p>
            </section>
            <div className="space-y-2"><p>推测的存档目录</p>
              {game.guessedSavePaths.length ? game.guessedSavePaths.map(path => <div className="path" key={path}>{path}</div>)
                : <p className="muted">暂未识别到存档目录</p>}
            </div>
            <PathField label="自定义存档目录" value={draft.customSavePath} change={customSavePath => change({ customSavePath })} />
            <div className="space-y-2"><p>游戏目录</p><div className="path">{game.folderPath}</div></div>
            <button className="btn" onClick={() => leave('unpack')}><Boxes size={16} />检测到 {game.archiveFiles.length} 个封包文件<ChevronRight size={16} /></button>
          </>}
        </fieldset>
        <footer className="flex items-center justify-between border-t border-white/[.08] px-6 py-4">
          <button className="flex items-center gap-2 text-[13px] text-rose-300 hover:text-rose-200" disabled={busy}
            onClick={() => ask('delete')}><Trash2 size={15} />从游戏库移除</button>
          <button className="btn primary" disabled={busy || !dirty} onClick={save}><Save size={16} />保存更改</button>
        </footer>
      </div>
    </div>
    {overlay === 'match' && <MetadataMatchModal game={game} busy={busy} close={() => show(null)} apply={scrape} />}
    {overlay === 'cover' && <CoverPickerModal game={game} coverVersion={coverVersion} busy={busy} close={() => show(null)} apply={applyCover} />}
    {confirm && <div className="absolute inset-0 grid place-items-center bg-black/60 backdrop-blur-sm">
      <div className="panel max-h-full w-96 overflow-y-auto break-all p-6" role="alertdialog">
        <h2 className="text-lg font-semibold">{deleting ? '从游戏库移除？' : '放弃未保存的修改？'}</h2>
        <p className="muted my-4 break-words">{deleting ? '将移除《' + game.title + '》的游戏库记录。' : '离开后，本次编辑的内容将丢失。'}</p>
        <div className="flex justify-end gap-2">
          <button autoFocus className="btn" disabled={busy} onClick={() => ask(null)}>取消</button>
          <button className="btn bg-rose-600 hover:bg-rose-500" disabled={busy} onClick={confirmAction}>{deleting ? '确认移除' : '放弃修改'}</button>
        </div>
      </div>
    </div>}
  </dialog>
}
