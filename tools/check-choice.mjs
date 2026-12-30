// Проверяем обе кнопки очистки и то, что они на самом деле отправляют движку. Только стенд.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

function install() {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) return
  const sent = []
  let reply
  const host = {
    addEventListener(name, callback) { if (name === 'message') reply = callback },
    async postMessage({ id, cmd, args }) {
      sent.push({ cmd, args })
      const { answer } = await import('/src/lib/rehearsal.ts')
      if (cmd === 'ignore') await new Promise(resolve => setTimeout(resolve, 500))
      const data = await answer(cmd, args)
      if (cmd === 'hello') {
        data.settings.reducedMotion = true
        data.lastMeal = {
          at: new Date().toISOString(), seconds: 2, eaten: 12345678, held: 12345678, freed: 0,
          drives: [], outcomes: [{ title: 'Проба', files: 1, bytes: 12345678, skippedCount: 0, skipped: [], method: 'quarantine' }],
        }
      }
      reply({ data: { reply: id, data } })
    },
  }
  window.chrome.webview = host
  window.testHost = { host, sent }
}

async function check() {
  if (location.origin !== 'http://localhost:5199' || !window.testHost || window.testHost.host !== window.chrome?.webview) throw Error('Нужен стенд')
  const load = name => import(performance.getEntriesByType('resource').find(e => e.name.includes(`/src/lib/${name}.ts`)).name)
  const { app } = await load('state.svelte')
  const sent = cmd => window.testHost.sent.filter(x => x.cmd === cmd)
  const el = s => document.querySelector(s), all = s => [...document.querySelectorAll(s)]
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms))
  const until = async (test, timeout = 4000) => {
    const end = performance.now() + timeout
    while (!test() && performance.now() < end) await wait(50)
    return !!test()
  }
  const issues = []
  let total = 0
  const expect = (ok, message) => { ++total; if (!ok) issues.push(message) }
  const done = () => ({ size: [innerWidth, innerHeight], total, issues })
  const key = (node, key, extra = {}, type = 'keydown') => node?.dispatchEvent(new KeyboardEvent(type, { key, bubbles: true, cancelable: true, ...extra }))
  const visible = node => {
    if (!node) return false
    const r = node.getBoundingClientRect()
    return r.left >= 0 && r.right <= innerWidth && r.top >= 0 && r.bottom <= innerHeight && r.height >= 24 && r.width >= 24 &&
      node.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2))
  }
  const equal = (ids, expected) => ids?.length === expected.length && expected.every(id => ids.includes(id))
  if (!await until(() => el('main') && app.scan)) throw Error('Нет загрузки со стенда')
  expect(app.meal?.eaten === 12345678 && el('.meal'), 'После выгрузки потерян итог')
  expect(app.picked.size === 0 && !sent('devour').length, 'Повторена прошлая очистка или вернулись галочки')
  expect(/\d\d:\d\d/.test(el('.meal')?.innerText), 'У сохранённого отчёта нет времени очистки')
  expect(/перенесено в карантин/i.test(el('.meal')?.innerText) && /сейчас.*0\s*Б/i.test(el('.meal')?.innerText), 'После возврата файлы из старого отчёта якобы ещё в карантине')
  expect(!el('.meal .acts .link'), 'Итог направляет в пустой карантин')
  expect(/перенесено/i.test(el('.hole')?.innerText), 'Сумма переноса не подписана: ' + JSON.stringify([el('.hole')?.innerText, el('.hole')?.textContent]))
  app.quarantineIncomplete = true
  await wait(120)
  expect(!/сейчас.*0\s*Б/i.test(el('.meal')?.innerText) && /опи[сш]/i.test(el('.meal')?.innerText), 'Нечитаемая опись показана как пустая')
  app.quarantineIncomplete = false
  const original = app.meal
  const MB = 2 ** 20, free = 21 * 1024 * MB
  const disk = change => [{ letter: 'D', total: 931 * 1024 * MB, before: free, after: free + change }]
  const deleted = { method: 'delete', title: 'Кэш', files: 1, bytes: 0, skippedCount: 0, skipped: [], quarantineId: null }
  app.meal = { ...original, held: 0, eaten: 0, freed: MB, drives: disk(MB), outcomes: [deleted] }
  await wait(60)
  expect(!/перенос|карантин/i.test(el('.meal').innerText) && /1\s*файл/.test(el('.meal').innerText), 'Удаление пустого файла названо переносом в карантин')
  const skipped = Array.from({ length: 6 }, (_, i) => ({ path: `D:\\${'длинная папка\\'.repeat(12)}Файл-${i}.bin`, reason: `Причина ${i}` }))
  const outcomes = [
    { ...deleted, bytes: 6 * MB, skippedCount: 17, skipped },
    { ...deleted, method: 'quarantine', bytes: 190 * MB, quarantineId: 'batch' },
    { ...deleted, method: 'squeeze', bytes: 4 * MB },
  ]
  app.meal = { ...original, eaten: 200 * MB, held: 190 * MB, freed: -110592, drives: disk(-110592), outcomes }
  await wait(120)
  const text = el('.meal p').innerText
  expect(/удалено:?\s*6\s*МБ/i.test(text) && /сжати[еям].*4\s*МБ/i.test(text) && /190\s*МБ/.test(text), 'Смешаны объём удаления, перенос и экономия сжатия')
  expect(!/200\s*МБ/.test(el('.hole .result').innerText) && !/обработано:?\s*200\s*МБ/i.test(text), 'Вместо объёма сжатых файлов учтена экономия сжатия')
  expect(/−108\s*КБ/.test(el('.drives li').innerText), 'Округление скрыло уменьшение места на конкретном диске')
  const summary = el('.meal summary')
  expect(visible(summary) && /17\s*объектов/.test(summary.innerText), 'Счётчик пропусков обрезан, перекрыт или имеет слишком маленькую область нажатия')
  summary.click()
  await wait(100)
  const reasons = el('.meal details [role=region]')
  expect(/6 из 17/.test(el('.meal details').innerText) && skipped.every(s => el('.meal details').innerText.includes(s.path) && el('.meal details').innerText.includes(s.reason)), 'Недоступны пути и причины пропусков или не указан размер выборки')
  expect(reasons?.tabIndex === 0 && reasons.scrollWidth <= reasons.clientWidth + 1 && reasons.scrollHeight > reasons.clientHeight && visible(summary), 'Длинные пути в пропусках нельзя прокрутить с клавиатуры')
  if (reasons) {
    reasons.focus()
    reasons.scrollTop = reasons.scrollHeight
    expect(visible(reasons) && reasons.scrollTop > 0 && visible(summary), 'При прокрутке потеряна кнопка сворачивания или область списка')
  }
  summary.click()
  app.meal = { ...original, held: 0, eaten: 4 * MB, drives: disk(110592), freed: 110592, outcomes: [outcomes[2]] }
  await wait(60)
  expect(/\+108\s*КБ/.test(el('.drives li').innerText) && /сжати[еям].*4\s*МБ/i.test(el('.meal p').innerText) && !/удалено|карантин/i.test(el('.meal p').innerText), 'Сжатие без удаления: потеряна экономия или разница на диске')
  app.meal = original
  const saved = app.scan
  app.scan = { ...saved, findings: [] }
  app.go('horizon')
  await wait(600)
  const center = () => el('.hole .face:not([inert]) button:enabled')
  expect(/итог|отчёт/i.test(center()?.innerText) && /итог|очистк/i.test(el('main h1')?.innerText), 'Пустой остаток скрыл сохранённый отчёт на главной')
  if (/итог|отчёт/i.test(center()?.innerText)) center().click()
  await wait(450)
  expect(el('.meal') && app.meal?.eaten === 12345678 && !sent('scan').length, 'Переход к отчёту запустил повторный поиск или потерял итог')
  app.scan = saved
  app.go('accretion')
  await wait(450)
  el('.meal .acts button')?.click()
  await until(() => el('.group'))
  const by = method => app.scan.findings.filter(f => f.method === method)
  const [del, extra] = by('delete'), [keep, ignore] = by('quarantine')
  if (!del || !keep || !extra || !ignore) throw Error('Не хватает примеров')
  const at = app.scan.at
  app.preview = true
  app.opened = (by('delete').find(f => f.targets.length > 1) ?? del).id
  await wait(240)
  expect(el('.more button.act') && !el('.more button.act:enabled, .paths button:enabled'), 'В просмотре активна команда движка')
  app.preview = false
  app.opened = ignore.id
  await wait(120)
  el(`li[data-id="${ignore.id}"] .acts button.act:nth-child(2)`)?.click()
  await wait(70)
  expect(sent('ignore').length === 1 && el('button.again')?.disabled, 'Можно начать скан до сохранения исключения')
  await wait(540)
  expect(!el(`li[data-id="${ignore.id}"]`) && !app.opened, 'Исключённая находка осталась открыта')
  app.toggle(del, true)
  app.toggle(keep, true)
  await wait(520)
  const bottom = () => el('.foot .eat')
  const hole = () => el('.hole button')
  const caption = node => node?.getAttribute('aria-label') ?? node?.innerText ?? ''
  const review = () => /проверить выбор/i.test(caption(bottom()))
  const confirm = () => /держите|удерживайте/i.test(caption(bottom())) && /удал/i.test(caption(bottom()))
  expect(review() && /проверить выбор/i.test(caption(hole())), 'Нет отдельной проверки выбора на обеих кнопках')
  key(bottom(), ' ')
  await wait(250)
  expect(!el('.hole .arc'), 'До проверки можно начать удержание')
  key(bottom(), ' ', {}, 'keyup')
  bottom()?.click()
  await wait(340)
  expect(confirm() && /удал/i.test(caption(hole())), 'После проверки не объяснено действие на кнопках')
  expect(!sent('devour').length && !app.job, 'Обычный щелчок привёл к удалению')
  if (!confirm()) return done()
  const chosen = [del.id, keep.id]
  expect(equal(all('.group li[data-id]').map(row => row.dataset.id), chosen), 'На проверке видны посторонние строки')
  expect(el('#g-delete')?.innerText.includes(del.title) && el('#g-quarantine')?.innerText.includes(keep.title), 'Действия перепутаны')
  expect(!el('.group .tick:enabled, .group .cap button:enabled, button.again:enabled'), 'Состав подтверждения меняется в обход отмены')
  expect(/безвозвратно|навсегда|необратимо/i.test(el('.panel .top').innerText), 'Нет предупреждения о безвозвратном удалении')
  expect(el('.panel .top')?.contains(document.activeElement), 'Фокус не перешёл к предупреждению')
  expect([bottom(), hole()].every(b => b && document.getElementById(b.getAttribute('aria-describedby'))?.innerText.includes('карантин')), 'Нет доступной расшифровки сумм')
  expect(visible(bottom()) && visible(hole()), 'Удержание перекрыто')
  expect(el('.panel .scroll').clientHeight >= 138 && el('.foot').scrollWidth <= el('.foot').clientWidth, 'Список или кнопки не помещаются')
  const cancel = () => all('.panel button').find(b => /изменить выбор|к выбору|назад/i.test(b.innerText))
  expect(visible(cancel()), 'Нет явного возврата к выбору')
  cancel()?.click()
  await wait(90)
  expect(review() && document.activeElement === bottom(), 'Не возвращён фокус на кнопку проверки')
  hole()?.click()
  await wait(120)
  expect(confirm(), 'Центральная кнопка не открывает проверку')
  key(bottom(), 'Enter')
  await wait(150)
  key(window, 'Escape')
  await wait(460)
  expect(app.section === 'accretion' && review() && !el('.hole .arc') && !sent('devour').length, 'Escape не отменяет проверку и удержание')
  bottom()?.click()
  await wait(100)
  app.visible = false
  await wait(90)
  app.visible = true
  await wait(80)
  expect(review(), 'После скрытия окна не сброшено подтверждение')
  bottom()?.click()
  await wait(100)
  app.go('horizon')
  await wait(240)
  app.go('accretion')
  await wait(900)
  expect(review(), 'Подтверждение пережило выход из раздела')
  bottom()?.click()
  await wait(120)
  key(bottom(), ' ')
  await wait(180)
  app.toggle(extra, true)
  await wait(510)
  expect(review() && !el('.hole .arc') && !sent('devour').length, 'Изменение выбора не отменило подтверждение')
  app.toggle(extra, false)
  await wait(80)
  app.devour()
  await wait(125)
  expect(!sent('devour').length, 'Можно послать удаление без проверенного состава')
  if (sent('devour').length) return done()
  bottom()?.click()
  await wait(120)
  key(bottom(), 'Enter', { ctrlKey: true })
  await wait(280)
  expect(!el('.hole .arc'), 'Сочетание Ctrl+Enter запустило удержание')
  key(bottom(), 'Enter', {}, 'keyup')
  await wait(250)
  key(bottom(), 'Enter')
  expect(await until(() => app.meal && !app.job, 5500), 'Подтверждённое действие не дошло до отчёта')
  const requests = sent('devour')
  expect(requests.length === 1 && requests[0].args.scanAt === at, 'Нет связи с единственным конкретным сканом')
  expect(equal(requests[0]?.args.ids, chosen) && equal(requests[0]?.args.deleteIds, [del.id]), 'Неверный список подтверждённых действий')
  expect(equal(app.meal?.outcomes.map(o => o.findingId), chosen), 'Не совпал итог')
  app.meal = null
  app.job = 'devour'
  app.go('horizon')
  await wait(600)
  expect(/очистк/i.test(el('main h1')?.innerText) && /очистк|обработано/i.test(center()?.innerText), 'Во время очистки главный экран сообщает о завершении поиска')
  center()?.click()
  await wait(500)
  expect(app.section === 'accretion' && /остановить/i.test(el('.foot')?.innerText) && sent('devour').length === 1, 'Нельзя вернуться к остановке уже начатой очистки')
  return done()
}

const port = process.argv[2] ?? '9333'
for (const size of [[1100, 700], [1704, 1032], [2560, 1440]]) {
  const go = `http://localhost:5199/?with=scan&speed=40&k=${Date.now()}#accretion`
  const input = JSON.stringify([{ size, go, before: `(${install})()`, wait: 1500 }, { eval: `(${check})()` }])
  const log = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 29000 }).trim()
  console.log(log)
  assert.doesNotMatch(log, /\[исключение\]|\[error\]|\[ошибка eval\]/)
  const { total, issues } = JSON.parse(log.split('\n').at(-1))
  assert.ok(total > 0)
  if (issues.length) process.exitCode = 1
}
