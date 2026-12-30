<script lang="ts">
  import { onMount } from 'svelte'
  import { fade } from 'svelte/transition'
  import { arrange, callout, GAP, TAIL, type Lead, type Turn } from '../lib/callouts'
  import { director, panelWidth } from '../lib/director'
  import { num, plural } from '../lib/format'
  import { parts } from '../lib/hardware'
  import { sound } from '../lib/sound'
  import { app } from '../lib/state.svelte'
  import Digits from '../parts/Digits.svelte'
  import Tabs from '../parts/Tabs.svelte'
  import type { PartId } from '../scene/twin'
  import Bench from './iron/Bench.svelte'
  import Checks from './iron/Checks.svelte'
  import Xray from './iron/Xray.svelte'

  const TABS = [{ id: 'checks', name: 'Осмотр' }, { id: 'bench', name: 'Замеры' }, { id: 'xray', name: 'Задержки' }] as const
  let tab = $state<(typeof TABS)[number]['id']>('checks')

  const list = $derived(parts()), part = $derived(list.find(p => p.id === app.part))
  const by = $derived((g: string) => app.machine?.checks.filter(c => c.grade === g).length ?? 0)
  const HEADS = ['', 'Одна беда', 'Две беды', 'Три беды', 'Четыре беды']
  const head = $derived(!app.machine ? 'Осматриваю.' : by('bad') ? `${HEADS[by('bad')] ?? 'Много бед'}, остальное в строю.` : by('warn') ? 'Беды нет, но есть к чему присмотреться.' : 'Железо в порядке.')

  const LEADS: Record<PartId, Lead> = {
    gpu: { x: 0.2, y: 0.86, dx: -34, dy: 44 }, cpu: { x: 0.3, y: 0.16, dx: -44, dy: -34 }, ram: { x: 0.72, y: 0.1, dx: 24, dy: -34 }, board: { x: 0.2, y: 0.12, dx: -40, dy: -30 },
    'disk-C': { x: 0.72, y: 0.92, dx: 22, dy: 30 }, 'disk-D': { x: 0.75, y: 0.9, dx: 26, dy: 26 }, 'disk-E': { x: 0.2, y: 0.4, dx: -20, dy: -46 }, screen: { x: 0.2, y: 0.9, dx: -20, dy: 30 },
  }
  const tags: Record<string, HTMLElement> = $state({}), lines: Record<string, SVGPathElement> = $state({}), widths: Record<string, number> = $state({})
  onMount(() => {
    // Раскладку выбираем, когда все детали на местах, и держим, пока не изменится окно: иначе подписи прыгали бы от покачивания.
    let turns: Map<string, Turn> | null = null, timer = 0
    const off = director.onframe(hole => {
      const places = director.twin?.places ?? [], ready = places.length ? Math.min(...places.map(p => p.alpha)) : 0
      const area = { left: 14, right: innerWidth - panelWidth() - 8, top: 92, bottom: innerHeight - dock - 62 }
      if (!turns && !app.part && ready > 0.95) {
        const glow = { left: hole.x - hole.r * 3, right: hole.x + hole.r * 3, top: hole.y - hole.r * 1.35, bottom: hole.y + hole.r * 1.35 }
        turns = arrange(places.filter(p => tags[p.id]).map(p => ({ id: p.id, box: p, lead: LEADS[p.id], width: widths[p.id] ?? 120 })), [glow], area)
      }
      for (const id in tags) {
        const tag = tags[id], line = lines[id], p = places.find(x => x.id === id), turn = turns?.get(id)
        if (!tag || !line) continue
        const show = p && turn !== undefined && !app.part ? p.alpha * ready : 0
        tag.style.opacity = line.style.opacity = show.toFixed(3)
        tag.style.pointerEvents = show > 0.5 ? 'auto' : 'none'
        if (!p || turn === undefined || !show) continue
        const c = callout(p, LEADS[p.id], widths[id] ?? 0, turn, area)
        line.setAttribute('d', `M${c.x.toFixed(1)} ${c.y.toFixed(1)}L${c.ex.toFixed(1)} ${c.ey.toFixed(1)}h${c.out * TAIL}`)
        tag.style.translate = `${(c.ex + c.out * (TAIL + GAP)).toFixed(1)}px ${c.ey.toFixed(1)}px`
        tag.dataset.left = String(c.out < 0)
      }
    })
    const resized = () => { clearTimeout(timer); timer = window.setTimeout(() => { turns = null }, 700) }
    addEventListener('resize', resized)
    return () => { off(); clearTimeout(timer); removeEventListener('resize', resized); app.part = app.aimed = null }
  })
  let dock = $state(60)
  $effect(() => director.clear(dock))
  $effect(() => director.aim(app.part))
  $effect(() => director.point(app.aimed))
  $effect(() => { if (director.twin) { director.twin.alarm = Object.fromEntries(list.filter(p => p.grade === 'bad').map(p => [p.id, 1])); director.twin.fan = (app.pulse?.gpu?.fan ?? 30) / 100 } })

  function choose(id: PartId | null) { app.part = app.part === id ? null : id; sound[app.part ? 'fly' : 'tick']() }
</script>

<section in:fade={{ duration: 400, delay: 200 }}>
  <svg class="lines" aria-hidden="true">{#each list as p (p.id)}<path bind:this={lines[p.id]} class={{ bad: p.grade === 'bad', aimed: app.aimed === p.id }} />{/each}</svg>
  {#each list as p (p.id)}
    <button class={['tag', p.grade, { aimed: app.aimed === p.id }]} bind:this={tags[p.id]} tabindex="-1" onclick={() => choose(p.id)} onpointerenter={() => { app.aimed = p.id }} onpointerleave={() => { app.aimed = null }}>
      <span bind:offsetWidth={widths[p.id]}><b>{p.label}</b><small class="mono">{p.brief}</small></span>
    </button>
  {/each}

  <div class="dock" bind:offsetHeight={dock}>
    {#if part}
      {#key part.id}
        <div class="close" in:fade={{ duration: 420, delay: 180 }}>
          <h2>{part.full}</h2>
          <p class="mono">{part.note}</p>
          <dl>
            {#each part.specs as s (s.name)}<div><dd><Digits value={s.value} />{#if s.unit}<small>{s.unit}</small>{/if}</dd><dt>{s.name}</dt></div>{/each}
            {#if part.id === 'cpu' && app.pulse}
              <div class="threads" aria-hidden="true"><dd>{#each app.pulse.cpu.threads as t, i (i)}<i style:--v={t / 100}></i>{/each}</dd><dt>Потоки</dt></div>
            {/if}
          </dl>
        </div>
      {/key}
    {/if}
    <div class="picker" role="group" aria-label="Детали">
      <button aria-pressed={!app.part} onclick={() => { if (app.part) choose(app.part) }}>Всё</button>
      {#each list as p (p.id)}<button class={p.grade} aria-pressed={app.part === p.id} onclick={() => choose(p.id)} onpointerenter={() => { app.aimed = p.id }} onpointerleave={() => { app.aimed = null }}>{p.tab}</button>{/each}
    </div>
  </div>

  <div class="panel">
    <div class="top">
      {#key head}<h1 in:fade={{ duration: 400 }}>{head}</h1>{/key}
      <p>Это не картинка из каталога, а ваш компьютер. {#if app.machine}{num(app.machine.checks.length)} {plural(app.machine.checks.length, 'проверка', 'проверки', 'проверок')}, {num(by('good'))} без замечаний.{/if} Нажмите на деталь, чтобы рассмотреть, и крутите её мышью.</p>
      <Tabs tabs={TABS} bind:at={tab} label="Железо" />
    </div>
    <div class="scroll fade" role="tabpanel">
      {#if tab === 'checks'}<Checks />{:else if tab === 'bench'}<Bench />{:else}<Xray />{/if}
    </div>
  </div>
</section>

<style>
  section { position: absolute; inset: 0; pointer-events: none; }
  h1 { font-size: clamp(30px, 2.7vw, 54px); font-weight: 230; line-height: 1.08; letter-spacing: -.03em; }
  .top { padding-top: 20px; }
  .top > p { margin: 12px 0 14px; color: var(--soft); max-width: 54ch; }
  .scroll { margin: 0 calc(var(--edge) * -1 + 10px) 0 -8px; padding: 10px calc(var(--edge) - 16px) 34px 8px; }

  .lines { position: absolute; inset: 0; width: 100%; height: 100%; }
  path { fill: none; stroke: rgb(244 239 230 / .42); stroke-width: 1; transition: stroke .25s; }
  path.bad { stroke: var(--danger); }
  path.aimed { stroke: var(--accent); }
  .tag { position: absolute; left: 0; top: 0; opacity: 0; }
  .tag span { position: absolute; left: 0; top: -13px; white-space: nowrap; text-shadow: 0 0 10px #000, 0 0 3px #000; padding: 0 6px 6px 0; }
  .tag:global([data-left='true']) span { left: auto; right: 0; text-align: right; padding: 0 0 6px 6px; }
  .tag b { display: block; font-weight: 420; font-size: 15px; line-height: 1.5; transition: color .25s; }
  .tag small { display: block; color: var(--soft); font-size: 12px; }
  .tag.bad small { color: var(--danger); }
  .tag.aimed b, .tag:hover b { color: var(--accent); }

  .dock { position: absolute; left: var(--edge); right: calc(var(--panel) + 24px); bottom: 26px; }
  .close { position: relative; }
  .close::before { content: ""; position: absolute; inset: -30px -60px -70px calc(var(--edge) * -1); z-index: -1; background: radial-gradient(closest-side, rgb(5 5 6 / .86), rgb(5 5 6 / .6) 60%, transparent); }
  .close h2 { font-size: clamp(30px, 2.9vw, 56px); font-weight: 210; letter-spacing: -.035em; line-height: 1.05; }
  .close > p { color: var(--soft); margin-top: 6px; }
  dl { display: flex; flex-wrap: wrap; gap: 12px 34px; margin: 20px 0 24px; }
  dl div { display: flex; flex-direction: column; }
  dd { margin: 0; font-size: 25px; font-weight: 270; letter-spacing: -.03em; line-height: 1.2; font-variant-numeric: tabular-nums; white-space: nowrap; }
  dd small { font-size: 13px; font-weight: 380; letter-spacing: 0; color: var(--soft); margin-left: 5px; }
  dt { font-size: 12.5px; color: var(--faint); }
  .threads dd { display: flex; align-items: flex-end; gap: 3px; height: 30px; }
  .threads i { width: 9px; height: 26px; border-radius: 2px; background: linear-gradient(to top, var(--accent) calc(var(--v) * 100%), rgb(244 239 230 / .14) 0); }

  .picker { display: flex; flex-wrap: wrap; gap: 2px; margin-left: -12px; pointer-events: auto; width: max-content; max-width: 100%; }
  .picker button { position: relative; padding: 7px 12px; font-size: 14px; color: var(--soft); border-radius: 10px; transition: color .2s, background .2s; }
  .picker button:hover { color: var(--paper); background: rgb(244 239 230 / .07); }
  .picker button[aria-pressed='true'] { color: var(--paper); background: rgb(244 239 230 / .11); }
  .picker .bad::after, .picker .warn::after { content: ''; display: inline-block; width: 5px; height: 5px; margin-left: 6px; border-radius: 50%; vertical-align: 2px; background: var(--danger); }
  .picker .warn::after { background: var(--ember); }
</style>
