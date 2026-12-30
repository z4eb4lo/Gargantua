// Лента, архив и сравнение профилей. Только на стенде с подставным движком.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

async function check() {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) throw Error('Нужен стенд')
  const load = name => import(performance.getEntriesByType('resource').find(e => e.name.includes(`/src/lib/${name}.ts`)).name)
  const { app } = await load('state.svelte')
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
  const problems = []
  let total = 0
  const expect = (ok, reason) => { total++; if (!ok) problems.push(reason) }
  const el = selector => document.querySelector(selector)
  const page = () => el('main').innerText
  const log = () => [...document.querySelectorAll('.log li button')]
  const first = app.sessions[0]
  const header = (id, quasar, activeSeconds, fps, low1) => ({
    ...first, id, quasar, activeSeconds, seconds: 3600,
    summary: { ...first.summary, frames: activeSeconds * fps, fps, low1 },
  })
  app.games = app.games.slice(0, 1)
  const lit = header('s1', true, 120, 100, 50)
  const dark = header('s3', false, 300, 180, 90)
  const PageDate = window.Date
  const now = +new PageDate(2026, 11, 31, 23, 59, 59, 999)
  try {
    window.Date = class extends PageDate {
      constructor(...args) { super(...(args.length ? args : [now])) }
      static now() { return now }
    }
    const midnight = new Date().setHours(0, 0, 0, 0)
    const yesterday = new Date(midnight - 1)
    app.sessions = [{ ...lit, started: new Date(midnight).toISOString() }, { ...dark, started: yesterday.toISOString() }]
    await delay(500)
    expect(page().includes(first.gameName), 'При одной игре не видно её названия')
    expect(!el('.versus'), 'В сравнении засчитано время свёрнутого окна')
    const dates = log().map(b => b.querySelector('span').innerText.replace(/\s+/g, ' ').trim())
    expect(dates[0] === 'сегодня, 00:00' && dates[1] === '30 декабря, 23:59', 'Соседние записи по разные стороны полуночи показаны за один день')
    expect(document.documentElement.scrollWidth === innerWidth, `Архив увеличил ширину окна с ${innerWidth} до ${document.documentElement.scrollWidth}`)
    const today = new Date(midnight)
    const tomorrow = new Date(today.getFullYear(), today.getMonth(), today.getDate() + 1)
    const expected = '1 января 2027, 00:00'
    app.sessions = [{ ...lit, started: tomorrow.toISOString() }, ...app.sessions.slice(1)]
    await Promise.resolve()
    const stamp = log()[0].querySelector('span').innerText.replace(/\s+/g, ' ').trim()
    expect(stamp === expected && !stamp.includes('сегодня'), `Будущая сессия: ожидалось «${expected}», получено «${stamp}»`)
  } finally {
    window.Date = PageDate
  }
  const mixed = { ...header('s2', true, 450, 225, 125), mixed: true }
  app.sessions = [lit, mixed, dark]
  await delay(80)
  expect(!el('.versus'), 'Смешанная запись приписана одному профилю')
  app.sessions = [lit, mixed, dark, header('s4', true, 480, 200, 125)]
  await delay(120)
  expect(/180 и 110/.test(el('.versus')?.innerText), 'Сравнение не учитывает разную длительность активной игры')
  expect(/1\s*%/.test(el('.versus')?.innerText), 'У сравнения нет пояснения величин')
  const word = el('.word')
  expect([...word.querySelectorAll('li')].every(li => li.getBoundingClientRect().height > 0), 'В низком окне скрыты замечания о железе')
  expect(word.getBoundingClientRect().bottom <= el('.flight').getBoundingClientRect().top + 1, 'Текст заходит на график')
  const score = el('.score').getBoundingClientRect()
  expect([...el('.score').querySelectorAll('dd,dt,.versus span,.versus small')].every(node => {
    const r = node.getBoundingClientRect()
    return r.left >= score.left - 1 && r.right <= score.right + 1 && r.bottom <= el('.flight canvas').getBoundingClientRect().top
  }), 'Сводка и сравнение профилей выходят за границы колонки')
  expect(word.scrollHeight <= word.clientHeight + 1 || getComputedStyle(word).overflowY === 'auto', 'До части замечаний не прокрутить')
  expect(el('.flight canvas').clientHeight >= 145, 'График не помещается в окно')
  const graph = el('.flight [role=slider]')
  const key = async key => {
    graph?.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }))
    await delay(80)
    return graph?.getAttribute('aria-valuetext') ?? ''
  }
  graph?.focus()
  await key('Home')
  const one = await key('ArrowRight')
  expect(document.activeElement === graph && /0:01/.test(one) && /FPS/.test(one), 'Нельзя изучать график стрелками')
  expect(/°C/.test(one) && /МГц/.test(one) && /%/.test(one), 'С клавиатуры нет показаний датчиков')
  expect(/40:59/.test(await key('End')), 'Нет перехода к концу записи')
  expect(/0:00/.test(await key('Home')), 'Нет перехода к началу записи')
  graph?.blur()
  app.visible = false
  await delay(60)
  expect(!el('.log button.danger:enabled'), 'Удержание доступно при скрытом окне')
  app.visible = true
  app.preview = true
  await delay(60)
  expect(!el('.log button.danger:enabled'), 'Просмотр позволяет стереть запись')
  app.preview = false
  app.sessions = [lit, { ...dark, id: 'недоступная', activeSeconds: 0 }, dark]
  await delay(80)
  expect(/—|время недоступно/i.test(log()[1].querySelector('small').innerText) && !/1\s*мин/.test(log()[1].innerText), 'Неподтверждённое время старой записи показано как минута игры')
  log()[1].click()
  await delay(500)
  expect(!el('.flight canvas') && !el('.score'), 'Показаны данные предыдущей записи при ошибке чтения')
  expect(el('main [role=alert]') && /недоступ|прочитать/i.test(page()), 'Нет объяснения ошибки чтения')
  expect(log().length === 3 && !el('.log button.danger:enabled'), 'При ошибке нельзя выбрать другую запись или доступно удаление')
  log()[2]?.click()
  await delay(600)
  expect(el('.flight canvas') && !el('main [role=alert]') && log()[2]?.getAttribute('aria-pressed') === 'true', 'Не восстановился просмотр после ошибки')
  const previous = app.session
  const data = await app.session('s1')
  const sample = { ...data.session.samples[0], cpuPeak: 70, gpuWatts: 51, gpuMhz: 2640 }
  const session = { ...lit, id: 'sensors', samples: [
    { ...sample, t: 0, gpuLoad: null, gpuTemp: 0, vram: null, cpuPeak: null },
    { ...sample, t: 1, gpuLoad: 0, gpuTemp: 60, gpuMhz: 0, vram: 0, cpuPeak: 0 },
    { ...sample, t: 2, gpuLoad: 80, gpuTemp: 70, vram: 2048 },
  ] }
  app.session = async () => ({ ...data, session })
  app.sessions = [session]
  await delay(600)
  const slider = el('.flight [role=slider]'), ctx = el('.flight canvas').getContext('2d')
  const labels = [], write = ctx.fillText
  ctx.fillText = function(text, ...pos) { labels.push(text); write.call(this, text, ...pos) }
  slider.focus()
  await delay(100)
  const detail = slider.getAttribute('aria-valuetext')
  expect(!/Видеокарта 0\s*%|0\s*°C|0,0\s*ГБ|NaN/.test(detail) && /загрузк[аи] (?:карты |видеокарты )?(?:нет|недоступна)/i.test(detail), 'Запись без датчика выглядит как простой видеокарты')
  expect(/2\s*640\s*МГц/.test(detail) && /51\s*Вт/.test(detail), 'Вместе с загрузкой пропали исправные датчики')
  expect(!/Пик ЦП 0\s*%/.test(detail) && /ЦП недоступ/i.test(detail), 'Потеря измерения пика ЦП выглядит как простой')
  expect(labels.includes('—') && !labels.some(text => /^(0 %|0 °C|0,0 ГБ)$/.test(text)), 'У пропусков на графике есть численное значение')
  slider.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }))
  await delay(100)
  expect(/Видеокарта 0\s*%/.test(slider.getAttribute('aria-valuetext')), 'Загрузка при нулевой частоте потеряна для клавиатуры')
  expect(/Пик ЦП 0\s*%/.test(slider.getAttribute('aria-valuetext')), 'Настоящий нулевой пик ЦП не показан')
  labels.length = 0
  slider.blur()
  await delay(100)
  expect(labels.includes('40 %') && (!labels.includes('Нагрев карты') || labels.includes('65 °C')), 'Средние на графике включают недостоверные отсчёты')
  expect(!labels.includes('Пик ЦП') || labels.includes('35 %'), 'Неверное среднее пиков ЦП')
  ctx.fillText = write
  const forget = app.forget, sent = []
  app.forget = async (id, revision) => { sent.push({ id, revision }); return true }
  const erase = () => el('.log button.danger')
  const hold = () => erase()?.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true }))
  const newer = { ...session, gameName: 'Новая проба', seconds: 76, activeSeconds: 76,
    samples: Array.from({ length: 76 }, (_, t) => ({
      ...sample, t, front: true, fps: 120, worst: 9, gpuLoad: t === 25 ? null : 50, cpuPeak: 50, gpuTemp: 60, vram: 2048,
    })),
  }
  hold()
  await delay(240)
  app.session = async () => ({ ...data, session: newer, revision: 'new-version' })
  app.sessions = [newer]
  await delay(1400)
  expect(!sent.length && page().includes('Новая проба'), 'Смена записи под старым именем не остановила удержание или не обновила график')
  // На ровном участке все линии должны проходить через каждую секунду. На 25-й пропал только датчик карты.
  const plot = el('.flight canvas'), drawing = plot.getContext('2d')
  function linesAt(t) {
    const x = Math.round((118 + (plot.clientWidth - 210) * t / 75) * devicePixelRatio)
    const p = drawing.getImageData(x, 0, 1, plot.height - 24 * devicePixelRatio).data
    let lines = 0
    for (let i = 3; i < p.length; i += 4) if (p[i] > 90 && !(p[i - 4] > 90)) ++lines
    return lines
  }
  const lines = linesAt(50)
  expect(lines >= 2 && linesAt(52) === lines, 'На 53-м отсчёте из 76 оборвались непрерывные линии FPS и датчиков')
  expect(linesAt(25) === lines - 1, 'Линия не отражает пропуск показания карты')
  hold()
  await delay(1650)
  expect(sent.length === 1 && sent[0].id === newer.id && sent[0].revision === 'new-version', 'Удаление не связано с открытой версией файла')
  app.forget = forget
  app.session = previous
  app.sessions = []
  app.preview = true
  app.settings = { ...app.settings, quasar: { ...app.settings.quasar, record: false } }
  await delay(600)
  expect(!el('.none button:enabled'), 'Режим просмотра позволяет включить запись')
  expect(/актив|переднем плане/i.test(page()) && !/каждый кадр/i.test(page()), 'Не объяснено условие записи')
  return { width: innerWidth, height: innerHeight, total, problems }
}

const port = process.argv[2] ?? '9333'
const flat = process.argv.includes('--flat')
const before = flat ? `const get = HTMLCanvasElement.prototype.getContext
  HTMLCanvasElement.prototype.getContext = function(type, ...args) {
    if (type.startsWith('webgl')) throw Error('Проверка без 3D')
    return get.call(this, type, ...args)
  }` : undefined
for (const size of flat ? [[1704, 1032]] : [[1100, 700], [1704, 1032], [2560, 1440]]) {
  const go = `http://localhost:5199/?with=sessions&k=${Date.now()}#blackbox`
  const input = JSON.stringify([{ size, go, before, wait: 1500 }, { eval: `(${check})()` }, { go: 'about:blank' }])
  const result = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 27000 }).trim()
  console.log(result)
  assert.doesNotMatch(result, /\[исключение\]|\[error\]|\[ошибка eval\]/)
  const { total, problems } = JSON.parse(result.split('\n').at(-1))
  assert.ok(total > 0)
  if (problems.length) process.exitCode = 1
}
