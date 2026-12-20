import { useState } from 'react'
import { Archive, Download, FolderOpen } from 'lucide-react'
import { api } from '../api'
import type { ExtractResponse } from '../types'
import { Spinner } from './Controls'
import { StudioDialog } from './StudioControls'
import { useTask } from './Toast'

export interface ArchiveSource {
  archivePath: string
  schemeName?: string | null
}

const options = [
  ['convertImages', '自动转换专有图片为 PNG'],
  ['convertAudio', '自动转换专有音频为 WAV'],
  ['decompilePsb', '自动使用 FreeMote 反编译 .pimg / .psb'],
] as const

export function ExtractResult({ result }: { result: ExtractResponse }) {
  const folder = useTask()
  return <div className="space-y-4">
    <div role="status" className={'rounded-xl p-4 ' + (result.failedCount || !result.ok
      ? 'bg-amber-400/10 text-amber-200' : 'bg-emerald-400/10 text-emerald-200')}>
      {!result.ok && !result.extractedCount ? '导出失败' : '成功导出 ' + result.extractedCount.toLocaleString('zh-CN') + ' 个文件'}
      {!!result.failedCount && <span>，失败 {result.failedCount} 个</span>}
      {!!result.errors.length && <pre className="mt-2 max-h-32 overflow-auto whitespace-pre-wrap break-all text-xs">
        {result.errors.join('\n')}
      </pre>}
    </div>
    {result.outputDir && <>
      <p className="caption select-text break-all">{result.outputDir}</p>
      <button className="btn primary" disabled={folder.busy} onClick={() => folder.run(async () => {
        await api.openOutputFolder(result.outputDir)
      })}>{folder.busy ? <Spinner /> : <FolderOpen size={16} />}打开输出文件夹</button>
    </>}
  </div>
}

export function ExtractDialog({ source, entryNames, total, close }: {
  source: ArchiveSource, entryNames: string[] | null, total: number, close: () => void
}) {
  const [path, setPath] = useState('')
  const [flags, setFlags] = useState({ convertImages: true, convertAudio: true, decompilePsb: true })
  const [result, setResult] = useState<ExtractResponse>()
  const picker = useTask()
  const extract = useTask()
  const busy = picker.busy || extract.busy
  return <StudioDialog title={result ? '导出结果' : entryNames ? '导出选中' : '整包导出'} busy={busy} close={close}>
    <div className="path flex items-center gap-3">
      <Archive className="text-violet-300" size={20} />
      <div className="min-w-0">
        <p className="truncate" title={source.archivePath}>{source.archivePath.split(/[\\/]/).pop()}</p>
        <p className="caption">{entryNames ? '已选' : '全部'} {(entryNames?.length ?? total).toLocaleString('zh-CN')} 个文件</p>
      </div>
    </div>
    {result ? <ExtractResult result={result} /> :
      <fieldset className="min-w-0 space-y-5" disabled={busy}>
        <div className="space-y-2">
          <label htmlFor="output-dir">输出目录</label>
          <div className="flex gap-2">
            <input id="output-dir" className="field" value={path} onChange={e => setPath(e.target.value)}
              placeholder="留空使用默认输出目录 / 封包名" />
            <button className="btn" onClick={() => picker.run(async () => {
              const picked = await api.folder('选择输出文件夹')
              if (picked) setPath(picked)
            })}>{picker.busy ? <Spinner /> : <FolderOpen size={16} />}选择文件夹</button>
          </div>
        </div>
        <div className="space-y-3 rounded-xl bg-surface-850 p-4 shadow-[inset_0_1px_0_#ffffff0d] text-[13px]">
          {options.map(([key, label]) => <label key={key} className="flex cursor-pointer items-center gap-3">
            <input type="checkbox" checked={flags[key]} className="size-4 cursor-pointer accent-accent"
              onChange={() => setFlags(prev => ({ ...prev, [key]: !prev[key] }))} />{label}
          </label>)}
        </div>
        <div className="flex justify-end gap-2">
          <button className="btn" onClick={close}>取消</button>
          <button className="btn primary" onClick={() => extract.run(async () => {
            setResult(await api.extractEntries({ ...source, entryNames, ...flags, outputDir: path.trim() || null }))
          })}>{extract.busy ? <><Spinner />正在导出…</> : <><Download size={16} />开始导出</>}</button>
        </div>
      </fieldset>}
  </StudioDialog>
}
