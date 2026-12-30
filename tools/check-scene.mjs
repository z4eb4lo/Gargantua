// Стенд с подставным движком. Отказы отрисовки и отключение движения без изменения настроек Windows.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

async function check(scenario) {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) throw Error('Нужен стенд')
  const load = name => import(performance.getEntriesByType('resource').find(e => e.name.includes(`/src/lib/${name}.ts`)).name)
  const { app } = await load('state.svelte')
  const { director } = await load('director')
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
  const until = async (predicate, ms = 5000) => {
    const end = performance.now() + ms
    while (!predicate() && performance.now() < end) await delay(50)
    return !!predicate()
  }
  const problems = []
  let total = 0
  const expect = (ok, reason) => { total++; if (!ok) problems.push(reason) }
  const el = s => document.querySelector(s)
  const visible = el => {
    if (!el) return false
    const r = el.getBoundingClientRect()
    return r.left >= 0 && r.right <= innerWidth && r.top >= 0 && r.bottom <= innerHeight && r.width >= 24 && r.height >= 24 &&
      el.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2))
  }
  const details = {}
  const result = () => ({ scenario, total, problems, ...(problems.length ? { details } : {}) })
  if (scenario === 'engine') {
    expect(await until(() => el('[role=alert]')?.innerText.includes('движок') || el('[role=alert]')?.innerText.includes('Движок')), 'Нет ошибки запуска')
    expect([...document.querySelectorAll('button')].some(b => visible(b) && /повтор|заново/i.test(b.innerText)), 'Нельзя повторить запуск без движка')
    expect(visible(el('button[aria-label="Спрятать в трей"]')), 'Нельзя закрыть окно после ошибки запуска')
    details.buttons = [...document.querySelectorAll('button')].map(b => [b.innerText, b.offsetWidth, b.offsetHeight])
    return result()
  }
  expect(await until(() => el('main') && app.ready), 'Окно не открылось')
  if (!el('main')) return result()
  if (scenario === 'fonts') return result()
  if (scenario === 'measuring') {
    let frames = 0
    const off = director.onframe(() => { frames++ })
    const requested = () => performance.getEntriesByType('resource').some(e => e.initiatorType === 'fetch' && /\.glb(\?|$)/.test(e.name))
    expect(await until(() => frames > 1), 'Нет кадров до замера')
    const { on } = await load('bridge')
    let activeAtStart
    const release = on('tune', () => { activeAtStart ??= director.stage?.animating })
    await app.tune()
    release()
    expect(activeAtStart === false, '3D ещё работает к первой пробе карты')
    expect(await until(() => director.stage?.animating), 'Калибровка не вернула сцену')
    for (const job of ['tune', 'bench', 'xray']) {
      app.job = job
      await delay(120)
      const start = frames
      if (job === 'tune') app.go('iron')
      await delay(800)
      expect(start === frames, `${job}: интерфейс потратил ${frames - start} кадров на измеряемой видеокарте`)
      expect(!requested(), `${job}: началась загрузка модели во время замера`)
      expect(visible(el('.picker button:nth-child(2)')), `${job}: нельзя выбрать деталь на паузе`)
      expect(/приостанов|на паузе/i.test(el('.model')?.innerText), `${job}: не объяснена пауза модели`)
    }
    app.visible = false
    app.job = null
    await delay(160)
    expect(!director.stage?.animating, 'Скрытое окно возобновило работу после замера')
    expect(!requested(), 'Скрытое окно начало загружать модель после замера')
    app.visible = true
    const paused = frames
    expect(await until(() => frames > paused && requested()), 'Сцена и модель не вернулись после замера')
    off()
    return result()
  }
  if (scenario === 'audio') {
    const { sound } = await load('sound')
    sound.on = true
    try { app.startScan() } catch (e) { details.error = e.message }
    expect(await until(() => !app.job && app.scan && app.picked.size), 'Отказ звукового устройства сорвал сканирование')
    return result()
  }
  if (scenario === 'render') {
    expect(!!director.stage, 'Нет исходной 3D-сцены')
    director.stage.renderer.render = () => { throw Error('Отказ видеокарты') }
    expect(await until(() => !director.stage && el('.notice')?.innerText.includes('3D'), 1000), 'Отказ отрисовки лишил пользователя интерфейса')
    expect(visible(el('.hole button')), 'Кнопка недоступна после сбоя кадра')
    return result()
  }
  if (scenario === 'model') {
    const requested = () => performance.getEntriesByType('resource').some(e => e.initiatorType === 'fetch' && /\.glb(\?|$)/.test(e.name))
    await delay(4000)
    expect(!requested(), 'Текстуры компьютера загружаются без входа в «Железо»')
    app.go('iron')
    expect(await until(() => requested()), 'Раздел не запросил модель')
    expect(await until(() => /модель.*недоступна|не удалось.*модель/i.test(el('main').innerText)), 'Сбой загрузки модели не объяснён')
    expect(visible(el('.picker button:nth-child(2)')), 'Сбой модели лишил доступа к датчикам')
    return result()
  }
  if (scenario === 'lost' || scenario === 'hidden') {
    expect(!!director.stage, 'Нет исходной 3D-сцены')
    app.go('accretion')
    await until(() => el('.group'))
    app.toggle(app.scan.findings.find(f => f.method === 'quarantine'), true)
    app.devour()
    expect(await until(() => app.flying, 9000), 'Не начался показ результата')
    if (scenario === 'lost') el('#app > canvas').dispatchEvent(new Event('webglcontextlost', { cancelable: true }))
    else app.visible = false
    expect(await until(() => !app.job && app.meal && !app.flying, 650), 'Готовый отчёт зависит от кадров анимации')
    if (scenario === 'hidden') {
      app.visible = true
      expect(await until(() => el('.meal')), 'Нет отчёта после открытия')
      return result()
    }
    expect(!director.stage && [...document.querySelectorAll('[role=status]')].some(s => s.innerText.includes('3D')), 'Потеря контекста оставила сломанную сцену')
    details.status = [...document.querySelectorAll('[role=status]')].map(n => [n.className, n.innerText])
    app.meal = null
    app.go('horizon')
  }
  if (scenario === 'lost' || scenario === 'disabled') {
    expect(!director.stage, 'Включена недоступная 3D-сцена')
    expect(document.querySelectorAll('nav button').length === 6, 'Не видны разделы')
    await delay(800)
    expect(visible(el('.hole button')), 'Основная кнопка не в окне')
    app.go('quasar')
    await delay(850)
    const button = el('.hole button')
    expect(visible(button) && button.getBoundingClientRect().right < innerWidth - 500, 'Квазар перекрывает панель или недоступен')
    app.go('iron')
    expect(await until(() => el('.picker button:nth-child(2)')), 'Нет ручного выбора деталей')
    await delay(350)
    const tabs = [...document.querySelectorAll('main [role=tab]')]
    expect(tabs.length >= 3 && tabs.every(visible), 'Пустая область сцены перекрывает вкладки железа')
    el('.picker button:nth-child(2)')?.click()
    expect(await until(() => el('.dock dl dd')), 'Данные о железе требуют 3D')
    return result()
  }
  if (scenario === 'calm') {
    const stage = director.stage
    expect(stage?.calm, 'Игнорируется системное уменьшение движения')
    const time = stage.time
    await delay(400)
    expect(time === stage.time, 'Фон движется в спокойном режиме')
    stage.rig.grab()
    stage.rig.drag(140, 50, 0.1)
    stage.rig.release()
    await delay(110)
    const eye = stage.rig.eye.clone()
    await delay(220)
    expect(eye.distanceTo(stage.rig.eye) < 0.001, 'Камера продолжает вращение после отпускания мыши')
    app.go('quasar')
    await delay(160)
    expect(Math.abs(stage.rig.now.x + 500 / innerWidth) < 0.001, 'Длинный облёт камеры при уменьшении движения')
    expect(!el('nav .mark').getAnimations().length, 'Метка раздела продолжает летать')
    const mark = el('nav .mark')
    details.mark = [document.documentElement.dataset.calm, getComputedStyle(mark).transition, ...mark.getAnimations().map(a => a.transitionProperty ?? a.constructor.name)]
    app.go('accretion')
    await until(() => el('.group'))
    el('.group button.title').click()
    await delay(90)
    expect(!el('.group .more')?.getAnimations().some(a => a.playState === 'running'), 'Разворачивание находки всё ещё анимировано')
    app.toggle(app.scan.findings.find(f => f.method === 'quarantine'), true)
    app.devour()
    await until(() => app.flying || app.meal, 10000)
    expect(!!app.meal && !app.flying, 'При уменьшении движения всё ещё летит комета')
    return result()
  }
  throw Error('Неизвестный сценарий')
}

const port = process.argv[2] ?? '9333'
const fail = {
  disabled: `const original = HTMLCanvasElement.prototype.getContext
    HTMLCanvasElement.prototype.getContext = function(type, ...args) { return type.startsWith('webgl') ? null : original.call(this, type, ...args) }`,
  engine: `const original = window.fetch
    window.fetch = (url, ...args) => String(url).endsWith('/mock/hello.json') ? Promise.reject(Error('Нет связи')) : original(url, ...args)`,
  audio: `window.AudioContext = class { constructor() { throw Error('Аудиоустройство недоступно') } }`,
  fonts: `document.fonts.load = () => new Promise(() => {})`,
  model: `const original = window.fetch
    window.fetch = async (...args) => {
      const response = await original(...args)
      return /\\.glb(\\?|$)/.test(response.url) ? new Response('нет модели', { status: 404 }) : response
    }`,
}
const cases = process.argv.slice(3)
for (const scenario of cases.length ? cases : ['disabled', 'engine', 'hidden', 'lost', 'calm', 'model', 'audio', 'fonts', 'render', 'measuring']) {
  const go = `http://localhost:5199/?speed=40&with=scan&k=${Date.now()}`
  const media = scenario === 'calm' ? [{ name: 'prefers-reduced-motion', value: 'reduce' }] : []
  const size = scenario === 'disabled' ? [1084, 692] : [1100, 700]
  const input = JSON.stringify([{ size, media, go, before: fail[scenario], wait: 1050 }, { eval: `(${check})('${scenario}')` }, { media: [], go: 'about:blank' }])
  const log = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 35000 }).trim()
  console.log(log)
  const line = log.split('\n').find(l => l.startsWith('{"scenario"'))
  if (!line || /\[исключение\]|\[ошибка eval\]/.test(log)) process.exitCode = 1
  if (line) {
    const { total, problems } = JSON.parse(line)
    assert.ok(total > 0)
    if (problems.length) process.exitCode = 1
  }
}
