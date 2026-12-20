import { useEffect, useState } from 'react'
import { Boxes, BookOpen, Database, Eye, EyeOff, Languages, Network, RadioTower, CircleCheck, CircleX, Monitor, Globe2, Globe, FolderOutput, Folder, FolderPlus, Folders, Import, Puzzle, Save, ScanLine, Trash2 } from 'lucide-react'
import type { AppSettings, NetworkTestResult } from '../types'
import { api } from '../api'
import { message, pathKey } from '../utils'
import { Empty, PathField, Spinner } from './Controls'
import { useTask, useToast } from './Toast'

const tools = [
  ['localeRemulatorPath', 'Locale Remulator', Globe2, 'LRProc.exe'],
  ['localeEmulatorPath', 'Locale Emulator', Globe, 'LEProc.exe'],
  ['magpiePath', 'Magpie', Monitor, 'Magpie.exe'],
  ['translatorPath', '翻译工具', Languages, 'LunaTranslator 等'],
] as const
const directories = [
  ['unpackOutputRoot', '默认解包输出目录', FolderOutput, '选择文件夹'],
  ['rulesDirectory', '解包规则目录', BookOpen, 'Formats.dat / HxNames'],
] as const

function NetworkPanel({ settings, change }: { settings: AppSettings, change: (value: AppSettings) => void }) {
  const [visible, setVisible] = useState(false)
  const [result, setResult] = useState<NetworkTestResult>()
  const test = useTask()

  function edit(patch: Partial<AppSettings>) {
    setResult(undefined)
    change({ ...settings, ...patch })
  }

  return <section className="panel">
    <div className="mb-3 flex items-center justify-between">
      <h2 className="section-title"><Network />网络代理与元数据刮削</h2>
      <button className="btn" disabled={test.busy} onClick={() => test.run(async () => {
        setResult(undefined)
        setResult(await api.testNetwork(settings.proxyUrl, settings.bangumiToken))
      })}>{test.busy ? <Spinner /> : <RadioTower size={15} />}{test.busy ? '测试中…' : '测试连通性'}</button>
    </div>
    <label className="preference-row">代理地址
      <input className="field" type="text" disabled={test.busy} value={settings.proxyUrl}
        placeholder="http://127.0.0.1:7890（留空直连，代理失败时自动回退直连）"
        onChange={e => edit({ proxyUrl: e.target.value })} />
    </label>
    <div className="preference-row items-start">
      <label htmlFor="bangumi-token" className="pt-2">Bangumi 个人令牌</label>
      <div className="min-w-0">
        <div className="relative">
          <input id="bangumi-token" className="field pr-10" type={visible ? 'text' : 'password'} autoComplete="off"
            disabled={test.busy} spellCheck={false} value={settings.bangumiToken} onChange={e => edit({ bangumiToken: e.target.value })} />
          <button className="icon-btn absolute right-1 top-px" aria-label={visible ? '隐藏令牌' : '显示令牌'}
            onClick={() => setVisible(!visible)}>{visible ? <EyeOff size={16} /> : <Eye size={16} />}</button>
        </div>
        <p className="caption mt-2 select-text">可选：用于访问 Bangumi 完整/敏感条目，可在 next.bgm.tv/demo/access-token 生成</p>
      </div>
    </div>
    {result && <div className="enter mt-2 space-y-2" role="status">
      <p className="caption">{result.proxyUsed ? '已使用代理' : result.proxyConfigured ? '已配置代理，本次未使用' : '直接连接'}</p>
      <div className="grid grid-cols-3 gap-3">
        {result.endpoints.map(endpoint => {
          const Icon = endpoint.ok ? CircleCheck : CircleX
          return <div key={endpoint.name} className="rounded-xl border border-white/[.06] bg-surface-950/50 p-3">
            <div className="flex items-center justify-between gap-1">
              <span className={'badge ' + (endpoint.ok ? 'bg-emerald-400/10 text-emerald-300' : 'bg-rose-400/10 text-rose-300')}>
                <Icon size={13} aria-label={endpoint.ok ? '成功' : '失败'} />{endpoint.name}
              </span>
              <span className="caption tabular-nums">{endpoint.latencyMs} ms</span>
            </div>
            <p className="caption mt-1 break-words">{endpoint.detail}</p>
          </div>
        })}
      </div>
    </div>}
  </section>
}

export function SettingsView({ scan, imported, busy }: { scan: () => Promise<void>, imported: () => Promise<void>, busy: boolean }) {
  const [settings, set] = useState<AppSettings>()
  const [saved, remember] = useState<AppSettings>()
  const [moeDir, setMoeDir] = useState('')
  const [error, fail] = useState('')
  const [attempt, retry] = useState(0)
  const task = useTask()
  const toast = useToast()
  useEffect(() => {
    let active = true
    fail('')
    api.settings().then(s => { if (active) { set(s); remember(s) } }).catch(e => { if (active) fail(message(e)) })
    return () => { active = false }
  }, [attempt])

  if (!settings) return <Empty>{error || <Spinner />}{error &&
    <button className="btn" onClick={() => retry(n => n + 1)}>重试</button>}</Empty>
  const roots = settings.libraryRoots
  const locked = task.busy || busy
  function save(andScan: boolean) {
    if (!settings) return
    void task.run(async () => {
      const result = await api.saveSettings(settings)
      set(result)
      remember(result)
      toast('设置已保存')
      if (andScan) await scan()
    })
  }

  return <div className="view">
    <header className="toolbar">
      <h1>设置</h1>
      {JSON.stringify(saved) !== JSON.stringify(settings) && <span className="badge enter bg-amber-300/10 text-amber-200">有未保存的更改</span>}
      <div className="flex-1" />
      <button className="btn" disabled={locked} onClick={() => save(false)}><Save size={16} />保存设置</button>
      <button className="btn primary" disabled={locked} onClick={() => save(true)}>
        {locked ? <Spinner /> : <ScanLine size={16} />}保存并扫描</button>
    </header>
    <div className="gutter flex-1 overflow-y-auto py-6">
      <fieldset disabled={locked} className="mx-auto min-w-0 max-w-3xl space-y-5">
        <section className="panel">
          <div className="mb-4 flex items-center justify-between">
            <h2 className="section-title"><Folders />游戏库目录<span className="badge">{roots.length}</span></h2>
            <button className="btn" onClick={() => task.run(async () => {
              const path = await api.folder('添加游戏库根目录')
              if (!path) return
              if (roots.some(r => pathKey(r) === pathKey(path))) return toast('此目录已添加', 'warning')
              set({ ...settings, libraryRoots: [...roots, path] })
            })}><FolderPlus size={16} />添加目录</button>
          </div>
          {roots.length ? roots.map((root, i) => <div key={root} className="flex items-center gap-3 border-t border-white/[.06] py-2 last:pb-0">
            <Folder className="text-amber-200" size={17} /><span className="min-w-0 flex-1 select-text break-all text-[13px]">{root}</span>
            <button className="icon-btn hover:text-rose-300" aria-label={'移除目录 ' + root}
              onClick={() => set({ ...settings, libraryRoots: roots.filter((_, j) => j !== i) })}><Trash2 size={16} /></button>
          </div>) : <p className="muted">尚未添加目录。选择游戏所在的上级文件夹，保存后即可扫描。</p>}
        </section>
        <NetworkPanel settings={settings} change={set} />
        {[tools, directories].map((fields, i) => <section className="panel" key={i}>
          <h2 className="section-title mb-4">{i ? <Boxes /> : <Puzzle />}{i ? '解包与规则目录' : '启动与周边工具'}</h2>
          <div className="grid">
            {fields.map(([key, label, Icon, hint]) => <PathField icon={<Icon />} hint={hint} key={key} file={!i} label={label} value={settings[key]}
              change={path => set(prev => prev && { ...prev, [key]: path })} />)}
          </div>
        </section>)}
        <section className="panel">
          <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
            <h2 className="section-title"><Database />导入 MoeShelf 历史数据</h2>
            <button className="btn primary" disabled={locked || !moeDir.trim()} onClick={() => task.run(async () => {
              const res = await api.importMoeShelf(moeDir.trim())
              await imported()
              const nextSettings = await api.settings()
              set(nextSettings)
              remember(nextSettings)
              toast(`已导入 MoeShelf 数据：新增 ${res.addedCount} 款，更新 ${res.updatedCount} 款，封面 ${res.coversImported} 张，时长 ${res.playtimeImported} 条`)
            })}>{task.busy ? <Spinner /> : <Import size={15} />}一键导入</button>
          </div>
          <p className="caption mb-3">自动迁移 MoeShelf 中的游戏库、本地封面缓存、中文名/开发商/简介/标签、通关状态与游玩时长（只读读取，不修改原文件）。</p>
          <PathField icon={<Folder />} hint="选择 MoeShelf 的 data 目录（含 moeshelf.db）" label="MoeShelf 数据目录" value={moeDir} change={setMoeDir} />
        </section>
      </fieldset>
    </div>
  </div>
}
