<script lang="ts">
  import { fade, slide } from 'svelte/transition'
  import { flip } from 'svelte/animate'
  import HoldButton from '../parts/HoldButton.svelte'
  import Icon from '../parts/Icon.svelte'
  import { clamp, count, day, files, left, num, size, trail } from '../lib/format'
  import { app } from '../lib/state.svelte'
  import { sound } from '../lib/sound'

  const list = $derived([...app.batches].sort((a, b) => a.expires.localeCompare(b.expires)))
  const held = $derived(list.reduce((s, b) => s + b.bytes, 0))
  let open = $state<string | null>(null), busy = $state<string | null>(null)

  let now = $state(Date.now())
  $effect(() => { const t = setInterval(() => { now = Date.now() }, 30000); return () => clearInterval(t) })
  const remains = (b: { at: string; expires: string }) => clamp((+new Date(b.expires) - now) / (+new Date(b.expires) - +new Date(b.at)))

  async function act(id: string, work: () => Promise<unknown>) { busy = id; try { await work() } finally { busy = null } }
  async function everything() { for (const b of [...list]) await act(b.id, () => app.purge(b)) }
</script>

<section class="panel" in:fade={{ duration: 500, delay: 260 }}>
  <div class="top">
    <h1>{list.length ? 'Ещё можно передумать.' : 'Карантин пуст.'}</h1>
    <p>{list.length
      ? `Чёрные дыры понемногу испаряются. Эта возвращает съеденное, пока не вышел срок: ${size(held)} лежат нетронутыми на своих дисках, место освободится после распада.`
      : 'Сюда на неделю попадает всё, в чём улики есть, а полной уверенности нет. Вернуть можно одним нажатием, байт в байт.'}</p>
  </div>
  <div class="scroll fade">
    <ul>
      {#each list as b, i (b.id)}
        <li class={['rise', { busy: busy === b.id }]} style:--i={i} animate:flip={{ duration: 420 }} out:slide={{ duration: 300 }}>
          <button class="title" aria-expanded={open === b.id} onclick={() => { open = open === b.id ? null : b.id; sound.tick() }}>
            <span>{b.title}</span>
            <small class="mono">{day(b.at)}, {files(b.files)}{#if b.count > 1}, {count(b.count, 'место', 'места', 'мест')}{/if}</small>
          </button>
          <b>{size(b.bytes)}</b>
          <div class="decay" title="До распада"><i style:scale="{remains(b)} 1"></i></div>
          <span class="mono term">распад через {left(b.expires)}</span>
          <div class="acts">
            <button class="act" disabled={!!busy} onclick={() => act(b.id, () => app.restore(b))}><Icon name="undo" size={17} />Вернуть</button>
            <HoldButton text="Распылить" danger disabled={!!busy} done={() => act(b.id, () => app.purge(b))} />
          </div>
          {#if open === b.id}
            <ul class="items mono" transition:slide={{ duration: 260 }}>
              {#each b.items as p (p)}<li title={p}>{trail(p, 64)}</li>{/each}
              {#if b.items.length < b.count}<li>и ещё {num(b.count - b.items.length)}</li>{/if}
            </ul>
          {/if}
        </li>
      {/each}
    </ul>
  </div>
  {#if list.length > 1}
    <div class="foot"><HoldButton wide danger seconds={2} text="Держите, чтобы распылить всё: {size(held)}" disabled={!!busy} done={everything} /></div>
  {/if}
</section>

<style>
  .top { padding: 20px 0 14px; }
  h1 { font-size: clamp(30px, 2.7vw, 54px); font-weight: 230; line-height: 1.08; letter-spacing: -.03em; }
  .top p { margin-top: 14px; color: var(--soft); max-width: 56ch; }
  .scroll { margin: 0 calc(var(--edge) * -1 + 10px) 0 -8px; padding: 10px calc(var(--edge) - 16px) 30px 8px; }
  .scroll > ul > li { display: grid; grid-template-columns: 1fr auto; gap: 2px 18px; padding: 16px 0 18px; transition: opacity .4s; }
  .scroll > ul > li + li { border-top: 1px solid var(--line); }
  .busy { opacity: .4; }
  .title { min-width: 0; }
  .title span { display: block; font-size: 15.5px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .title small { color: var(--faint); font-size: 11.5px; }
  .title:hover span { color: var(--accent); }
  b { font-size: 21px; font-weight: 300; letter-spacing: -.025em; white-space: nowrap; text-align: right; }
  .decay { align-self: center; height: 2px; border-radius: 2px; background: rgb(244 239 230 / .14); margin-top: 8px; }
  .decay i { display: block; height: 100%; border-radius: 2px; background: linear-gradient(to right, var(--danger), var(--accent) 60%); transform-origin: left; }
  .term { color: var(--soft); font-size: 11.5px; margin-top: 8px; }
  .acts { grid-column: 1 / -1; display: flex; align-items: center; gap: 22px; margin-top: 8px; }
  .acts > :global(:last-child) { margin-left: auto; min-height: 34px; font-size: 13px; }
  .act { display: inline-flex; align-items: center; gap: 8px; min-height: 36px; font-size: 14px; }
  .act:hover:not(:disabled) { color: var(--accent); }
  .act :global(svg) { color: var(--accent); }
  .items { grid-column: 1 / -1; color: var(--soft); font-size: 11.5px; padding-top: 8px; user-select: text; }
  .items li { padding: 2px 0; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .foot { padding: 14px 0 26px; }
</style>
