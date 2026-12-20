import { useEffect, useState } from 'react'
import { Archive, BookOpen, FileArchive, Folder, FolderOpen, Import, PanelLeftClose, PanelLeftOpen, RefreshCw } from 'lucide-react'
import { api } from '../api'
import type { ArchiveFileInfo, ArchiveReport, GameItem, RulePackStatus, UnpackEngineStatus } from '../types'
import { fileSize, message, pathKey } from '../utils'
import { ArchiveBrowser } from './ArchiveBrowser'
import { Empty, EngineBadge, Select, Spinner } from './Controls'
import { StudioDialog, type CoverTarget } from './StudioControls'
import { useTask, useToast } from './Toast'

const archiveFilter = '游戏封包与资源 (*.xp3;*.pfs;*.pck;*.arc;*.int;*.pack;*.pac;*.noa;*.paz;*.hfa;*.afs;*.gpk;*.isa;*.dxa;*.sdat;*.mcdat;*.rpa;*.pimg;*.psb;*.dat;*.bin;*.grp;*.bundle;*.ab;*.unity3d;*.assets;*.zip)|*.xp3;*.pfs;*.pck;*.arc;*.int;*.pack;*.pac;*.noa;*.paz;*.hfa;*.afs;*.gpk;*.isa;*.dxa;*.sdat;*.mcdat;*.rpa;*.pimg;*.psb;*.dat;*.bin;*.grp;*.bundle;*.ab;*.unity3d;*.assets;*.zip|所有文件 (*.*)|*.*'

function Rules({ close, reload }: { close: () => void, reload: () => void }) {
  const [rules, set] = useState<RulePackStatus>()
  const [error, fail] = useState('')
  const [attempt, retry] = useState(0)
  const { busy, run } = useTask()
  const toast = useToast()
  useEffect(() => {
    let active = true
    fail('')
    api.rules().then(r => { if (active) set(r) }).catch(e => { if (active) fail(message(e)) })
    return () => { active = false }
  }, [attempt])
  return <StudioDialog title="规则库 (Formats / HxNames)" busy={busy} close={close}>
    <div className="flex flex-wrap items-center justify-between gap-2">
      <span className="caption">导入后将自动重载解包引擎</span>
      <button className="btn" disabled={busy || (!rules && !error)} onClick={() => run(async () => {
        const path = await api.file('导入规则文件', '解包规则 (Formats.dat, HxNames*.lst)|*.dat;*.lst|所有文件 (*.*)|*.*')
        if (!path) return
        set(await api.importRule(path))
        fail('')
        reload()
        toast('规则文件已导入')
      })}>{busy ? <Spinner /> : <Import size={16} />}导入规则文件</button>
    </div>
    {error ? <Empty>{error}<button className="btn" onClick={() => retry(n => n + 1)}>重试</button></Empty>
      : !rules ? <Spinner /> : <>
        <p className="caption my-3 select-text break-all">{rules.rulesDirectory || '默认规则目录'}</p>
        <div className="grid gap-3 text-[13px] sm:grid-cols-2">
          <div className="path">
            <p className="mb-1 font-semibold text-slate-200">Formats.dat</p>
            {rules.hasFormatsDat ? <span className="text-emerald-300">已就绪 · {fileSize(rules.formatsDatSize)}
              {rules.formatsDatModified && ' · ' + new Date(rules.formatsDatModified).toLocaleDateString('zh-CN')}</span>
              : <span className="text-amber-300">未导入</span>}
          </div>
          <div className="path">
            <p className="mb-1 font-semibold text-slate-200">HxNames*.lst</p>
            {rules.hxNamesFiles.length ? <ul className="max-h-24 overflow-auto text-emerald-300">
              {rules.hxNamesFiles.map(name => <li key={name}>{name}</li>)}
            </ul> : <span className="text-amber-300">未导入</span>}
          </div>
        </div>
      </>}
  </StudioDialog>
}

function EngineStatus({ reload }: { reload: () => void }) {
  const [status, set] = useState<UnpackEngineStatus>()
  const [error, fail] = useState('')
  useEffect(() => {
    let active = true
    api.unpackStatus().then(result => { if (active) set(result) })
      .catch(err => { if (active) fail(message(err)) })
    return () => { active = false }
  }, [])
  const problem = error || status?.error
  const ready = status?.ready && status.garbroReady
  return <div className={'badge mr-auto rounded-full px-3 py-1 ' + (ready ? 'bg-emerald-400/10 text-emerald-300' : 'bg-amber-400/10 text-amber-200')}>
    {!status ? error ? '引擎状态不可用' : <><Spinner />正在检测引擎…</> : <>
      <i className="studio-dot" data-ready={ready} />
      <span className="truncate" title={status.workerPath + ' · 封包 / 图像 / 音频'}>
        GARbro-Mod · {status.arcFormatCount}/{status.imageFormatCount}/{status.audioFormatCount}
      </span>
      <span className={status.freeMoteReady ? 'text-emerald-300' : 'text-amber-200'}>· FreeMote{!status.freeMoteReady && ' 未就绪'}</span>
    </>}
    {(problem || (status && !status.ready)) &&
      <button className="studio-link text-amber-200" title={problem || '引擎未就绪'} onClick={reload}>
        <RefreshCw size={13} />重试
      </button>}
  </div>
}

function Sources({ games, game, select, external, path, open }: {
  games: GameItem[], game?: GameItem, select: (id: string) => void, external: string[], path?: string, open: (path: string) => void
}) {
  const [report, setReport] = useState<ArchiveReport>()
  const [error, fail] = useState('')
  const [attempt, retry] = useState(0)
  const id = game?.id
  useEffect(() => {
    let active = true
    setReport(undefined)
    fail('')
    if (id) api.archives(id).then(data => { if (active) setReport(data) })
      .catch(e => { if (active) fail(message(e)) })
    return () => { active = false }
  }, [id, attempt])
  const current = report?.gameId === id ? report : undefined
  const info = current ?? game
  const files = current?.archives ?? game?.archiveFiles ?? []
  const known = new Set(files.map(file => pathKey(file.fullPath)))
  const other = external.filter(file => !known.has(pathKey(file)))
  const directory = (file: ArchiveFileInfo) => file.extension.toLowerCase() === '.dir' || file.name.startsWith('📁')
  const directories = files.filter(directory)
  const archives = files.filter(file => !directory(file))
  function row(file: string, label: string, detail: string, directory = false, extension = '') {
    const ext = extension.replace(/^\./, '').toUpperCase()
    return <button key={file} title={file} aria-pressed={!!path && pathKey(path) === pathKey(file)}
      className="studio-row py-2" onClick={() => open(file)}>
      {directory ? <Folder className="text-amber-300" size={16} fill="currentColor" fillOpacity={0.16} />
        : <FileArchive className="text-accent-hover" size={16} />}
      <span className="min-w-0 flex-1 truncate">{label.replace(/^📁\s*/, '')}</span>
      {ext && !directory && <span className="max-w-12 truncate rounded bg-white/[.06] px-1 py-0.5 text-[10px] font-semibold text-slate-300">{ext}</span>}
      {detail && <span className="caption shrink-0 text-[11px] tabular-nums">{detail}</span>}
    </button>
  }
  return <aside className="studio-sources">
    <div className="space-y-2 border-b border-white/[.06] p-3">
      <h2 className="flex items-center gap-2 font-semibold"><Archive size={16} className="text-accent-hover" />资源来源</h2>
      <Select value={id || ''} aria-label="选择游戏" title={game?.title} onChange={e => select(e.target.value)}>
        <option value="">仅外部封包</option>
        {games.map(g => <option value={g.id} key={g.id}>{g.title}</option>)}
      </Select>
      {info && <div className="flex flex-wrap items-center gap-2">
        <div className="flex min-w-0 max-w-full items-center gap-2" title={info.engineEvidence.join(' · ')}>
          <EngineBadge engine={info.engine} />
          {!error && !current && <Spinner />}
        </div>
        {info.unpackerHint && <span className="caption flex-1 truncate" title={info.unpackerHint}>{info.unpackerHint}</span>}
        {error && <button className="studio-link text-amber-200" title={error} onClick={() => retry(n => n + 1)}>
          <RefreshCw size={13} />使用库中记录，重新检测</button>}
      </div>}
    </div>
    <div className="min-h-24 flex-1 space-y-0.5 overflow-y-auto px-2 pb-3">
      {!!directories.length && <>
        <div className="caption flex justify-between px-2 pb-1 pt-3">资源目录<span>{directories.length}</span></div>
        {directories.map(f => row(f.fullPath, f.relativePath || f.name, '', true))}
      </>}
      <div className="caption flex justify-between px-2 pb-1 pt-3">封包文件<span>{archives.length + other.length}</span></div>
      {other.map(file => row(file, file.split(/[\\/]/).pop()!, '外部', false, file.match(/\.[^.\\/]+$/)?.[0]))}
      {archives.map(f => row(f.fullPath, f.relativePath || f.name, fileSize(f.sizeBytes), false, f.extension))}
      {!files.length && !other.length && <Empty>{game ? '未检测到封包文件' : '可直接打开外部封包'}</Empty>}
    </div>
  </aside>
}

interface Props extends Pick<CoverTarget, 'onGameUpdated'> {
  games: GameItem[]
  selectedGameId: string
  select: (id: string) => void
}

export function UnpackerView({ games, selectedGameId, select, onGameUpdated }: Props) {
  const [external, setExternal] = useState<string[]>([])
  const [session, setSession] = useState({ path: '', version: 0 })
  const [collapsed, collapse] = useState(false)
  const [rules, showRules] = useState(false)
  const [version, refresh] = useState(0)
  const picker = useTask()
  const game = selectedGameId === 'external' ? undefined : games.find(g => g.id === selectedGameId) ?? games[0]
  const open = (path: string) => {
    if (path && window.matchMedia('(max-width: 604px)').matches) collapse(true)
    setSession(prev => ({ path, version: prev.version + 1 }))
  }
  const reload = () => refresh(n => n + 1)
  const toggle = collapsed ? '展开资源来源' : '收起资源来源'
  const PanelIcon = collapsed ? PanelLeftOpen : PanelLeftClose
  return <div className="view studio">
    <header className="toolbar gap-2 px-4">
      <button className="icon-btn" aria-label={toggle} title={toggle} onClick={() => collapse(!collapsed)}>
        <PanelIcon size={18} />
      </button>
      <h1>解包中心</h1>
      <EngineStatus key={version} reload={reload} />
      <button className="btn" onClick={() => showRules(true)}><BookOpen size={16} />规则库</button>
      <button className="btn primary" disabled={picker.busy} onClick={() => picker.run(async () => {
        const path = await api.file('打开外部封包', archiveFilter)
        if (!path) return
        setExternal(prev => [path, ...prev.filter(p => pathKey(p) !== pathKey(path))])
        open(path)
      })}>{picker.busy ? <Spinner /> : <FolderOpen size={16} />}打开外部封包</button>
    </header>
    <div className="relative flex min-h-0 flex-1">
      {!collapsed && <Sources games={games} game={game} external={external} path={session.path} open={open}
        select={id => { select(id || 'external'); open('') }} />}
      <ArchiveBrowser key={session.version} path={session.path} game={game} onGameUpdated={onGameUpdated} />
    </div>
    {rules && <Rules close={() => showRules(false)} reload={reload} />}
  </div>
}
