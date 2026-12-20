import { ChevronDown, FolderOpen, LoaderCircle, Search, X } from 'lucide-react'
import type { ReactNode, SelectHTMLAttributes } from 'react'
import { engineHue, statusKeys, statuses } from '../utils'
import { api } from '../api'
import { useTask } from './Toast'
import type { PlayStatus } from '../types'

export function Spinner() {
  return <LoaderCircle className="animate-spin" aria-label="处理中" size={17} />
}

export function SearchBox({ value, change, placeholder = '搜索游戏、标签…' }: {
  value: string, change: (value: string) => void, placeholder?: string
}) {
  return <div className="relative min-w-0">
    <Search className="muted absolute left-3 top-1/2 -translate-y-1/2" size={16} />
    <input type="search" className="field peer px-9" aria-keyshortcuts="Control+k" placeholder={placeholder} aria-label={placeholder} value={value}
      onChange={e => change(e.target.value)} />
    {!value && <kbd className="shortcut">Ctrl K</kbd>}
    {value && <button aria-label="清空搜索" className="muted absolute right-3 top-1/2 -translate-y-1/2 hover:text-white"
      onClick={() => change('')}><X size={15} /></button>}
  </div>
}

export function EngineBadge({ engine }: { engine: string }) {
  const hue = engineHue(engine)
  return <span title={engine} className="inline-block max-w-full truncate rounded-md px-2 py-0.5 text-[11px] font-semibold leading-4"
    style={{ backgroundColor: `hsl(${hue} 60% 50% / .2)`, color: `hsl(${hue} 95% 82%)` }}>
    {engine || '未知引擎'}
  </span>
}

export function Select({ className = '', ...props }: SelectHTMLAttributes<HTMLSelectElement>) {
  return <div className="relative min-w-0">
    <select className={'field truncate cursor-pointer appearance-none pr-8 ' + className} {...props} />
    <ChevronDown className="muted pointer-events-none absolute right-2.5 top-1/2 -translate-y-1/2" size={15} />
  </div>
}

export function StatusPills({ value, change, all, counts }: {
  value: PlayStatus | '', change: (v: PlayStatus) => void, all?: () => void, counts?: Record<PlayStatus | "all", number>
}) {
  return <div className="segments flex-wrap">
    {all && <button className="pill" aria-pressed={!value} onClick={all}>全部{counts && <small>{counts.all}</small>}</button>}
    {statusKeys.map(key => <button key={key} className="pill" aria-pressed={value === key}
      onClick={() => change(key)}>{statuses[key]}{counts && <small>{counts[key]}</small>}</button>)}
  </div>
}

export function PathField({ label, value, change, file, children, icon, hint }: {
  label: string, value: string, change: (path: string) => void, file?: boolean, children?: ReactNode, icon?: ReactNode, hint?: string
}) {
  const { busy, run } = useTask()
  return <div className={icon ? 'preference-row' : 'min-w-0 space-y-2'}>
    <div className="flex items-center gap-2 font-medium">{icon}{label}</div>
    <div className="flex min-w-0 gap-2">
      {children ?? <input className="field flex-1" aria-label={label} value={value} title={value} placeholder={hint || (file ? '选择可执行文件' : '选择文件夹')}
        onChange={e => change(e.target.value)} />}
      <button disabled={busy} className="btn px-3" aria-label={'浏览' + label} title="浏览" onClick={() => run(async () => {
        const path = await (file ? api.file : api.folder)('选择' + label)
        if (path) change(path)
      })}>{busy ? <Spinner /> : <FolderOpen size={15} />}浏览</button>
    </div>
  </div>
}

export function Empty({ children }: { children: ReactNode }) {
  return <div className="empty muted flex min-h-36 flex-1 flex-col items-center justify-center gap-3 break-all p-5 text-center text-[13px] leading-6">{children}</div>
}
