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
  app.sessions = [lit, dark]
  await delay(500)
  expect(page().includes(first.gameName), 'При одной игре не видно её названия')
  expect(!el('.versus'), 'В сравнении засчитано время свёрнутого окна')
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
  app.sessions = [lit, { ...dark, id: 'недоступная' }, dark]
  await delay(80)
  log()[1].click()
  await delay(500)
  expect(!el('.flight canvas') && !el('.score'), 'Показаны данные предыдущей записи при ошибке чтения')
  expect(el('main [role=alert]') && /недоступ|прочитать/i.test(page()), 'Нет объяснения ошибки чтения')
  expect(log().length === 3 && !el('.log button.danger:enabled'), 'При ошибке нельзя выбрать другую запись или доступно удаление')
  log()[2]?.click()
  await delay(600)
  expect(el('.flight canvas') && !el('main [role=alert]') && log()[2]?.getAttribute('aria-pressed') === 'true', 'Не восстановился просмотр после ошибки')
  app.sessions = []
  app.preview = true
  app.settings = { ...app.settings, quasar: { ...app.settings.quasar, record: false } }
  await delay(600)
  expect(!el('.none button:enabled'), 'Режим просмотра позволяет включить запись')
  expect(/актив|переднем плане/i.test(page()) && !/каждый кадр/i.test(page()), 'Не объяснено условие записи')
  return { width: innerWidth, height: innerHeight, total, problems }
}

const port = process.argv[2] ?? '9333'
for (const size of [[1100, 700], [1704, 1032], [2560, 1440]]) {
  const go = `http://localhost:5199/?with=sessions&k=${Date.now()}#blackbox`
  const input = JSON.stringify([{ size, go, wait: 1500 }, { eval: `(${check})()` }])
  const result = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 27000 }).trim()
  console.log(result)
  assert.doesNotMatch(result, /\[исключение\]|\[error\]|\[ошибка eval\]/)
  const { total, problems } = JSON.parse(result.split('\n').at(-1))
  assert.ok(total > 0)
  if (problems.length) process.exitCode = 1
}
