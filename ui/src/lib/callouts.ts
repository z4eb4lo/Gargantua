// Подписи к деталям: куда повернуть выноску, чтобы текст не лёг ни на железо, ни на дыру, ни на соседнюю подпись.

export interface Box { left: number; top: number; right: number; bottom: number }
/** Откуда растёт выноска (доли рамки детали) и как изгибается, в точках. */
export interface Lead { x: number; y: number; dx: number; dy: number }
export interface Callout { x: number; y: number; ex: number; ey: number; out: 1 | -1; text: Box }
/** Бит 0: зеркально по горизонтали, бит 1: по вертикали. */
export type Turn = 0 | 1 | 2 | 3

/** Горизонтальный хвостик, зазор до текста, высота двух строк и насколько первая поднята над хвостиком. */
export const TAIL = 16, GAP = 8
const HEIGHT = 46, RISE = 13
/** Насколько неохотно уходим от задуманного положения, в квадратных точках накрытого. */
const HABIT = 250

export function callout(part: Box, lead: Lead, width: number, turn: Turn, area: Box): Callout {
  const dx = turn & 1 ? -lead.dx : lead.dx, dy = turn & 2 ? -lead.dy : lead.dy
  const x = part.left + (part.right - part.left) * (turn & 1 ? 1 - lead.x : lead.x), y = part.top + (part.bottom - part.top) * (turn & 2 ? 1 - lead.y : lead.y)
  const out = dx < 0 ? -1 : 1, far = x + dx + out * (TAIL + GAP + width)
  const ex = x + dx + (out < 0 ? Math.max(0, area.left - far) : Math.min(0, area.right - far)), ey = Math.min(area.bottom, Math.max(area.top, y + dy))
  const near = ex + out * (TAIL + GAP), end = near + out * width
  return { x, y, ex, ey, out, text: { left: Math.min(near, end), right: Math.max(near, end), top: ey - RISE, bottom: ey - RISE + HEIGHT } }
}

const overlap = (a: Box, b: Box) => Math.max(0, Math.min(a.right, b.right) - Math.max(a.left, b.left)) * Math.max(0, Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top))

/** Подписи занимают места по очереди. */
export function arrange(parts: { id: string; box: Box; lead: Lead; width: number }[], taken: Box[], area: Box) {
  const busy = [...taken, ...parts.map(p => p.box)], turns = new Map<string, Turn>()
  for (const p of parts) {
    const tries = ([0, 1, 2, 3] as Turn[]).map(turn => {
      const { text } = callout(p.box, p.lead, p.width, turn, area)
      return { turn, text, cost: busy.reduce((s, b) => s + overlap(text, b), turn ? HABIT : 0) }
    })
    const best = tries.reduce((a, b) => b.cost < a.cost ? b : a)
    turns.set(p.id, best.turn)
    // Поля по бокам, чтобы две соседние подписи не читались как одна строка.
    busy.push({ ...best.text, left: best.text.left - 24, right: best.text.right + 24 })
  }
  return turns
}