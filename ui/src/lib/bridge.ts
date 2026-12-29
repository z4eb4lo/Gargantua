// Связь с движком. В окне программы это WebView2, на стенде разработчика подставной движок с записанными ответами.

interface Host { postMessage(message: unknown): void; addEventListener(type: 'message', fn: (e: { data: any }) => void): void }

const host: Host | undefined = (window as any).chrome?.webview
let next = 1
const waiting = new Map<number, { yes(v: any): void; no(e: Error): void }>()
const ears = new Map<string, Set<(data: any) => void>>()

host?.addEventListener('message', e => {
  const m = e.data
  if (m.event) emit(m.event, m.data)
  else if (m.reply) {
    const w = waiting.get(m.reply)
    waiting.delete(m.reply)
    if (m.error) w?.no(new Error(m.error))
    else w?.yes(m.data)
  }
})

export function emit(event: string, data: any) { ears.get(event)?.forEach(fn => fn(data)) }

export function on<T>(event: string, fn: (data: T) => void) {
  const set = ears.get(event) ?? new Set()
  ears.set(event, set.add(fn))
  return () => { set.delete(fn) }
}

export async function ask<T = void>(cmd: string, args?: object): Promise<T> {
  if (import.meta.env.DEV && !host) return (await import('./rehearsal')).answer(cmd, args) as Promise<T>
  return new Promise<T>((yes, no) => {
    const id = next++
    waiting.set(id, { yes, no })
    host!.postMessage({ id, cmd, args })
  })
}
