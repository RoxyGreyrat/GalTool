import type { AppSettings, ArchiveReport, GameItem, GamePatch, MoeShelfImportResult, RulePackStatus, ScanResult } from './types'
import type { ExtractRequest, ExtractResponse, OpenArchiveResponse, PreviewEntryResponse, RecoverNamesResponse, SchemeItem, UnpackEngineStatus } from './types'
import type { BatchScrapeStatus, CharactersResponse, CoverCandidate, NetworkTestResult, ScrapeGameResponse, SearchResponse } from './types'

async function request<T>(path: string, method = 'GET', body?: unknown): Promise<T> {
  let response: Response
  try {
    response = await fetch('/api' + path, {
      method, cache: 'no-store',
      headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    })
  } catch {
    throw new Error('无法连接到 GalTool 服务，请检查服务是否在运行。')
  }
  const text = await response.text()
  let data
  try {
    data = JSON.parse(text)
  } catch {
    throw new Error(response.ok ? '服务返回了无效数据' : `请求失败（${response.status}）`)
  }
  // These replies carry actionable state even when the worker reports failure.
  if (path === '/metadata/test-network' && Array.isArray(data?.endpoints)) return data as T
  if (path === '/unpack/open' && data?.needsScheme === true) return data as T
  if (path === '/unpack/extract' && typeof data?.extractedCount === 'number' && Array.isArray(data.errors)) return data as T
  if (!response.ok || data?.ok === false) {
    throw new Error(data?.error || data?.message || data?.detail || (typeof data === 'string' && data) || `操作失败（${response.status}）`)
  }
  return data as T
}

const game = (id: string) => '/games/' + encodeURIComponent(id)
async function pick(kind: 'folder' | 'file', title: string, filter?: string) {
  const result = await request<{ cancelled: boolean, path?: string }>(
    '/dialog/pick-' + kind, 'POST', { title, filter })
  return result.cancelled ? undefined : result.path
}

export const api = {
  games: () => request<GameItem[]>('/games'),
  game: (id: string) => request<GameItem>(game(id)),
  patch: (id: string, fields: GamePatch) => request<GameItem>(game(id), 'PATCH', fields),
  remove: (id: string) => request<{ ok: boolean }>(game(id), 'DELETE'),
  add: (folderPath: string) => request<GameItem>('/games/add-folder', 'POST', { folderPath }),
  scan: () => request<ScanResult>('/scan', 'POST'),
  importMoeShelf: (dataDir: string) => request<MoeShelfImportResult>('/import/moeshelf', 'POST', { dataDir }),
  launch: (id: string) => request<{ ok: boolean, pid: number, error?: string }>(game(id) + '/launch', 'POST'),
  open: (id: string) => request<{ ok: boolean }>(game(id) + '/open-folder', 'POST'),
  icon: (id: string, version?: number) => '/api' + game(id) + '/icon' + (version ? '?v=' + version : ''),
  setCoverFromToken: (id: string, token: string) => request<GameItem>(game(id) + '/set-cover-from-token', 'POST', { token }),
  setCoverFromDataUrl: (id: string, dataUrl: string) => request<GameItem>(game(id) + '/set-cover-from-dataurl', 'POST', { dataUrl }),
  scrapeGame: (id: string, force = false) => request<ScrapeGameResponse>(game(id) + '/scrape', 'POST', { force }),
  matchGame: (id: string, source: string, sourceId: string) =>
    request<ScrapeGameResponse>(game(id) + '/match', 'POST', { source, id: sourceId }),
  characters: (id: string, force = false) => request<CharactersResponse>(game(id) + '/characters?force=' + (force ? 1 : 0)),
  setManualCv: (id: string, characterName: string, cv: string) =>
    request<CharactersResponse>(game(id) + '/characters/cv', 'PUT', { characterName, cv }),
  covers: (id: string) => request<{ ok: boolean, covers: CoverCandidate[] }>(game(id) + '/covers'),
  setCoverFromUrl: (id: string, url: string) => request<GameItem>(game(id) + '/set-cover-from-url', 'POST', { url }),
  searchMetadata: (q: string, source = 'all') =>
    request<SearchResponse>('/metadata/search?' + new URLSearchParams({ q, source })),
  startBatchScrape: (onlyMissing = true, gameIds?: string[]) =>
    request<BatchScrapeStatus>('/metadata/batch-scrape', 'POST', { onlyMissing, gameIds }),
  batchScrapeStatus: () => request<BatchScrapeStatus>('/metadata/batch-scrape/status'),
  cancelBatchScrape: () => request<BatchScrapeStatus>('/metadata/batch-scrape/cancel', 'POST'),
  testNetwork: (proxyUrl?: string, bangumiToken?: string) =>
    request<NetworkTestResult>('/metadata/test-network', 'POST', { proxyUrl, bangumiToken }),
  imageProxy: (url: string) => '/api/metadata/image-proxy?url=' + encodeURIComponent(url),
  unpackStatus: () => request<UnpackEngineStatus>('/unpack/status'),
  unpackSchemes: (formatTag?: string, query?: string) => {
    const params = new URLSearchParams()
    if (formatTag) params.set('formatTag', formatTag)
    if (query) params.set('query', query)
    return request<{ schemes: SchemeItem[] }>('/unpack/schemes' + (params.size ? '?' + params : ''))
  },
  openArchive: (archivePath: string, schemeName?: string | null) =>
    request<OpenArchiveResponse>('/unpack/open', 'POST', { archivePath, schemeName }),
  previewEntry: (archivePath: string, entryName: string, schemeName?: string | null) =>
    request<PreviewEntryResponse>('/unpack/preview', 'POST', { archivePath, entryName, schemeName }),
  extractEntries: (body: ExtractRequest) => request<ExtractResponse>('/unpack/extract', 'POST', body),
  recoverNames: (archivePath: string) => request<RecoverNamesResponse>('/unpack/recover-names', 'POST', { archivePath }),
  saveComposedPng: (dataUrl: string, defaultFileName: string) =>
    request<{ ok: boolean, cancelled: boolean, savedPath?: string | null }>('/unpack/save-png', 'POST', { dataUrl, defaultFileName }),
  openOutputFolder: (path: string) => request<{ ok: boolean }>('/unpack/open-output', 'POST', { path }),
  archives: (id: string) => request<ArchiveReport>(game(id) + '/archives'),
  settings: () => request<AppSettings>('/settings'),
  saveSettings: (settings: AppSettings) => request<AppSettings>('/settings', 'PUT', settings),
  rules: () => request<RulePackStatus>('/rules'),
  importRule: (filePath: string) => request<RulePackStatus>('/rules/import', 'POST', { filePath }),
  folder: (title: string) => pick('folder', title),
  file: (title: string, filter = '可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*') => pick('file', title, filter),
}
