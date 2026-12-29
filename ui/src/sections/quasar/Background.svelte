<script lang="ts">
  import { onMount } from 'svelte'
  import { count, size } from '../../lib/format'
  import { sound } from '../../lib/sound'
  import { app } from '../../lib/state.svelte'
  import type { Fate, Program } from '../../lib/types'

  onMount(() => { void app.lookAround() })

  // Этих утилита не тронет, даже если попросить.
  const SEALED = ['это я', 'сама игра', 'сеть не трогаю', 'нужно системе', 'служба', 'запускает игры']
  const sealed = (p: Program) => p.fate === 'leave' && !p.chosen && SEALED.includes(p.reason)
  const list = $derived((app.programs ?? []).filter(p => !sealed(p))), safe = $derived((app.programs ?? []).filter(sealed))
  const frozen = $derived(list.filter(p => p.fate === 'freeze')), confined = $derived(list.filter(p => p.fate === 'confine'))
  const FATES: { id: Fate; name: string; path: string }[] = [
    { id: 'leave', name: 'Не трогать', path: 'M10 4.5a5.5 5.5 0 1 0 0 11 5.5 5.5 0 0 0 0-11z' },
    { id: 'confine', name: 'Прижать к одному ядру', path: 'M3 10h5M5.8 7.4L8.4 10l-2.6 2.6M17 10h-5M14.2 7.4L11.6 10l2.6 2.6' },
    { id: 'freeze', name: 'Заморозить', path: 'M10 3v14M3.9 6.5l12.2 7M16.1 6.5l-12.2 7M8.2 4.6L10 6.3l1.8-1.7M8.2 15.4l1.8-1.7 1.8 1.7' },
  ]
  // Одинаковые названия у разных программ: люди читают их один раз.
  const calm = $derived([...new Set(safe.map(p => p.title))])
</script>

{#if app.programs}
  <p class="lead">Если зажечь прямо сейчас, {frozen.length ? `заморожу ${count(frozen.length, 'программу', 'программы', 'программ')} и верну ${size(frozen.reduce((s, p) => s + p.bytes, 0))} памяти, ещё ` : ''}{count(confined.length, 'программу', 'программы', 'программ')} прижму к одному ядру.</p>
  <ul>
    {#each list as p, i (p.name)}
      <li class="rise" style:--i={Math.min(i, 12)}>
        <div>
          <h3>{p.title}{#if p.count > 1}<small>{count(p.count, 'процесс', 'процесса', 'процессов')}</small>{/if}</h3>
          <p>{p.reason}{#if p.chosen}, <button class="link" onclick={() => app.decide(p, null)}>решай сам</button>{/if}</p>
        </div>
        <span class="mono">{size(p.bytes)}</span>
        <div class="fates" role="radiogroup" aria-label="Что делать с {p.title}">
          {#each FATES as f (f.id)}
            <button role="radio" aria-checked={p.fate === f.id} aria-label={f.name} title={f.name} class={f.id} onclick={() => { if (p.fate !== f.id) { sound.tap(f.id !== 'leave'); void app.decide(p, f.id) } }}>
              <svg viewBox="0 0 20 20" aria-hidden="true"><path d={f.path} /></svg>
            </button>
          {/each}
        </div>
      </li>
    {/each}
  </ul>
  {#if safe.length}
    <h3 class="cap">Не трону, даже если попросите</h3>
    <p class="safe">{calm.join(', ')}. Это система, сеть и VPN, лаунчеры и я сам.</p>
  {/if}
{:else}<p class="lead">Смотрю, кто чем занят…</p>{/if}

<style>
  .lead { padding: 14px 0 8px; color: var(--soft); max-width: 56ch; }
  li { display: grid; grid-template-columns: 1fr auto auto; gap: 16px; align-items: center; min-height: 58px; }
  li > div:first-child { min-width: 0; }
  h3 { font-size: 15px; line-height: 1.4; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  h3 small { margin-left: 10px; font-size: 12.5px; color: var(--faint); }
  li p { font-size: 13px; color: var(--faint); }
  .mono { color: var(--soft); white-space: nowrap; }
  .fates { display: flex; padding: 3px; border-radius: 20px; box-shadow: inset 0 0 0 1px var(--line); }
  .fates button { width: 34px; height: 32px; display: grid; place-items: center; border-radius: 16px; color: rgb(244 239 230 / .42); transition: color .2s, background .25s, box-shadow .25s; }
  .fates button:hover { color: var(--paper); }
  .fates [aria-checked='true'] { color: var(--paper); background: rgb(244 239 230 / .13); }
  .fates .confine[aria-checked='true'] { color: var(--ember); background: rgb(255 154 60 / .16); }
  .fates .freeze[aria-checked='true'] { color: var(--quasar); background: rgb(142 197 255 / .18); box-shadow: 0 0 16px rgb(142 197 255 / .25); }
  svg { width: 19px; height: 19px; fill: none; stroke: currentColor; stroke-width: 1.4; stroke-linecap: round; stroke-linejoin: round; }
  .cap { margin-top: 26px; }
  .safe { font-size: 13.5px; color: var(--faint); margin-top: 6px; max-width: 64ch; }
</style>
