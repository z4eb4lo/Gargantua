// Условия запуска, сохранение настроек и сброс исключений проверяем только на изолированном стенде.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

function install(broken, flat) {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) return
  if (flat) {
    const original = HTMLCanvasElement.prototype.getContext
    HTMLCanvasElement.prototype.getContext = function(type, ...args) {
      if (type.startsWith('webgl')) throw Error('Проверка без 3D')
      return original.call(this, type, ...args)
    }
  }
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
      if (cmd === host.rejectNext) {
        host.rejectNext = null
        reply({ data: { reply: id, error: 'Диск занят' } })
        return
      }
      if (host.failure && (cmd === 'repair' || cmd === 'unrepair')) {
        reply({ data: { reply: id, error: host.failure } })
        return
      }
      const { answer } = await import('/src/lib/rehearsal.ts')
      if (cmd === 'forgive') await new Promise(resolve => setTimeout(resolve, 420))
      const data = await answer(cmd, args)
      if (cmd === 'machine' && host.measure) await host.measure(data)
      if (cmd === 'settings' && host.pending) await host.pending
      if (host.delayed?.cmd === cmd) {
        const delay = host.delayed
        host.delayed = null
        delay.ready()
        await delay.pending
      }
      if (cmd === 'hello') {
        data.preview = broken
        data.autostart = false
        data.canExtinguish = !broken
        data.settingsError = broken ? 'Ошибка settings.json. Проверьте файл и перезапустите программу.' : null
        data.settings = await answer('settings', { ignored: broken ? [] : ['id1', 'id2'], reducedMotion: false })
        if (!broken) {
          reply({ data: { event: 'session', data: data.sessions[1] } })
          reply({ data: { event: 'session', data: data.sessions.shift() } })
          reply({ data: { event: 'quasar', data: { ...data.quasar, game: { id: 'early', name: 'Игра на старте' } } } })
        }
      }
      reply({ data: { reply: id, data } })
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
    app.quasar = { ...app.quasar, mood: 'on', byHand: true }
    await wait(100)
    expect(!el('.hole button:enabled'), 'Отладка разрешает гасить профиль при потере настроек')
    app.quasar = { ...app.quasar, mood: 'off', byHand: false }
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
  if (!await until(() => app.machine?.gpu && app.pulse?.gpu)) throw Error('Нет тестовых датчиков')
  const { parts } = await import(performance.getEntriesByType('resource').find(e => e.name.includes('/src/lib/hardware.ts')).name)
  const { emit } = await import(performance.getEntriesByType('resource').find(e => e.name.includes('/src/lib/bridge.ts')).name)
  expect(app.quasar.game?.id === 'early' && !app.canScan, 'Начальный ответ скрыл игру, которая запустилась во время чтения данных')
  expect(app.sessions.map(s => s.id).join() === 's1,s2,s3,s4', 'Начальный ответ потерял или задвоил только что записанный полёт')
  emit('quasar', { ...app.quasar, game: null })
  const { host } = window.testHost
  const delayNext = cmd => {
    let ready, release
    const started = new Promise(resolve => { ready = resolve })
    host.delayed = { cmd, ready, pending: new Promise(resolve => { release = resolve }) }
    return { started, release }
  }
  // В четырёх записях стенда активны 2370, 3260, 1840 и 4990 секунд.
  const played = () => app.games.find(g => g.id === 'genshin').seconds
  expect(played() === 12460, 'Время игры не учитывает запись, полученную во время запуска')
  app.go('blackbox')
  await until(() => el('main .log li'))
  const archive = delayNext('forget')
  const removal = app.forget('s4', app.sessions[3].started)
  await archive.started
  const fresh = { ...app.sessions[0], id: 's5', activeSeconds: 120, seconds: 180, started: new Date().toISOString() }
  emit('session', fresh)
  emit('session', { ...fresh })
  expect(played() === 12580, 'Игровое время после события устарело или двойное')
  archive.release()
  expect(await removal && app.sessions.map(s => s.id).join() === 's5,s1,s2,s3', 'Ответ удаления скрыл новую запись или вернул удалённую')
  expect(played() === 7590, 'После удаления время игры расходится с архивом')
  el('.notice button')?.click()
  const original = app.settings.quasar
  const { light } = await import(performance.getEntriesByType('resource').find(e => e.name.includes('/src/lib/holds.ts')).name)
  const start = () => el('.auto .link')
  const previous = app.quasar
  app.go('quasar')
  await app.change({ sound: true, quasar: { off: ['gpu-clocks'], auto: ['genshin'], coreOffset: 0, memoryOffset: 0, record: true } })
  expect(await until(() => start() && el('.hole button')), 'Нет предложения автозапуска')
  const tab = name => [...document.querySelectorAll('main [role=tab]')].find(t => t.innerText === name)
  tab('Игры')?.click()
  await wait(120)
  const gameRow = [...document.querySelectorAll('main li')].find(li => li.querySelector('h3')?.textContent === 'Genshin Impact')
  expect(/2,1\s*ч в записях/.test(gameRow?.innerText), 'В разделе «Игры» осталось неверное время Genshin')
  tab('Ступени')?.click()
  const startup = delayNext('autostart')
  start()?.click()
  await startup.started
  start()?.click()
  await wait(60)
  expect(sent('autostart').length === 1 && start()?.disabled, 'Повторный ввод отправил вторую команду планировщику')
  startup.release()
  expect(await until(() => app.autostart && !start()), 'Автозапуск не подтверждён')
  await app.setAutostart(false)
  host.rejectNext = 'autostart'
  await app.setAutostart(true)
  expect(!app.autostart && !start()?.disabled && app.notice?.text === 'Диск занят', 'При ошибке автозапуска переключатель застрял или сохранил неверное состояние')
  host.rejectNext = 'settings'
  const savedSound = await app.change({ sound: false })
  expect(!savedSound && app.settings.sound && !app.saving && app.canToggleQuasar, 'После неудачной записи изменились настройки или очередь осталась занятой')
  el('.notice[role=alert] button')?.click()
  await wait(250)
  const lamp = el('.hole button')
  hold(lamp)
  await wait(120)
  expect(light.held, 'Не удалось начать удержание профиля')
  emit('quasar', { ...previous, game: { id: 'fake-game', name: 'Проба' } })
  await wait(120)
  expect(!light.held, 'Удержание включения продолжилось после смены игры')
  lamp?.dispatchEvent(new KeyboardEvent('keyup', { key: ' ', bubbles: true }))
  emit('quasar', previous)
  const unchanged = app.settings
  hold(lamp)
  await wait(120)
  expect(light.held, 'Не удалось начать подтверждение перед сменой мощности')
  app.settings = { ...unchanged, quasar: { ...unchanged.quasar, gpuWatts: 118 } }
  await wait(150)
  expect(!light.held, 'Подтверждение профиля продолжилось при смене лимита мощности')
  lamp?.dispatchEvent(new KeyboardEvent('keyup', { key: ' ', bubbles: true }))
  app.settings = unchanged

  // Сохранение других настроек может завершиться и до, и после ответа калибровки.
  const slowTune = delayNext('tune')
  const run = app.tune()
  await slowTune.started
  await app.change({ sound: false, quasar: { record: false } })
  slowTune.release()
  await run
  expect(!app.settings.sound && !app.settings.quasar.record, 'Ответ калибровки отменил более позднюю настройку звука и записи')
  expect(app.settings.quasar.off.includes('gpu-clocks'), 'Калибровка сама включила разгон')
  expect(app.settings.quasar.coreOffset === 165 && app.settings.quasar.memoryOffset === 1300, 'Не показаны новые частоты')
  await app.change({ quasar: { off: ['gpu-clocks'], coreOffset: 0, memoryOffset: 0 } })
  const slowSound = delayNext('settings')
  const secondRun = app.tune()
  const edit = app.change({ sound: true })
  await slowSound.started
  expect(await until(() => app.tuneSteps.at(-1)?.phase === 'proof'), 'Нет финальной пробы на стенде')
  await wait(200)
  slowSound.release()
  await Promise.all([secondRun, edit])
  expect(app.settings.sound && app.settings.quasar.coreOffset === 165 && app.settings.quasar.memoryOffset === 1300, 'Опоздавшая настройка звука сбросила новые частоты')
  expect(!app.saving && app.canToggleQuasar && !app.job, 'После подтверждения верных частот режим остался заблокирован')

  emit('quasar', { ...previous, mood: 'on', byHand: true })
  const oldMode = delayNext('extinguish')
  const off = app.extinguish()
  await oldMode.started
  emit('quasar', { ...previous, mood: 'on', game: { id: 'other', name: 'Другая игра' } })
  oldMode.release()
  await off
  expect(app.quasar.mood === 'on' && app.quasar.game?.id === 'other', 'Старый ответ гашения скрыл новую игру и её профиль')
  emit('quasar', previous)
  app.go('horizon')
  await wait(700)
  await app.change({ quasar: { off: ['gpu-clocks'], auto: ['genshin'] } })
  const slow = delayNext('settings')
  const power = app.flip('off', 'power')
  await slow.started
  const screen = app.flip('off', 'screen')
  await wait(60)
  expect(!app.canToggleQuasar, 'Можно начать включение профиля до подтверждения его настроек')
  slow.release()
  await Promise.all([power, screen])
  const marked = ['gpu-clocks', 'power', 'screen']
  expect(marked.every(id => app.settings.quasar.off.includes(id)), 'При двух быстрых переключениях пропала отключённая ступень')
  expect(marked.every(id => sent('settings').at(-1).args.quasar.off.includes(id)), 'Вторая команда забыла предыдущее отключение ступени')
  expect(app.canToggleQuasar, 'Включение не разблокировалось после записи настроек')
  await Promise.all([app.flip('auto', 'genshin'), app.flip('auto', 'steam-570')])
  expect(!app.settings.quasar.auto.includes('genshin') && app.settings.quasar.auto.includes('steam-570'), 'Два переключателя игр перезаписали друг друга')
  const value = delayNext('settings')
  const lower = app.change({ quasar: { gpuWatts: 118 } })
  await value.started
  const latest = app.change({ quasar: { gpuWatts: 134 } })
  await wait(60)
  value.release()
  await Promise.all([lower, latest])
  expect(app.settings.quasar.gpuWatts === 134, 'Запоздалая команда вернула прежнее значение ползунка')
  const normal = app.machine
  const changing = delayNext('settings')
  const first = app.change({ quasar: { record: false } })
  await changing.started
  const enable = app.flip('off', 'gpu-clocks')
  app.machine = { ...normal, gpuPower: null }
  changing.release()
  await Promise.all([first, enable])
  expect(app.settings.quasar.off.includes('gpu-clocks'), 'Отложенная команда включила разгон после потери карты')
  expect(/видеокарт/i.test(el('.notice[role=alert]')?.innerText), 'Нет причины отмены включения разгона')
  el('.notice[role=alert] button')?.click()
  app.machine = normal
  await app.change({ quasar: original })
  const saved = app.pulse, machine = app.machine
  const cpuGauge = () => [...document.querySelectorAll('.gauges .gauge')].find(x => x.innerText.includes('Процессор'))?.innerText
  const cpu = () => parts().find(p => p.id === 'cpu')
  emit('pulse', { ...saved, cpu: { load: null, peak: null, mhz: 4100, threads: [] } })
  await Promise.resolve()
  expect(!/%|NaN/.test(cpuGauge()) && /4,10\s*ГГц/.test(cpuGauge()) && cpuGauge()?.includes('—'), 'Недоступная загрузка процессора показана как простой или скрывает частоту')
  expect(!/%|NaN/.test(cpu().brief) && cpu().specs.length === 1 && cpu().specs[0].name === 'Частота', 'На модели есть вымышленные показания загрузки ЦП')
  expect(app.past.cpu.at(-1) == null, 'Пропуск в истории ЦП показан как простой')
  emit('pulse', { ...saved, cpu: { load: 0, peak: 0, mhz: 0, threads: [0, 0] } })
  await Promise.resolve()
  expect(/0\s*%/.test(cpuGauge()) && !/ГГц|NaN/.test(cpuGauge()), 'Нет настоящего простоя ЦП или нарисована нулевая частота')
  expect(!/ГГц|NaN/.test(cpu().brief) && cpu().specs.length === 2 && cpu().specs.every(s => s.value === '0' && s.unit === '%'), 'В карточке ЦП перепутаны недоступная частота и измеренный простой')
  app.machine = { ...machine, gpu: { ...machine.gpu, pcieGen: 0, pcieWidth: 0, driver: '' } }
  app.pulse = { ...saved, gpu: { ...saved.gpu, temperature: 0, watts: 0, coreMhz: 0, vramTotal: 0, load: 0, fan: 0 } }
  await Promise.resolve()
  const gpu = parts().find(p => p.id === 'gpu')
  expect(!/0 Вт|0°/.test(gpu.brief) && !/×0|PCIe 0|драйвер ,/.test(gpu.note), 'На модели подставлены нули вместо отсутствующих показаний')
  expect(!gpu.specs.some(x => ['Нагрев', 'Ядро', 'Мощность', 'Видеопамять'].includes(x.name) && /^(0|0°)$/.test(x.value)), 'В сведениях о карте потеря датчика выглядит как измеренный ноль')
  expect(gpu.specs.some(x => x.name === 'Загрузка' && x.value === '0'), 'Потерян реальный простой карты')
  expect(gpu.specs.some(x => x.name === 'Вентиляторы' && x.value === '0'), 'Потеряно настоящее нулевое задание вентилятора')
  const gauge = () => [...document.querySelectorAll('.gauges .gauge')].find(x => x.innerText.includes('Видеокарта'))
  expect(/нет данных/i.test(gauge()?.innerText), 'На главной не объяснено отсутствие показаний')
  app.pulse = { ...saved, gpu: { ...saved.gpu, watts: 54, temperature: 0 } }
  await Promise.resolve()
  expect(/54\s*Вт/.test(gauge()?.innerText) && !/0\s*°/.test(gauge()?.innerText), 'При недоступной температуре потеряна мощность или видны нулевые градусы')
  emit('pulse', { ...saved, gpu: { ...saved.gpu, watts: 51, load: null, fan: null, temperature: 48 } })
  await Promise.resolve()
  const failed = parts().find(p => p.id === 'gpu')
  expect(!failed.specs.some(x => ['Загрузка', 'Вентиляторы'].includes(x.name)), 'Показаны фиктивные проценты при потере датчиков')
  expect(/51\s*Вт/.test(gauge()?.innerText) && /48\s*°/.test(gauge()?.innerText) && !/%|NaN/.test(gauge()?.innerText), 'Потеря загрузки скрыла исправные показания или выглядит как простой')
  expect(gauge()?.innerText.includes('—') && app.past.gpu.at(-1) == null, 'Пропуск в истории загрузки выглядит как измеренное значение')
  app.pulse = saved
  app.machine = machine
  app.go('accretion')
  await wait(900)
  const scan = app.scan
  app.scan = null
  await wait(300)
  expect(visible(reset()) && /2\s+исключения/i.test(el('main').innerText), 'Исключения нельзя вернуть перед поиском')
  const search = () => el('.hole .face:not([inert]) button:enabled')
  expect(/без удаления|только чтение/i.test(search()?.innerText) && !/полминуты|три диска/i.test(search()?.innerText), 'Поиск обещает фиксированное время и число дисков')
  const exclusions = app.settings
  hold(reset())
  await wait(180)
  expect(el('.excluded button')?.innerText === 'Держите…', 'Не началось удержание сброса')
  app.settings = { ...exclusions, ignored: ['новое', 'другое'] }
  await wait(200)
  expect(el('.excluded button')?.innerText !== 'Держите…', 'Удержание сброса продолжилось при изменившихся исключениях')
  el('.excluded button')?.dispatchEvent(new KeyboardEvent('keyup', { key: ' ', bubbles: true }))
  app.settings = exclusions
  app.job = 'scan'
  const progress = (fraction, files) => emit('scan', { fraction, stage: 'Проверяю копии', files, drives: { C: 1, E: 1 }, found: null })
  progress(0.209, 12001)
  await wait(550)
  const during = () => el('.hole .face:not([inert])')?.innerText.replaceAll(/\s/g, '')
  expect(/21(процент$|%)/i.test(during()) && /12\s*001\s+файл(?:$|,)/.test(el('main .scan p')?.innerText), 'Неверная подпись для 21 % и 12 001 файла')
  progress(0.42, 12002)
  await wait(100)
  expect(/42(процента$|%)/i.test(during()) && /12\s*002\s+файла(?:$|,)/.test(el('main .scan p')?.innerText), 'Неверная подпись для 42 % и 12 002 файлов')
  app.go('horizon')
  await wait(750)
  expect(/поиск/i.test(el('main h1')?.innerText) && /42/.test(search()?.innerText), 'Главный экран предлагает новый поиск и скрывает ход текущего')
  progress(0.71, 12011)
  await wait(120)
  expect(/71/.test(search()?.innerText), 'На главной остановился счётчик поиска')
  search()?.click()
  await wait(700)
  expect(app.section === 'accretion' && app.job === 'scan' && !sent('scan').length && /12\s*011\s+файлов/.test(el('main .scan p')?.innerText), 'Не удалось вернуться к текущему поиску одним нажатием')
  app.job = app.scanStep = null
  app.go('accretion')
  await wait(550)
  const inGame = { ...app.quasar, game: { id: 'test', name: 'Проверка' } }
  const afterGame = { ...app.quasar, game: null }
  emit('quasar', inGame)
  await wait(300)
  expect(!el('.hole button:enabled') && /закройте игру/i.test(document.body.innerText), 'При свёрнутой игре можно начать поиск или нет пояснения')
  emit('quasar', afterGame)
  await wait(280)
  expect(el('.hole button:enabled')?.innerText.includes('Найти мусор'), 'Поиск недоступен после выхода из игры')
  app.scan = scan
  await wait(900)
  const candidate = scan.findings.find(f => f.method === 'delete')
  app.toggle(candidate, true)
  app.review()
  await wait(250)
  expect(app.reviewing, 'Не удалось начать проверку перед запуском игры')
  emit('quasar', inGame)
  await wait(300)
  expect(!app.reviewing && !app.canClean && el('.foot .eat')?.disabled && el('button.again')?.disabled, 'Игра не остановила подтверждение очистки и повторный поиск')
  expect(/закройте игру/i.test(el('#actions')?.innerText), 'Нет причины блокировки под списком находок')
  emit('quasar', afterGame)
  await wait(300)
  expect(app.canClean && app.needsReview && !app.reviewing && !el('button.again')?.disabled, 'После игры восстановилось старое согласие на удаление или поиск заблокирован')
  app.cancelReview()
  app.toggle(candidate, false)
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
  const stale = delayNext('settings')
  const early = app.change({ sound: false })
  await stale.started
  const button = reset()
  if (!button) return result()
  button.scrollIntoView({ block: 'center' })
  hold(button)
  await wait(1350)
  stale.release()
  await early
  expect(await until(() => sent('forgive').length), 'Удержание не вернуло находки в поиск')
  expect(el('button.again')?.disabled && app.job === 'ignore', 'Поиск доступен до записи исключений')
  await until(() => !app.job)
  expect(!reset() && !app.settings.ignored.length && sent('forgive').length === 1, 'Сброс не применился или сработал дважды')
  expect(app.scan === scan && !app.picked.size && !sent('devour').length && !sent('scan').length, 'Сброс изменил уже просмотренный выбор или повторил скан')
  expect(/следующ|заново/i.test(el('.notice')?.innerText), 'Не объяснено, когда находки снова появятся')
  const physical = { width: 2560, height: 1440, hz: 260, remote: false }
  const remote = { width: 0, height: 0, hz: 0, remote: true }
  let actual = remote, watts = 130, delay = 0, reading = 0, peak = 0
  window.testHost.host.measure = async m => {
    peak = Math.max(peak, ++reading)
    m.screen = actual
    m.bestHz = actual.hz
    m.gpuPower = { ...m.gpuPower, currentWatts: watts }
    if (delay) await wait(delay)
    --reading
  }
  app.go('iron')
  const pulse = () => emit('pulse', { ...app.pulse, screen: actual })
  app.machine = { ...app.machine, screen: remote, bestHz: 0 }
  pulse()
  await wait(300)
  actual = physical
  pulse()
  await wait(450)
  expect(app.machine.screen.hz === 260 && !app.machine.screen.remote && /260\s*Гц/.test(el('main').textContent), 'Сохранился удалённый экран после возврата за монитор')
  const inspections = sent('machine').length
  for (let i = 0; i < 10; i++) pulse()
  await wait(150)
  expect(sent('machine').length === inspections, 'Каждый отсчёт без изменения режима заново опрашивает все устройства')
  watts = 140
  emit('quasar', { ...app.quasar, mood: 'on', byHand: true })
  await wait(400)
  expect(app.machine.gpuPower?.currentWatts === 140, 'Показан прежний лимит GPU после применения профиля')
  delay = 250
  actual = remote
  pulse()
  await wait(80)
  actual = { ...physical, hz: 144 }
  watts = 130
  pulse()
  emit('quasar', { ...app.quasar, mood: 'off', byHand: false })
  await wait(850)
  expect(peak === 1 && app.machine.screen.hz === 144 && app.machine.gpuPower?.currentWatts === 130, 'Опоздавший осмотр заменил новый режим или два осмотра идут одновременно')
  emit('visible', false)
  await wait(100)
  const hidden = sent('machine').length
  actual = remote
  pulse()
  await wait(100)
  expect(sent('machine').length === hidden, 'Скрытое окно опрашивает железо')
  emit('visible', true)
  await wait(550)
  expect(app.machine.screen.remote && !app.machine.screen.hz, 'При открытии остался недоступный монитор')
  delay = 0
  const game = { id: 'fake', name: 'Тестовая игра' }
  watts = 140
  emit('quasar', { ...app.quasar, game, mood: 'on', byHand: true })
  expect(await until(() => app.machine.gpuPower?.currentWatts === 140, 1100), 'При свёрнутой игре не виден новый лимит GPU')
  watts = 130
  emit('quasar', { ...app.quasar, game, mood: 'off', byHand: false })
  expect(await until(() => app.machine.gpuPower?.currentWatts === 130, 1100), 'При свёрнутой игре не виден возврат исходного лимита GPU')
  emit('quasar', { ...app.quasar, game: null })
  const card = () => app.machine.checks.find(c => c.id === 'gpu-idle')
  const row = [...document.querySelectorAll('main li > button')].find(b => b.textContent.includes(card().title))
  row?.click()
  await wait(120)
  expect(!!el('li.open .acts button:enabled') && !card().canUndo, 'Нет доступной починки перед проверкой сбоя')
  const action = el('li.open .acts button:enabled')
  const oldReport = app.machine
  hold(action)
  await wait(180)
  expect(action?.innerText === 'Держите…', 'Не началось подтверждение починки')
  app.machine = { ...oldReport, checks: oldReport.checks.map(c => c.id === 'gpu-idle' ? { ...c, warning: 'Профиль устройства сменился' } : c) }
  await wait(200)
  expect(el('li.open .warning')?.innerText.includes('сменился') && action?.innerText !== 'Держите…', 'Удержание продолжилось с новым предупреждением о починке')
  action?.dispatchEvent(new KeyboardEvent('keyup', { key: ' ', bubbles: true }))
  app.machine = oldReport
  host.failure = 'Драйвер не подтвердил новые параметры питания'
  host.measure = m => { m.checks.find(c => c.id === 'gpu-idle').canUndo = true }
  const before = sent('machine').length
  await app.repair(card())
  const undo = () => [...document.querySelectorAll('li.open .acts button:enabled')].find(b => /вернуть как было/i.test(b.innerText))
  expect(await until(() => card().canUndo && undo(), 1100), 'После отказа драйвера недоступна сохранённая копия')
  expect(sent('repair').length === 1 && sent('machine').length === before + 1, 'Нужен один осмотр после отказа без повтора починки')
  expect(el('.notice[role=alert]')?.innerText.includes(host.failure), 'Пропала причина ошибки починки')
  host.failure = 'Ошибка исходных данных в repairs.json'
  host.measure = m => { Object.assign(m.checks.find(c => c.id === 'gpu-idle'), { fix: null, canUndo: false }) }
  await app.repair(card(), true)
  expect(await until(() => !card().fix && !card().canUndo && !el('li.open .acts button:enabled'), 1100), 'После ошибки чтения копии остались прежние кнопки')
  expect(sent('unrepair').length === 1 && sent('machine').length === before + 2, 'После отказа отмены нужен один осмотр без повтора команды')
  expect([...document.querySelectorAll('.notice[role=alert]')].some(n => n.innerText.includes(host.failure)), 'Пропала причина ошибки восстановления')
  app.go('quasar')
  emit('quasar', { ...app.quasar, mood: 'on', byHand: true })
  await wait(850)
  let release
  host.pending = new Promise(resolve => { release = resolve })
  const count = sent('settings').length
  const pending = app.change({ sound: true })
  await until(() => sent('settings').length > count)
  const queued = app.flip('auto', 'steam-570')
  expect(app.canToggleQuasar, 'Ожидание настроек не даёт погасить активный профиль')
  const settingsError = 'Файл settings.json недоступен. Перезапустите программу.'
  const settings = { ...app.settings, sound: false, quasar: { ...app.settings.quasar, auto: [], record: false, off: ['power', 'gpu-power', 'gpu-clocks', 'screen'] } }
  emit('settingsLost', { settingsError, settings })
  release()
  await Promise.all([pending, queued])
  expect(sent('settings').length === count + 1, 'После перехода в режим просмотра ушло отложенное изменение')
  await wait(250)
  expect(app.preview && app.settingsError === settingsError && !app.settings.sound && !app.settings.quasar.record && !app.settings.quasar.auto.length, 'Опоздавшая команда вернула настройки или не включился просмотр')
  expect(!el('button[role=switch]:enabled, .auto button:enabled, button[aria-label="Звук"]:enabled'), 'Правки доступны после потери настроек')
  expect(/settings\.json/.test(el('.panel .top').innerText), 'Потеря настроек не объяснена при активном профиле')
  const rollback = el('.hole button[aria-label*="погасить"]')
  expect(visible(rollback), 'Нельзя вернуть железо при утрате настроек')
  hold(rollback)
  const done = await until(() => app.quasar.mood === 'off')
  expect(done && sent('extinguish').length === 2, `Удержание не погасило квазар после потери настроек: ${app.quasar.mood}, команд: ${sent('extinguish').length}`)
  await wait(200)
  expect(!el('.hole button:enabled') && !sent('ignite').length, 'После гашения можно снова зажечь квазар с потерянными настройками')
  return result()
}

const port = process.argv[2] ?? '9333'
const flat = process.argv.includes('--flat')
for (const size of flat ? [[1100, 700]] : [[1100, 700], [1704, 1032], [2560, 1440]]) for (const broken of [true, false]) {
  const go = `http://localhost:5199/?with=scan,quarantine,sessions&speed=40&k=${Date.now()}`
  const input = JSON.stringify([{ size, go, before: `(${install})(${broken}, ${flat})`, wait: 1500 }, { eval: `(${check})(${broken})` }, { go: 'about:blank' }])
  const log = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 36000 }).trim()
  console.log(log)
  assert.doesNotMatch(log, /\[исключение\]|\[error\]|\[ошибка eval\]|derived_inert/)
  const { total, problems } = JSON.parse(log.split('\n').at(-1))
  assert.ok(total > 0)
  if (problems.length) process.exitCode = 1
}
