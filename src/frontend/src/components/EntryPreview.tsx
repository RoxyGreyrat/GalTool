import { useEffect, useState } from 'react'
import { AudioLines, Copy, Download, Layers3, Monitor, RotateCw, WrapText } from 'lucide-react'
import { api } from '../api'
import type { ExtractResponse, PreviewEntryResponse, UnpackEntry } from '../types'
import { fileSize, message } from '../utils'
import { Empty, Spinner } from './Controls'
import { ExtractResult, type ArchiveSource } from './ExtractDialog'
import { PsbCompositor } from './PsbCompositor'
import { CoverButton, ImageStage, StudioDialog, type CoverTarget } from './StudioControls'
import { useTask, useToast } from './Toast'

function ImagePreview({ data }: { data: PreviewEntryResponse }) {
  const [size, setSize] = useState({ width: data.width || 1, height: data.height || 1 })
  const [loading, setLoading] = useState(true)
  const [failed, fail] = useState(false)
  const { width, height } = size
  if (failed || !data.fileUrl) return <Empty>无法载入图片，请重新预览</Empty>
  return <div className="view relative">
    <ImageStage width={width} height={height}
      metadata={[width + ' × ' + height, data.bpp && data.bpp + '-bit', data.formatTag].filter(Boolean).join(' · ')}>
      <img src={data.fileUrl} alt={data.entryName} draggable={false} onError={() => fail(true)}
        onLoad={e => {
          setSize({ width: data.width || e.currentTarget.naturalWidth, height: data.height || e.currentTarget.naturalHeight })
          setLoading(false)
        }} />
    </ImageStage>
    {loading && <div className="absolute inset-0 grid place-items-center bg-surface-950/80"><Spinner /></div>}
  </div>
}

function PreviewContent({ data, entry, source, siblings, onCompose, ...cover }: CoverTarget & {
  data: PreviewEntryResponse, entry: UnpackEntry, source: ArchiveSource,
  siblings?: UnpackEntry[], onCompose?: (items: UnpackEntry[], focusName?: string) => void
}) {
  const task = useTask()
  const toast = useToast()
  const [wrap, setWrap] = useState(false)
  const [result, setResult] = useState<ExtractResponse>()
  const { kind, fileUrl, fileToken, psb } = data
  if (kind === 'psb' && psb) return <PsbCompositor data={psb} name={entry.name} {...cover} />
  const image = kind === 'image'
  const audio = kind === 'audio'
  const button = <button className="btn primary" disabled={task.busy} onClick={() => task.run(async () => {
    setResult(await api.extractEntries({ ...source, entryNames: [entry.name], outputDir: null,
      convertImages: image, convertAudio: audio, decompilePsb: false }))
  })}>{task.busy ? <Spinner /> : <Download size={16} />}{image ? '导出 PNG' : audio ? '导出音频' : kind === 'text' ? '导出文本' : '导出原始文件'}</button>
  return <>
    {result && <StudioDialog title="导出结果" busy={false} close={() => setResult(undefined)}>
      <ExtractResult result={result} />
    </StudioDialog>}
    {kind === 'text' ? <>
      <div className="studio-actions">
        <span className="badge mr-auto max-w-full bg-amber-300/10 text-amber-200"><span className="truncate">{data.encoding || '未知编码'}</span></span>
        <button className="view-mode" title="自动换行" aria-label="自动换行" aria-pressed={wrap} onClick={() => setWrap(!wrap)}><WrapText size={16} /></button>
        <button className="btn" disabled={task.busy} onClick={() => task.run(async () => {
          await navigator.clipboard.writeText(data.text ?? '')
          toast('文本已复制')
        })}><Copy size={15} />复制内容</button>
        {button}
      </div>
      <div className="studio-code px-0">
        <code className={'block ' + (wrap ? 'whitespace-pre-wrap [overflow-wrap:anywhere]' : 'w-max min-w-full whitespace-pre')}>
          {(data.text || '文件内容为空').split(/\r\n?|\n/).map((line, i) =>
            <span key={i} className="code-line" data-line={i + 1}>{line}</span>)}
        </code>
      </div>
    </> : image ? <>
      <div className="studio-actions">
        {button}
        {!!siblings && siblings.length >= 2 && onCompose && (
          <button className="btn border-accent/35 bg-accent/15 text-violet-200 hover:bg-accent/25"
            title="自动加载同组底图与表情差分图层进行实时叠加合成"
            onClick={() => onCompose(siblings, entry.name)}>
            <Layers3 size={15} />差分合成 ({siblings.length})
          </button>
        )}
        <CoverButton {...cover} disabled={!fileToken} save={id => api.setCoverFromToken(id, fileToken!)} />
        <span className="caption ml-auto truncate">{[data.formatTag, data.bpp && data.bpp + '-bit'].filter(Boolean).join(' · ')}</span>
      </div>
      <ImagePreview data={data} />
    </> : audio ? <div className="studio-glow flex flex-1 overflow-auto p-4">
      <div className="panel m-auto w-full min-w-0 max-w-md space-y-5 text-center">
        <div className="mx-auto grid size-24 place-items-center rounded-full border border-violet-300/20 bg-gradient-to-br from-violet-400/30 via-indigo-500/10 to-sky-400/20 text-violet-200 shadow-[0_0_50px_#7c6cf62b] ring-4 ring-white/[.03]">
          <AudioLines size={42} strokeWidth={1.5} />
        </div>
        <div>
          <h3 className="mb-2 truncate text-base font-semibold" title={entry.name}>{entry.name.split(/[\\/]/).pop()}</h3>
          <span className="badge bg-emerald-400/10 text-emerald-300">{data.formatTag || entry.extension.replace(/^\./, '').toUpperCase() || data.mimeType || '音频'}</span>
        </div>
        {fileUrl ? <audio controls autoPlay={false} src={fileUrl} className="h-10 w-full accent-accent" onError={() => toast('音频无法播放，可尝试导出', 'warning')} />
          : <p className="muted">此音频暂时无法播放</p>}
        {button}
      </div>
    </div> : <>
      <div className="studio-actions"><span className="caption mr-auto">十六进制预览</span>{button}</div>
      <pre className="studio-code">{data.hexPreview || '此文件暂无预览'}</pre>
    </>}
  </>
}

export function EntryPreview({ entry, source, siblings, onCompose, ...cover }: CoverTarget & {
  entry: UnpackEntry, source: ArchiveSource,
  siblings?: UnpackEntry[], onCompose?: (items: UnpackEntry[], focusName?: string) => void
}) {
  const [data, setData] = useState<PreviewEntryResponse>()
  const [error, fail] = useState('')
  const [attempt, retry] = useState(0)
  const { archivePath, schemeName } = source
  useEffect(() => {
    let active = true
    fail('')
    api.previewEntry(archivePath, entry.name, schemeName)
      .then(value => { if (active) setData(value) })
      .catch(err => { if (active) fail(message(err)) })
    return () => { active = false }
  }, [archivePath, entry.name, schemeName, attempt])
  return <>
    <header className="flex h-11 shrink-0 items-center gap-2 border-b border-white/[.06] px-4">
      <Monitor size={17} className="text-accent-hover" />
      <h2 className="flex-1 truncate font-semibold" title={entry.name}>{entry.name}</h2>
      <span className="caption">{fileSize(data?.size ?? entry.size)}</span>
    </header>
    {error ? <Empty><p className="break-all">{error}</p>
      <button className="btn" onClick={() => retry(n => n + 1)}><RotateCw size={15} />重新预览</button>
    </Empty> : !data ? <Empty><Spinner />正在生成预览…</Empty> :
      <PreviewContent data={data} entry={entry} source={source} siblings={siblings} onCompose={onCompose} {...cover} />}
  </>
}
