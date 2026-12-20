import { useCallback, useEffect, useRef, useState } from 'react'
import { api } from './api'
import { message, pathKey } from './utils'
import type { UpdateCharacters } from './components/CharacterGrid'
import type { BatchScrapeStatus, GameItem, Page } from './types'
import { Sidebar } from './components/Sidebar'
import { LibraryView } from './components/LibraryView'
import { GameDetailModal } from './components/GameDetailModal'
import { SettingsView } from './components/SettingsView'
import { UnpackerView } from './components/UnpackerView'
import { ToastProvider, useTask, useToast } from './components/Toast'

export default function App() {
  return <ToastProvider><Workspace /></ToastProvider>
}

function useBatchScrape(refresh: () => Promise<void>) {
  const toast = useToast()
  const task = useTask()
  const [status, setStatus] = useState<BatchScrapeStatus>()
  const [stopping, setStopping] = useState(false)
  const refreshed = useRef(0)
  const sequence = useRef(0)

  const accept = useCallback((next: BatchScrapeStatus) => {
    setStatus(next)
    if (!next.running) setStopping(false)
    if (!next.running || next.completed - refreshed.current >= 3) {
      refreshed.current = next.completed
      void refresh()
    }
  }, [refresh])

  const running = status?.running
  useEffect(() => {
    let active = true
    let pending = false
    let warned = false
    async function check() {
      if (pending) return
      pending = true
      const version = sequence.current
      try {
        const next = await api.batchScrapeStatus()
        if (active && version === sequence.current && (running || next.running)) accept(next)
        warned = false
      } catch (err) {
        if (active && !warned) toast('无法获取刮削进度，' + message(err), 'warning')
        warned = true
      } finally { pending = false }
    }
    if (!running) {
      if (running === undefined) void check()
      return () => { active = false }
    }
    const timer = setInterval(check, 1500)
    return () => { active = false; clearInterval(timer) }
  }, [running, accept, toast])

  function start() {
    void task.run(async () => {
      sequence.current++
      const next = await api.startBatchScrape(true)
      refreshed.current = 0
      if (!next.total) {
        setStatus(undefined)
        toast('游戏库中的元数据已齐全，无需刮削', 'info')
      } else accept(next)
    })
  }

  function cancel() {
    void task.run(async () => {
      const next = await api.cancelBatchScrape()
      sequence.current++
      setStopping(next.running)
      accept(next)
    })
  }

  return { status, stopping, busy: task.busy, start, cancel, dismiss: () => setStatus(undefined) }
}

function Workspace() {
  const toast = useToast()
  const [page, navigate] = useState<Page>('library')
  const [games, setGames] = useState<GameItem[]>([])
  const [ready, setReady] = useState(false)
  const [error, setError] = useState('')
  const [detailId, setDetailId] = useState('')
  const [studioSession, restartStudio] = useState(0)
  const [target, setTarget] = useState('')
  const [coverVersions, setCoverVersions] = useState<Record<string, number>>({})
  const [launching, setLaunching] = useState<string[]>([])
  const [scanning, setScanning] = useState(false)
  const adding = useTask()
  const revision = useRef(0)
  const loaded = useRef(false)

  const refresh = useCallback(async (poll = false) => {
    const version = poll ? revision.current : ++revision.current
    try {
      const list = await api.games()
      if (version !== revision.current) return
      if (poll && loaded.current) {
        const byId = new Map(list.map(game => [game.id, game]))
        setGames(prev => {
          let changed = false
          const next = prev.map(game => {
            const live = byId.get(game.id)
            if (!live || (live.isRunning === game.isRunning && live.playtimeSeconds === game.playtimeSeconds)) return game
            changed = true
            return { ...game, isRunning: live.isRunning, playtimeSeconds: live.playtimeSeconds }
          })
          return changed ? next : prev
        })
      } else {
        setGames(list)
        loaded.current = true
        setReady(true)
      }
      setError('')
    } catch (err) {
      if (version === revision.current && (!poll || !loaded.current)) setError(message(err))
    }
  }, [])

  useEffect(() => {
    let pending = false
    void refresh()
    const timer = setInterval(async () => {
      if (pending) return
      pending = true
      try { await refresh(true) } finally { pending = false }
    }, 15000)
    return () => clearInterval(timer)
  }, [refresh])

  const batch = useBatchScrape(refresh)

  const updateCharacters: UpdateCharacters = (original, characters, manual) => {
    setGames(prev => prev.map(game => {
      if (game.id !== original.id || game.metadataUpdatedAt !== original.metadataUpdatedAt) return game
      if (!manual) return { ...game, characters }
      // The CV endpoint returns the cast only. Mirror NormalizeCharName for the local map.
      const key = manual.name.normalize('NFKC').toLowerCase().replace(/[\s·・-]/g, '')
      const manualCvMap = { ...game.manualCvMap }
      if (manual.cv) manualCvMap[key] = manual.cv
      else delete manualCvMap[key]
      return { ...game, characters, manualCvMap }
    }))
  }

  function update(item: GameItem, bumpCover = false) {
    if (bumpCover) setCoverVersions(prev => ({ ...prev, [item.id]: Date.now() }))
    revision.current++
    setGames(prev => prev.some(g => g.id === item.id)
      ? prev.map(g => g.id === item.id ? { ...item, isRunning: g.isRunning || item.isRunning } : g) : [item, ...prev])
  }

  async function scan() {
    setScanning(true)
    try {
      const result = await api.scan()
      const { addedCount, updatedCount, totalCount, errors } = result
      const summary = `扫描完成，新增 ${addedCount} 款，更新 ${updatedCount} 款，共 ${totalCount} 款`
      if (errors.length) toast(summary + `\n${errors.length} 个问题\n` + errors.join('\n'), 'warning')
      else toast(summary)
      await refresh()
    } catch (err) { toast('扫描失败，' + message(err), 'error') }
    finally { setScanning(false) }
  }

  function add(root: boolean, reset: () => void) {
    void adding.run(async () => {
      const path = await api.folder(root ? '选择游戏库根目录' : '选择单个游戏目录')
      if (!path) return
      if (root) {
        const settings = await api.settings()
        if (!settings.libraryRoots.some(p => pathKey(p) === pathKey(path))) {
          await api.saveSettings({ ...settings, libraryRoots: [...settings.libraryRoots, path] })
          toast('已添加游戏库根目录')
        }
        reset()
        await scan()
      } else {
        const item = await api.add(path)
        update(item)
        reset()
        toast('已添加《' + item.title + '》')
      }
    })
  }

  async function launch(game: GameItem) {
    if (game.isRunning || launching.includes(game.id)) return
    setLaunching(prev => [...prev, game.id])
    try {
      await api.launch(game.id)
      revision.current++
      setGames(prev => prev.map(g => g.id === game.id
        ? { ...g, isRunning: true, lastPlayedAt: new Date().toISOString(), launchCount: g.launchCount + 1 } : g))
      toast('已启动《' + game.title + '》')
    } catch (err) { toast('启动失败，' + message(err), 'error') }
    finally { setLaunching(prev => prev.filter(id => id !== game.id)) }
  }

  useEffect(() => {
    function shortcut(event: KeyboardEvent) {
      if (!event.ctrlKey || event.key.toLowerCase() !== 'k' || event.isComposing) return
      event.preventDefault()
      const scope = document.querySelector('dialog[open]') ?? document
      const inputs = Array.from(scope.querySelectorAll<HTMLInputElement>('input[type="search"]'))
      const search = inputs.find(input => input.closest('.studio-preview')?.contains(document.activeElement) && input.offsetWidth)
        ?? inputs.find(input => input.offsetWidth)
      search?.focus()
      search?.select()
    }
    window.addEventListener('keydown', shortcut)
    return () => window.removeEventListener('keydown', shortcut)
  }, [])

  function unpackGame(id: string) {
    if (page === 'unpacker' && target !== id) restartStudio(n => n + 1)
    setTarget(id)
    navigate('unpacker')
    setDetailId('')
  }

  const detail = games.find(g => g.id === detailId)
  const busy = scanning || adding.busy
  return <div className="flex h-full">
    <Sidebar page={page} navigate={navigate} games={games} open={setDetailId} />
    <main className="flex min-w-0 flex-1 flex-col">
      {error && <div className="flex items-center justify-between gap-3 bg-rose-400/10 px-6 py-2 text-rose-200" role="alert">
        游戏库加载失败，{error}<button className="btn" onClick={() => refresh()}>重试</button>
      </div>}
      <div className={page === 'library' ? 'view' : 'hidden'}>
        <LibraryView {...{ games, batch, scanning, scan, add, launching, launch, unpackGame, coverVersions }} busy={busy || !ready} open={setDetailId}
          loading={!ready && !error} failed={!ready && !!error} />
      </div>
      {page === 'settings' && <SettingsView scan={scan} imported={async () => { await refresh(); setCoverVersions(prev => ({ ...prev, _all: Date.now() })) }} busy={busy} />}
      {page === 'unpacker' && <UnpackerView key={studioSession} games={games} selectedGameId={target} select={setTarget}
        onGameUpdated={item => update(item, true)} />}
    </main>
    {detail && <GameDetailModal key={detail.id} game={detail} close={() => setDetailId('')}
      coverVersion={coverVersions[detail.id]}
      updateCharacters={updateCharacters}
      launching={launching.includes(detail.id)} launch={launch} update={update}
      remove={() => {
        revision.current++
        setGames(prev => prev.filter(g => g.id !== detail.id))
        setDetailId('')
      }}
      unpack={() => unpackGame(detail.id)} />}
  </div>
}
