<script lang="ts">
  import { onMount } from 'svelte'
  import { count, num, size } from '../../lib/format'
  import { app } from '../../lib/state.svelte'

  let busy = $state(false), byMemory = $state(false)
  const rows = $derived(byMemory ? [...app.programs ?? []].sort((a, b) => b.bytes - a.bytes) : app.programs ?? [])
  const peak = $derived((byMemory ? rows[0]?.bytes : rows[0]?.cpu) || 1)
  async function measure() {
    busy = true
    try { await app.lookAround() } finally { busy = false }
  }
  onMount(() => { void measure() })
</script>

<p class="lead">Снимок нагрузки без игры и самой Гаргантюа. Квазар оставляет все программы и службы в покое.</p>
<div class="summary">
  <span role="status" aria-atomic="true">{busy ? 'Измеряю нагрузку…' : `${count(rows.length, 'программа', 'программы', 'программ')} · ${size(rows.reduce((s, p) => s + p.bytes, 0))}`}</span>
  <button class="link" disabled={busy} onclick={measure}>Обновить</button>
</div>
{#if rows.length}
  <div class="heads">
    <span>Программа</span>
    <button aria-pressed={!byMemory} onclick={() => byMemory = false}>ЦП {byMemory ? '' : '↓'}</button>
    <button aria-pressed={byMemory} onclick={() => byMemory = true}>Память {byMemory ? '↓' : ''}</button>
  </div>
  <ul aria-busy={busy}>
    {#each rows as p, i (p.name)}
      <li class="rise" style:--i={Math.min(i, 8)}>
        <div>
          <h3 title={p.name}>{p.name}{#if p.count > 1}<small>×{p.count}</small>{/if}</h3>
          <i aria-hidden="true" style:scale="{(byMemory ? p.bytes : p.cpu) / peak} 1"></i>
        </div>
        <span class="mono">{num(p.cpu, 1)} %</span>
        <span class="mono">{size(p.bytes)}</span>
      </li>
    {/each}
  </ul>
  <p class="note">ЦП — доля всех логических процессоров за время замера. Память — выделенная программе, включая выгруженную на диск. Шкала показывает долю от лидера. Скрыты программы до 20 МБ без заметной нагрузки.</p>
{/if}

<style>
  .lead { padding: 14px 0; color: var(--soft); max-width: 56ch; }
  .summary { display: flex; justify-content: space-between; align-items: center; gap: 12px; }
  button { min-height: 40px; }
  li, .heads { display: grid; grid-template-columns: minmax(0, 1fr) 76px 96px; gap: 14px; align-items: center; text-align: right; }
  .heads { margin-top: 6px; color: var(--soft); font-size: 13px; border-bottom: 1px solid var(--line); }
  .heads span, li div { text-align: left; }
  .heads button { text-align: right; }
  button:hover, button[aria-pressed='true'] { color: var(--accent); }
  li { min-height: 50px; }
  h3 { font-size: 15px; line-height: 1.4; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  small { margin-left: 10px; font-size: 13px; color: var(--soft); }
  i { display: block; height: 2px; margin-top: 6px; background: linear-gradient(90deg, var(--accent), transparent); transform-origin: left; transition: scale .3s; }
  .mono { color: var(--soft); white-space: nowrap; }
  .note { margin-top: 14px; color: var(--soft); font-size: 13px; }
</style>
