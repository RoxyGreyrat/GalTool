import { Boxes, LibraryBig, Settings2, Gamepad2, Clock3 } from 'lucide-react'
import type { Page, GameItem } from '../types'

const tabs = [
  ['library', '游戏库', LibraryBig],
  ['unpacker', '解包中心', Boxes],
  ['settings', '设置', Settings2],
] as const

export function Sidebar({ page, navigate, games, open }: {
  page: Page, navigate: (tab: Page) => void, games: GameItem[], open: (id: string) => void
}) {
  const running = games.filter(g => g.isRunning)
  const hours = (games.reduce((total, game) => total + game.playtimeSeconds, 0) / 3600).toFixed(1)
  return <aside className="flex w-[220px] shrink-0 flex-col overflow-y-auto border-r border-white/[.06] bg-surface-900 px-3 py-5 max-xl:w-[68px] max-xl:px-2.5">
    <div className="flex items-center gap-2.5 px-2 max-xl:justify-center max-xl:px-0" title="GalTool v0.3 · Galgame Studio">
      <svg viewBox="0 0 36 36" width="34" height="34" aria-label="GalTool">
        <defs><linearGradient id="logo" x2=".75" y2="1">
          <stop stopColor="#c2adff" /><stop offset="1" stopColor="#7158fc" />
        </linearGradient></defs>
        <path fill="url(#logo)" d="M18 1 33 9.5 26.5 13 18 8.3 9.3 13v10L18 28l8.7-5v-2.3h-9L12.4 15H33v11.4L18 35 3 26.4V9.6z" />
        <path fill="#6152d9" d="M3 26.4 9.3 23l8.7 5v7z" />
      </svg>
      <div className="max-xl:hidden">
        <div className="flex items-center gap-2 text-xl font-bold tracking-tight">GalTool
          <span className="rounded-md bg-accent-soft px-1.5 py-0.5 text-[10px] font-semibold tracking-normal text-violet-300">v0.3</span>
        </div>
        <p className="text-[11px] tracking-wide text-slate-400">Galgame Studio</p>
      </div>
    </div>
    <nav className="mt-2">
      {tabs.map(([id, label, Icon], index) => <div key={id}>
        {index !== 1 && <h2 className="mb-2 mt-7 px-3 text-[11px] font-medium tracking-widest text-slate-500 max-xl:h-px max-xl:bg-white/10 max-xl:text-[0px]">
          {index === 0 ? '工作区' : '系统'}
        </h2>}
        <button title={label} aria-label={label} onClick={() => navigate(id)}
          aria-current={page === id ? 'page' : undefined}
          className={'relative mb-1 flex h-10 w-full items-center gap-3 rounded-lg px-3.5 font-medium transition-colors max-xl:justify-center ' +
            (page === id ? 'bg-gradient-to-r from-accent/25 to-accent/10 text-[#bcb4ff] shadow-[inset_0_1px_0_#ffffff0d]' : 'text-slate-400 hover:bg-white/5 hover:text-white')}>
          {page === id && <i className="absolute left-0 h-5 w-[3px] rounded-full bg-accent-hover shadow-[0_0_10px_#8f80ff]" />}
          <Icon size={18} /><span className="max-xl:hidden">{label}</span>
        </button>
      </div>)}
    </nav>
    <div className="mt-auto pt-5">
      <div className="panel space-y-2 rounded-xl p-3.5 text-xs tabular-nums text-slate-400 max-xl:border-0 max-xl:bg-transparent max-xl:px-0 max-xl:shadow-none">
        <div className="flex items-center gap-2 max-xl:flex-col" title={games.length + ' 款游戏'}>
          <Gamepad2 size={16} /><span className="max-xl:hidden">游戏总数</span>
          <b className="text-slate-100 xl:ml-auto">{games.length}<span className="font-normal max-xl:hidden"> 款</span></b>
        </div>
        <div className="flex items-center gap-2 max-xl:flex-col" title={'累计 ' + hours + ' 小时'}>
          <Clock3 size={15} /><span className="max-xl:hidden">累计</span>
          <span className="text-slate-200 xl:ml-auto">{hours}<span className="max-xl:hidden"> 小时</span></span>
        </div>
        {!!running.length && <button className="flex w-full items-center gap-2 border-t border-white/[.06] pt-3 text-emerald-300 hover:text-emerald-100 max-xl:justify-center"
          onClick={() => open(running[0].id)} title={'运行中 · ' + running.map(g => g.title).join('、')}>
          <i className="live" /><span className="shrink-0 max-xl:hidden">运行中</span>
          <span className="truncate max-xl:hidden">{running[0].title}</span>
        </button>}
      </div>
    </div>
  </aside>
}
