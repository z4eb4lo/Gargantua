<script lang="ts">
  // Одна находка: строка списка, которая разворачивается в доказательства.
  import { slide } from 'svelte/transition'
  import { ago, count, num, size, split, trail } from '../lib/format'
  import { sound } from '../lib/sound'
  import { app } from '../lib/state.svelte'
  import type { Finding } from '../lib/types'
  import Icon from './Icon.svelte'

  let { f }: { f: Finding } = $props()
  let li: HTMLElement
  let all = $state(false)
  const isPath = (s: string) => /^[A-Z]:\\/.test(s)
  const picked = $derived(app.picked.has(f.id)), open = $derived(app.opened === f.id), course = $derived(app.courses.get(f.id))
  const gain = $derived(split(f.gain))
  const place = $derived(isPath(f.anchor) ? trail(f.anchor, 58) : f.targetCount > 1 ? count(f.targetCount, 'место', 'места', 'мест') : f.targets[0] ? trail(f.targets[0].path, 58) : '')
  const facts = $derived(f.facts.filter(x => x !== f.anchor))
  const FEW = 5
  const shown = $derived(all ? f.targets : f.targets.slice(0, f.targets.length === FEW + 1 ? FEW + 1 : FEW))

  $effect(() => {
    if (!open) return
    const calm = app.calm
    const timer = setTimeout(() => li?.scrollIntoView({ block: 'nearest', behavior: calm ? 'instant' : 'smooth' }), calm ? 0 : 260)
    return () => clearTimeout(timer)
  })
</script>

<li bind:this={li} data-id={f.id} class={{ open, picked, lit: app.hovered === f.id, done: course === 'done', eating: course === 'eating' }} onpointerenter={() => { app.hovered = f.id; app.pointed = false }} onpointerleave={() => { if (app.hovered === f.id) app.hovered = null }}>
  <div class="head">
    {#if f.method === 'advice'}
      <svg class="ring" viewBox="0 0 24 24" aria-hidden="true"><circle class="track" cx="12" cy="12" r="9" stroke-dasharray="2 3.65" /></svg>
    {:else}
      <button class="tick" role="checkbox" aria-checked={picked} aria-label="Выбрать: {f.title}" title="Уверенность {num(f.confidence * 100)} %" disabled={!!app.job || app.reviewing} onclick={() => { app.toggle(f); sound.tap(app.picked.has(f.id)) }}>
        <svg class="ring" viewBox="0 0 24 24" aria-hidden="true">
          <circle class="track" cx="12" cy="12" r="9" />
          <circle class="sure" cx="12" cy="12" r="9" pathLength="1" stroke-dasharray="{f.confidence} 1" />
          <circle class="core" cx="12" cy="12" r="4.4" />
        </svg>
      </button>
    {/if}
    <button class="title" aria-expanded={open} onclick={() => { app.opened = open ? null : f.id; sound.tick() }}>
      <span>{f.title}</span>
      <small class="mono">{place}</small>
    </button>
    <span class="size">{gain.n}<small>{gain.unit}</small></span>
  </div>

  {#if open}
    <div class="more" transition:slide={{ duration: app.calm ? 0 : 260 }}>
      <p>{f.why}</p>
      {#if facts.length}<ul class="facts">{#each facts as x}<li>{x}</li>{/each}</ul>{/if}
      <p class="after"><b>{f.method === 'delete' ? 'Удалю безвозвратно.' : f.method === 'quarantine' ? 'В карантин до вашего решения.' : f.method === 'squeeze' ? 'Сожму на месте.' : 'Только совет.'}</b> {f.after}</p>
      {#if f.targets.length > 1 || f.targets[0]?.twin}
        <ul class="paths mono">
          {#each shown as t (t.path)}
            <li><button disabled={app.preview} onclick={() => app.reveal(t.path)} title={t.path}>{trail(t.path, 62)}</button><span>{size(t.bytes)}</span>{#if t.twin}<small>живая копия: {trail(t.twin, 52)}</small>{/if}</li>
          {/each}
        </ul>
        {#if shown.length < f.targetCount}<button class="link small" onclick={() => { all = true }} disabled={all}>{all ? `и ещё ${num(f.targetCount - shown.length)}` : `Показать ещё ${num(f.targetCount - shown.length)}`}</button>{/if}
      {/if}
      <div class="acts">
        <button class="act" disabled={app.preview} onclick={() => app.reveal(f.targets[0]?.path ?? f.anchor)}><Icon name="folder" size={17} />Показать в папке</button>
        {#if f.method !== 'advice' && !app.reviewing}<button class="act" disabled={!!app.job || app.preview} onclick={() => app.ignore(f)}><Icon name="undo" size={17} />Это не мусор</button>{/if}
        <span class="mono">{ago(f.touched)}, {num(f.files)} шт.</span>
      </div>
    </div>
  {/if}
</li>

<style>
  li { position: relative; }
  .head { display: grid; grid-template-columns: 40px 1fr auto; align-items: center; min-height: 58px; }
  .tick { width: 40px; height: 44px; display: grid; place-items: center; margin-left: -8px; }
  .ring { width: 24px; height: 24px; overflow: visible; rotate: -90deg; }
  circle { fill: none; stroke-width: 1.4; }
  .track { stroke: rgb(244 239 230 / .20); }
  .sure { stroke: rgb(244 239 230 / .62); transition: stroke .3s; }
  .core { fill: var(--ember); stroke: none; scale: 0; transform-origin: 12px 12px; transition: scale .45s cubic-bezier(.3, 1.7, .5, 1), fill .3s; }
  .picked .core { scale: 1; }
  .picked .sure { stroke: var(--ember); }
  .tick:hover:not(:disabled) .track { stroke: rgb(244 239 230 / .5); }
  .title { min-width: 0; padding: 9px 0; }
  .title span { display: block; font-size: 15px; line-height: 1.35; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; color: var(--soft); transition: color .25s; }
  .title small { display: block; font-size: 11.5px; color: var(--faint); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .picked .title span, .open .title span, .title:hover span, .lit .title span { color: var(--paper); }
  .size { font-size: 21px; font-weight: 300; letter-spacing: -.025em; font-variant-numeric: tabular-nums; padding-left: 18px; color: var(--soft); white-space: nowrap; }
  .size small { font-size: 12.5px; font-weight: 400; margin-left: 5px; letter-spacing: 0; color: var(--faint); }
  .picked .size { color: var(--paper); }
  li::before { content: ''; position: absolute; inset: 0 -14px 0 -18px; border-radius: 12px; background: linear-gradient(to right, rgb(244 239 230 / .075), rgb(244 239 230 / .02)); opacity: 0; transition: opacity .25s; z-index: -1; }
  li.lit::before, li.open::before { opacity: 1; }

  .more { padding: 2px 4px 18px 32px; font-size: 14px; color: var(--soft); user-select: text; }
  .more p { max-width: 62ch; }
  .facts { margin: 10px 0; }
  .facts li, .paths li { position: relative; }
  .facts li { padding-left: 16px; }
  .facts li::before { content: ''; position: absolute; left: 2px; top: .68em; width: 4px; height: 4px; border-radius: 50%; background: var(--faint); inset-inline-end: auto; bottom: auto; opacity: 1; z-index: 0; }
  .paths li::before { display: none; }
  .after b { font-weight: 500; color: var(--paper); }
  .paths { margin-top: 12px; font-size: 11.5px; }
  .paths li { display: grid; grid-template-columns: 1fr auto; gap: 2px 14px; padding: 3px 0; }
  .paths button { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .paths button:hover:not(:disabled) { color: var(--paper); text-decoration: underline; text-underline-offset: 3px; }
  .paths small { grid-column: 1 / -1; color: var(--faint); font-size: 11px; padding-left: 12px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .small { font-size: 13px; margin-top: 6px; display: inline-block; }
  .acts { display: flex; align-items: center; gap: 22px; margin-top: 14px; }
  .act { display: inline-flex; align-items: center; gap: 8px; min-height: 32px; font-size: 13.5px; color: var(--soft); }
  .act:hover:not(:disabled) { color: var(--paper); }
  .act:disabled { opacity: .58; }
  .act :global(svg) { color: var(--accent); }
  .acts .mono { margin-left: auto; font-size: 11.5px; color: var(--faint); }

  .eating .title span { color: var(--accent); }
  .done { opacity: .32; transition: opacity .8s; }
  .done .title span { text-decoration: line-through; text-decoration-thickness: 1px; }
</style>
