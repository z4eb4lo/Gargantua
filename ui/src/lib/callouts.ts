// Подписи к деталям: куда повернуть выноску, чтобы текст не лёг ни на железо, ни на дыру, ни на соседнюю подпись.

export interface Box { left: number; top: number; right: number; bottom: number }
/** Откуда растёт выноска (доли рамки детали) и как изгибается, в точках. */
export interface Lead { x: number; y: number; dx: number; dy: number }
export interface Callout { box: Box; x: number; y: number; ex: number; ey: number; out: 1 | -1; text: Box }
/** Бит 0: зеркально по горизонтали, бит 1: по вертикали. */
type Turn = 0 | 1 | 2 | 3

/** Горизонтальный хвостик, зазор до текста, высота двух строк и насколько первая поднята над хвостиком. */
export const TAIL = 16, GAP = 8
const HEIGHT = 47, RISE = 13

function callout(box: Box, lead: Lead, width: number, turn: Turn, area: Box, extraX: number, extraY: number): Callout {
  const dx = (turn & 1 ? -1 : 1) * (lead.dx + Math.sign(lead.dx) * extraX), dy = (turn & 2 ? -1 : 1) * (lead.dy + Math.sign(lead.dy) * extraY)
  const x = turn & 1 ? 1 - lead.x : lead.x, y = turn & 2 ? 1 - lead.y : lead.y
  const px = box.left + (box.right - box.left) * x, py = box.top + (box.bottom - box.top) * y
  const out = dx < 0 ? -1 : 1, room = width + TAIL + GAP
  const ex = Math.min(area.right - (out > 0 ? room : 0), Math.max(area.left + (out < 0 ? room : 0), px + dx))
  const ey = Math.min(area.bottom, Math.max(area.top, py + dy))
  const near = ex + out * (TAIL + GAP), end = near + out * width
  return { box, x, y, ex, ey, out, text: { left: Math.min(near, end), right: Math.max(near, end), top: ey - RISE, bottom: ey - RISE + HEIGHT } }
}

const overlap = (a: Box, b: Box) => Math.max(0, Math.min(a.right, b.right) - Math.max(a.left, b.left)) * Math.max(0, Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top))

/** Перебираем четыре направления и удлиняем выноску до свободного места. Оставляем запас на покачивание. */
export function arrange(parts: { id: string; box: Box; lead: Lead; width: number }[], taken: Box[], area: Box) {
  const gap = Math.min(24, area.right * 0.017)
  const busy = [...taken, ...parts.map(({ box: b }) => ({ left: b.left - gap, right: b.right + gap, top: b.top - gap, bottom: b.bottom + gap }))]
  const slots = new Map<string, Callout>()
  for (const p of parts) {
    let best: Callout | undefined, cost = Infinity
    for (const turn of [0, 1, 2, 3] as const) {
      for (let d = 0; d <= 160; d += 16) {
        if (d >= cost) break
        for (const dx of d ? [0, d] : [0]) {
          const c = callout(p.box, p.lead, p.width, turn, area, dx, d - dx)
          const score = d + (turn ? 28 : 0) + busy.reduce((s, b) => s + overlap(c.text, b), 0)
          if (score < cost) { best = c; cost = score }
        }
      }
    }
    if (!best) continue
    slots.set(p.id, best)
    const b = best.text
    busy.push({ left: b.left - 20, right: b.right + 20, top: b.top - 6, bottom: b.bottom + 6 })
  }
  return slots
}
