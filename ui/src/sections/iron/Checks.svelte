<script lang="ts">
  import { slide } from 'svelte/transition'
  import { sound } from '../../lib/sound'
  import { app } from '../../lib/state.svelte'
  import type { Check, Section } from '../../lib/types'
  import HoldButton from '../../parts/HoldButton.svelte'
  import Icon from '../../parts/Icon.svelte'
  import type { PartId } from '../../scene/twin'

  let open = $state<string | null>(null), busy = $state(false)
  const blocked = $derived(busy || app.preview || !!app.job || !!app.quasar.game || app.quasar.mood !== 'off' || !app.visible || app.section !== 'iron')
  const all = $derived(app.machine?.checks ?? [])
  // Починенное остаётся сверху: его ещё могут захотеть вернуть.
  const loud = $derived(all.filter(c => c.grade !== 'good' || c.canUndo)), quiet = $derived(all.filter(c => c.grade === 'good' && !c.canUndo))
  const place = (c: Check) => c.part === 'system' ? null : c.part as PartId

  function toggle(c: Check) {
    open = open === c.id ? null : c.id
    app.part = open ? place(c) : null
    sound.tick()
  }
  // Выбрали другую деталь снизу или в облаке: раскрытая строка про чужое больше ни к чему.
  $effect(() => { const c = all.find(x => x.id === open); if (c && app.part && place(c) !== app.part) open = null })
  async function fix(c: Check, undo = false) { busy = true; await app.repair(c, undo); busy = false }
</script>

{#snippet row(c: Check, i: number)}
  <li class={['rise', c.grade, { open: open === c.id, aside: !!app.part && place(c) !== app.part }]} style:--i={i} onpointerenter={() => { app.aimed = place(c) }} onpointerleave={() => { app.aimed = null }}>
    <button aria-expanded={open === c.id} onclick={() => toggle(c)}>
      <i aria-hidden="true">{#if c.grade === 'good'}<Icon name="check" size={14} />{/if}</i><span>{c.title}</span><em>{c.value}</em>
    </button>
    {#if open === c.id}
      <div class="more" transition:slide={{ duration: app.calm ? 0 : 260 }}>
        <p>{c.why}</p>
        {#if c.warning}<p class="warning">{c.warning}</p>{/if}
        {#if c.fix || c.canUndo || c.goto}
          <div class="acts">
            {#if c.fix}<HoldButton text={c.fix} target={c} danger={!!c.warning} disabled={blocked || open !== c.id} done={() => fix(c)} />{/if}
            {#if c.goto === 'features'}<button class="pill" disabled={app.preview} onclick={() => app.open('features')}>Открыть компоненты Windows</button>
            {:else if c.goto}<button class="pill" onclick={() => app.go(c.goto as Section)}>К чистке диска</button>{/if}
            {#if c.canUndo}<HoldButton text="Вернуть как было" target={c} disabled={blocked || open !== c.id} done={() => fix(c, true)} />{/if}
            {#if c.fix || c.canUndo}<span class="mono">{app.preview ? 'Режим просмотра' : app.quasar.game ? 'Сначала закройте игру' : app.quasar.mood !== 'off' ? 'Погасите квазар' : 'Удерживайте кнопку'}</span>{/if}
            {#if c.restart && c.fix}<span class="mono">нужна перезагрузка</span>{/if}
          </div>
        {/if}
      </div>
    {/if}
  </li>
{/snippet}

<ul>{#each loud as c, i (c.id)}{@render row(c, i)}{/each}</ul>
{#if quiet.length}
  <h2>В порядке</h2>
  <ul>{#each quiet as c, i (c.id)}{@render row(c, loud.length + i)}{/each}</ul>
{/if}

<style>
  h2 { font-size: 15px; color: var(--soft); padding: 22px 0 6px; }
  li { position: relative; }
  li::before { content: ''; position: absolute; inset: 0 -14px 0 -8px; border-radius: 12px; background: linear-gradient(to right, rgb(244 239 230 / .075), rgb(244 239 230 / .02)); opacity: 0; transition: opacity .25s; z-index: -1; }
  li:hover::before, li.open::before { opacity: 1; }
  li > button { display: grid; grid-template-columns: 30px 1fr auto; align-items: center; width: 100%; min-height: 50px; }
  li { transition: opacity .3s; }
  .aside { opacity: .85; }
  .aside:hover, .aside:focus-within { opacity: 1; }
  i { width: 9px; height: 9px; margin-left: 4px; border-radius: 50%; background: rgb(244 239 230 / .4); }
  .bad i { background: var(--danger); box-shadow: 0 0 14px var(--danger); }
  .warn i { background: var(--ember); }
  .good i { background: none; width: 14px; height: 14px; margin-left: 1px; color: #8fd6a4; }
  .good i :global(svg) { display: block; }
  span { font-size: 15px; }
  .good > button { min-height: 40px; }
  .good > button span { color: var(--soft); }
  em { font: 330 12.5px/1.4 var(--mono); font-stretch: 87.5%; color: var(--soft); padding-left: 16px; text-align: right; }
  .bad em { color: var(--danger); }
  .more { padding: 0 6px 18px 30px; font-size: 14px; color: var(--soft); user-select: text; }
  .more p { max-width: 62ch; }
  .warning { margin-top: 8px; color: var(--ember); }
  .acts { display: flex; flex-wrap: wrap; align-items: center; gap: 12px 20px; margin-top: 14px; }
  .acts .mono { color: var(--faint); font-size: 12px; }
</style>
