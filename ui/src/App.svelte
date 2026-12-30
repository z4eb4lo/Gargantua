<script lang="ts">
  import { onMount, untrack } from 'svelte'
  import { fade, fly } from 'svelte/transition'
  import { director, type Scene } from './lib/director'
  import { typefaces } from './lib/fonts'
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
  const system = matchMedia('(prefers-reduced-motion: reduce)')
  let systemCalm = $state(system.matches)
  const calm = $derived(app.settings.reducedMotion || systemCalm)

  const scene = $derived<Scene>({
    section: app.section, scanning: app.job === 'scan', devouring: app.job === 'devour' && !app.flying, flying: app.flying || !!app.meal, scanned: !!app.scan, burning: app.burning,
  })

  const start = location.hash.slice(1) as Section
  if (SECTIONS.some(s => s.id === start)) app.section = start

  onMount(() => {
    void app.init().catch(e => app.say(`Движок не отвечает: ${e.message}`, true))
    void typefaces().then(() => { lettered = true })
    let close: (() => void) | undefined
    void director.open(canvas, untrack(() => scene)).then(c => { close = c; drawn = true })
    system.onchange = () => { systemCalm = system.matches }
    return () => close?.()
  })

  $effect(() => { const s = scene; if (drawn) untrack(() => director.show(s)) })
  $effect(() => { if (drawn && director.stage) director.stage.calm = calm })
  $effect(() => { document.documentElement.dataset.burning = String(app.burning); document.documentElement.dataset.calm = String(calm) })
  // Окно спрятано: сцена не рисует ни одного кадра.
  $effect(() => { const s = director.stage; if (!drawn || !s) return; if (app.visible) s.start(); else s.stop() })
  $effect(() => {
    const list = app.job === 'scan' ? app.found : app.scan?.findings ?? []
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
  function keys(e: KeyboardEvent) {
    if (e.key === 'F11') { e.preventDefault(); app.window('fullscreen') }
    else if (e.key === 'Escape') { if (app.opened) app.opened = null; else if (app.part) app.part = null; else app.go('horizon') }
    else if (e.key >= '1' && e.key <= '6' && !e.ctrlKey && !e.altKey && !(e.target instanceof HTMLInputElement)) app.go(SECTIONS[+e.key - 1].id)
  }
</script>

<svelte:window onpointermove={move} onkeydown={keys} onresize={() => director.reframe()} onfocus={() => { if (director.stage) director.stage.focused = true }} onblur={() => { if (director.stage) director.stage.focused = false }} />

<canvas bind:this={canvas} class={{ grabbing: !!grab, point: app.section === 'accretion' ? !!app.hovered : app.section === 'iron' && !!app.aimed }} onpointerdown={down} onpointerup={up} onpointercancel={up} onwheel={e => { hand()?.zoom(e.deltaY > 0 ? 1.08 : 0.925); director.stage?.wake(1) }}></canvas>

{#if app.ready && drawn && lettered}
  <Header />
  <main>
    {#key app.section}
      <div class="section" out:fade={{ duration: 160 }}>
        {#if app.section === 'horizon'}<Horizon />
        {:else if app.section === 'accretion'}<Accretion />
        {:else if app.section === 'quasar'}<Quasar />
        {:else if app.section === 'iron'}<Iron />
        {:else if app.section === 'blackbox'}<Blackbox />
        {:else if app.section === 'hawking'}<Hawking />{/if}
      </div>
    {/key}
  </main>
  <Hole />
{/if}

{#if app.notice}
  {#key app.notice.key}
    <div class={['notice', { bad: app.notice.bad }]} in:fly={{ y: 16, duration: 400 }} out:fade={{ duration: 160 }} role={app.notice.bad ? 'alert' : 'status'}>{app.notice.text}<button aria-label="Закрыть" onclick={() => { app.notice = null; sound.tap(false) }}><Icon name="close" size={16} /></button></div>
  {/key}
{/if}

<style>
  canvas { position: absolute; inset: 0; width: 100%; height: 100%; display: block; cursor: grab; touch-action: none; }
  .grabbing { cursor: grabbing; }
  .point { cursor: pointer; }
  main { position: absolute; inset: 0; pointer-events: none; z-index: 1; }
  .section { position: absolute; inset: 0; }
  .notice { display: flex; align-items: center; gap: 14px; position: absolute; z-index: 9; left: 50%; bottom: 34px; translate: -50% 0; max-width: min(720px, 80vw); padding: 13px 24px; border-radius: 26px; background: rgb(20 17 14 / .96); box-shadow: inset 0 0 0 1px rgb(244 239 230 / .18), 0 20px 60px rgb(0 0 0 / .6); font-size: 14.5px; user-select: text; }
  .notice { overflow-wrap: anywhere; max-height: 45vh; overflow-y: auto; }
  .notice button { flex: none; width: 36px; height: 36px; margin: -4px -10px -4px 0; display: grid; place-items: center; border-radius: 50%; color: var(--soft); }
  .notice button:hover { color: var(--paper); background: rgb(244 239 230 / .1); }
  .bad { box-shadow: inset 0 0 0 1px var(--danger), 0 20px 60px rgb(0 0 0 / .6); }
</style>
