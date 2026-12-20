import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { CircleAlert, CircleCheck, Info, TriangleAlert, X } from 'lucide-react'
import { createPortal } from 'react-dom'
import { message } from '../utils'

const icons = { info: Info, success: CircleCheck, error: CircleAlert, warning: TriangleAlert }
type Kind = keyof typeof icons
type Notice = { id: number, text: string, kind: Kind }
const ToastContext = createContext<(text: string, kind?: Kind) => void>(() => {})
export const useToast = () => useContext(ToastContext)
export const ToastHost = createContext<(element: HTMLElement | null) => void>(() => {})

export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<Notice[]>([])
  const [host, setHost] = useState<HTMLElement | null>(null)
  const sequence = useRef(0)
  const notify = useCallback((text: string, kind: Kind = 'success') => {
    const id = ++sequence.current
    setItems(prev => [...prev.slice(-3), { id, text, kind }])
  }, [])
  const close = useCallback((id: number) => setItems(prev => prev.filter(item => item.id !== id)), [])
  return <ToastContext.Provider value={notify}>
    <ToastHost.Provider value={setHost}>{children}</ToastHost.Provider>
    {createPortal(<div className="toasts pointer-events-none fixed bottom-6 right-6 z-[100] grid w-[min(390px,90vw)] gap-3">
      {items.map(item => <Toast key={item.id} item={item} close={close} />)}
    </div>, host ?? document.body)}
  </ToastContext.Provider>
}

function Toast({ item, close }: { item: Notice, close: (id: number) => void }) {
  const { kind, text, id } = item
  const Icon = icons[kind]
  const [leaving, leave] = useState(false)
  useEffect(() => {
    const timer = setTimeout(() => leaving ? close(id) : leave(true), leaving ? 180 : kind === 'success' || kind === 'info' ? 3500 : 9000)
    return () => clearTimeout(timer)
  }, [id, kind, close, leaving])
  return <div role={kind === 'error' ? 'alert' : 'status'}
    className={(leaving ? 'translate-y-2 opacity-0' : 'enter') + ' panel pointer-events-auto flex items-start gap-3 rounded-xl bg-surface-800/90 p-4 text-[13px] shadow-2xl backdrop-blur-xl transition duration-150'}>
    <Icon size={19} className={{ info: 'text-sky-300', success: 'text-emerald-400', error: 'text-rose-400', warning: 'text-amber-300' }[kind]} />
    <span className="max-h-44 flex-1 overflow-auto whitespace-pre-wrap break-all">{text}</span>
    <button aria-label="关闭通知" className="muted hover:text-white" onClick={() => leave(true)}><X size={16} /></button>
  </div>
}

export function useTask() {
  const [busy, setBusy] = useState(false)
  const toast = useToast()
  async function run(fn: () => Promise<void>) {
    if (busy) return
    setBusy(true)
    try { await fn() }
    catch (error) { toast(message(error), 'error') }
    finally { setBusy(false) }
  }
  return { busy, run }
}
