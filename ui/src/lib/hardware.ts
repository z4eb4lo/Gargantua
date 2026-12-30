// Что рассказать о каждой детали: короткая подпись в облаке и живые показания в крупном плане.
import type { PartId } from '../scene/twin'
import { day, knownBytes, num, size, split } from './format'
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
  const drive = app.drives.find(x => x.letter === d.letters && knownBytes(x.total, x.free))
  const score = app.bench[0]?.disks.find(x => x.letter === d.letters), h = d.health
  const id = `disk-${d.letters}` as PartId
  const link = app.machine?.checks.find(c => c.id === 'nvme-slot' && c.part === id)?.value
  const nvme = link?.startsWith('PCIe ') ? `NVMe, ${link}` : 'NVMe'
  const specs: Spec[] = []
  if (drive) { const s = split(drive.free); specs.push({ name: 'Свободно', value: s.n, unit: `${s.unit} из ${size(drive.total)}` }) }
  if (h?.temperature != null) specs.push({ name: 'Нагрев', value: `${h.temperature}°` })
  if (h?.powerOnHours != null) specs.push({ name: 'Отработал', ...age(h.powerOnHours) })
  if (h?.lifeLeft != null) specs.push({ name: 'Ресурс', value: num(h.lifeLeft), unit: '%' })
  if (h?.writtenBytes) specs.push({ name: 'Записано', value: num(h.writtenBytes / 1e12), unit: 'ТБ' })
  if (score) specs.push(score.sequential >= 1000 ? { name: 'Чтение', value: num(score.sequential / 1000, 1), unit: 'ГБ/с' } : { name: 'Чтение', value: num(score.sequential), unit: 'МБ/с' }, score.random >= 1000 ? { name: 'Отклик', value: num(score.random / 1000, 1), unit: 'мс' } : { name: 'Отклик', value: num(score.random), unit: 'мкс' })
  return {
    id, tab: `${d.letters}:`, label: `${d.letters}: ${d.kind === 'nvme' ? 'NVMe' : d.kind === 'hdd' ? 'жёсткий диск' : 'SSD'}`, brief: drive ? `свободно ${size(drive.free)}` : d.size > 0 ? size(d.size) : 'нет данных',
    full: d.model.replace(/^(KINGSTON) SKC3000S1024G$/, 'Kingston KC3000').replace(/^WDC (WD\w+)-.*/, 'WD Blue $1'), note: { nvme, sata: 'твердотельный, SATA', hdd: 'жёсткий диск' }[d.kind], specs,
  }
}

export function parts(): Part[] {
  const m = app.machine, p = app.pulse
  if (!m) return []
  const list: Omit<Part, 'grade'>[] = []
  const g = m.gpu, live = p?.gpu
  if (g) {
    const note = [g.driver && `драйвер ${g.driver}`, g.pcieGen > 0 && g.pcieWidth > 0 && `PCIe ${g.pcieGen}.0 ×${g.pcieWidth}`]
    const brief = live && [live.watts > 0 && `${num(live.watts)} Вт`, live.temperature > 0 && `${live.temperature}°`].filter(Boolean).join(', ')
    const specs: Spec[] = []
    if (live) {
      if (live.watts > 0) specs.push({ name: 'Мощность', value: num(live.watts), unit: m.gpuPower?.currentWatts ? `из ${m.gpuPower.currentWatts} Вт` : 'Вт' })
      if (live.temperature > 0) specs.push({ name: 'Нагрев', value: `${live.temperature}°` })
      if (live.load != null) specs.push({ name: 'Загрузка', value: num(live.load), unit: '%' })
      if (live.coreMhz > 0) specs.push({ name: 'Ядро', value: num(live.coreMhz), unit: 'МГц' })
      if (live.vramTotal > 0) specs.push({ name: 'Видеопамять', value: num(live.vramUsed / GIB, 1), unit: `из ${num(live.vramTotal / GIB)} ГБ` })
      if (live.fan != null) specs.push({ name: 'Вентиляторы', value: num(live.fan), unit: '%' })
    }
    list.push({
      id: 'gpu', tab: 'Карта', label: g.name.replace(/^NVIDIA GeForce /, '') || 'Видеокарта',
      brief: brief || (g.vram > 0 ? size(g.vram) : 'нет данных'), full: g.name.replace(/^NVIDIA /, '') || 'Видеокарта',
      note: note.filter(Boolean).join(', '), specs,
    })
  }
  const cpu = /i\d-\w+|Ryzen \d \w+/.exec(m.cpuName)?.[0] ?? m.cpuName
  const c = p?.cpu, specs: Spec[] = []
  if (c && c.mhz > 0) specs.push({ name: 'Частота', value: num(c.mhz), unit: 'МГц' })
  if (c?.load != null) specs.push({ name: 'Загрузка', value: num(c.load), unit: '%' })
  if (c?.peak != null) specs.push({ name: 'Самый занятый поток', value: num(c.peak), unit: '%' })
  const brief = c && [c.mhz > 0 && `${num(c.mhz / 1000, 1)} ГГц`, c.load != null && `${num(c.load)} %`].filter(Boolean).join(', ')
  list.push({
    id: 'cpu', tab: 'Процессор', label: cpu, brief: brief || `${m.cores} ядер`, full: `Core ${cpu}`, note: `${m.cores} ядер, ${m.threads} потоков, множитель заперт`, specs,
  })
  const modules = m.firmware.memory, test = app.bench[0]?.memory
  const total = modules.reduce((s, x) => s + x.bytes, 0) || p?.memory.total
  const speed = modules.length && modules.every(x => x.actualMts > 0) ? Math.min(...modules.map(x => x.actualMts)) : 0
  const memory = p && knownBytes(p.memory.total, p.memory.available) ? p.memory : null
  const capacity = total && total > 0 ? `${num(total / GIB)} ГБ` : 'Память'
  const amount = (name: string, bytes: number) => { const { n, unit } = split(bytes); return { name, value: n, unit } }
  list.push({
    id: 'ram', tab: 'Память', label: capacity, brief: memory ? `занято ${size(memory.total - memory.available)}` : speed ? `${speed} МТ/с` : 'нет данных', full: `${capacity} DDR4`, note: modules.map(x => `${slot(x.slot)} ${x.maker}`).join(', '),
    specs: [
      ...(memory ? [amount('Занято', memory.total - memory.available)] : []),
      ...(memory && knownBytes(memory.total, memory.standby) ? [amount('Под кэшем', memory.standby)] : []),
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
