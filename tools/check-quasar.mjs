// Воспроизводим пары событий калибровки и отладочный режим. Только подставной движок.
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

async function check() {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) throw Error('Нужен стенд')
  const load = name => import(performance.getEntriesByType('resource').find(e => e.name.includes(`/src/lib/${name}.ts`)).name)
  const { app } = await load('state.svelte')
  const { emit } = await load('bridge')
  const problems = []
  let total = 0
  const expect = (ok, reason) => { total++; if (!ok) problems.push(reason) }
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
  const tab = async name => {
    const b = [...document.querySelectorAll('[role=tab]')].find(el => el.innerText === name)
    if (!b) throw Error(`Нет вкладки ${name}`)
    b.click()
    await delay(350)
  }
  app.preview = true
  await delay(500)
  const active = s => document.querySelectorAll(s).length
  expect(!active('button[role=switch]:enabled, .auto button:enabled, .hole button:enabled'), 'Окно просмотра позволяет менять профиль')
  expect(!/Удерживайте чёрную дыру|держите/i.test(document.querySelector('.hole').innerText + document.querySelector('.panel .top').innerText), 'В просмотре предлагается зажечь квазар')
  expect(!active('button[aria-label="Звук"]:enabled'), 'Можно менять настройки в режиме просмотра')
  const initial = app.quasar
  expect(initial.stages.map(s => s.id).join() === 'power,gpu-power,gpu-clocks,screen', 'На стенде есть ступени, которых нет в аппаратном профиле')
  app.quasar = { ...initial, mood: 'off', report: initial.stages.map(s => ({ ...s, status: 'skipped', detail: 'уже 130 Вт' })) }
  await delay(500)
  expect(/без изменений|не изменил|пропущен/i.test(document.querySelector('.panel .top').innerText), 'Ни одна ступень не применилась, но об этом не сказано')
  expect(/уже 130 Вт/.test(document.querySelector('[role=tabpanel]').innerText), 'Нет причин пропуска всех ступеней')
  app.quasar = initial
  await tab('Игры')
  expect(!active('button[role=switch]:enabled'), 'В режиме просмотра доступны автозапуск и игры')
  await tab('Разгон')
  const inputs = () => active('[role=tabpanel] input:enabled, [role=tabpanel] button:enabled')
  expect(inputs() === 0, 'Можно начать калибровку или изменить частоты при просмотре')
  app.preview = false
  await delay(100)
  expect(inputs() >= 4, 'Недоступны регулировки на стенде')
  app.saving++
  await delay(80)
  expect(!active('.acts button:enabled'), 'До подтверждения настроек доступна калибровка')
  app.saving--
  const normal = app.machine
  const saved = app.settings
  const setProfile = part => { app.settings = { ...saved, quasar: { ...saved.quasar, ...part } } }
  await Promise.resolve()
  const tune = document.querySelector('.acts button:enabled')
  tune.focus()
  tune.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true }))
  await delay(160)
  expect(tune.innerText === 'Держите…', 'Не началось подтверждение калибровки')
  setProfile({ coreOffset: 160, memoryOffset: 1200 })
  await delay(160)
  expect(/заново/.test(tune.innerText), 'Удержание калибровки сохранилось при смене частот')
  tune.dispatchEvent(new KeyboardEvent('keyup', { key: ' ', bubbles: true }))
  app.settings = saved
  for (const [asked, effective] of [[250, normal.gpuPower.maxWatts], [1, normal.gpuPower.minWatts]]) {
    setProfile({ gpuWatts: asked })
    await delay(80)
    const power = document.querySelector('[role=tabpanel] input[type=range]')
    expect(+power.value === effective && power.getAttribute('aria-valuetext') === `${effective} Вт` && power.closest('label').innerText.includes(`${effective} Вт`), `Задано ${asked} Вт: шкала расходится с целью движка ${effective} Вт`)
  }
  app.settings = saved
  for (const [label, change] of [
    ['нулевой лимит', { gpuPower: { minWatts: 0, maxWatts: 0, defaultWatts: 0, currentWatts: 0 } }],
    ['потеря показаний', { gpuPower: { ...normal.gpuPower, currentWatts: 0 } }],
    ['исчезновение карты', { gpu: null }],
  ]) {
    app.machine = { ...normal, ...change }
    await delay(80)
    expect(!inputs(), `${label}: доступны частоты или калибровка`)
    expect(!/заводские|Верхний предел/.test(document.querySelector('[role=tabpanel]').innerText), `${label}: показаны недостоверные лимиты`)
  }
  await tab('Ступени')
  const controls = () => [...document.querySelectorAll('[role=tabpanel] button[role=switch]')].filter((_, i) => ['gpu-power', 'gpu-clocks'].includes(initial.stages[i].id))
  setProfile({ off: ['gpu-power', 'gpu-clocks'] })
  await delay(90)
  expect(controls().length === 2 && controls().every(el => el.disabled), 'При недоступной карте можно включить GPU во вкладке ступеней')
  expect(/недоступн|нет данных/i.test(document.querySelector('[role=tabpanel]').innerText), 'Нет причины блокировки ступеней GPU')
  setProfile({ off: [] })
  await delay(90)
  expect(controls().every(el => !el.disabled), 'Выключение выбранных ступеней должно оставаться доступным')
  app.machine = normal
  const stage = i => controls()[i]?.closest('li')?.innerText.replaceAll(/\s/g, '') ?? ''
  setProfile({ off: [], gpuWatts: 118, coreOffset: 315, memoryOffset: 2100 })
  await delay(100)
  expect(/118Вт/.test(stage(0)) && !/максимумватт/.test(stage(0)), 'При ограничении мощности до 118 Вт описание предлагает максимум')
  expect(/\+315МГц/.test(stage(1)) && /\+2100МГц/.test(stage(1)), 'Перед запуском не видны обе прибавки в игровом профиле')
  setProfile({ off: [], gpuWatts: 0, coreOffset: 0, memoryOffset: 0 })
  await delay(100)
  expect(/140Вт/.test(stage(0)), 'Автоматический лимит не показывает цель карты')
  expect(/нетприбавки|безприбавки|невыбран|неподобран|незадан|пропущен/i.test(stage(1)) && !/\+0МГц/.test(stage(1)), 'При нулевых частотах ступень обещает разгон')
  setProfile({ off: ['gpu-power', 'gpu-clocks'], gpuWatts: 118, coreOffset: 315, memoryOffset: 2100 })
  await delay(100)
  expect(!/118Вт|\+315МГц|\+2100МГц/.test(stage(0) + stage(1)), 'Выключенная ступень обещает применить частоты или лимит')
  setProfile({ off: [], gpuWatts: 500, coreOffset: 0, memoryOffset: 750 })
  await delay(100)
  expect(/140Вт/.test(stage(0)) && !/500Вт/.test(stage(0)), 'Лимит, сохранённый для другой карты, показан без поправки на доступный диапазон')
  expect(/ядро.*безприбавки/i.test(stage(1)) && /\+750МГц/.test(stage(1)), 'При разгоне только памяти непонятно, какая частота меняется')
  app.settings = saved
  await tab('Разгон')
  app.job = 'tune'
  const zero = { errors: 0, compute: 0, bandwidth: 0, temperature: 0, watts: 0, mhz: 0 }
  const send = async (phase, core, memory, ok, trial = zero) => {
    emit('tune', { phase, core, memory, ok, trial, note: '', fraction: 0.1 })
    await delay(70)
  }
  const real = { ...zero, compute: 100, bandwidth: 200, temperature: 53, watts: 102, mhz: 2550 }
  await send('baseline', 0, 0, null)
  expect(/на паузе|приостанов/i.test(document.querySelector('.panel .top').innerText), 'Нет объяснения паузы сцены при калибровке')
  expect(!document.querySelector('.live')?.innerText.includes('0 °C'), 'В начале шага показаны фиктивные датчики')
  expect(!active('[role=tabpanel] input:enabled'), 'Во время калибровки меняются частоты')
  expect(!active('.hole button:enabled'), 'Во время калибровки доступно включение профиля')
  expect(active('.acts button:enabled') === 1 && /прервать/i.test(document.querySelector('.acts button').innerText), 'Прервать калибровку невозможно')
  await send('baseline', 0, 0, true, real)
  await send('proof', 45, 300, true, { ...real, watts: 0, mhz: 0 })
  const partial = document.querySelector('.live').innerText
  expect(/53\s*°C/.test(partial) && !/0\s*(Вт|МГц)/.test(partial), 'Калибровка подставляет нули вместо недоступных датчиков')
  await send('core', 45, 0, null)
  expect(!active('.charts circle'), 'Прогресс до замера попал на график')
  await send('core', 45, 0, true, { ...real, compute: 105 })
  await send('core', 90, 0, null)
  await send('core', 90, 0, false, { ...real, compute: 110, errors: 1 })
  await send('memory', 0, 300, null)
  await send('memory', 0, 300, true, { ...real, bandwidth: 204 })
  const chart = document.querySelector('.charts')
  expect(active('.charts circle') === 3 && active('.charts .fail') === 1, 'Неверное количество точек')
  expect(!/Infinity|NaN|∞/.test(chart?.outerHTML), 'Неверные значения на графике')
  expect(/5,0\s*%/.test(chart?.innerText) && /2,0\s*%/.test(chart?.innerText), 'Нет прироста по удачным пробам')
  expect(!/90\s*МГц/.test(chart?.innerText), 'Неудачная проба показана как успешная')
  await send('memory', 0, 600, false)
  expect(!/0 °C|0 МГц/.test(document.querySelector('.live').innerText), 'При сбое драйвера показаны фиктивные данные')
  await send('baseline', 0, 0, true, { ...real, compute: 105, bandwidth: 198 })
  expect(!/5,0\s*%/.test(chart?.innerText) && /2,0\s*%/.test(chart?.innerText), 'Прирост на графике не сверен с лучшей скоростью без разгона')
  app.job = null
  app.tuned = { core: 315, memory: 900, seconds: 100, computeGain: -0.02, bandwidthGain: 0.06, resets: 1, steps: app.tuneSteps }
  app.settings = { ...app.settings, quasar: { ...app.settings.quasar, coreOffset: 315 } }
  await delay(100)
  const result = document.querySelector('.won').innerText
  expect(!/быстрее на [−-]/i.test(result) && /[−-]2,0\s*%/.test(result) && /6,0\s*%/.test(result), 'Снижение скорости выдано за ускорение')
  expect(/драйвер/i.test(result), 'В итоге потеряны перезапуски драйвера')
  expect(/FPS/i.test(result), 'Нет предупреждения о разнице между скоростью пробы и FPS игры')
  expect(document.querySelector('.two input').value === '315', 'Итоговая прибавка к ядру не помещается на шкале')
  setProfile({ coreOffset: 0, memoryOffset: 0 })
  app.tuned = { ...app.tuned, core: 0, memory: 0, computeGain: 0, bandwidthGain: 0 }
  await delay(100)
  const noGain = document.querySelector('.won')
  expect(/без разгона|без прибавки|заводск/i.test(noGain.innerText) && !/\+0\s*МГц/.test(noGain.innerText), 'Не объяснено, что полезную прибавку найти не удалось')
  expect(noGain.getAttribute('role') === 'status' && /драйвер/i.test(noGain.innerText), 'Итог без разгона теряет сообщение о сбоях или не объявляется')
  app.machine = { ...app.machine, gpuPower: null }
  await delay(100)
  expect(!inputs(), 'При недоступной видеокарте остались регулировки частот')
  app.machine = { ...app.machine, gameDrive: 'D' }
  app.bench = [{ disks: [{ letter: 'E', sequential: 6900, random: 111 }, { letter: 'D', sequential: 103, random: 15000 }] }]
  await tab('Плацебо')
  const explanation = () => document.querySelector('[role=tabpanel]').innerText
  expect(/D:/.test(explanation()) && /103\s*МБ\/с/.test(explanation()) && !/6,9\s*ГБ\/с/.test(explanation()), 'За замер диска игры выдан самый быстрый накопитель')
  app.machine = { ...app.machine, gameDrive: null }
  app.pulse = null
  await Promise.resolve()
  expect(!/20\s*ГБ|лежит на NVMe|6,9\s*ГБ\/с/i.test(explanation()), 'Без датчиков и пути игры показаны вымышленные значения')
  app.bench = [{ disks: [] }]
  await delay(250)
  expect(/Прогрев файлов/.test(explanation()) && !/\bNaN\b|undefined|Infinity/.test(explanation()), 'Замер без дисков сломал объяснение')
  return { total, problems }
}

const port = process.argv[2] ?? '9333'
const go = `http://localhost:5199/?k=${Date.now()}#quasar`
const before = process.argv.includes('--flat') ? `const get = HTMLCanvasElement.prototype.getContext
  HTMLCanvasElement.prototype.getContext = function(type, ...args) {
    if (type.startsWith('webgl')) throw Error('Проверка без 3D')
    return get.call(this, type, ...args)
  }` : undefined
const input = JSON.stringify([{ go, before, wait: 1500 }, { eval: `(${check})()` }, { go: 'about:blank' }])
const result = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 24000 }).trim()
console.log(result)
assert.doesNotMatch(result, /\[исключение\]|\[error\]|\[ошибка eval\]/)
const { total, problems } = JSON.parse(result.split('\n').at(-1))
assert.ok(total > 0)
assert.deepEqual(problems, [])
