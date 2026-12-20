export interface ArchiveFileInfo {
  name: string
  relativePath: string
  fullPath: string
  sizeBytes: number
  extension: string
}

export type PlayStatus = 'unplayed' | 'playing' | 'finished' | 'shelved'
export type LaunchMode = 'direct' | 'locale_remulator' | 'locale_emulator'

export interface CharacterEntry {
  name: string
  aliases: string[]
  cv?: string | null
  cvSource?: string | null
  role?: string | null
  imageUrl?: string | null
}

export interface GameItem {
  id: string
  title: string
  folderPath: string
  exePath: string
  candidateExes: string[]
  engine: string
  engineConfidence: 'high' | 'medium' | 'low'
  engineEvidence: string[]
  unpackerHint: string
  archiveFiles: ArchiveFileInfo[]
  peProductName?: string | null
  peCompanyName?: string | null
  peFileDescription?: string | null
  originalTitle?: string | null
  developer?: string | null
  releaseDate?: string | null
  description?: string | null
  vndbId?: string | null
  bangumiId?: string | null
  metadataSource?: string | null
  sourceUrl?: string | null
  ymgalId?: string | null
  cngalId?: string | null
  vndbRating?: number | null
  vndbVotes?: number | null
  bangumiRating?: number | null
  bangumiVotes?: number | null
  characters: CharacterEntry[]
  manualCvMap: Record<string, string>
  manualMatchSource?: string | null
  manualMatchId?: string | null
  metadataUpdatedAt?: string | null
  titleLocked: boolean
  developerLocked: boolean
  coverLocked: boolean
  coverUrl?: string | null
  coverPath?: string | null
  playStatus: PlayStatus
  rating: number
  tags: string[]
  notes: string
  playtimeSeconds: number
  launchCount: number
  lastPlayedAt?: string | null
  addedAt: string
  launchMode: LaunchMode
  launchArgs: string
  runMagpie: boolean
  runTranslator: boolean
  customSavePath?: string | null
  guessedSavePaths: string[]
  isRunning: boolean
}

export interface AppSettings {
  proxyUrl: string
  bangumiToken: string
  libraryRoots: string[]
  localeRemulatorPath: string
  localeEmulatorPath: string
  magpiePath: string
  translatorPath: string
  unpackOutputRoot: string
  rulesDirectory: string
}

export interface ScanResult {
  addedCount: number
  updatedCount: number
  totalCount: number
  errors: string[]
}

export interface MoeShelfImportResult {
  ok: boolean
  addedCount: number
  updatedCount: number
  skippedMissingCount: number
  coversImported: number
  playtimeImported: number
  totalCount: number
  errors: string[]
  error?: string | null
}

export interface RulePackStatus {
  rulesDirectory: string
  hasFormatsDat: boolean
  formatsDatSize: number
  formatsDatModified?: string | null
  hxNamesFiles: string[]
}

export type Page = 'library' | 'unpacker' | 'settings'
export type GamePatch = Partial<Pick<GameItem,
  'originalTitle' | 'developer' | 'releaseDate' | 'description' | 'vndbId' | 'bangumiId' |
  'titleLocked' | 'developerLocked' | 'coverLocked' | 'title' | 'exePath' | 'playStatus' | 'rating' | 'tags' | 'notes' | 'launchMode' |
  'launchArgs' | 'runMagpie' | 'runTranslator' | 'customSavePath' | 'coverPath'>>

export interface ArchiveReport {
  gameId: string
  engine: string
  engineConfidence: string
  engineEvidence: string[]
  unpackerHint: string
  archives: ArchiveFileInfo[]
}

export interface UnpackEngineStatus {
  ready: boolean
  workerPath: string
  garbroReady: boolean
  freeMoteReady: boolean
  arcFormatCount: number
  imageFormatCount: number
  audioFormatCount: number
  schemeCount: number
  formatsDatPath: string
  error?: string | null
}

export interface SchemeItem {
  formatTag: string
  name: string
}

export type UnpackEntryKind = 'image' | 'audio' | 'psb' | 'text' | 'video' | 'other'

export interface UnpackEntry {
  index: number
  name: string
  type: string
  size: number
  offset: number
  extension: string
  kind: UnpackEntryKind
}

export interface OpenArchiveResponse {
  ok: boolean
  archivePath: string
  formatTag: string
  description: string
  schemeUsed?: string | null
  needsScheme: boolean
  notice?: string | null
  availableSchemes: string[]
  entries: UnpackEntry[]
  error?: string | null
}

export interface PsbLayerInfo {
  id: string
  name: string
  groupId?: string | null
  layerType: number
  left: number
  top: number
  width: number
  height: number
  opacity: number
  visible: boolean
  imageToken?: string | null
  imageUrl?: string | null
}

export interface PsbPreviewData {
  width: number
  height: number
  sourceType: string
  layers: PsbLayerInfo[]
}

export interface PreviewEntryResponse {
  ok: boolean
  entryName: string
  kind: 'image' | 'audio' | 'psb' | 'text' | 'binary'
  mimeType?: string | null
  fileToken?: string | null
  fileUrl?: string | null
  width?: number | null
  height?: number | null
  bpp?: number | null
  offsetX?: number | null
  offsetY?: number | null
  formatTag?: string | null
  encoding?: string | null
  text?: string | null
  hexPreview?: string | null
  size?: number | null
  psb?: PsbPreviewData | null
  error?: string | null
}

export interface ExtractResponse {
  ok: boolean
  extractedCount: number
  failedCount: number
  outputDir: string
  errors: string[]
}

export interface RecoverNamesResponse {
  ok: boolean
  rulesFile?: string | null
  archivesScanned: number
  scriptsMined: number
  totalEntries: number
  recoveredNames: number
  recoveredPaths: number
  uniqueNamesMatched: number
  uniquePathsMatched: number
  error?: string | null
}

export interface ExtractRequest {
  archivePath: string
  entryNames?: string[] | null
  outputDir?: string | null
  schemeName?: string | null
  convertImages: boolean
  convertAudio: boolean
  decompilePsb: boolean
}

export interface SearchCandidate {
  source: string
  id: string
  title: string
  originalTitle?: string | null
  coverUrl?: string | null
  released?: string | null
  developers: string[]
  rating?: number | null
  votecount?: number | null
  sourceUrl?: string | null
}

export interface SearchGroup {
  source: string
  candidates: SearchCandidate[]
  error?: string | null
}

export interface SearchResponse {
  ok: boolean
  source: string
  byId: boolean
  proxyFallback: boolean
  candidates: SearchCandidate[]
  results: SearchGroup[]
  error?: string | null
}

export interface ScrapeGameResponse {
  ok: boolean
  game: GameItem | null
  source?: string | null
  sourcesTried: string[]
  proxyFallback: boolean
  warning?: string | null
  error?: string | null
}

export interface CharactersResponse {
  ok: boolean
  characters: CharacterEntry[]
  incomplete: boolean
  error?: string | null
}

export interface CoverCandidate {
  url: string
  source: string
  released?: string | null
  relTitle?: string | null
  width?: number | null
  height?: number | null
  isCurrent: boolean
}

export interface BatchScrapeStatus {
  running: boolean
  total: number
  completed: number
  succeeded: number
  failed: number
  currentGameId?: string | null
  currentGameTitle?: string | null
  startedAt?: string | null
  finishedAt?: string | null
  errors: string[]
}

export interface NetworkTestEndpointResult {
  name: string
  ok: boolean
  latencyMs: number
  detail: string
}

export interface NetworkTestResult {
  ok: boolean
  proxyConfigured: boolean
  proxyUsed: boolean
  endpoints: NetworkTestEndpointResult[]
}
