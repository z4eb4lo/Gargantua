<script lang="ts" generics="T extends string">
  // Вкладки внутри раздела. Стрелки переключают, как и положено вкладкам.
  import { plainKey } from '../lib/keys'
  import { sound } from '../lib/sound'
  let { tabs, at = $bindable(), label, panel }: { tabs: readonly { id: T; name: string; note?: string }[]; at: T; label: string; panel: string } = $props()
  const els: Record<string, HTMLElement> = $state({})
  const mark = $derived.by(() => { const t = els[at]; return t ? { x: t.offsetLeft, w: t.offsetWidth } : null })

  function pick(id: T) { if (id !== at) { at = id; sound.tick() } }
  function keys(e: KeyboardEvent) {
    if (!plainKey(e)) return
    const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
    if (!step && e.key !== 'Home' && e.key !== 'End') return
    e.preventDefault()
    const next = tabs[e.key === 'Home' ? 0 : e.key === 'End' ? tabs.length - 1 : (tabs.findIndex(t => t.id === at) + step + tabs.length) % tabs.length]
    pick(next.id)
    els[next.id]?.focus()
  }
</script>

<div class="tabs" role="tablist" tabindex="-1" aria-label={label} onkeydown={keys}>
  {#each tabs as t (t.id)}
    <button bind:this={els[t.id]} role="tab" id="{panel}-{t.id}" aria-controls={panel} aria-selected={at === t.id} tabindex={at === t.id ? 0 : -1} onclick={() => pick(t.id)}>{t.name}{#if t.note}<small>{t.note}</small>{/if}</button>
  {/each}
  {#if mark}<i style:translate="{mark.x}px 0" style:width="{mark.w}px"></i>{/if}
</div>

<style>
  .tabs { position: relative; display: flex; gap: 24px; border-bottom: 1px solid var(--line); }
  button { padding: 10px 0 11px; font-size: 14.5px; color: var(--soft); white-space: nowrap; transition: color .25s; }
  button:hover, button[aria-selected='true'] { color: var(--paper); }
  small { margin-left: 6px; font-size: 12px; color: var(--faint); }
  i { position: absolute; left: 0; bottom: -1px; height: 1.5px; background: var(--accent); box-shadow: 0 0 10px var(--accent); transition: translate .5s cubic-bezier(.3, 1.2, .4, 1), width .5s cubic-bezier(.3, 1.2, .4, 1); }
</style>
