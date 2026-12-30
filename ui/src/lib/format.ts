const NB = '\u00a0', THIN = '\u202f'
const UNITS = ['Б', 'КБ', 'МБ', 'ГБ', 'ТБ']

/** 1234.5 → «1 234,5». */
export function num(n: number, digits = 0) {
  const [whole, part] = Math.abs(n).toFixed(digits).split('.')
  return (n < 0 && Number(n.toFixed(digits)) !== 0 ? '−' : '') + whole.replace(/\B(?=(\d{3})+$)/g, THIN) + (part ? ',' + part : '')
}

/** Объём отдельно числом и единицей: число набирается крупно. */
export function split(bytes: number) {
  let v = Math.abs(bytes), i = 0
  while (v >= 1000 && i < UNITS.length - 1) { v /= 1024; i++ }
  return { n: num(v, i < 3 || v >= 99.95 ? 0 : v >= 0.095 || v === 0 ? 1 : 2), unit: UNITS[i] }
}

export const size = (bytes: number) => { const s = split(bytes); return s.n + NB + s.unit }

/** Нулевой остаток возможен и у тома, и у ОЗУ. Нулевая ёмкость означает пропуск. */
export function knownBytes(total: number, bytes: number | null): bytes is number {
  return Number.isFinite(total) && total > 0 && bytes != null && Number.isFinite(bytes) && bytes >= 0 && bytes <= total
}

export function plural(n: number, one: string, few: string, many: string) {
  const a = Math.abs(Math.trunc(n)) % 100, b = a % 10
  return a > 10 && a < 20 ? many : b === 1 ? one : b > 1 && b < 5 ? few : many
}
export const count = (n: number, one: string, few: string, many: string) => num(n) + NB + plural(n, one, few, many)
export const files = (n: number) => count(n, 'файл', 'файла', 'файлов')

const MONTHS = ['января', 'февраля', 'марта', 'апреля', 'мая', 'июня', 'июля', 'августа', 'сентября', 'октября', 'ноября', 'декабря']
export function day(iso: string | Date) {
  const d = new Date(iso)
  return `${d.getDate()}${NB}${MONTHS[d.getMonth()]}${d.getFullYear() === new Date().getFullYear() ? '' : NB + d.getFullYear()}`
}
export const clock = (iso: string | Date) => new Date(iso).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })

export function ago(iso: string) {
  // Между соседними местными полуночами при переводе часов бывает 23 или 25 часов.
  const date = (d: Date) => Date.UTC(d.getFullYear(), d.getMonth(), d.getDate())
  const days = (date(new Date()) - date(new Date(iso))) / 864e5
  if (days < 0) return day(iso)
  if (days === 0) return 'сегодня'
  if (days === 1) return 'вчера'
  if (days < 45) return `${count(days, 'день', 'дня', 'дней')} назад`
  if (days < 700) return `${count(Math.round(days / 30.4), 'месяц', 'месяца', 'месяцев')} назад`
  return `${count(Math.round(days / 365), 'год', 'года', 'лет')} назад`
}

/** Длительность часами: 1:04:09 или 4:09. */
export function span(seconds: number) {
  const s = Math.max(0, Math.floor(seconds)), h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60
  const two = (n: number) => String(n).padStart(2, '0')
  return h ? `${h}:${two(m)}:${two(s % 60)}` : `${m}:${two(s % 60)}`
}
export function hours(seconds: number) {
  if (seconds < 3600) return `${Math.max(1, Math.round(seconds / 60))}${NB}мин`
  return num(seconds / 3600, seconds < 36000 ? 1 : 0) + NB + 'ч'
}

/** Длинный путь: видно начало (чей проект) и имя, середина сокращена. */
export function trail(path: string, max = 64) {
  if (path.length <= max) return path
  const parts = path.split('\\')
  let name = parts.pop() ?? ''
  const most = Math.floor(max * 0.55)
  if (name.length > most) name = `${name.slice(0, Math.ceil(most * 0.45))}…${name.slice(-Math.floor(most * 0.5))}`
  let head = parts.shift() ?? ''
  for (const p of parts) {
    if (head.length + p.length + name.length + 4 > max) break
    head += '\\' + p
  }
  return `${head}\\…\\${name}`
}

export const clamp = (x: number, a = 0, b = 1) => Math.min(b, Math.max(a, x))
