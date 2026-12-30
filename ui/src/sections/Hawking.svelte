<script lang="ts">
  import { fade, slide } from 'svelte/transition'
  import { flip } from 'svelte/animate'
  import HoldButton from '../parts/HoldButton.svelte'
  import Icon from '../parts/Icon.svelte'
  import Paths from '../parts/Paths.svelte'
  import { count, day, files, size } from '../lib/format'
  import { app } from '../lib/state.svelte'
  import { sound } from '../lib/sound'

  const list = $derived([...app.batches].sort((a, b) => b.at.localeCompare(a.at)))
  let open = $state<string | null>(null), busy = $state<string | null>(null)
  const blocked = $derived(!!busy || !!app.job || app.preview || !app.visible || app.section !== 'hawking')
  const noPurge = $derived(blocked || !!app.quasar.game || app.quarantineIncomplete)
  async function act(id: string, work: () => Promise<unknown>) {
    if (blocked) return
    busy = id
    try { return await work() } finally { busy = null }
  }
  async function everything() {
    if (app.interrupted || app.quarantineIncomplete) return
    const confirmed = list
    const left = new Map(confirmed.map(b => [b.id, b.revision]))
    for (const b of confirmed) {
      if (noPurge || app.interrupted) return
      if (app.batches.length !== left.size || app.batches.some(x => !x.revision || left.get(x.id) !== x.revision)) {
        app.say('Карантин изменился. Проверьте оставшиеся файлы перед удалением.', true)
        return
      }
      if (!await act(b.id, () => app.purge(b))) break
      left.delete(b.id)
    }
  }
</script>

<section class="panel" in:fade={{ duration: 500, delay: 260 }}>
  <div class="top">
    <h1>{app.quarantineIncomplete ? 'Опись неполна.' : list.length ? 'Ещё можно передумать.' : 'Карантин пуст.'}</h1>
    {#if app.quarantineIncomplete}
      <p class="warning" role="alert">Часть описей недоступна или копии расходятся. Сохраните все копии журнала. {app.preview ? 'В режиме просмотра возврат и удаление недоступны.' : 'Очистка приостановлена, доступные файлы можно вернуть.'}</p>
    {:else if list.length && app.preview}
      <p>Режим просмотра. Нажмите на название, чтобы увидеть исходные пути. Возврат и удаление недоступны.</p>
    {:else if list.length && app.quasar.game}
      <p>Перед удалением закройте игру. Файлы можно вернуть и сейчас.</p>
    {:else if list.length}
      <p>Файлы остаются на своих дисках до вашего решения. Верните их или удерживайте кнопку удаления, чтобы освободить место.</p>
    {:else}
      <p>Здесь будут храниться файлы, которые вы решите отложить при очистке. Срока хранения нет. Место освободится после удаления из карантина.</p>
    {/if}
  </div>
  <div class="scroll fade">
    <ul>
      {#each list as b, i (b.id)}
        <li class={['rise', { busy: busy === b.id }]} style:--i={i} animate:flip={{ duration: app.calm ? 0 : 420 }} out:slide={{ duration: app.calm ? 0 : 300 }}>
          <button class="title" aria-expanded={open === b.id} onclick={() => { open = open === b.id ? null : b.id; sound.tick() }}>
            <span>{b.title}</span>
            <small class="mono">{day(b.at)}, {b.pending || b.partial ? 'в описи: ' : ''}{files(b.files)}{#if b.count > 1}, {count(b.count, 'место', 'места', 'мест')}{/if}</small>
          </button>
          <b>{b.pending || b.partial ? 'до ' : ''}{size(b.bytes)}</b>
          {#if b.pending}<p class="warning">Перенос прерван. Верните то, что успело попасть в карантин.</p>
          {:else if b.partial}<p class="warning">Удаление прервано. Можно вернуть только уцелевшие файлы.</p>{/if}
          <div class="acts">
            <button class="act" aria-label="{b.partial ? 'Вернуть остаток' : 'Вернуть'}: {b.title}" disabled={blocked || !b.revision} onclick={() => act(b.id, () => app.restore(b))}><Icon name="undo" size={17} />{b.partial ? 'Вернуть остаток' : 'Вернуть'}</button>
            {#if !b.pending}<HoldButton text="Удалить навсегда" label="Удалить навсегда: {b.title}" target={app.batches} danger disabled={noPurge || !b.revision} done={() => act(b.id, () => app.purge(b))} />{/if}
          </div>
          {#if open === b.id}
            <div class="items" transition:slide={{ duration: app.calm ? 0 : 260 }}>
              {#key b.revision}<Paths source={b} />{/key}
            </div>
          {/if}
        </li>
      {/each}
    </ul>
  </div>
  {#if list.length > 1 && !app.preview && !app.interrupted && !app.quarantineIncomplete}
    <div class="foot"><HoldButton wide danger seconds={2} target={app.batches} text="Держите, чтобы удалить всё навсегда: {size(app.held)}" disabled={noPurge} done={everything} /></div>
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
  p.warning { grid-column: 1 / -1; color: var(--ember); font-size: 14px; margin-top: 8px; }
  .acts { grid-column: 1 / -1; display: flex; align-items: center; gap: 22px; margin-top: 8px; }
  .acts > :global(.danger) { margin-left: auto; min-height: 34px; font-size: 13px; }
  .act { display: inline-flex; align-items: center; gap: 8px; min-height: 36px; font-size: 14px; }
  .act:hover:not(:disabled) { color: var(--accent); }
  .act:disabled { opacity: .4; }
  .act :global(svg) { color: var(--accent); }
  .items { grid-column: 1 / -1; min-width: 0; }
  .foot { padding: 14px 0 26px; }
</style>
