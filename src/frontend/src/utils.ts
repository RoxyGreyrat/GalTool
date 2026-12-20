import type { PlayStatus, UnpackEntry } from './types'

export const statuses: Record<PlayStatus, string> = {
  unplayed: '未玩', playing: '攻略中', finished: '已推完', shelved: '搁置',
}
export const statusKeys = Object.keys(statuses) as PlayStatus[]
export const statusColors = {
  unplayed: 'text-slate-300 bg-slate-400/10',
  playing: 'text-violet-300 bg-violet-400/10',
  finished: 'text-emerald-300 bg-emerald-400/10',
  shelved: 'text-amber-300 bg-amber-400/10',
}

export function playtime(seconds: number) {
  if (!seconds) return '未游玩'
  if (seconds < 60) return '不足 1 分钟'
  if (seconds < 3600) return Math.floor(seconds / 60) + ' 分钟'
  return Number((seconds / 3600).toFixed(1)) + ' 小时'
}

export function fileSize(bytes: number) {
  if (bytes < 1024) return bytes + ' B'
  const unit = Math.min(4, Math.floor(Math.log(bytes) / Math.log(1024)))
  return (bytes / 1024 ** unit).toFixed(1) + ' ' + ['B', 'KB', 'MB', 'GB', 'TB'][unit]
}

export function engineHue(engine: string) {
  if (/kirikiri|吉里吉里|krkr/i.test(engine)) return 263
  if (/unity/i.test(engine)) return 204
  if (/ren.?py/i.test(engine)) return 334
  if (/rpg/i.test(engine)) return 158
  if (/artemis|siglus/i.test(engine)) return 31
  return 228
}

export const pathKey = (path: string) => path.trim().replaceAll('/', '\\').replace(/\\+$/, '').toLowerCase()
export const message = (error: unknown) => error instanceof Error ? error.message : '操作失败，请重试'

function splitDirAndStem(name: string) {
  const norm = name.replaceAll('\\', '/')
  const slash = norm.lastIndexOf('/')
  const dir = slash >= 0 ? norm.slice(0, slash + 1).toLowerCase() : ''
  const file = slash >= 0 ? norm.slice(slash + 1) : norm
  const dot = file.lastIndexOf('.')
  const stem = (dot > 0 ? file.slice(0, dot) : file).toLowerCase()
  return { dir, file, stem }
}

/**
 * Find sibling diff images in the same folder/archive (e.g. akcg01b_a1..a3 + akcg01b_b1..b4,
 * ev01_base + ev01_face01, cg01a + cg01b). Base (larger) images sort first so overlays paint on top.
 */
export function findSiblingImages(target: UnpackEntry, all: UnpackEntry[], limit = 48): UnpackEntry[] {
  if (target.kind !== 'image') return []
  const { dir, stem } = splitDirAndStem(target.name)
  if (stem.length < 3) return []

  const prefixes: string[] = []
  const lastSep = Math.max(stem.lastIndexOf('_'), stem.lastIndexOf('-'))
  if (lastSep >= 3) prefixes.push(stem.slice(0, lastSep + 1))
  const firstSep = stem.search(/[_-]/)
  if (firstSep >= 3 && firstSep !== lastSep) prefixes.push(stem.slice(0, firstSep + 1))
  const digitMatch = stem.match(/^(.+?\d+)[a-z]\d*$/)
  if (digitMatch && digitMatch[1].length >= 3) prefixes.push(digitMatch[1])

  const sameDirImages = all.filter(e => e.kind === 'image' && splitDirAndStem(e.name).dir === dir)

  for (const prefix of prefixes) {
    const matched = sameDirImages.filter(e => {
      const s = splitDirAndStem(e.name).stem
      return s === prefix.replace(/[_-]$/, '') || s.startsWith(prefix)
    })
    if (matched.length >= 2 && matched.length <= limit) {
      return sortLayersBaseFirst(matched)
    }
  }
  return []
}

export function sortLayersBaseFirst(items: UnpackEntry[]): UnpackEntry[] {
  const maxSize = Math.max(...items.map(i => i.size), 1)
  return [...items].sort((a, b) => {
    const aBase = a.size >= maxSize * 0.4 ? 0 : 1
    const bBase = b.size >= maxSize * 0.4 ? 0 : 1
    if (aBase !== bBase) return aBase - bBase
    return a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' })
  })
}
