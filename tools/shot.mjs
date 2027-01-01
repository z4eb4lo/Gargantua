// Снимки интерфейса через протокол отладки Chrome: node tools/shot.mjs <порт> <сценарий.json | -> <папка>
// Сценарий: массив шагов { go?, eval?, wait?, shot?, size?, key?, click?: [x, y], move?: [x, y] }
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'

const [port, script, out = 'shots'] = process.argv.slice(2)
const steps = JSON.parse(script === '-' ? readFileSync(0, 'utf8') : readFileSync(script, 'utf8'))
mkdirSync(out, { recursive: true })

const pages = await (await fetch(`http://127.0.0.1:${port}/json`)).json()
const page = pages.find(p => p.type === 'page')
const ws = new WebSocket(page.webSocketDebuggerUrl)
await new Promise(r => ws.addEventListener('open', r, { once: true }))

let next = 1, live = false // до включения журнала браузер пересказывает старые ошибки прошлой страницы
const waiting = new Map()
ws.addEventListener('message', e => {
  const m = JSON.parse(e.data)
  if (m.id) { waiting.get(m.id)?.(m); waiting.delete(m.id) }
  else if (!live) return
  else if (m.method === 'Runtime.consoleAPICalled' && ['error', 'warning'].includes(m.params.type)) console.log(`[${m.params.type}]`, m.params.args.map(a => a.value ?? a.description).join(' ').slice(0, 600))
  else if (m.method === 'Runtime.exceptionThrown') console.log('[исключение]', (m.params.exceptionDetails.exception?.description ?? m.params.exceptionDetails.text).slice(0, 800))
})
const call = (method, params = {}) => new Promise(r => { const id = next++; waiting.set(id, r); ws.send(JSON.stringify({ id, method, params })) })
const sleep = ms => new Promise(r => setTimeout(r, ms))

await call('Runtime.enable')
live = true
await call('Page.enable')
// Без эмуляции страница не имеет фокуса документа: focus() не даёт событий и прокрутки.
await call('Emulation.setFocusEmulationEnabled', { enabled: true })
for (const s of steps) {
  if (s.size) await call('Emulation.setDeviceMetricsOverride', { width: s.size[0], height: s.size[1], deviceScaleFactor: 1, mobile: false })
  if (s.media) await call('Emulation.setEmulatedMedia', { features: s.media })
  if (s.go) {
    let before
    if (s.before) {
      if (new URL(s.go).origin !== 'http://localhost:5199') throw Error('Подмена условий запуска доступна только на стенде')
      const { result } = await call('Page.addScriptToEvaluateOnNewDocument', { source: `if (location.origin === 'http://localhost:5199') { ${s.before} }` })
      before = result.identifier
    }
    try { await call('Page.navigate', { url: s.go }); await sleep(300) }
    finally { if (before) await call('Page.removeScriptToEvaluateOnNewDocument', { identifier: before }) }
  }
  if (s.move) await call('Input.dispatchMouseEvent', { type: 'mouseMoved', x: s.move[0], y: s.move[1] })
  if (s.click) for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased']) await call('Input.dispatchMouseEvent', { type, x: s.click[0], y: s.click[1], button: type === 'mouseMoved' ? 'none' : 'left', clickCount: 1 })
  if (s.press) await call('Input.dispatchMouseEvent', { type: 'mousePressed', x: s.press[0], y: s.press[1], button: 'left', clickCount: 1 })
  if (s.release) await call('Input.dispatchMouseEvent', { type: 'mouseReleased', x: s.release[0], y: s.release[1], button: 'left', clickCount: 1 })
  if (s.key) for (const type of ['keyDown', 'keyUp']) await call('Input.dispatchKeyEvent', {
    type, key: s.key, code: s.code ?? s.key, windowsVirtualKeyCode: s.vk ?? 0,
    text: type === 'keyDown' && s.key === 'Enter' ? '\r' : undefined,
  })
  if (s.eval) {
    const r = await call('Runtime.evaluate', { expression: s.eval, awaitPromise: true, returnByValue: true })
    if (r.result?.exceptionDetails) console.log('[ошибка eval]', r.result.exceptionDetails.exception?.description ?? r.result.exceptionDetails.text)
    else if (r.result?.result?.value !== undefined) console.log(typeof r.result.result.value === 'string' ? r.result.result.value : JSON.stringify(r.result.result.value))
  }
  if (s.wait) await sleep(s.wait)
  if (s.shot) {
    const r = await call('Page.captureScreenshot', { format: s.shot.endsWith('.jpg') ? 'jpeg' : 'png', quality: s.shot.endsWith('.jpg') ? 88 : undefined, clip: s.clip ? { x: s.clip[0], y: s.clip[1], width: s.clip[2], height: s.clip[3], scale: s.clip[4] ?? 1 } : undefined })
    if (r.result?.data) writeFileSync(`${out}/${s.shot}`, Buffer.from(r.result.data, 'base64'))
    else console.log('снимок не удался', r.error?.message)
  }
}
ws.close()
