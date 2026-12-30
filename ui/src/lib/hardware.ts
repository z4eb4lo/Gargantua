// Что рассказать о каждой детали: короткая подпись в облаке и живые показания в крупном плане.
import type { PartId } from '../scene/twin'
import { day, num, size, split } from './format'
import { app } from './state.svelte'
import type { Disk, Grade } from './types'

export interface Spec { name: string; value: string; unit?: string }
export interface Part { id: PartId; tab: string; label: string; brief: string; full: string; note: string; specs: Spec[]; grade: Grade }

const GIB = 1024 ** 3
const YEAR = 8766
const worst: Grade[] = ['good', 'note', 'warn', 'bad']

export const age = (hours: number) => hours > YEAR ? { value: num(hours / YEAR, 1), unit: 'года' } : { value: num(hours), unit: 'ч' }
/** Слот памяти по-человечески: «Controller0-ChannelA-DIMM1» → «A2». */
export const slot = (s: string) => { const m = /Channel(\w).*DIMM(\d)/i.exec(s); return m ? m[1] + (Number(m[2]) + 1) : s }

function disk(d: Disk): Omit<Part, 'grade'> {
  const drive = app.drives.find(x => x.letter === d.letters), score = app.bench[0]?.disks.find(x => x.letter === d.letters), h = d.health
  const specs: Spec[] = []
  if (drive) { const s = split(drive.free); specs.push({ name: 'Свободно', value: s.n, unit: `${s.unit} из ${size(drive.total)}` }) }
  if (h?.temperature != null) specs.push({ name: 'Нагрев', value: `${h.temperature}°` })
  if (h?.powerOnHours != null) specs.push({ name: 'Отработал', ...age(h.powerOnHours) })
  if (h?.lifeLeft != null) specs.push({ name: 'Ресурс', value: num(h.lifeLeft), unit: '%' })
  if (h?.writtenBytes) specs.push({ name: 'Записано', value: num(h.writtenBytes / 1e12), unit: 'ТБ' })
  if (score) specs.push(score.sequential >= 1000 ? { name: 'Чтение', value: num(score.sequential / 1000, 1), unit: 'ГБ/с' } : { name: 'Чтение', value: num(score.sequential), unit: 'МБ/с' }, score.random >= 1000 ? { name: 'Отклик', value: num(score.random / 1000, 1), unit: 'мс' } : { name: 'Отклик', value: num(score.random), unit: 'мкс' })
  return {
    id: `disk-${d.letters}` as PartId, tab: `${d.letters}:`, label: `${d.letters}: ${d.kind === 'nvme' ? 'NVMe' : d.kind === 'hdd' ? 'жёсткий диск' : 'SSD'}`, brief: drive ? `свободно ${size(drive.free)}` : size(d.size),
    full: d.model.replace(/^(KINGSTON) SKC3000S1024G$/, 'Kingston KC3000').replace(/^WDC (WD\w+)-.*/, 'WD Blue $1'), note: { nvme: 'NVMe, PCIe 4.0', sata: 'твердотельный, SATA', hdd: 'жёсткий диск, 7200 об/мин' }[d.kind], specs,
  }
}

export function parts(): Part[] {
  const m = app.machine, p = app.pulse
  if (!m) return []
  const list: Omit<Part, 'grade'>[] = []
  const g = m.gpu, live = p?.gpu
  if (g) list.push({
    id: 'gpu', tab: 'Карта', label: g.name.replace(/^NVIDIA GeForce /, ''), brief: live ? `${num(live.watts)} Вт, ${live.temperature}°` : size(g.vram), full: g.name.replace(/^NVIDIA /, ''), note: `драйвер ${g.driver}, PCIe ${g.pcieGen}.0 ×${g.pcieWidth}`,
    specs: live ? [
      { name: 'Мощность', value: num(live.watts), unit: m.gpuPower?.currentWatts ? `из ${m.gpuPower.currentWatts} Вт` : 'Вт' }, { name: 'Нагрев', value: `${live.temperature}°` }, { name: 'Загрузка', value: num(live.load), unit: '%' },
      { name: 'Ядро', value: num(live.coreMhz), unit: 'МГц' }, { name: 'Видеопамять', value: num(live.vramUsed / GIB, 1), unit: `из ${num(live.vramTotal / GIB)} ГБ` }, { name: 'Вентиляторы', value: num(live.fan), unit: '%' },
    ] : [],
  })
  const cpu = /i\d-\w+|Ryzen \d \w+/.exec(m.cpuName)?.[0] ?? m.cpuName
  list.push({
    id: 'cpu', tab: 'Процессор', label: cpu, brief: p ? `${num(p.cpu.mhz / 1000, 1)} ГГц, ${num(p.cpu.load)} %` : `${m.cores} ядер`, full: `Core ${cpu}`, note: `${m.cores} ядер, ${m.threads} потоков, множитель заперт`,
    specs: p ? [{ name: 'Частота', value: num(p.cpu.mhz), unit: 'МГц' }, { name: 'Загрузка', value: num(p.cpu.load), unit: '%' }, { name: 'Самый занятый поток', value: num(p.cpu.peak), unit: '%' }] : [],
  })
  const total = m.firmware.memory.reduce((s, x) => s + x.bytes, 0) || p?.memory.total, speed = m.firmware.memory[0]?.actualMts, test = app.bench[0]?.memory
  const capacity = total ? `${num(total / GIB)} ГБ` : 'Память'
  const amount = (name: string, bytes: number) => { const { n, unit } = split(bytes); return { name, value: n, unit } }
  list.push({
    id: 'ram', tab: 'Память', label: capacity, brief: p ? `занято ${size(p.memory.total - p.memory.available)}` : speed ? `${speed} МТ/с` : 'нет данных', full: `${capacity} DDR4`, note: m.firmware.memory.map(x => `${slot(x.slot)} ${x.maker}`).join(', '),
    specs: [
      ...(p ? [amount('Занято', p.memory.total - p.memory.available), amount('Под кэшем', p.memory.standby)] : []),
      ...(speed ? [{ name: 'Скорость', value: num(speed), unit: 'МТ/с' }] : []), ...(test ? [{ name: 'Задержка', value: num(test.ram), unit: 'нс' }, { name: 'Полоса', value: num(test.bandwidth), unit: 'ГБ/с' }] : []),
    ],
  })
  const f = m.firmware, board = f.board.replace(/\s*\(.*\)/, '')
  list.push({
    id: 'board', tab: 'Плата', label: board.replace(/^MAG |\s+WIFI$/g, '') || 'Плата', brief: f.biosVersion ? `BIOS ${f.biosVersion}` : 'нет данных BIOS', full: board ? `MSI ${board}` : 'Материнская плата', note: 'LGA1200, чипсет B560',
    specs: [
      ...(f.biosVersion ? [{ name: 'BIOS', value: f.biosVersion, unit: f.biosDate && f.biosDate !== '0001-01-01' ? `от ${day(f.biosDate)}` : '' }] : []),
      ...(g?.pcieWidth && g.pcieGen ? [{ name: 'Видеокарте отдано', value: `×${g.pcieWidth}`, unit: `PCIe ${g.pcieGen}.0` }] : []),
    ],
  })
  list.push(...m.disks.filter(d => d.letters.length === 1).map(disk))
  const { remote, hz, width, height } = m.screen, measured = !remote && hz > 1
  list.push({
    id: 'screen', tab: 'Экран', label: 'Экран', brief: remote ? 'удалённый сеанс' : measured ? `${hz} Гц` : 'нет данных',
    full: remote || !width || !height ? 'Монитор' : `${width}×${height}`,
    note: remote ? 'Проверьте частоту за этим компьютером' : measured ? 'режим экрана в Windows' : 'Windows не сообщила частоту обновления',
    specs: measured ? [{ name: 'Частота', value: num(hz), unit: 'Гц' }, { name: 'Интервал', value: num(1000 / hz, 2), unit: 'мс' },
      ...(m.bestHz > 1 ? [{ name: 'Предел', value: num(m.bestHz), unit: 'Гц' }] : [])] : [],
  })
  const grade = (id: PartId) => m.checks.filter(c => c.part === id).reduce<Grade>((a, c) => worst.indexOf(c.grade) > worst.indexOf(a) ? c.grade : a, 'good')
  return list.map(x => ({ ...x, grade: grade(x.id) }))
}
