<script lang="ts">
  import { ask } from '../lib/bridge'
  import { num, size } from '../lib/format'
  import { app } from '../lib/state.svelte'
  import type { Batch, Finding, Target } from '../lib/types'

  let { source }: { source: Finding | Batch } = $props()
  const first = $derived('items' in source ? source.items : source.targets)
  const total = $derived('items' in source ? source.count : source.targetCount)
  let expanded = $state(false), busy = $state(false), offset = $state(0), error = $state('')
  let page = $state.raw<(Target | string)[] | null>(null)
  let area: HTMLElement | undefined
  const visible = $derived(expanded ? page ?? first : first.slice(0, total === 6 ? 6 : 5))

  function toggle() {
    if (busy) return
    expanded = !expanded
    page = null
    offset = 0
    error = ''
    if (area) area.scrollTop = 0
  }

  async function turn(to: number, button: HTMLButtonElement) {
    if (busy || to < 0 || to >= total) return
    const expected = Math.min(first.length, total - to)
    busy = true
    error = ''
    try {
      const result = to === 0 ? first : 'items' in source
        ? await ask<string[]>('batchItems', { id: source.id, revision: source.revision, offset: to })
        : await ask<Target[]>('targets', { id: source.id, scanAt: app.scan?.at, offset: to })
      // При смене скана или описи родитель пересоздаёт весь список.
      if (!area?.isConnected || area.closest('[inert]')) return
      if (result.length !== expected) throw Error('Список неполный. Откройте его заново.')
      page = result
      offset = to
      area.scrollTop = 0
      if (document.activeElement === button) area.focus({ preventScroll: true })
    } catch (e) { error = e instanceof Error ? e.message : 'Не удалось прочитать пути.' }
    finally { busy = false }
  }
</script>

{#if total > 6}
  <div class="pages">
    <button class="link" aria-expanded={expanded} aria-disabled={busy} onclick={toggle}>{expanded ? 'Свернуть' : `Все пути · ${num(total)}`}</button>
    {#if expanded && total > first.length}
      <span class="mono" role="status">{busy ? 'Читаю…' : `${num(offset + 1)}–${num(offset + visible.length)} из ${num(total)}`}</span>
      <button class="link" disabled={!offset} aria-disabled={busy || !offset} onclick={e => turn(offset - first.length, e.currentTarget)}>Назад</button>
      <button class="link" disabled={offset + visible.length >= total} aria-disabled={busy || offset + visible.length >= total} onclick={e => turn(offset + first.length, e.currentTarget)}>Далее</button>
    {/if}
  </div>
{/if}
{#if error}<p role="alert">{error}</p>{/if}
<!-- svelte-ignore a11y_no_noninteractive_tabindex (В развёрнутом списке прокрутка должна работать и без мыши.) -->
<div class={['scroll', { expanded }]} role="region" aria-label="Пути: {source.title}" tabindex={expanded ? 0 : undefined} bind:this={area}>
  <ul class="paths mono">
    {#each visible as item}
      {#if typeof item === 'string'}
        <li>{item}</li>
      {:else}
        <li class="target">
          <button disabled={app.preview} onclick={() => app.reveal(item.path)}>{item.path}</button>
          <span>{size(item.bytes)}</span>
          {#if item.twin}<small>Остаётся: {item.twin}</small>{/if}
        </li>
      {/if}
    {/each}
  </ul>
</div>

<style>
  .pages { display: flex; align-items: center; flex-wrap: wrap; gap: 0 14px; margin-top: 6px; font-size: 13px; }
  .pages button { min-height: 44px; min-width: 44px; text-align: center; }
  .pages button[aria-disabled='true'] { color: var(--faint); cursor: default; text-decoration: none; }
  .pages span { margin-left: auto; color: var(--soft); }
  p { color: var(--ember); font-size: 14px; }
  .scroll { padding: 6px; margin: 4px -6px 0; }
  .expanded { max-height: min(32vh, 360px); border-block: 1px solid var(--line); overscroll-behavior: auto; }
  .paths { color: var(--soft); user-select: text; overflow-wrap: anywhere; font-size: 12px; }
  li { padding: 5px 0; }
  li + li { border-top: 1px solid var(--line); }
  .target { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 2px 14px; }
  .target button { min-width: 0; white-space: pre-wrap; user-select: text; }
  .target button:hover:not(:disabled) { color: var(--paper); text-decoration: underline; text-underline-offset: 3px; }
  small { grid-column: 1 / -1; color: var(--faint); font-size: inherit; padding-left: 12px; }
</style>
