import { useEffect, useMemo, useRef, useState } from 'react'
import { ArrowLeft, AudioLines, ChevronRight, File, FileImage, FileText, Film, FolderOpen, KeyRound,
  Layers3, LockKeyhole, Monitor, PackageOpen, RotateCw, Sparkles } from 'lucide-react'
import { api } from '../api'
import type { OpenArchiveResponse, UnpackEntry, UnpackEntryKind } from '../types'
import { fileSize, findSiblingImages, message, sortLayersBaseFirst } from '../utils'
import { Empty, SearchBox, Spinner } from './Controls'
import { EntryPreview } from './EntryPreview'
import { ExtractDialog, type ArchiveSource } from './ExtractDialog'
import { MultiImageCompositor } from './MultiImageCompositor'
import { WindowList, type CoverTarget } from './StudioControls'
import { useTask, useToast } from './Toast'

const filters = [['', '全部'], ['image', '图片'], ['audio', '音频'], ['psb', 'PSB'], ['text', '文本']] as const
const icons = {
  image: [FileImage, 'text-sky-300'], audio: [AudioLines, 'text-emerald-300'], psb: [Layers3, 'text-violet-300'],
  text: [FileText, 'text-amber-200'], video: [Film, 'text-pink-300'], other: [File, 'text-slate-400'],
} as const

function SchemePicker({ archive, choose, cancel, error }: {
  archive: OpenArchiveResponse, choose: (name?: string) => void, cancel: () => void, error: string
}) {
  const [query, search] = useState('')
  const [names, setNames] = useState(archive.availableSchemes)
  const [loading, setLoading] = useState(!names.length)
  const [failure, fail] = useState('')
  useEffect(() => {
    if (archive.availableSchemes.length) return
    let active = true
    api.unpackSchemes(archive.formatTag).then(({ schemes }) => {
      if (active) setNames([...new Set(schemes.map(s => s.name))])
    }).catch(err => { if (active) fail(message(err)) })
      .finally(() => { if (active) setLoading(false) })
    return () => { active = false }
  }, [archive])
  const filtered = names.filter(name => name.toLowerCase().includes(query.trim().toLowerCase()))
  return <div className="view gap-3 p-3">
    <div className="space-y-2 rounded-xl border border-accent/25 bg-accent/10 p-4">
      <LockKeyhole size={21} className="text-violet-300" />
      <h2 className="font-semibold">{archive.needsScheme ? '该封包已加密 — 请选择解密方案' : '切换解密方案'}</h2>
      <p className="caption max-h-24 overflow-auto break-all text-violet-200">
        {error || archive.notice || archive.error || '可按游戏名或方案名搜索，点击方案即可重新打开封包。'}
      </p>
    </div>
    <SearchBox value={query} change={search} placeholder="搜索方案或游戏名，如 Tenshi、Limelight" />
    <div className="flex items-center justify-between gap-2">
      <span className="caption">{filtered.length} 个方案</span>
      {!archive.needsScheme && <>
        <button className="studio-link" onClick={() => choose()}>自动检测</button>
        <button className="studio-link" onClick={cancel}>返回文件列表</button>
      </>}
    </div>
    {loading ? <Empty><Spinner /></Empty> : !filtered.length ?
      <Empty>{failure || (names.length ? '没有匹配的方案' : '暂无可用方案，请先在规则库中导入规则文件并重开封包')}</Empty> :
      <WindowList key={query} label="解密方案" items={filtered} rowHeight={38} render={name =>
        <button className="studio-row h-9" aria-pressed={name === archive.schemeUsed} title={name} onClick={() => choose(name)}>
          <KeyRound size={14} /><span className="flex-1 truncate">{name}</span><ChevronRight size={14} />
        </button>} />}
  </div>
}

function EntryList({ archive, source, changeScheme, reloadArchive, active, preview, onCompose }: {
  archive: OpenArchiveResponse, source: ArchiveSource, changeScheme: () => void, reloadArchive: (schemeName?: string) => void,
  active?: UnpackEntry, preview: (entry: UnpackEntry) => void,
  onCompose: (items: UnpackEntry[], focusName?: string) => void
}) {
  const [query, search] = useState('')
  const [kind, filter] = useState<UnpackEntryKind | ''>('')
  const [selected, select] = useState(new Set<number>())
  const [extract, setExtract] = useState<string[] | null>()
  const recover = useTask()
  const toast = useToast()
  const check = useRef<HTMLInputElement>(null)
  const entries = archive.entries
  const matches = useMemo(() => {
    const term = query.trim().toLowerCase()
    return term ? entries.filter(entry => entry.name.toLowerCase().includes(term)) : entries
  }, [entries, query])
  const counts = useMemo(() => {
    const result = { image: 0, audio: 0, psb: 0, text: 0, other: 0, video: 0 }
    for (const entry of matches) result[entry.kind]++
    return result
  }, [matches])
  const filtered = useMemo(() => kind ? matches.filter(e => e.kind === kind) : matches, [matches, kind])
  const activeIndex = active ? filtered.indexOf(active) : -1
  useEffect(() => {
    if (!active) return
    function move(event: KeyboardEvent) {
      if (event.defaultPrevented || event.isComposing || event.ctrlKey || event.altKey || event.metaKey ||
        document.querySelector('dialog[open]') ||
        (event.target instanceof Element && event.target.closest('input,textarea,select,audio,[contenteditable]'))) return
      const direction = event.key === 'ArrowDown' ? 1 : event.key === 'ArrowUp' ? -1 : 0
      if (!direction) return
      event.preventDefault()
      const next = activeIndex < 0 ? (direction > 0 ? 0 : filtered.length - 1) : activeIndex + direction
      if (filtered[next]) preview(filtered[next])
    }
    window.addEventListener('keydown', move)
    return () => window.removeEventListener('keydown', move)
  }, [active, activeIndex, filtered, preview])

  const count = useMemo(() => filtered.reduce((n, entry) => n + Number(selected.has(entry.index)), 0), [filtered, selected])
  const all = !!filtered.length && count === filtered.length
  useEffect(() => { if (check.current) check.current.indeterminate = count > 0 && !all }, [count, all])

  function toggle(items: UnpackEntry[], checked: boolean) {
    const next = new Set(selected)
    for (const entry of items) {
      if (checked) next.add(entry.index)
      else next.delete(entry.index)
    }
    select(next)
  }

  const selectedImages = useMemo(
    () => entries.filter(e => selected.has(e.index) && e.kind === 'image'),
    [entries, selected]
  )

  return <>
    <div className="space-y-2 border-b border-white/[.06] p-3 pt-1">
      <div className="flex items-center gap-1.5">
        <span className="badge truncate text-[11px]" title={source.schemeName || '自动检测'}>
          <KeyRound size={12} /><span className="truncate">{source.schemeName || '自动检测'}</span>
        </span>
        <div className="ml-auto flex shrink-0 items-center gap-2">
          {archive.formatTag === 'XP3' && (
            <button className="studio-link text-violet-200" disabled={recover.busy}
              title="从同目录游戏脚本自动挖掘并哈希校验还原 HxV4 混淆文件名"
              onClick={() => recover.run(async () => {
                const res = await api.recoverNames(source.archivePath)
                toast(`已还原 ${res.recoveredNames.toLocaleString('zh-CN')} / ${res.totalEntries.toLocaleString('zh-CN')} 个文件名（挖掘 ${res.scriptsMined} 个脚本，已存入规则库）`)
                reloadArchive(archive.schemeUsed ?? undefined)
              })}>
              {recover.busy ? <Spinner /> : <Sparkles size={13} />}{recover.busy ? '正在还原…' : '恢复文件名'}
            </button>
          )}
          <button className="studio-link" onClick={changeScheme}><KeyRound size={13} />切换方案</button>
        </div>
      </div>
      {archive.notice && <p className="max-h-16 overflow-auto break-all text-xs text-amber-200">{archive.notice}</p>}
      <SearchBox value={query} change={search} placeholder="搜索封包文件…" />
      <div className="grid grid-cols-5 gap-1">
        {filters.map(([value, title]) => <button key={value} className="pill h-auto min-w-0 flex-col gap-0.5 px-0 py-1 text-xs"
          aria-pressed={value === kind} onClick={() => filter(value)}>{title}
          <span className="max-w-full truncate rounded bg-white/[.05] px-1 text-[10px] leading-4 tabular-nums">{value ? counts[value] : matches.length}</span>
        </button>)}
      </div>
    </div>
    <div className="flex flex-wrap items-center gap-1.5 bg-white/[.02] px-3 py-2">
      <label className="flex cursor-pointer items-center gap-2 text-xs text-slate-300" title="全选筛选结果">
        <input type="checkbox" ref={check} aria-label="全选筛选结果" checked={all} disabled={!filtered.length}
          onChange={e => toggle(filtered, e.target.checked)} />已选 {selected.size}
      </label>
      <div className="ml-auto flex flex-wrap items-center gap-1.5">
        {selectedImages.length >= 2 && (
          <button className="btn h-7 border-accent/40 bg-accent/15 px-2 text-xs text-violet-200 hover:bg-accent/25"
            title="将勾选的图片按底图到差分顺序叠加合成"
            onClick={() => onCompose(sortLayersBaseFirst(selectedImages))}>
            <Layers3 size={13} />叠层合成 ({selectedImages.length})
          </button>
        )}
        <button className="btn primary h-7 px-2 text-xs" disabled={!selected.size}
          onClick={() => setExtract(entries.filter(e => selected.has(e.index)).map(e => e.name))}>导出选中</button>
        <button className="btn h-7 px-2 text-xs" disabled={!entries.length} onClick={() => setExtract(null)}>整包导出</button>
      </div>
    </div>
    {filtered.length ? <WindowList label="封包文件" activeIndex={activeIndex} key={kind + ':' + query} items={filtered} rowHeight={38} render={entry => {
      const [Icon, color] = icons[entry.kind] ?? icons.other
      return <div className="studio-entry" data-active={active?.index === entry.index}>
        <input type="checkbox" aria-label={'选择 ' + entry.name} checked={selected.has(entry.index)}
          onChange={e => toggle([entry], e.target.checked)} />
        <button className="flex h-full min-w-0 flex-1 items-center gap-2 text-left" title={entry.name}
          aria-current={active === entry ? true : undefined} onClick={() => preview(entry)}>
          <Icon size={16} className={color} />
          <span className="flex-1 truncate" dir="ltr">{entry.name}</span>
          <span className="caption shrink-0 text-[11px] tabular-nums">{fileSize(entry.size)}</span>
        </button>
      </div>
    }} /> : <Empty>{entries.length ? '没有匹配的文件' : '封包内没有文件'}</Empty>}
    <footer className="caption flex justify-between border-t border-white/10 px-3 py-2">
      显示 {filtered.length.toLocaleString('zh-CN')} 个文件
      {!!selected.size && <button className="studio-link" onClick={() => select(new Set())}>清空选择</button>}
    </footer>
    {extract !== undefined && <ExtractDialog source={source} entryNames={extract} total={entries.length} close={() => setExtract(undefined)} />}
  </>
}

export function ArchiveBrowser({ path, ...cover }: CoverTarget & { path?: string }) {
  const [archive, setArchive] = useState<OpenArchiveResponse>()
  const [error, fail] = useState('')
  const [request, open] = useState<{ schemeName?: string }>({})
  const [switching, switchScheme] = useState(false)
  const [active, setActive] = useState<UnpackEntry>()
  const [compose, setCompose] = useState<{ entries: UnpackEntry[], focusName?: string } | null>(null)
  const [loading, setLoading] = useState(!!path)
  function preview(entry?: UnpackEntry) {
    setCompose(null)
    setActive(entry)
  }
  useEffect(() => {
    if (!path) return
    let current = true
    setLoading(true)
    fail('')
    setCompose(null)
    setActive(undefined)
    api.openArchive(path, request.schemeName).then(result => {
      if (!current) return
      setArchive({ ...result, schemeUsed: result.schemeUsed ?? request.schemeName })
      switchScheme(result.needsScheme)
    }).catch(err => { if (current) fail(message(err)) })
      .finally(() => { if (current) setLoading(false) })
    return () => { current = false }
  }, [path, request])

  const siblings = useMemo(
    () => (active && archive ? findSiblingImages(active, archive.entries) : []),
    [active, archive]
  )
  const source = { archivePath: archive?.archivePath || path || '', schemeName: archive?.schemeUsed || null }
  return <>
    <section className="studio-files">
      <header className="flex h-11 shrink-0 items-center gap-2 px-3">
        <PackageOpen size={17} className="text-accent-hover" />
        <h2 className="truncate font-semibold" title={path}>{path?.split(/[\\/]/).pop() || '封包内容'}</h2>
        {archive && !loading && <>
          <span className="badge max-w-[28%] bg-accent-soft text-violet-200" title={archive.description}>
            <span className="truncate">{archive.formatTag || '未知格式'}</span>
          </span>
          <span className="caption ml-auto shrink-0 tabular-nums">{(archive.entries?.length ?? 0).toLocaleString('zh-CN')} 个文件</span>
        </>}
      </header>
      {!path ? <Empty><FolderOpen size={28} />选择左侧封包，或打开外部封包</Empty> :
        loading ? <Empty><Spinner />正在读取封包…</Empty> :
        !archive ? <Empty><p className="break-all">{error}</p>
          <button className="btn" onClick={() => open({})}><RotateCw size={15} />重新打开</button>
        </Empty> : switching ?
          <SchemePicker archive={archive} choose={schemeName => open({ schemeName })} cancel={() => switchScheme(false)} error={error} /> :
          <>
            {error && <p role="alert" className="max-h-16 overflow-auto break-all px-3 text-xs text-amber-200">{error}</p>}
            <EntryList archive={archive} source={source} changeScheme={() => { preview(undefined); switchScheme(true) }}
              reloadArchive={schemeName => open(prev => ({ schemeName: schemeName ?? prev.schemeName }))}
              onCompose={(items, focusName) => setCompose({ entries: items, focusName })}
              active={active} preview={preview} />
          </>}
    </section>
    <section className="studio-preview" data-open={!!active || !!compose}>
      {compose ? <>
        <button className="studio-back" onClick={() => setCompose(null)}><ArrowLeft size={14} />返回文件列表</button>
        <MultiImageCompositor
          key={source.archivePath + ':' + (compose.focusName || compose.entries.map(e => e.name).join('|'))}
          entries={compose.entries} focusName={compose.focusName} source={source}
          onBack={() => setCompose(null)} {...cover} />
      </> : active ? <>
        <button className="studio-back" onClick={() => preview(undefined)}><ArrowLeft size={14} />返回文件列表</button>
        <EntryPreview key={active.index} entry={active} source={source} siblings={siblings}
          onCompose={(items, focusName) => setCompose({ entries: items, focusName })} {...cover} />
      </> : <div className="studio-glow flex h-full items-center justify-center p-5">
        <div className="space-y-3 text-center">
          <div className="mx-auto grid h-16 w-16 place-items-center rounded-2xl border border-accent/20 bg-accent/10 text-violet-300">
            <Monitor size={30} strokeWidth={1.5} />
          </div>
          <h2 className="text-base font-semibold">实时预览</h2>
          <p className="caption">点击文件预览资源，同组差分图或 PSB / PIMG 可直接叠层合成</p>
        </div>
      </div>}
    </section>
  </>
}
