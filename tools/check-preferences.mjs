// Условия запуска, сохранение настроек и сброс исключений проверяем только на изолированном стенде.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

function install(broken) {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) return
  const warn = console.warn
  console.warn = (...args) => {
    warn(...args)
    if (args.some(a => String(a).includes('derived_inert'))) warn(new Error().stack.replaceAll(/http:\/\/localhost:5199\/(?:node_modules\/\.vite\/deps\/)?/g, ''))
  }
  const sent = []
  let reply
  const host = {
    addEventListener(name, callback) { if (name === 'message') reply = callback },
    async postMessage({ id, cmd, args }) {
      sent.push({ cmd, args })
      const { answer } = await import('/src/lib/rehearsal.ts')
      if (cmd === 'forgive') await new Promise(resolve => setTimeout(resolve, 420))
      const data = await answer(cmd === 'forgive' ? 'hello' : cmd, args)
      if (cmd === 'hello') {
        data.preview = broken
        data.settingsError = broken ? 'Ошибка settings.json. Проверьте файл и перезапустите программу.' : null
      }
      if (cmd === 'hello' || cmd === 'settings') {
        const settings = cmd === 'hello' ? data.settings : data
        settings.ignored = broken ? [] : ['id1', 'id2']
        if (cmd === 'hello') settings.reducedMotion = false
      }
      reply({ data: { reply: id, data: cmd === 'forgive' ? { ...data.settings, ignored: [] } : data } })
    },
  }
  window.chrome.webview = host
  window.testHost = { host, sent }
}

async function check(broken) {
  if (location.origin !== 'http://localhost:5199' || !window.testHost || window.testHost.host !== window.chrome?.webview) throw Error('Нужен стенд')
  const { app } = await import(performance.getEntriesByType('resource').find(e => e.name.includes('/src/lib/state.svelte.ts')).name)
  const problems = []
  let total = 0
  const expect = (ok, reason) => { ++total; if (!ok) problems.push(reason) }
  const sent = cmd => window.testHost.sent.filter(x => x.cmd === cmd)
  const el = s => document.querySelector(s)
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms))
  const until = async (test, timeout = 4000) => {
    const end = performance.now() + timeout
    while (!test() && performance.now() < end) await wait(60)
    return !!test()
  }
  const visible = button => {
    if (!button) return false
    const r = button.getBoundingClientRect()
    return r.width >= 24 && r.height >= 24 && r.right <= innerWidth && r.bottom <= innerHeight && r.left >= 0 && r.top >= 0 &&
      button.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2))
  }
  const motion = () => el('button[aria-label="Уменьшить движение"]')
  const reset = () => [...document.querySelectorAll('main button')].find(b => /вернуть всё в поиск|сбросить исключения/i.test(b.innerText))
  const hold = b => b?.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true }))
  const result = () => ({ broken, width: innerWidth, height: innerHeight, total, problems })
  if (!await until(() => el('main') && app.ready)) throw Error('Нет загрузки')
  expect([...document.querySelectorAll('header button')].every(visible), 'Потеряны кнопки верхней строки')
  expect(el('nav').getBoundingClientRect().right <= el('.tools').getBoundingClientRect().left, 'Инструменты перекрывают меню')
  if (broken) {
    expect(/settings\.json/.test(el('main').innerText) && /перезапустите/i.test(el('main').innerText), 'На главной нет причины и инструкции')
    expect(motion()?.disabled && el('button[aria-label="Звук"]')?.disabled, 'Настройки доступны при ошибке чтения')
    app.go('quasar')
    await wait(900)
    expect(/settings\.json/.test(el('.panel .top').innerText) && !/без отладки/.test(el('.panel .top').innerText), 'Профиль путает сбой настроек с отладкой')
    expect(!el('button[role=switch]:enabled, .auto button:enabled, .hole button:enabled'), 'Можно применить профиль с нечитаемыми настройками')
    app.go('accretion')
    await wait(900)
    expect(el('.foot .eat')?.disabled && !sent('devour').length, 'Сбой загрузки исключений позволяет начать очистку')
    return result()
  }
  expect(visible(motion()) && motion().getAttribute('aria-pressed') === 'false', 'Уменьшение движения недоступно')
  motion()?.click()
  await wait(350)
  expect(sent('settings').length === 1 && sent('settings')[0].args.reducedMotion === true, 'Не сохраняется настройка движения')
  expect(app.calm && document.documentElement.dataset.calm === 'true' && motion()?.getAttribute('aria-pressed') === 'true', 'Переключатель не остановил движение')
  motion()?.click()
  await wait(300)
  expect(!app.calm && sent('settings').length === 2, 'Движение нельзя вернуть')
  app.systemCalm = true
  await wait(200)
  expect(motion()?.disabled && motion()?.getAttribute('aria-pressed') === 'true', 'Системное ограничение не показано')
  app.go('accretion')
  await wait(900)
  const scan = app.scan
  app.scan = null
  await wait(300)
  expect(visible(reset()) && /2\s+исключения/i.test(el('main').innerText), 'Исключения нельзя вернуть перед поиском')
  app.scan = scan
  await wait(900)
  reset()?.scrollIntoView({ block: 'center' })
  await wait(150)
  expect(visible(reset()), 'Исключения нельзя вернуть после поиска')
  app.preview = true
  await wait(150)
  expect(!reset() || reset().disabled, 'Доступен сброс в просмотре')
  app.preview = false
  await wait(150)
  reset()?.click()
  await wait(150)
  expect(!sent('forgive').length, 'Короткое нажатие сбросило все исключения')
  hold(reset())
  await wait(240)
  app.go('horizon')
  await wait(1350)
  expect(!sent('forgive').length, 'Сброс продолжился после перехода')
  app.go('accretion')
  await wait(850)
  const button = reset()
  if (!button) return result()
  button.scrollIntoView({ block: 'center' })
  hold(button)
  expect(await until(() => sent('forgive').length), 'Удержание не вернуло находки в поиск')
  expect(el('button.again')?.disabled && app.job === 'ignore', 'Поиск доступен до записи исключений')
  await until(() => !app.job)
  expect(!reset() && !app.settings.ignored.length && sent('forgive').length === 1, 'Сброс не применился или сработал дважды')
  expect(app.scan === scan && !app.picked.size && !sent('devour').length && !sent('scan').length, 'Сброс изменил уже просмотренный выбор или повторил скан')
  expect(/следующ|заново/i.test(el('.notice')?.innerText), 'Не объяснено, когда находки снова появятся')
  return result()
}

const port = process.argv[2] ?? '9333'
for (const size of [[1100, 700], [1704, 1032], [2560, 1440]]) for (const broken of [true, false]) {
  const go = `http://localhost:5199/?with=scan,quarantine&k=${Date.now()}`
  const input = JSON.stringify([{ size, go, before: `(${install})(${broken})`, wait: 1500 }, { eval: `(${check})(${broken})` }])
  const log = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 29000 }).trim()
  console.log(log)
  assert.doesNotMatch(log, /\[исключение\]|\[error\]|\[ошибка eval\]|derived_inert/)
  const { total, problems } = JSON.parse(log.split('\n').at(-1))
  assert.ok(total > 0)
  if (problems.length) process.exitCode = 1
}
