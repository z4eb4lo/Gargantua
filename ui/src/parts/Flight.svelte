<script lang="ts">
  // Лента полёта: кадры сверху, датчики под ними, одно время на всех.
  import { clamp, num, span } from '../lib/format'
  import type { Session } from '../lib/types'

  let { s }: { s: Session } = $props()
  let canvas: HTMLCanvasElement
  let width = $state(0), height = $state(0), at = $state<number | null>(null)

  const LEFT = 118, RIGHT = 92, STRIP = 40, GAP = 8, AXIS = 24
  const all = $derived([
    { name: 'Карта', get: (i: number) => s.samples[i].gpuLoad, max: 100, show: (v: number) => `${num(v)} %` },
    { name: 'Пик ЦП', get: (i: number) => s.samples[i].cpuPeak, max: 100, show: (v: number) => `${num(v)} %` },
    { name: 'Нагрев карты', get: (i: number) => s.samples[i].gpuTemp > 0 ? (s.samples[i].gpuTemp - 35) / 50 : null, max: 1, show: (v: number) => `${num(v * 50 + 35)} °C` },
    { name: 'Видеопамять', get: (i: number) => s.samples[i].vram, max: s.vramTotal || s.samples.reduce((m, x) => Math.max(m, x.vram ?? 0), 1), show: (v: number) => `${num(v / 1024, 1)} ГБ` },
  ])
  // В низком окне кадры важнее датчиков.
  const strips = $derived(all.slice(0, clamp(Math.floor((height - AXIS - 130) / (STRIP + GAP)), 1, all.length)))
  const n = $derived(s.samples.length)
  /** Секунда, в которой был кадр длиннее, чем человек готов простить. */
  const HITCH = 40
  const top = $derived.by(() => { const by = s.samples.map(x => x.fps).sort((a, b) => a - b); return Math.max(60, by[Math.floor(by.length * 0.995)] ?? 60) * 1.08 })
  const now = $derived(at === null ? null : s.samples[at])
  const details = $derived(now ? [
    `${span(now.t)}, ${num(now.fps)} FPS, худший кадр ${num(now.worst, 1)} мс`,
    now.front ? '' : 'свёрнута', now.cpuPeak == null ? 'Пик ЦП недоступен' : `Пик ЦП ${num(now.cpuPeak)} %`, now.cpuMhz > 0 ? `${num(now.cpuMhz)} МГц` : '',
    now.gpuLoad == null ? 'Загрузка видеокарты недоступна' : `Видеокарта ${num(now.gpuLoad)} %`,
    now.gpuMhz > 0 ? `${num(now.gpuMhz)} МГц` : '',
    now.gpuTemp > 0 ? `${num(now.gpuTemp)} °C` : '', now.gpuWatts > 0 ? `${num(now.gpuWatts)} Вт` : '',
    now.vram != null ? `Видеопамять ${num(now.vram / 1024, 1)} ГБ` : '',
  ].filter(Boolean).join(', ') : `В среднем ${num(s.summary.fps)} FPS. Выберите секунду стрелками.`)

  $effect(() => {
    if (!width || !height || !n) return
    const g = canvas.getContext('2d')!, k = devicePixelRatio, style = getComputedStyle(canvas)
    canvas.width = Math.round(width * k); canvas.height = Math.round(height * k)
    g.setTransform(k, 0, 0, k, 0, 0)
    const accent = style.getPropertyValue('--accent').trim() || '#ff9a3c', danger = style.getPropertyValue('--danger').trim()
    const w = width - LEFT - RIGHT, main = height - AXIS - strips.length * (STRIP + GAP) - 10
    const x = (i: number) => LEFT + i / Math.max(1, n - 1) * w, y = (f: number) => 6 + (main - 6) * (1 - clamp(f / top))
    g.font = `330 11px ${style.getPropertyValue('--mono')}`
    g.textBaseline = 'middle'

    // Сетка по круглым значениям и время снизу.
    const step = top > 900 ? Math.ceil(top / 600) * 100 : top > 300 ? 100 : top > 160 ? 60 : 30
    g.textAlign = 'right'
    for (let f = step; f < top; f += step) {
      g.strokeStyle = 'rgb(244 239 230 / .075)'; g.beginPath(); g.moveTo(LEFT, y(f)); g.lineTo(LEFT + w, y(f)); g.stroke()
      g.fillStyle = 'rgb(244 239 230 / .5)'; g.fillText(String(f), LEFT - 14, y(f))
    }
    const every = [5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600].find(t => n / t <= 9) ?? 7200
    g.textAlign = 'center'
    for (let t = every; t < n - every * 0.35; t += every) { g.fillStyle = 'rgb(244 239 230 / .58)'; g.fillText(span(s.samples[t].t), x(t), height - 9) }

    // Свёрнутая игра: эти секунды в счёт не идут.
    g.fillStyle = 'rgb(244 239 230 / .045)'
    for (let i = 0; i < n; i++) if (!s.samples[i].front) { let e = i; while (e < n && !s.samples[e].front) e++; g.fillRect(x(i), 0, Math.max(1, x(e) - x(i)), height - AXIS); i = e }

    // На пиксель приходится много секунд: рисуем среднее линией, а провалы отдельно, чтобы они не потерялись.
    type Read = (i: number) => number | null
    const average = (get: Read, start: number, end: number) => {
      let sum = 0, count = 0
      for (let i = start; i < end; i++) {
        const value = get(i)
        if (value != null) { sum += value; count++ }
      }
      return count ? sum / count : null
    }
    // Умножаем до деления: при одной точке на секунду 53 / 76 * 76 округлялось вниз до 52.
    const bins = Math.min(n, Math.round(w / 1.5)), mean = (get: Read) => Array.from({ length: bins }, (_, b) =>
      average(get, Math.floor(b * n / bins), Math.floor((b + 1) * n / bins)))
    const bx = (b: number) => LEFT + b / Math.max(1, bins - 1) * w
    const trace = (values: (number | null)[], fy: (v: number) => number) => {
      const p = new Path2D()
      values.forEach((v, b) => {
        if (v == null) return
        if (values[b - 1] == null) p.moveTo(bx(b), fy(v))
        else p.lineTo(bx(b), fy(v))
      })
      return p
    }

    const fps = mean(i => s.samples[i].fps), line = trace(fps, y), area = new Path2D(line)
    area.lineTo(LEFT + w, main); area.lineTo(LEFT, main)
    const fill = g.createLinearGradient(0, 0, 0, main)
    g.globalAlpha = 0.34; fill.addColorStop(0, accent); fill.addColorStop(1, 'transparent'); g.fillStyle = fill; g.fill(area); g.globalAlpha = 1
    g.lineWidth = 1.6; g.lineJoin = 'round'; g.strokeStyle = accent; g.stroke(line)
    g.strokeStyle = danger; g.lineWidth = 1.2
    for (let i = 0; i < n; i++) if (s.samples[i].worst > HITCH && s.samples[i].front) { g.beginPath(); g.moveTo(x(i), y(s.samples[i].fps)); g.lineTo(x(i), y(1000 / s.samples[i].worst)); g.stroke() }

    strips.forEach((r, j) => {
      const base = main + 14 + j * (STRIP + GAP), ry = (v: number) => base + STRIP - 3 - (STRIP - 6) * clamp(v / r.max)
      g.strokeStyle = 'rgb(244 239 230 / .075)'; g.lineWidth = 1; g.beginPath(); g.moveTo(LEFT, base + STRIP - 2); g.lineTo(LEFT + w, base + STRIP - 2); g.stroke()
      g.strokeStyle = 'rgb(244 239 230 / .72)'; g.lineWidth = 1.2; g.stroke(trace(mean(r.get), ry))
      g.textAlign = 'left'; g.fillStyle = 'rgb(244 239 230 / .72)'; g.fillText(r.name, 0, base + STRIP / 2)
      const value = at === null ? average(r.get, 0, n) : r.get(at)
      g.textAlign = 'right'; g.fillStyle = '#f4efe6'; g.fillText(value == null ? '—' : r.show(value), width, base + STRIP / 2)
    })
    g.textAlign = 'left'; g.fillStyle = 'rgb(244 239 230 / .72)'; g.fillText('FPS', 0, 10)

    if (at !== null) {
      g.strokeStyle = 'rgb(244 239 230 / .5)'; g.lineWidth = 1; g.beginPath(); g.moveTo(x(at), 0); g.lineTo(x(at), height - AXIS); g.stroke()
      g.fillStyle = '#f4efe6'; g.beginPath(); g.arc(x(at), y(s.samples[at].fps), 3.4, 0, 7); g.fill()
    }
  })

  function move(e: PointerEvent) {
    const share = (e.offsetX - LEFT) / (width - LEFT - RIGHT)
    at = share < -0.01 || share > 1.01 ? null : Math.round(clamp(share) * (n - 1))
  }

  function keys(e: KeyboardEvent) {
    const i = at ?? 0
    const next: Record<string, number> = { Home: 0, End: n - 1, ArrowLeft: i - 1, ArrowDown: i - 1, ArrowRight: i + 1, ArrowUp: i + 1, PageUp: i + 60, PageDown: i - 60 }
    if (!n || !Object.hasOwn(next, e.key)) return
    e.preventDefault()
    at = clamp(next[e.key], 0, n - 1)
  }
</script>

<div bind:clientWidth={width} bind:clientHeight={height} role="slider" tabindex="0" aria-label="Кадры и датчики по времени" aria-valuemin={0} aria-valuemax={Math.max(0, n - 1)} aria-valuenow={at ?? 0} aria-valuetext={details} onkeydown={keys} onfocus={() => { at ??= 0 }} onblur={() => { at = null }}>
  <canvas bind:this={canvas} onpointermove={move} onpointerleave={() => { at = null }}></canvas>
  {#if now && at !== null}
    <p class="mono" style:left="{clamp(LEFT + at / Math.max(1, n - 1) * (width - LEFT - RIGHT), 320, width - 320)}px"><b>{span(now.t)}</b> {num(now.fps)} FPS, худший кадр {num(now.worst, 1)} мс{#if !now.front}, свёрнута{/if}{#if now.gpuMhz > 0} · GPU {num(now.gpuMhz)} МГц{/if}{#if now.cpuMhz > 0} · ЦП {num(now.cpuMhz)} МГц{/if}</p>
  {/if}
</div>

<style>
  div { position: relative; width: 100%; height: 100%; min-height: 0; pointer-events: auto; }
  canvas { position: absolute; inset: 0; width: 100%; height: 100%; cursor: crosshair; }
  p { position: absolute; top: -22px; translate: -50% 0; white-space: nowrap; color: var(--soft); font-size: 12px; pointer-events: none; }
  b { color: var(--accent); font-weight: 400; margin-right: 8px; }
</style>
