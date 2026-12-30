// Клавиатурный маршрут и отмена удержания. Не запускает работу на диске.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

async function check() {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) throw Error('Нужен стенд')
  const load = name => import(performance.getEntriesByType('resource').find(e => e.name.includes(`/src/lib/${name}.ts`)).name)
  const { app } = await load('state.svelte'), { Hold } = await load('hold.svelte')
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms))
  const el = s => document.querySelector(s), all = s => [...document.querySelectorAll(s)]
  const send = (target, key, options = {}) => {
    const event = new KeyboardEvent('keydown', { bubbles: true, cancelable: true, key, ...options })
    if (options.prevented) event.preventDefault()
    target.dispatchEvent(event)
  }
  const problems = []
  let total = 0
  const expect = (ok, message) => { ++total; if (!ok) problems.push(message) }
  for (let i = 0; i < 80 && !el('nav'); i++) await wait(100)
  const nav = all('nav button')
  expect(nav.length === 6 && nav.every((b, i) => b.getAttribute('aria-keyshortcuts') === String(i + 1)), 'У разделов не объявлены клавиши')
  for (const flag of ['ctrlKey', 'metaKey', 'altKey', 'shiftKey', 'repeat', 'isComposing', 'prevented']) {
    app.go('horizon')
    send(window, '2', { [flag]: true })
    expect(app.section === 'horizon', 'Лишнее переключение: ' + flag)
  }
  const field = document.createElement('textarea')
  document.body.append(field)
  app.go('horizon')
  send(field, '4')
  expect(app.section === 'horizon', 'Цифра перехвачена у поля ввода')
  field.remove()
  for (const flags of [{ ctrlKey: true }, { altKey: true }, { metaKey: true }, { shiftKey: true }, { isComposing: true }, { prevented: true }, { repeat: true }, {}]) {
    const button = document.createElement('button')
    let fired = 0
    const detach = new Hold({ seconds: .1, done: () => { fired++ } }).on(button)
    send(button, 'Enter', flags)
    await wait(340)
    detach()
    expect(fired === (Object.keys(flags).length ? 0 : 1), `Удержание Enter: ${Object.keys(flags)[0] ?? 'обычное'}`)
  }
  const outgoing = document.createElement('div')
  const action = outgoing.appendChild(document.createElement('button'))
  document.body.append(outgoing)
  let stale = 0, committed = false
  const release = new Hold({
    seconds: .14, able: () => { if (outgoing.inert) stale++; return true }, done: () => { committed = true },
  }).on(action)
  send(action, 'Enter')
  outgoing.inert = true
  await wait(340)
  release()
  outgoing.remove()
  expect(!committed && !stale, 'Действие продолжается на исчезающей панели')
  app.go('horizon')
  app.part = 'cpu'
  app.opened = app.scan.findings[0].id
  for (const [number, label] of [[3, 'Квазар'], [4, 'Железо']]) {
    send(window, String(number))
    await wait(920)
    const tabs = all('[role=tab]'), panel = el('[role=tabpanel]')
    expect(document.activeElement === nav[number - 1] && el('nav [aria-current=page]') === document.activeElement, `${label}: фокус не следует за разделом`)
    expect(tabs.length >= 3 && panel?.id && panel.tabIndex === 0 && tabs.every(t => t.id && t.getAttribute('aria-controls') === panel.id), `${label}: нет связи с содержимым вкладок`)
    const first = tabs[0], last = tabs.at(-1)
    first.focus()
    const checkTab = async (key, next, options = {}) => {
      send(document.activeElement, key, options)
      await wait(100)
      expect(document.activeElement === next && next.getAttribute('aria-selected') === 'true' && next.tabIndex === 0, `${label}: ${key} ${Object.keys(options)}`)
      expect(panel?.getAttribute('aria-labelledby') === next.id && !!next.id && tabs.filter(t => t.tabIndex === 0).length === 1, `${label}: подпись после ${key}`)
    }
    await checkTab('End', last)
    await checkTab('Home', first)
    await checkTab('ArrowLeft', last)
    await checkTab('ArrowRight', first)
    await checkTab('ArrowRight', first, { altKey: true })
    await checkTab('ArrowRight', first, { prevented: true })
    panel.focus()
    expect(document.activeElement === panel && getComputedStyle(panel).maskImage === 'none', `${label}: маска скрывает рамку фокуса`)
    if (number === 3) {
      send(window, 'Escape')
      expect(app.section === 'horizon', 'Escape перехвачен другим разделом')
    }
  }
  app.go('horizon')
  await wait(270)
  send(window, '2')
  await wait(880)
  const target = el('.group .title')
  if (target?.getAttribute('aria-expanded') !== 'true') target?.click()
  await wait(390)
  expect(app.opened && target?.getAttribute('aria-expanded') === 'true', 'Не открылись подробности находки')
  send(window, 'Escape')
  expect(app.section === 'accretion' && !app.opened, 'Escape не закрыл подробности')
  send(window, 'Escape')
  expect(app.section === 'horizon', 'Escape не вернул на главную')
  return { size: [innerWidth, innerHeight], total, problems }
}

for (const size of [[1100, 700], [1704, 1032], [2560, 1440]]) {
  const go = `http://localhost:5199/?with=scan&speed=40&k=${Date.now()}`
  const input = JSON.stringify([{ size, go, wait: 1500 }, { eval: `(${check})()` }])
  const log = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), process.argv[2] ?? '9333', '-'], { encoding: 'utf8', input, timeout: 27000 }).trim()
  console.log(log)
  assert.doesNotMatch(log, /\[исключение\]|\[error\]|\[ошибка eval\]/)
  const { total, problems } = JSON.parse(log.split('\n').at(-1))
  assert.ok(total > 0)
  if (problems.length) process.exitCode = 1
}
