import { useMemo, useState } from 'react'
import { ArrowDownWideNarrow, FolderPlus, LayoutGrid, List, Plus, ScanLine, SearchX, SlidersHorizontal, Sparkles, X } from 'lucide-react'
import type { BatchScrapeStatus, GameItem, PlayStatus } from '../types'
import { Empty, SearchBox, Select, Spinner, StatusPills } from './Controls'
import { GameCard, Spotlight } from './GameCard'
import { Twilight } from './Twilight'

interface Props {
  games: GameItem[]
  batch: {
    status?: BatchScrapeStatus
    stopping: boolean
    busy: boolean
    start: () => void
    cancel: () => void
    dismiss: () => void
  }
  coverVersions: Record<string, number>
  loading: boolean
  failed: boolean
  busy: boolean
  scanning: boolean
  scan: () => void
  add: (root: boolean, reset: () => void) => void
  unpackGame: (id: string) => void
  open: (id: string) => void
  launching: string[]
  launch: (game: GameItem) => void
}

const date = (value?: string | null) => value ? Date.parse(value) || 0 : 0
const sorts = {
  '最近游玩': (a, b) => date(b.lastPlayedAt) - date(a.lastPlayedAt),
  '名称 A-Z': (a, b) => a.title.localeCompare(b.title, 'zh-CN', { numeric: true, sensitivity: 'base' }),
  '游玩时长': (a, b) => b.playtimeSeconds - a.playtimeSeconds,
  '评分最高': (a, b) => b.rating - a.rating,
  '发售日期': (a, b) => date(b.releaseDate) - date(a.releaseDate),
  '最近添加': (a, b) => date(b.addedAt) - date(a.addedAt),
} satisfies Record<string, (a: GameItem, b: GameItem) => number>

export function LibraryView({ games, batch, coverVersions, loading, failed, busy, scanning, scan, add, open, unpackGame, launching, launch }: Props) {
  const progress = batch.status
  const [missing, setMissing] = useState(false)
  const [query, search] = useState('')
  const [engine, filter] = useState('')
  const [status, change] = useState<PlayStatus | ''>('')
  const [list, setList] = useState(false)
  const engines = [...new Set(games.map(g => g.engine))].sort()
  const [sort, order] = useState<keyof typeof sorts>('最近游玩')
  const recent = games.reduce<GameItem | undefined>((prev, g) =>
    !prev || date(g.lastPlayedAt) > date(prev.lastPlayedAt) ? g : prev, undefined)
  const { visible, counts } = useMemo(() => {
    const term = query.trim().toLowerCase()
    const counts = { all: 0, unplayed: 0, playing: 0, finished: 0, shelved: 0 }
    const matches = games.filter(g => (!engine || engine === g.engine) &&
      (!missing || (!g.metadataSource && !g.vndbId && !g.bangumiId && !g.ymgalId && !g.cngalId)) &&
      (!term || [g.title, g.originalTitle, g.developer, g.vndbId, g.bangumiId, g.ymgalId, g.cngalId, g.engine, ...g.tags]
        .some(s => s?.toLowerCase().includes(term))))
    counts.all = matches.length
    for (const game of matches) counts[game.playStatus]++
    return { visible: matches.filter(g => !status || status === g.playStatus).sort(sorts[sort]), counts }
  }, [games, engine, query, status, sort, missing])
  const actions = (game: GameItem) => ({
    game, coverVersion: coverVersions[game.id], open: () => open(game.id),
    launch: () => launch(game), launching: launching.includes(game.id), unpackGame: () => unpackGame(game.id),
  })
  function reset() { search(''); filter(''); change(''); setMissing(false) }
  const single = <button className="btn" disabled={busy} onClick={() => add(false, reset)}>
    <Plus size={17} />添加游戏</button>
  return <>
    <header className="toolbar">
      <h1>游戏库</h1>
      <span className="badge mr-auto">{games.length} 款游戏</span>
      <div className="w-[28%] min-w-36 max-w-80"><SearchBox placeholder="搜索游戏、开发商、ID…" value={query} change={search} /></div>
      {single}
      {!!games.length && <button className="icon-btn -ml-2" disabled={busy} title="添加游戏库目录" aria-label="添加游戏库目录"
        onClick={() => add(true, reset)}><FolderPlus size={16} /></button>}
      <button className="btn" disabled={busy || !games.length || batch.busy || progress?.running} onClick={batch.start}
        title="补全缺少条目、简介或封面的游戏"><Sparkles size={15} className="text-violet-300" />批量刮削</button>
      <button className="btn primary" disabled={busy} onClick={scan}>
        {scanning ? <Spinner /> : <ScanLine size={16} />}{scanning ? '扫描中…' : '扫描库'}
      </button>
    </header>
    {progress && <div className="gutter enter flex shrink-0 items-center gap-4 border-b border-accent/15 bg-accent/5 py-2 text-xs tabular-nums">
      <div className="flex min-w-0 flex-1 items-center gap-2" role="status">
        <Sparkles size={15} className="text-violet-300" />
        <span className="truncate">{progress.running ? batch.stopping ? '正在停止…' : progress.currentGameTitle || '准备刮削…'
          : progress.completed < progress.total ? '批量刮削已停止' : '批量刮削完成'}</span>
      </div>
      <div className="h-1.5 w-1/4 overflow-hidden rounded-full bg-white/10" role="progressbar" aria-label="刮削进度"
        aria-valuenow={progress.completed} aria-valuemax={progress.total}>
        <div className="h-full rounded-full bg-accent transition-all" style={{ width: progress.completed / Math.max(1, progress.total) * 100 + '%' }} />
      </div>
      <span>{progress.completed} / {progress.total}</span>
      <span className="muted" title={progress.errors.join('\n')}>成功 <b className="text-emerald-300">{progress.succeeded}</b> · 失败 <b className={progress.failed ? 'text-rose-300' : ''}>{progress.failed}</b></span>
      {progress.running ? <button className="btn h-7 text-xs" disabled={batch.busy || batch.stopping} onClick={batch.cancel}>停止</button>
        : <button className="icon-btn size-7" onClick={batch.dismiss} aria-label="关闭刮削进度"><X size={15} /></button>}
    </div>}
    <div className="filters gutter flex flex-wrap items-center justify-between gap-2 py-4">
      <StatusPills counts={counts} value={status} change={change} all={() => change('')} />
      <div className="flex items-center gap-2">
        <button className="pill" aria-pressed={missing} onClick={() => setMissing(!missing)}>未刮削</button>
        <div className="relative">
          <SlidersHorizontal size={14} className="muted pointer-events-none absolute left-3 top-2.5 z-10" />
          <Select aria-label="按引擎筛选" className="h-[34px] max-w-36 pl-9 text-[13px]" value={engine} onChange={e => filter(e.target.value)}>
            <option value="">全部引擎</option>
            {engines.map(s => <option key={s}>{s}</option>)}
          </Select>
        </div>
        <div className="relative">
          <ArrowDownWideNarrow size={15} className="muted pointer-events-none absolute left-3 top-2.5 z-10" />
          <Select aria-label="排序方式" className="pl-9" value={sort} onChange={e => order(e.target.value as keyof typeof sorts)}>
            {Object.keys(sorts).map(name => <option key={name}>{name}</option>)}
          </Select>
        </div>
        <div className="segments">
          {[LayoutGrid, List].map((Icon, i) => <button className="view-mode" key={i}
            title={i ? '列表视图' : '网格视图'} aria-pressed={list === !!i} onClick={() => setList(!!i)}><Icon size={16} /></button>)}
        </div>
      </div>
    </div>
    <section className="gutter min-h-0 flex-1 overflow-y-auto pb-8 pt-1">
      {loading ? <Empty><Spinner />正在加载游戏库…</Empty> : failed ? null : !games.length ?
        <div className="welcome enter relative flex min-h-[350px] items-center overflow-hidden rounded-2xl border border-white/10 bg-[#171932]">
          <Twilight />
          <div className="relative px-[5%] py-12">
            <div className="mb-6 flex h-12 w-12 items-center justify-center rounded-2xl border border-violet-300/20 bg-accent-soft text-violet-300">
              <FolderPlus size={24} />
            </div>
            <h2 className="text-[28px] font-semibold tracking-wide">开启你的游戏库</h2>
            <p className="mb-7 mt-3 leading-6 text-slate-300">添加游戏所在的文件夹，自动识别游戏与引擎。</p>
            <div className="flex flex-wrap gap-3">
              <button className="btn primary" disabled={busy} onClick={() => add(true, reset)}>
                <FolderPlus size={17} />添加游戏库目录
              </button>
              {single}
            </div>
          </div>
        </div> : visible.length ? <>
        {recent && !missing && !engine && !status && !query.trim() && <Spotlight {...actions(recent)} />}
        <div className={list ? 'grid gap-2' : 'grid grid-cols-[repeat(auto-fill,minmax(166px,1fr))] gap-4 2xl:grid-cols-[repeat(auto-fill,minmax(186px,1fr))]'}>
          {visible.map(game => <GameCard key={game.id} list={list} {...actions(game)} />)}
        </div>
      </> : <Empty><SearchX size={30} />没有符合筛选条件的游戏<button className="btn" onClick={reset}>清空筛选</button></Empty>}
    </section>
  </>
}
