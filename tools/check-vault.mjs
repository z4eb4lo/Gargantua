// Удержание, смена состава и остановка серии. Отправка команд возможна только подставному хосту.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

function install(flat) {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) return
  if (flat) {
    const original = HTMLCanvasElement.prototype.getContext
    HTMLCanvasElement.prototype.getContext = function(type, ...rest) {
      if (type.startsWith('webgl')) throw Error('Проверка без 3D')
      return original.call(this, type, ...rest)
    }
  }
  let reply
  const host = {
    sent: [], rows: [], after: null, reads: [],
    addEventListener(name, callback) { if (name === 'message') reply = callback },
    async postMessage({ id, cmd, args }) {
      if (cmd === 'batchItems' || cmd === 'targets') {
        host.reads.push({ cmd, ...args })
        const page = host.paths.slice(args.offset, args.offset + 120)
        const data = cmd === 'targets' ? page : page.map(t => t.path)
        if (host.slow) await new Promise(resolve => { host.release = resolve })
        reply({ data: { reply: id, data, error: host.failure } })
        return
      }
      if (cmd === 'purge' || cmd === 'restore') {
        host.sent.push({ cmd, ...args })
        host.rows = host.rows.filter(row => row.id !== args.id)
        host.after?.()
        const data = { quarantine: structuredClone(host.rows), quarantineIncomplete: false, returned: 1, renamed: 0, failed: [], skippedCount: 0, files: 1, skipped: [] }
        reply({ data: { reply: id, data } })
        return
      }
      const { answer } = await import('/src/lib/rehearsal.ts')
      const data = await answer(cmd, args)
      reply({ data: { reply: id, data } })
    },
  }
  window.chrome.webview = window.vaultHost = host
}

async function check() {
  const host = window.vaultHost
  if (location.origin !== 'http://localhost:5199' || !host || host !== window.chrome?.webview) throw Error('Нужен стенд')
  const { app } = await import(performance.getEntriesByType('resource').find(e => e.name.includes('/src/lib/state.svelte.ts')).name)
  let total = 0
  const problems = [], expect = (ok, why) => { ++total; if (!ok) problems.push(why) }
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms))
  const until = async test => {
    const end = performance.now() + 5000
    while (!test() && performance.now() < end) await wait(50)
    return !!test()
  }
  if (!await until(() => app.ready && app.section === 'hawking')) throw Error('Нет раздела карантина')
  const row = (id, revision = 'v1') => ({
    id: `b${id}`, revision, kind: 'test', title: `Черновик ${id}`, at: `2026-01-0${id}T12:00:00Z`, bytes: 2 ** 20,
    files: 1, items: [`D:\\test\\${id}-${revision}.tmp`], count: 1, pending: false, partial: false,
  })
  const show = (...rows) => { app.batches = host.rows = rows }
  const reset = async () => {
    host.sent.length = 0
    host.after = null
    show(row(2), row(1))
    await wait(450)
  }
  const one = () => document.querySelector('main li button.danger:enabled')
  const all = () => document.querySelector('main .foot button.danger:enabled')
  const undo = () => document.querySelector('main li .acts button.act:enabled')
  const start = async button => {
    if (!button) throw Error('Нет кнопки')
    button.focus()
    button.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true }))
    await wait(200)
    expect(/держите…/i.test(button.innerText), 'Удержание не началось')
  }
  const release = button => button.dispatchEvent(new KeyboardEvent('keyup', { key: ' ', bubbles: true }))

  await reset()
  const idle = app.quasar
  const held = one()
  await start(held)
  app.quasar = { ...idle, game: { id: 'test', name: 'Проверка' } }
  await wait(1400)
  release(held)
  expect(!host.sent.length && !one() && !all() && undo(), 'Во время игры разрешено удаление или заблокирован возврат')
  expect(/закройте игру/i.test(document.querySelector('main').innerText), 'Нет пояснения, почему удаление недоступно во время игры')
  app.quasar = idle
  await wait(300)
  expect(one() && all() && undo(), 'После выхода из игры удаление не восстановилось')

  await reset()
  expect(one()?.getAttribute('aria-label')?.includes('Черновик 2') && undo()?.getAttribute('aria-label')?.includes('Черновик 2'), 'С клавиатуры не различить порции по названию действия')
  const single = one()
  await start(single)
  show(row(2, 'v2'), row(1))
  await wait(1400)
  release(single)
  expect(!host.sent.length, 'Удержание затронуло новую опись с прежним номером')

  await reset()
  const group = all()
  await start(group)
  show(row(3), row(1))
  await wait(2200)
  release(group)
  expect(!host.sent.length, 'Изменение состава с той же суммой не остановило удаление всех порций')

  await reset()
  const leaving = one()
  await start(leaving)
  app.go('horizon')
  await wait(1300)
  release(leaving)
  expect(!host.sent.length, 'Незавершённое удержание продолжилось в другом разделе')
  app.go('hawking')
  await wait(900)
  await reset()
  const normal = one()
  await start(normal)
  expect(await until(() => host.sent.length === 1), 'Удержание не сработало')
  release(normal)
  expect(host.sent[0]?.id === 'b2' && host.sent[0]?.revision === 'v1' && host.sent[0]?.cmd === 'purge', 'Не подтверждена показанная версия порции')
  await wait(500)
  undo()?.click()
  await wait(200)
  expect(host.sent[1]?.id === 'b1' && host.sent[1]?.revision === 'v1' && host.sent[1]?.cmd === 'restore', 'Не подтверждена версия при возврате')

  await reset()
  host.after = () => { if (host.sent.length === 1) host.rows = [row(1, 'v2')] }
  const changed = all()
  await start(changed)
  await until(() => host.sent.length)
  release(changed)
  await wait(500)
  expect(host.sent.length === 1 && app.batches[0]?.revision === 'v2', 'Серия продолжилась после изменения оставшейся порции')

  await reset()
  const steady = all()
  await start(steady)
  await until(() => host.sent.length === 2)
  release(steady)
  expect(host.sent.length === 2 && host.sent.every(x => x.cmd === 'purge' && x.revision === 'v1') && !app.batches.length, 'Обычная серия не завершилась по подтверждённому списку')
  app.quarantineIncomplete = true
  show(row(1, ''))
  await wait(500)
  expect(!undo() && !one() && !all(), 'Занятая опись позволяет начать действие')
  show(row(1))
  await wait(250)
  expect(undo() && !one() && !all(), 'Возврат по читаемой описи заблокирован')

  // В одной реальной порции оказалось 538 корней, в первом ответе только 120.
  app.quarantineIncomplete = false
  app.preview = true
  show(row(2), row(1))
  await wait(450)
  expect(!/держите/i.test(document.querySelector('main .foot')?.innerText) && !document.querySelector('main button:disabled[title="Держите"]'), 'Окно просмотра предлагает удержание недоступной команды')
  const paths = host.paths = Array.from({ length: 242 }, (_, i) => ({
    path: `D:\\Копия\\${'Папка'.repeat(21)}\\файл-${i}.dat`, bytes: 42, isDir: false, twin: `E:\\Игра\\файл-${i}.dat`,
  }))
  const many = { ...row(1), files: paths.length, count: paths.length, items: paths.slice(0, 120).map(t => t.path) }
  const button = pattern => [...document.querySelectorAll('main button:enabled')].find(b => pattern.test(b.innerText))
  const text = () => document.querySelector('main').textContent
  const next = () => button(/^Далее$/)
  const back = () => button(/^Назад$/)
  const expand = async () => { button(/все пути|показать ещё/i)?.click(); await wait(100) }
  const wide = () => [...document.querySelectorAll('main .scroll')].some(s => s.scrollWidth > s.clientWidth + 1)
  show(many)
  await wait(450)
  expect(/просмотр/i.test(document.querySelector('main .top')?.innerText) && !/удерживайте|верните их/i.test(document.querySelector('main .top')?.innerText), 'Подсказка в режиме просмотра предлагает недоступное удаление или восстановление')
  const blockedRestore = document.querySelector('main .acts button.act:disabled')
  expect(blockedRestore && Number(getComputedStyle(blockedRestore).opacity) < 1, 'Недоступный возврат выглядит как действующая кнопка')
  document.querySelector('main button.title').click()
  await wait(360)
  await expand()
  expect(next() && text().includes(paths[119].path), 'Нельзя прочитать первую страницу описи целиком')
  host.failure = 'Опись изменилась'
  next()?.click()
  await wait(100)
  expect(text().includes(host.failure) && text().includes('файл-119.dat'), 'Ошибка чтения скрыла причины или прежние пути')
  host.failure = null
  const area = () => document.querySelector('main [role=region][aria-label^="Пути:"]')
  expect(area()?.tabIndex === 0 && area()?.scrollHeight > area()?.clientHeight, 'Длинную опись нельзя прокрутить с клавиатуры')
  if (area()) area().scrollTop = 320
  next()?.focus()
  next()?.click()
  await wait(100)
  const read = host.reads.at(-1)
  expect(read?.cmd === 'batchItems' && read.id === many.id && read.revision === many.revision && read.offset === 120, 'Дочитывание описи не привязано к её версии')
  expect(text().includes(paths[120].path) && !text().includes(paths[119].path) && !wide(), 'Не видны полные пути со второй страницы описи')
  expect(document.activeElement === area() && area()?.scrollTop === 0, 'Чтение новой страницы не начинается сверху или потерян фокус')
  next()?.click()
  await wait(100)
  expect(text().includes(paths[241].path) && !next() && back(), 'Не видно конца описи или нельзя вернуться')
  back()?.click()
  await wait(100)
  expect(text().includes(paths[120].path) && !text().includes(paths[241].path), 'Возврат пропустил вторую страницу')
  host.slow = true
  next()?.click()
  next()?.click()
  await wait(80)
  expect(host.reads.filter(r => r.offset === 240).length === 2, 'Повторный ввод отправил лишний запрос')
  show(row(1, 'v2'))
  await wait(150)
  host.release?.()
  host.slow = false
  await wait(350)
  expect(text().includes('1-v2.tmp') && !text().includes('файл-241.dat'), 'К новой описи подмешан ответ для старой')
  const source = app.scan
  const f = { ...source.findings[0], targets: paths.slice(0, 120), targetCount: paths.length, method: 'quarantine' }
  app.scan = { ...source, findings: [f] }
  app.go('accretion')
  app.opened = f.id
  await wait(900)
  await expand()
  next()?.click()
  await wait(140)
  const targets = host.reads.at(-1)
  expect(targets?.cmd === 'targets' && targets.id === f.id && targets.scanAt === source.at && targets.offset === 120, 'Продолжение списка не связано с открытым сканом')
  expect(text().includes(paths[120].path) && text().includes(paths[120].twin) && !wide(), 'Не видны оба пути двойников после первых 120 мест')
  next()?.click()
  await wait(140)
  expect(text().includes(paths[241].path) && !next() && back(), 'Нельзя проверить последнюю цель очистки')
  expect(!app.picked.size && !one() && !all(), 'Просмотр списка изменил выбор или разрешил удаление')
  host.slow = true
  back()?.click()
  await wait(100)
  const only = { ...paths[0], path: 'D:\\Пример\\' + 'Место'.repeat(35) + '\\новый.txt', twin: null }
  app.scan = { ...source, at: '2026-01-02T10:00:00.0000001Z', findings: [{ ...f, targets: [only], targetCount: 1 }] }
  await wait(150)
  host.release?.()
  await wait(150)
  expect(text().includes(only.path) && !text().includes('файл-120.dat') && !wide(), 'При смене скана подмешался прежний ответ или одиночный путь обрезан')
  return { width: innerWidth, height: innerHeight, total, problems }
}

const port = process.argv[2] ?? '9333'
const flat = process.argv.includes('--flat')
for (const size of flat ? [[1100, 700]] : [[1100, 700], [1704, 1032], [2560, 1440]]) {
  const go = `http://localhost:5199/?with=scan&k=${Date.now()}#hawking`
  const input = JSON.stringify([{ size, go, before: `(${install})(${flat})`, wait: 1400 }, { eval: `(${check})()` }, { go: 'about:blank' }])
  const log = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 42000 }).trim()
  console.log(log)
  assert.doesNotMatch(log, /\[исключение\]|\[error\]|\[ошибка eval\]|derived_inert/)
  const { total, problems } = JSON.parse(log.split('\n').at(-1))
  assert.ok(total > 0)
  if (problems.length) process.exitCode = 1
}
