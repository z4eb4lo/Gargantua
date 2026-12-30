// Приёмка на стенде с подставным движком: node tools/check-ui.mjs <порт Chrome>
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

async function check() {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) throw Error('Нужен стенд')
  const load = name => import(performance.getEntriesByType('resource').find(e => e.name.includes(`/src/lib/${name}.ts`)).name)
  const { app } = await load('state.svelte')
  const { Hold } = await load('hold.svelte')
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
  const until = async predicate => {
    const deadline = performance.now() + 10000
    while (!predicate()) {
      if (performance.now() > deadline) throw Error('Не дождались: ' + predicate)
      await delay(50)
    }
  }
  const problems = []
  let total = 0
  const expect = (ok, reason) => { total++; if (!ok) problems.push(reason) }
  await until(() => app.scan && document.querySelector('main'))
  expect(app.picked.size === 0, 'Снятые галочки вернулись при загрузке прежнего списка')
  const screen = () => document.querySelector('main').innerText
  const old = () => /неделю|распад через|через 7 дней/i.test(screen())
  const batch = (id, flags) => ({
    id, revision: 'v1', title: id, kind: 'test', at: new Date().toISOString(), expires: '2020-01-01',
    bytes: 2 ** 30, files: 1, items: ['D:\\example\\' + id], count: 1, pending: false, partial: false, ...flags,
  })
  app.batches = [batch('Прервано', { pending: true }), batch('Остаток', { partial: true }), batch('Целиком')]
  await delay(500)
  const row = title => [...document.querySelectorAll('li')].find(el => el.querySelector('button.title')?.textContent.includes(title))
  expect(!old(), 'Карантин обещает автоматическое удаление')
  expect(!row('Прервано')?.querySelector('button.danger:enabled'), 'Удаление во время незаконченного переноса')
  const restoreX = name => row(name)?.querySelector('button.act')?.getBoundingClientRect().left
  expect(Math.abs(restoreX('Прервано') - restoreX('Целиком')) < 2, 'Кнопка возврата смещается на место удаления')
  expect(/уцелевш|частичн|часть файлов/i.test(row('Остаток')?.innerText), 'Нет предупреждения о частичном удалении')
  expect(row('Целиком')?.querySelector('button.danger:enabled'), 'Нет способа удалить после проверки')
  expect(!document.querySelector('.foot button.danger:enabled'), 'Доступно массовое удаление прерванных операций')
  app.preview = true
  await delay(80)
  expect(!document.querySelector('.acts button:enabled'), 'Можно изменить карантин из отладочного окна')
  app.preview = false
  app.job = 'bench'
  await delay(60)
  expect(!document.querySelector('.acts button:enabled'), 'Доступно изменение карантина во время замеров')
  app.job = null
  app.batches = []
  app.quarantineIncomplete = true
  await delay(550)
  expect(!/карантин пуст/i.test(screen()) && /опис|журнал/i.test(screen()), 'Нечитаемая опись показана как пустой карантин')
  app.quarantineIncomplete = false
  app.picked.clear()
  app.go('horizon')
  await delay(600)
  expect(!/Чисто\.|Ничего стоящего/.test(screen()), 'Снятие галочек выдаётся за чистый диск')
  app.quasar = { ...app.quasar, byHand: true, mood: 'on' }
  await delay(80)
  expect(!/фон прижат|двум потокам|когда игра закроется/i.test(screen()), 'Ложное обещание игрового режима')
  app.quasar = { ...app.quasar, byHand: false, mood: 'off' }
  const before = app.scan
  app.scan = null
  app.quasar = { ...app.quasar, game: { id: 'demo', name: 'Тестовая игра' } }
  await delay(500)
  expect(!/нажмите на дыру/i.test(screen()) && /игр/i.test(document.querySelector('main .word')?.innerText), 'Главная предлагает искать мусор во время игры')
  app.quasar = { ...app.quasar, game: null }
  app.job = 'bench'
  await delay(100)
  expect(!/нажмите на дыру/i.test(screen()) && /замер/i.test(document.querySelector('main .word')?.innerText), 'Главная во время замера предлагает поиск, который нельзя запустить')
  app.job = null
  app.scan = before
  const held = app.scan.findings.find(f => f.method === 'quarantine')
  app.toggle(held, true)
  app.go('accretion')
  app.opened = held.id
  await until(() => document.querySelector('.group .after'))
  expect(!old() && /карантин/i.test(document.querySelector('.foot').innerText), 'Не объяснено действие с выбранными файлами')
  app.preview = true
  await delay(180)
  expect(!document.querySelector('.foot .eat:enabled, .hole button:enabled'), 'Можно подтвердить очистку из отладочного окна')
  app.preview = false
  await delay(220)
  const eat = document.querySelector('.foot .eat')
  eat.dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }))
  await delay(180)
  app.toggle(app.scan.findings.find(f => f.method === 'delete'), true)
  await delay(650)
  expect(!document.querySelector('.hole .arc') && !app.job, 'Удержание продолжается после добавления нового файла')
  eat.dispatchEvent(new KeyboardEvent('keyup', { key: ' ' }))
  app.toggle(app.scan.findings.find(f => f.method === 'delete'), false)
  // Переход к проверке необратимых действий заменяет кнопку. Удерживаем ту, что сейчас на экране.
  await until(() => /Держите/.test(document.querySelector('.foot .eat')?.innerText))
  const confirm = document.querySelector('.foot .eat')
  confirm.dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }))
  await delay(2400)
  expect(app.job === 'devour' || app.meal, 'Неизменившийся выбор не удаётся подтвердить')
  confirm.dispatchEvent(new KeyboardEvent('keyup', { key: ' ' }))
  await until(() => !app.job)
  expect(app.meal?.outcomes.length === 1 && app.meal.outcomes[0]?.findingId === held.id, 'Операция затронула другую находку')
  app.meal = { freed: 0, eaten: 2 ** 30, held: 2 ** 30, outcomes: [], drives: [], seconds: 2 }
  await delay(650)
  expect(!old() && /карантин/i.test(screen()) && !/прибавилось/i.test(screen()), 'Перенос обещает освободить место')
  expect(/перенесено/i.test(document.querySelector('.hole').innerText), 'Цифра переноса выдана за освобождённое место или текущий остаток')
  app.meal = { ...app.meal, eaten: 0, held: 0, outcomes: [{ files: 0, skippedCount: 1, skipped: [{ path: 'example', reason: 'занят' }] }] }
  await delay(80)
  expect(!/комета|ни одного отказа/i.test(screen()), 'Отказ оформлен как успех')
  const press = async interrupt => {
    let active = true, done = 0
    const button = document.createElement('button')
    const hold = new Hold({ seconds: 0.1, able: () => active, done: () => done++ })
    const detach = hold.on(button)
    button.dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }))
    if (interrupt === 'disabled') active = false
    if (interrupt === 'blur') window.dispatchEvent(new Event('blur'))
    if (interrupt === 'released') button.dispatchEvent(new KeyboardEvent('keyup', { key: ' ' }))
    await delay(400)
    detach()
    return done
  }
  for (const action of ['disabled', 'blur', 'released', 'full'])
    expect(await press(action) === (action === 'full' ? 1 : 0), `Удержание: ${action}`)
  app.go('iron')
  await until(() => app.machine && document.querySelector('.picker'))
  const machine = app.machine
  app.machine = { ...machine, checks: ['bad', 'bad', 'warn', 'note', 'good'].map((grade, i) => ({ ...machine.checks[0], id: `grade${i}`, grade })) }
  await delay(550)
  const top = document.querySelector('.panel .top')
  expect(!/\.[А-ЯЁ]/.test(top.querySelector('p').innerText), 'Склеены предложения в сводке осмотра')
  expect(!/остальное в строю/i.test(top.innerText) && /предупрежден/i.test(top.innerText), 'Сводка осмотра скрывает предупреждение')
  app.machine = { ...app.machine, checks: [{ ...app.machine.checks[0], grade: 'good' }] }
  await delay(500)
  expect(/в порядке|без проблем/i.test(top.querySelector('h1').innerText), 'Сводка без ошибок не показывает результат проверки')
  app.machine = { ...app.machine, checks: [{ ...app.machine.checks[0], grade: 'bad', fix: 'Применить', warning: null, canUndo: true, goto: null }] }
  await delay(120)
  document.querySelector('.panel li.bad > button').click()
  await until(() => document.querySelector('.panel li.bad .acts'))
  expect(!document.querySelector('.panel li.bad .acts .pill:enabled') && document.querySelector('.panel li.bad .acts [title="Держите"]:enabled'), 'Изменение железа доступно обычным щелчком')
  app.preview = true
  await delay(80)
  expect(!document.querySelector('.panel li.bad .acts button:enabled'), 'Кнопка починки активна при просмотре')
  app.preview = false
  app.quasar = { ...app.quasar, game: { id: 'test', name: 'Проба' } }
  await delay(80)
  expect(!document.querySelector('.panel li.bad .acts button:enabled'), 'Во время игры можно менять постоянные параметры железа')
  ;[...document.querySelectorAll('button')].find(el => el.innerText === 'Замеры').click()
  await until(() => document.querySelector('.panel .go button'))
  expect(!document.querySelector('.panel .go button:enabled') && /игр/i.test(document.querySelector('.panel .go').innerText), 'Во время игры можно запустить нагрузку на все ядра')
  app.quasar = { ...app.quasar, game: null }
  app.part = null
  app.machine = machine
  const { parts } = await load('hardware')
  const part = id => parts().find(p => p.id === id)
  const pulse = app.pulse, drives = app.drives
  app.machine = { ...machine, gpuPower: null }
  app.pulse = { ...pulse, gpu: { ...pulse.gpu, watts: 51 } }
  expect(!JSON.stringify(part('gpu').specs).includes('130 Вт'), 'Неизвестный лимит мощности заменён заводским')
  app.pulse = null
  app.machine = { ...machine, gpu: null, firmware: { board: '', memory: [], biosVersion: '', biosDate: '0001-01-01' } }
  expect(!/×16|PCIe 4\.0|января/.test(JSON.stringify(part('board'))), 'Плата показывает несуществующие линии и дату BIOS')
  expect(!/undefined|0 ГБ/.test(part('ram').label + part('ram').brief) && !part('ram').specs.some(x => x.unit === 'МТ/с' && x.value === '0'), 'Без SMBIOS показана выдуманная память')
  app.machine = machine
  app.pulse = { ...pulse, memory: { total: 32 * 2 ** 30, available: 30 * 2 ** 30, standby: 512 * 2 ** 20 } }
  expect(part('ram').specs.some(x => x.value === '512' && x.unit === 'МБ'), '512 МБ кэша названы гигабайтами')
  app.drives = [{ letter: 'D', total: 930 * 2 ** 30, free: 500 * 2 ** 20 }]
  expect(/500.*МБ.*930.*ГБ/.test(JSON.stringify(part('disk-D').specs[0])), 'Не различаются единицы свободного и полного объёма')
  app.drives = drives
  app.pulse = pulse
  const display = () => parts().find(p => p.id === 'screen')
  const mode = (hz, remote) => {
    app.machine = { ...app.machine, screen: { width: 2560, height: 1440, hz, remote }, bestHz: hz }
  }
  mode(0, true)
  expect(/удалён/i.test(display().brief) && display().specs.length === 0, 'У удалённого монитора есть выдуманная частота')
  app.latency = { seconds: 10, calls: 5, worst: 251, drivers: [] }
  ;[...document.querySelectorAll('button')].find(el => el.innerText === 'Задержки').click()
  await until(() => screen().includes('251'))
  const latency = () => document.querySelector('[role=tabpanel]').innerText
  expect(!/∞|NaN|Infinity|Кадр на вашем экране|31\s?250/.test(latency()), 'Сравнение с кадром недоступного монитора')
  mode(0, false)
  expect(!/0 Гц|∞|NaN|Infinity/.test(JSON.stringify(display())) && display().specs.length === 0, 'Фиктивная нулевая частота')
  mode(250, false)
  await delay(80)
  expect(/4\s?000/.test(latency()) && display().brief === '250 Гц', 'Нет сравнения с интервалом обновления локального экрана')
  app.latency = { seconds: 0, calls: 0, worst: 0, drivers: [] }
  await delay(80)
  expect(!/тихо|NaN|∞|Infinity/.test(latency()), 'Пустое измерение выдано за отсутствие задержек')
  app.say('Ошибка записи', true)
  await delay(120)
  expect(document.querySelector('[role=alert]')?.innerText.includes('Ошибка записи'), 'Не объявлена ошибка сохранения')
  return { total, problems }
}

const port = process.argv[2] ?? '9333'
const go = `http://localhost:5199/?with=scan,quarantine&speed=4&k=${Date.now()}#hawking`
const input = JSON.stringify([{ go, wait: 850 }, { eval: `(${check})()` }])
const result = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 35000 }).trim()
console.log(result)
assert.doesNotMatch(result, /\[исключение\]|\[error\]|\[ошибка eval\]/)
const { total, problems } = JSON.parse(result.split('\n').at(-1))
assert.ok(total > 0)
assert.deepEqual(problems, [])
