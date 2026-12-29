// Команда живому приложению через протокол отладки: node tools/ask.mjs <порт> <команда> [аргументы JSON | @файл] [файл ответа]
import { readFileSync, writeFileSync } from 'node:fs'

const [port, cmd, raw = '{}', out] = process.argv.slice(2)
const args = raw.startsWith('@') ? readFileSync(raw.slice(1), 'utf8') : raw
const pages = await (await fetch(`http://127.0.0.1:${port}/json`)).json()
const ws = new WebSocket(pages.find(p => p.type === 'page').webSocketDebuggerUrl)
await new Promise(r => ws.addEventListener('open', r, { once: true }))

const expression = `new Promise((done, fail) => {
  const id = 900000 + Math.floor(Math.random() * 90000)
  const hear = e => {
    const m = typeof e.data === 'string' ? JSON.parse(e.data) : e.data
    if (m.reply !== id) return
    window.chrome.webview.removeEventListener('message', hear)
    m.error ? fail(new Error(m.error)) : done(JSON.stringify(m.data, null, 1))
  }
  window.chrome.webview.addEventListener('message', hear)
  window.chrome.webview.postMessage({ id, cmd: ${JSON.stringify(cmd)}, args: ${args} })
})`
ws.send(JSON.stringify({ id: 1, method: 'Runtime.evaluate', params: { expression, awaitPromise: true, returnByValue: true } }))
const answer = await new Promise(r => ws.addEventListener('message', e => { const m = JSON.parse(e.data); if (m.id === 1) r(m) }))
ws.close()
const failed = answer.result?.exceptionDetails
if (failed) { console.log('ошибка:', failed.exception?.description ?? failed.text); process.exit(1) }
const text = answer.result.result.value ?? 'null'
if (out) { writeFileSync(out, text); console.log(`${cmd}: ${text.length} символов -> ${out}`) }
else console.log(text)
