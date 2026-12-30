<script lang="ts">
  import { onMount, tick, untrack } from 'svelte'
  import { fade, fly } from 'svelte/transition'
  import { director, type Scene } from './lib/director'
  import { typefaces } from './lib/fonts'
  import { plainKey } from './lib/keys'
  import { app, SECTIONS } from './lib/state.svelte'
  import { sound } from './lib/sound'
  import type { Section } from './lib/types'
  import Header from './parts/Header.svelte'
  import Hole from './parts/Hole.svelte'
  import Icon from './parts/Icon.svelte'
  import Accretion from './sections/Accretion.svelte'
  import Blackbox from './sections/Blackbox.svelte'
  import Hawking from './sections/Hawking.svelte'
  import Horizon from './sections/Horizon.svelte'
  import Iron from './sections/Iron.svelte'
  import Quasar from './sections/Quasar.svelte'

  let canvas: HTMLCanvasElement
  let drawn = $state(false), lettered = $state(false)
  let flat = $state(false), hidden = $state(document.hidden), startupError = $state('')
  const paused = $derived(flat || app.measuring)
  const system = matchMedia('(prefers-reduced-motion: reduce)')

  const scene = $derived<Scene>({
    section: app.section, scanning: app.job === 'scan', devouring: app.job === 'devour' && !app.flying, flying: app.flying || !!app.meal, scanned: !!app.scan, burning: app.burning,
  })

  const start = location.hash.slice(1) as Section
  if (SECTIONS.some(s => s.id === start)) app.section = start

  onMount(() => {
    const waiting = setTimeout(() => { startupError = 'Движок долго не отвечает. Можно подождать или попробовать заново.' }, 15000)
    void app.init().catch(e => { startupError = `Движок не отвечает: ${e.message}` }).finally(() => clearTimeout(waiting))
    const showText = () => { lettered = true }
    const fonts = setTimeout(showText, 2300)
    void typefaces().then(showText, showText).finally(() => clearTimeout(fonts))
    // Потеря контекста не должна унести уже полученный результат или прервать операцию.
    let closed = false
    const fallback = () => {
      if (closed || flat) return
      flat = drawn = true
      director.close()
      if (!app.notice) app.say('3D недоступно. Можно продолжать работу без анимации.')
    }
    const slow = setTimeout(fallback, 12000)
    canvas.addEventListener('webglcontextlost', fallback)
    void director.open(canvas, untrack(() => scene), fallback).then(() => { drawn = true }, fallback).finally(() => clearTimeout(slow))
    system.onchange = () => { app.systemCalm = system.matches }
    return () => {
      closed = true
      clearTimeout(slow)
      clearTimeout(waiting)
      clearTimeout(fonts)
      system.onchange = null
      canvas?.removeEventListener('webglcontextlost', fallback)
      director.close()
    }
  })

  // Не нагружаем измеряемое железо собственной сценой.
  $effect(() => { if (drawn) director.playback(app.visible && !hidden && !paused, app.calm) })
  $effect(() => { if (!app.visible || hidden || app.preview || app.quarantineIncomplete) app.cancelReview() })
  $effect(() => { const s = scene; if (drawn) director.show(s, app.calm) })
  $effect(() => { document.documentElement.dataset.burning = String(app.burning); document.documentElement.dataset.calm = String(app.calm) })
  $effect(() => {
    const list = app.job === 'scan' ? app.found : app.reviewing ? app.selection : app.scan?.findings ?? []
    const picked = new Set(app.job === 'scan' ? app.found.filter(f => f.selected).map(f => f.id) : app.picked)
    if (drawn) director.sync(list, picked, untrack(() => app.section !== 'accretion'))
  })
  $effect(() => { if (drawn) director.hover(app.hovered) })

  // Мышь: лёгкий параллакс всегда, облёт камеры при перетаскивании, выбор тела щелчком. В «Железе» рука держит детали, а не камеру.
  const hand = () => app.section === 'iron' ? director.twin : director.stage?.rig
  let grab = $state.raw<{ x: number; y: number; t: number; moved: number } | null>(null)
  function move(e: PointerEvent) {
    const [x, y] = [e.clientX / innerWidth * 2 - 1, e.clientY / innerHeight * 2 - 1]
    director.stage?.rig.look(x, y)
    director.twin?.look(x, y)
    director.stage?.wake(0.8)
    if (grab) {
      const dx = e.clientX - grab.x, dy = e.clientY - grab.y
      grab.moved += Math.abs(dx) + Math.abs(dy)
      hand()?.drag(dx, dy, (e.timeStamp - grab.t) / 1000)
      grab = { ...grab, x: e.clientX, y: e.clientY, t: e.timeStamp }
    } else if (app.section === 'accretion' && e.target === canvas) { app.hovered = director.bodies?.pick(e.clientX, e.clientY)?.id ?? null; app.pointed = true }
    else if (app.section === 'iron' && e.target === canvas) app.aimed = app.part ? null : director.twin?.pick(e.clientX, e.clientY) ?? null
  }
  function down(e: PointerEvent) {
    if (e.button !== 0) return
    canvas.setPointerCapture(e.pointerId)
    grab = { x: e.clientX, y: e.clientY, t: e.timeStamp, moved: 0 }
    hand()?.grab()
  }
  function up() {
    if (!grab) return
    if (grab.moved < 6 && app.section === 'accretion' && app.hovered) app.opened = app.opened === app.hovered ? null : app.hovered
    if (grab.moved < 6 && app.section === 'iron') { const to = app.part ? null : app.aimed; if (to !== app.part) { app.part = to; sound.fly() } }
    grab = null
    hand()?.release()
  }
  async function jump(section: Section) {
    app.go(section)
    await tick()
    document.querySelector<HTMLButtonElement>('nav [aria-current="page"]')?.focus()
  }
  // Сообщение остаётся доступным, но не закрывает выбранную кнопку или галочку.
  function clearFocus(notice: HTMLElement) {
    const place = () => {
      const active = document.activeElement
      if (!active || active === document.body || notice.contains(active)) return
      const r = active.getBoundingClientRect(), box = notice.getBoundingClientRect()
      if (r.right < box.left - 6 || r.left > box.right + 6 || r.bottom < box.top - 22 || r.top > box.bottom + 6) return
      notice.toggleAttribute('data-high', r.top + r.bottom > innerHeight)
    }
    place()
    document.addEventListener('focusin', place)
    document.addEventListener('scroll', place, true)
    window.addEventListener('resize', place)
    return () => {
      document.removeEventListener('focusin', place)
      document.removeEventListener('scroll', place, true)
      window.removeEventListener('resize', place)
    }
  }
  function keys(e: KeyboardEvent) {
    if (e.repeat || !plainKey(e)) return
    if (e.key === 'F11') { e.preventDefault(); app.window('fullscreen') }
    else if (e.key === 'Escape') {
      if (app.reviewing) app.cancelReview()
      else if (app.section === 'accretion' && app.opened) app.opened = null
      else if (app.section === 'iron' && app.part) app.part = null
      else void jump('horizon')
    }
    else if (/^[1-6]$/.test(e.key)) {
      if (e.target instanceof HTMLElement && (e.target.isContentEditable || e.target.matches('input, textarea, select'))) return
      void jump(SECTIONS[+e.key - 1].id)
    }
  }
</script>

<svelte:window onpointermove={move} onkeydown={keys} onresize={() => director.reframe()} onfocus={() => { if (director.stage) director.stage.focused = true }} onblur={() => { if (director.stage) director.stage.focused = false }} />
<svelte:document onvisibilitychange={() => { hidden = document.hidden }} />

<canvas bind:this={canvas} aria-hidden="true" class={{ flat: paused, grabbing: !!grab, point: app.section === 'accretion' ? !!app.hovered : app.section === 'iron' && !!app.aimed }} onpointerdown={down} onpointerup={up} onpointercancel={up} onwheel={e => { hand()?.zoom(e.deltaY > 0 ? 1.08 : 0.925); director.stage?.wake(1) }}></canvas>

{#if app.ready && drawn && lettered}
  <Header />
  <main>
    {#key app.section}
      <div class="section" out:fade={{ duration: 160 }}>
        {#if app.section === 'horizon'}<Horizon />
        {:else if app.section === 'accretion'}<Accretion />
        {:else if app.section === 'quasar'}<Quasar />
        {:else if app.section === 'iron'}<Iron {flat} />
        {:else if app.section === 'blackbox'}<Blackbox />
        {:else if app.section === 'hawking'}<Hawking />{/if}
      </div>
    {/key}
  </main>
  {#key paused}<Hole flat={paused} />{/key}
{:else if startupError && !app.ready}
  <div class="startup">
    <h1>Гаргантюа</h1>
    <p role="alert">{startupError}</p>
    <button class="pill" onclick={() => location.reload()}>Повторить запуск</button>
    <button class="link" aria-label="Спрятать в трей" onclick={() => app.window('close')}>Спрятать в трей</button>
  </div>
{/if}

{#if app.notice}
  {#key app.notice.key}
    <div class={['notice', { bad: app.notice.bad }]} {@attach clearFocus} in:fly={{ y: app.calm ? 0 : 16, duration: app.calm ? 0 : 400 }} out:fade={{ duration: 160 }} role={app.notice.bad ? 'alert' : 'status'}>
      <span>{app.notice.text}</span>
      <button aria-label="Закрыть" onclick={() => { app.notice = null; sound.tap(false) }}><Icon name="close" size={16} /></button>
    </div>
  {/key}
{/if}

<style>
  canvas { position: absolute; inset: 0; width: 100%; height: 100%; display: block; cursor: grab; touch-action: none; }
  canvas.flat { visibility: hidden; }
  .startup { position: absolute; top: 50%; left: 50%; translate: -50% -50%; width: min(580px, 85vw); padding: 48px; background: rgb(5 5 6 / .94); }
  .startup p { margin: 12px 0 24px; color: var(--soft); overflow-wrap: anywhere; max-height: 45vh; overflow: auto; }
  .startup .link { margin-left: 24px; min-height: 40px; }
  .grabbing { cursor: grabbing; }
  .point { cursor: pointer; }
  main { position: absolute; inset: 0; pointer-events: none; z-index: 1; }
  .section { position: absolute; inset: 0; }
  .notice { display: flex; align-items: center; gap: 14px; position: absolute; z-index: 9; left: 50%; bottom: 34px; translate: -50% 0; max-width: min(720px, 80vw); padding: 13px 24px; border-radius: 26px; background: rgb(20 17 14 / .96); box-shadow: inset 0 0 0 1px rgb(244 239 230 / .18), 0 20px 60px rgb(0 0 0 / .6); font-size: 14.5px; user-select: text; }
  .notice:global([data-high]) { top: calc(var(--bar) + 10px); bottom: auto; }
  .notice span { min-width: 0; overflow-wrap: anywhere; max-height: min(26vh, 300px); overflow-y: auto; overscroll-behavior: contain; scrollbar-width: thin; }
  .notice button { flex: none; width: 36px; height: 36px; margin: -4px -10px -4px 0; display: grid; place-items: center; border-radius: 50%; color: var(--soft); }
  .notice button:hover { color: var(--paper); background: rgb(244 239 230 / .1); }
  .bad { box-shadow: inset 0 0 0 1px var(--danger), 0 20px 60px rgb(0 0 0 / .6); }
</style>
