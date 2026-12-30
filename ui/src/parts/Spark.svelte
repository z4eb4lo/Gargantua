<script lang="ts">
  import { app } from '../lib/state.svelte'
  // Живая линия последних полутора минут. Рисуется раз в секунду, когда приходит новый замер.
  let { values, max, min = 0 }: { values: (number | null)[]; max: number; min?: number } = $props()
  let canvas: HTMLCanvasElement

  $effect(() => {
    void app.pulse
    const g = canvas.getContext('2d')!, k = devicePixelRatio, w = canvas.clientWidth, h = canvas.clientHeight
    if (canvas.width !== Math.round(w * k)) { canvas.width = Math.round(w * k); canvas.height = Math.round(h * k) }
    g.setTransform(k, 0, 0, k, 0, 0)
    g.clearRect(0, 0, w, h)
    if (values.length < 2) return
    const color = getComputedStyle(canvas).color, x = (i: number) => w - (values.length - 1 - i) * (w / 89), y = (v: number) => h - 2 - (h - 5) * Math.min(1, Math.max(0, (v - min) / (max - min)))
    const path = new Path2D()
    values.forEach((v, i) => {
      if (v == null) return
      if (values[i - 1] == null) path.moveTo(x(i), y(v))
      else path.lineTo(x(i), y(v))
    })
    const fade = g.createLinearGradient(0, 0, w, 0)
    fade.addColorStop(0, 'transparent'); fade.addColorStop(0.45, color); fade.addColorStop(1, color)
    g.strokeStyle = fade; g.lineWidth = 1.4; g.lineJoin = 'round'
    g.stroke(path)
    const last = values.at(-1)
    if (last == null) return
    g.fillStyle = color
    g.beginPath(); g.arc(w - 1.8, y(last), 1.8, 0, 7); g.fill()
  })
</script>

<canvas bind:this={canvas} aria-hidden="true"></canvas>

<style>canvas { width: 100%; height: 100%; display: block; color: var(--accent); }</style>
