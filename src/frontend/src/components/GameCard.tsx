import { useState } from 'react'
import { Boxes, Clock3, ImagePlus, Play, Star, History, ChevronRight } from 'lucide-react'
import type { GameItem } from '../types'
import { api } from '../api'
import { engineHue, playtime, statusColors, statuses } from '../utils'
import { Twilight } from './Twilight'
import { EngineBadge, Spinner } from './Controls'

export function Artwork({ game, coverVersion }: { game: GameItem, coverVersion?: number }) {
  const [failed, setFailed] = useState<string[]>([])
  const cover = game.coverPath && /^(?:https?:\/\/|data:image\/|\/(?!\/))/i.test(game.coverPath) ? game.coverPath : ''
  // Batch scrapes may publish new bytes at the same local cover path.
  const updated = game.coverPath && game.metadataUpdatedAt ? Date.parse(game.metadataUpdatedAt) : 0
  const icon = api.icon(game.id, Math.max(coverVersion || 0, updated || 0))
  const src = (coverVersion ? [icon, cover] : [cover, icon]).find(url => url && !failed.includes(url))
  const hue = engineHue(game.engine)
  const shift = Array.from(game.id).reduce((n, c) => n + c.charCodeAt(0), 0) % 90
  return <div aria-hidden className="artwork absolute inset-0 grid place-items-center overflow-hidden"
    style={{ background: `radial-gradient(ellipse at 70% 35%, hsl(${hue + shift} 74% 72% / .75), transparent 65%),
      linear-gradient(155deg, hsl(${hue} 49% 25%), hsl(${hue} 55% 49%) 55%, #171932)` }}>
    <svg className="absolute h-full w-full" viewBox="0 0 180 240" preserveAspectRatio="xMidYMid slice" fill="#090c26">
      <circle cx="90" cy="118" r="71" fill="none" stroke="white" strokeOpacity=".2" strokeWidth=".6" />
      <path opacity=".18" d="M0 143 22 151 43 144 88 178 143 148 159 151 180 133V240H0Z" />
      <path opacity=".35" d="M0 179 21 163 62 191 90 192 139 179 163 162 180 167V240H0Z" />
      <path opacity=".5" d="M0 169 58 198 83 210 124 201 180 177V240H0Z" />
      <path fill="#fff" opacity=".8" d="m133 48 1 5 4 1-4 1-1 5-1-5-4-1 4-1zm-90 77 1 3 3 1-3 1-1 3-1-3-3-1 3-1z" />
    </svg>
    {src ? <img key={src} src={src} alt="" loading="lazy" draggable={false}
      className={src === cover || game.coverPath ? 'absolute inset-0 h-full w-full object-cover' : 'relative w-[52%] drop-shadow-xl'}
      onError={() => setFailed(prev => [...prev, src])} />
      : <span className="relative font-serif text-[42cqw] font-bold tracking-tight text-white/90 drop-shadow-lg">{Array.from(game.title)[0]}</span>}
  </div>
}

interface GameActions {
  game: GameItem
  coverVersion?: number
  open: () => void
  launch: () => void
  unpackGame: () => void
  launching: boolean
}

export function BannerArtwork({ game, coverVersion, pickCover }: Pick<GameActions, 'game' | 'coverVersion'> & { pickCover?: () => void }) {
  return <>
    {game.coverPath
      ? <div className="backdrop"><Artwork game={game} coverVersion={coverVersion} /></div>
      : <div className="absolute inset-y-0 right-0 -z-10 w-[60%] opacity-80"><Twilight panoramic /></div>}
    <div className={'relative aspect-[3/4] shrink-0 overflow-hidden rounded-lg shadow-xl ' + (pickCover ? 'h-32' : 'h-[77%]')}>
      <Artwork game={game} coverVersion={coverVersion} />
      {pickCover && <button className="absolute inset-0 flex flex-col items-center justify-center gap-2 bg-black/60 text-xs text-white opacity-0 transition hover:opacity-100 focus-visible:opacity-100"
        onClick={pickCover}><ImagePlus size={19} />更换封面</button>}
    </div>
  </>
}

export function Spotlight({ game, coverVersion, launch, launching, open, unpackGame }: GameActions) {
  return <div className="cinema mb-5 flex h-[136px] items-center gap-5 rounded-2xl px-5">
    <BannerArtwork game={game} coverVersion={coverVersion} />
    <div className="min-w-0 flex-1">
      <div className="flex items-center gap-2 text-xs font-medium text-violet-200">
        <History size={14} />{game.lastPlayedAt ? '最近游玩' : '快速启动'}
        <span className="mx-1 h-3 w-px bg-white/20" />
        <span className="flex max-w-[35%]"><EngineBadge engine={game.engine} /></span>
        <Clock3 size={13} className="ml-1" />{playtime(game.playtimeSeconds)}
      </div>
      <h2 className="mb-3 mt-1 truncate text-[23px] font-semibold leading-8 text-white" title={game.title}>{game.title}</h2>
      <div className="flex gap-2">
        <button className="btn primary px-4" disabled={launching || game.isRunning} onClick={launch}>
          {game.isRunning ? <i className="live" /> : launching ? <Spinner /> : <Play size={14} fill="currentColor" />}
          {game.isRunning ? '运行中' : launching ? '启动中…' : '立即启动'}
        </button>
        <button className="btn bg-white/10 backdrop-blur-md" onClick={unpackGame}><Boxes size={15} />解包资源</button>
        <button className="btn border-transparent bg-transparent shadow-none" onClick={open}>查看详情<ChevronRight size={14} /></button>
      </div>
    </div>
  </div>
}

export function GameCard({ game, coverVersion, open, launch, unpackGame, launching, list }: GameActions & { list: boolean }) {
  const actions = <div className={'z-10 flex items-center gap-2 ' + (list ? 'relative' :
    'absolute inset-x-3 bottom-3 translate-y-1.5 opacity-0 transition duration-200 group-hover:translate-y-0 group-hover:opacity-100 group-focus-within:translate-y-0 group-focus-within:opacity-100')}>
    <button className={'btn primary h-8 rounded-full ' + (list ? 'px-4' : 'flex-1')}
      aria-label={'启动' + game.title} disabled={launching || game.isRunning} onClick={launch}>
      {launching ? <Spinner /> : <Play size={13} fill="currentColor" />}{game.isRunning ? '运行中' : '启动'}
    </button>
    <button className="btn size-8 rounded-full bg-slate-950/70 p-0 backdrop-blur-md" title="解包" aria-label={'解包' + game.title}
      onClick={unpackGame}><Boxes size={15} /></button>
  </div>
  const score = game.rating || (game.vndbRating ?? game.bangumiRating)
  const source = game.rating ? '个人评分' : game.vndbRating != null ? 'VNDB' : 'BGM'
  const subtitle = [game.developer, list && game.releaseDate].filter(Boolean).join(' · ')
  const rating = score != null && <span className="glass flex shrink-0 items-center gap-1 px-1.5 text-[11px] font-semibold tabular-nums text-amber-200">
    <Star size={11} fill="currentColor" /><span title={source}>{game.rating || source + ' ' + score.toFixed(1)}</span></span>

  return <article className={'poster group ' + (list ? 'flex items-center gap-4 p-2 pr-4' : '')}>
    <div className={'relative aspect-[3/4] overflow-hidden ' + (list ? 'w-11 shrink-0 rounded-md' : 'rounded-t-xl')}>
      <Artwork game={game} coverVersion={coverVersion} />
      {!list && <>
        <div className="absolute inset-0 bg-gradient-to-b from-black/30 via-transparent to-slate-950/75 ring-1 ring-inset ring-white/10" />
        <div className="absolute inset-x-2.5 top-2.5 flex justify-between gap-1">
          <div className="glass flex min-w-0"><EngineBadge engine={game.engine} /></div>{rating}
        </div>
        {game.isRunning && <span className="glass absolute bottom-3 left-3 flex items-center gap-2 px-2 py-1 text-xs text-emerald-200 group-focus-within:hidden group-hover:hidden">
          <i className="live" />运行中</span>}
        {actions}
      </>}
    </div>
    <div className={list ? 'min-w-0 flex-1' : 'px-3 pb-3 pt-2.5'}>
      <h3 className="flex font-semibold">
        <button title={game.title} className="w-full truncate text-left after:absolute after:inset-0 after:rounded-xl focus-visible:after:ring-2 focus-visible:after:ring-accent" onClick={open}>{game.title}</button>
      </h3>
      {subtitle && <p className="muted mt-0.5 truncate text-xs" title={subtitle}>{subtitle}</p>}
      <div className="muted mt-1.5 flex items-center gap-1 text-[11px] tabular-nums">
        <Clock3 size={12} />{playtime(game.playtimeSeconds)}
        <span className={'rounded-md px-1.5 py-0.5 ' + statusColors[game.playStatus] + (list ? ' ml-3' : ' ml-auto')}>{statuses[game.playStatus]}</span>
      </div>
    </div>
    {list && <>{rating}<div className="flex max-w-[25%]"><EngineBadge engine={game.engine} /></div>{actions}</>}
  </article>
}
