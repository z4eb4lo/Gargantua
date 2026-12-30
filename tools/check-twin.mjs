// Проверка геометрии, подписей и выбора деталей на живом стенде. node tools/check-twin.mjs 9333
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

async function check(width, height) {
  if (location.origin !== 'http://localhost:5199' || window.chrome?.webview) throw Error('Нужен стенд')
  const load = name => import(performance.getEntriesByType('resource').find(e => e.name.includes(`/src/lib/${name}.ts`)).name)
  const { director } = await load('director'), { app } = await load('state.svelte')
  const until = async predicate => {
    const deadline = performance.now() + 18000
    while (!predicate()) {
      if (performance.now() > deadline) throw Error('Не дождались: ' + predicate)
      await new Promise(resolve => setTimeout(resolve, 50))
    }
  }
  const problems = [], ids = ['gpu', 'cpu', 'ram', 'board', 'disk-C', 'disk-D', 'disk-E', 'screen']
  let total = 0
  const expect = (ok, reason) => { total++; if (!ok) problems.push(reason) }
  await until(() => director.twin && app.machine && document.querySelectorAll('.picker button').length === 9)
  const { stage, twin } = director
  const labels = () => [...document.querySelectorAll('button.tag')]
  await until(() => labels().length === 8 && labels().every(b => +b.style.opacity >= 0.99) && Math.abs(stage.shadow.x / width - (1 + stage.rig.now.x) / 2) < 0.001)
  await new Promise(resolve => setTimeout(resolve, 1800))
  expect(innerWidth === width && innerHeight === height, 'Неверный размер окна')
  expect(twin.places.length === ids.length && ids.every(id => twin.places.some(p => p.id === id)), 'Нет одной из деталей')
  const keys = [...document.querySelectorAll('.picker button')], top = keys[0].getBoundingClientRect().top
  expect(keys.every(b => b.getBoundingClientRect().top === top), 'Перенос нижнего переключателя')
  const boxes = labels().map(el => ({ name: el.querySelector('b').textContent, r: el.querySelector('span').getBoundingClientRect() }))
  for (const [i, { name, r }] of boxes.entries()) {
    expect(r.left >= 0 && r.right < document.querySelector('.panel h1').getBoundingClientRect().left && r.bottom <= top && r.top >= 62, `Подпись вне сцены: ${name}`)
    for (const { name: other, r: b } of boxes.slice(0, i))
      expect(b.left >= r.right || b.right <= r.left || b.top >= r.bottom || b.bottom <= r.top, `Текст на тексте: ${name} / ${other}`)
    const hits = new Set()
    for (const x of [0.12, 0.5, 0.88]) for (const y of [0.22, 0.7]) {
      const part = twin.pick(r.x + x * r.width, r.y + y * r.height)
      if (part) hits.add(part)
    }
    expect(!hits.size, `Подпись закрывает деталь: ${name} / ${[...hits]}`)
  }
  let panel
  twin.scene.traverse(n => { if (n.material?.map && n.name.startsWith('screen-panel')) panel = n })
  expect(!!panel, 'У монитора нет изображения')
  if (panel) {
    const uv = panel.geometry.getAttribute('uv'), x = [], y = []
    for (let i = 0; i < uv.count; i++) { x.push(uv.getX(i) * width); y.push(uv.getY(i) * height) }
    const w = Math.max(...x) - Math.min(...x), h = Math.max(...y) - Math.min(...y)
    expect(Math.abs(w / h - 16 / 9) < 0.002, `Монитор растягивает сцену: ${(w / h).toFixed(3)}`)
    const s = stage.shadow
    expect(s.x - s.r > Math.min(...x) && s.x + s.r < Math.max(...x) && height - s.y - s.r > Math.min(...y) && height - s.y + s.r < Math.max(...y), 'Дыра не помещается на мониторе')
  }
  for (const p of twin.pieces) {
    const c = p.node.position.clone().applyMatrix4(twin.group.matrixWorld).project(twin.camera)
    expect(twin.pick((1 + c.x) * width / 2, (1 - c.y) * height / 2) === p.part, `Центр детали недоступен: ${p.node.name}`)
  }
  const machine = app.machine, drives = app.drives
  const detail = () => document.querySelector('.close > p').textContent
  const value = name => [...document.querySelectorAll('.close dt')].find(t => t.textContent === name)?.previousElementSibling.textContent
  for (const [i, id] of ids.entries()) {
    keys[i + 1].click()
    await until(() => document.querySelector('.close') && keys[i + 1].getAttribute('aria-pressed') === 'true')
    expect(app.part === id && twin.focus === id, `Не выбрана деталь ${id}`)
    if (id === 'ram') {
      const speed = async rates => {
        const memory = rates.map((actualMts, i) => ({ ...machine.firmware.memory[i], actualMts, ratedMts: 3200 }))
        app.machine = { ...machine, firmware: { ...machine.firmware, memory } }
        await Promise.resolve()
        return value('Скорость')?.replace(/\s/g, '')
      }
      expect(await speed([3333, 3000]) === '3000МТ/с', 'Модель показывает скорость первой планки вместо общей')
      expect(!await speed([3333, 0]), 'Пропуск фактической скорости памяти замаскирован скоростью другой планки')
      expect(!await speed([]), 'При недоступности SMBIOS показана вымышленная скорость памяти')
      app.machine = machine
    }
    if (id === 'disk-D') expect(!/об\/мин/.test(detail()), 'Модель придумала частоту вращения жёсткого диска')
    if (id === 'disk-E') {
      const link = { ...machine.checks[0], id: 'nvme-slot', part: id, grade: 'warn', value: 'PCIe 3.0 ×2 из 4.0 ×4' }
      const checks = machine.checks.filter(c => c.id !== 'nvme-slot')
      app.machine = { ...machine, checks: [...checks, link] }
      await Promise.resolve()
      expect(detail().includes('PCIe 3.0 ×2'), 'Подпись NVMe расходится с измеренным режимом слота')
      app.machine = { ...machine, checks: [...checks, { ...link, part: 'disk-C' }] }
      await Promise.resolve()
      expect(/NVMe/.test(detail()) && !/PCIe/.test(detail()), 'Диску приписан режим PCIe без данных о его слоте')
      app.machine = { ...machine, checks: [...checks, { ...link, grade: 'note', value: 'нет данных' }] }
      await Promise.resolve()
      expect(/NVMe/.test(detail()) && !/PCIe/.test(detail()), 'Потеря показаний шины не сняла прежнюю подпись NVMe')
      app.machine = machine
      app.drives = [{ letter: 'E', total: 0, free: 0 }]
      await Promise.resolve()
      expect(!value('Свободно'), 'При недоступности тома показан нулевой остаток')
      app.drives = [{ letter: 'E', total: 2 ** 30, free: 0 }]
      await Promise.resolve()
      expect(/^0\s*Б/.test(value('Свободно')), 'Потерян подтверждённый нулевой остаток места')
      app.drives = drives
    }
  }
  keys[0].click()
  await until(() => !app.part && !twin.focus)
  return { width, height, total, problems }
}

const port = process.argv[2] ?? '9333'
const go = `http://localhost:5199/?k=${Date.now()}#iron`
const input = JSON.stringify([[1100, 700], [1704, 1032], [2560, 1440]].flatMap(([w, h], i) => [
  { size: [w, h], go: i ? undefined : go, wait: i ? 1800 : 1100 },
  { eval: `(${check})(${w}, ${h})` },
]))
const result = execFileSync(process.execPath, [fileURLToPath(new URL('./shot.mjs', import.meta.url)), port, '-'], { encoding: 'utf8', input, timeout: 95000 }).trim()
console.log(result)
assert.doesNotMatch(result, /\[исключение\]|\[error\]|\[ошибка eval\]/)
const runs = result.split('\n').filter(line => line.startsWith('{')).map(line => JSON.parse(line))
assert.equal(runs.length, 3)
assert.ok(runs.every(r => r.total > 0 && !r.problems.length))
