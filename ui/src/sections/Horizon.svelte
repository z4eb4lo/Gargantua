<script lang="ts">
  import Spark from '../parts/Spark.svelte'
  import Icon from '../parts/Icon.svelte'
  import { day, knownBytes, num, size, split } from '../lib/format'
  import { app } from '../lib/state.svelte'
  import type { Section } from '../lib/types'

  const measured = $derived(app.drives.filter(d => knownBytes(d.total, d.free)))
  const tight = $derived(measured.filter(d => d.free / d.total < 0.05).sort((a, b) => a.free / a.total - b.free / b.total)[0])
  const now = $derived(app.selection.filter(f => f.method !== 'quarantine').reduce((s, f) => s + f.gain, 0))
  const later = $derived(app.gain - now)

  // Подсказка на главной соответствует действию в центре экрана.
  const word = $derived.by((): { head: string; text: string } => {
    if (app.settingsError) return { head: 'Проверьте настройки.', text: app.settingsError }
    if (app.job === 'scan') return { head: 'Идёт поиск.', text: 'Нажмите на чёрную дыру, чтобы увидеть ход поиска по дискам или остановить его.' }
    if (app.job === 'devour') return { head: 'Идёт очистка.', text: `Обработано ${size(app.eaten)}. В «Аккреции» можно остановить оставшиеся действия.` }
    if (app.burning) return { head: app.quasar.game ? `Квазар для ${app.quasar.game.name}.` : 'Квазар горит.', text: app.quasar.byHand
      ? 'Вы включили игровой профиль вручную. Погасите квазар, чтобы вернуть настройки железа.'
      : 'Профиль действует до выхода из игры. В «Квазаре» видно, какие настройки железа изменились.' }
    if (app.quarantineIncomplete) return { head: 'Проверьте карантин.', text: 'Часть описей недоступна. Подробности в разделе «Излучение».' }
    if (app.meal) return { head: 'Итог очистки.', text: 'В «Аккреции» можно проверить, что удалось обработать и какие файлы остались на месте.' }
    if (app.scan && app.gain) return { head: `Выбрано ${size(app.gain)}.`, text: [
      now ? `Сразу можно освободить около ${size(now)}.` : '',
      later ? `В карантин уйдёт ${size(later)}. Эти файлы займут место до удаления вручную.` : 'Проверьте список в «Аккреции» перед очисткой.',
    ].filter(Boolean).join(' ') }
    if (app.scan?.findings.length) return { head: 'Поиск завершён.', text: 'Ничего не выбрано. Посмотрите находки и советы в «Аккреции».' }
    if (app.quasar.game) return { head: 'Игра запущена.', text: 'Поиск и очистка станут доступны после выхода из игры.' }
    if (app.measuring) return { head: 'Идёт замер.', text: app.job === 'tune' ? 'Проверяю видеокарту. Прервать калибровку можно в «Квазар → Разгон».' : 'Сцена на паузе. Результат появится в разделе «Железо».' }
    if (app.job) return { head: 'Завершаю операцию.', text: 'Сразу после этого можно будет запустить поиск.' }
    if (app.scan) return { head: 'Чисто.', text: `По итогам поиска за ${day(app.scan.at)} в списке ничего не осталось.` }
    if (tight) return { head: `Диск ${tight.letter} задыхается.`, text: `Свободно ${size(tight.free)} из ${size(tight.total)}. Нажмите на дыру: она прочитает диски напрямую и найдёт, чем их разгрузить.` }
    if (!measured.length) return { head: 'Нет данных о дисках.', text: 'Не удалось определить свободное место. Проверьте доступность томов в Windows.' }
    if (measured.length < app.drives.length) return { head: 'Данные не по всем дискам.', text: 'Прочерк означает, что свободное место на этом томе определить не удалось.' }
    return { head: 'Всё спокойно.', text: 'Нажмите на дыру, чтобы найти мусор.' }
  })

  interface Line { title: string; value: string; go: Section; tone: 'bad' | 'warn' | 'good' | 'plain' }
  const lines = $derived.by((): Line[] => {
    const list: Line[] = []
    const genshin = app.games.find(g => g.id === 'genshin'), auto = app.settings.quasar.auto.includes('genshin')
    for (const c of app.machine?.checks ?? []) if ((c.grade === 'bad' || c.grade === 'warn') && c.goto !== 'accretion' && list.length < 2) list.push({ title: c.title, value: c.value, go: 'iron', tone: c.grade })
    if (genshin) list.push({ title: 'Квазар для Genshin', value: app.settingsError ? 'недоступен' : auto ? (app.autostart ? 'зажжётся сам' : 'сам, пока я в трее') : 'только вручную', go: 'quasar', tone: auto ? 'good' : 'plain' })
    const last = app.sessions[0]
    if (last) list.push({ title: 'Последний полёт', value: `${num(last.summary.fps)} FPS, 1 % ${num(last.summary.low1)}`, go: 'blackbox', tone: 'plain' })
    if (app.batches.length || app.quarantineIncomplete) list.push({ title: 'Карантин', value: app.quarantineIncomplete ? 'опись неполна' : app.interrupted ? 'проверьте остаток' : size(app.held), go: 'hawking', tone: app.interrupted || app.quarantineIncomplete ? 'warn' : 'plain' })
    return list
  })
  const gpu = $derived(app.pulse?.gpu), cpu = $derived(app.pulse?.cpu), memory = $derived(app.pulse?.memory)
  const readings = $derived(gpu && [
    gpu.temperature > 0 && `${num(gpu.temperature)} °C`,
    gpu.watts > 0 && `${num(gpu.watts)} Вт`,
  ].filter(Boolean).join(', '))
</script>

<section>
  <div class="word">
    <h1 class="rise" style:--i={0}>{word.head}</h1>
    <p class="rise" style:--i={2} role={app.settingsError ? 'alert' : undefined}>{word.text}</p>
  </div>

  <ul class="lines">
    {#each lines as l, i (l.title)}
      <li class="rise" style:--i={2 + i}><button onclick={() => app.go(l.go)}><i class={l.tone}></i><span>{l.title}</span><em class="mono">{l.value}</em><Icon name="arrow" size={18} /></button></li>
    {/each}
  </ul>

  <div class="gauges rise" style:--i={5}>
    {#if gpu}
      <button class="gauge" onclick={() => app.go('iron')}>
        <span class="name">Видеокарта</span>
        <span class="big">{#if gpu.load == null}<span title="Загрузка недоступна">—</span>{:else}{num(gpu.load)}<small>%</small>{/if}</span>
        <span class="mono">{readings || 'нет данных'}</span>
        <span class="spark"><Spark values={app.past.gpu} max={100} /></span>
      </button>
    {/if}
    {#if cpu}
      <button class="gauge" onclick={() => app.go('iron')}>
        <span class="name">Процессор</span>
        <span class="big">{#if cpu.load == null}<span title="Загрузка недоступна">—</span>{:else}{num(cpu.load)}<small>%</small>{/if}</span>
        <span class="mono">{cpu.mhz > 0 ? `${num(cpu.mhz / 1000, 2)} ГГц` : 'нет частоты'}</span>
        <span class="spark"><Spark values={app.past.cpu} max={100} /></span>
      </button>
    {/if}
    {#if memory}
      <button class="gauge" onclick={() => app.go('iron')}>
        <span class="name">Память</span>
        {#if knownBytes(memory.total, memory.available)}
          <span class="big">{num((memory.total - memory.available) / 1024 ** 3, 1)}<small>ГБ</small></span>
          <span class="mono">из {num(memory.total / 1024 ** 3)} ГБ</span>
        {:else}
          <span class="big">—</span><span class="mono">нет данных</span>
        {/if}
        <span class="spark"><Spark values={app.past.ram} max={1} /></span>
      </button>
    {/if}
    {#each app.drives as d (d.letter)}
      {const free = $derived(knownBytes(d.total, d.free) ? split(d.free) : null)}
      <button class={['gauge', 'disk', { tight: free && d.free / d.total < 0.05 }]} onclick={() => app.go('accretion')}>
        <span class="name">Диск {d.letter}</span>
        {#if free}
          <span class="big">{free.n}<small>{free.unit}</small></span>
          <span class="mono">свободно из {size(d.total)}</span>
          <span class="fill"><i style:scale="{1 - d.free / d.total} 1"></i></span>
        {:else}
          <span class="big">—</span><span class="mono">нет данных</span>
        {/if}
      </button>
    {/each}
  </div>
</section>

<style>
  section { position: absolute; inset: 0; pointer-events: none; }
  section::after { content: ''; position: absolute; inset: auto 0 0; height: 46%; z-index: -1; background: linear-gradient(to top, rgb(5 5 6 / .86), rgb(5 5 6 / .52) 38%, transparent); }
  button { pointer-events: auto; }
  .word { position: absolute; left: var(--edge); bottom: 172px; width: min(37vw, 620px); }
  h1 { font-size: clamp(32px, 3.05vw, 62px); font-weight: 230; line-height: 1.06; letter-spacing: -.032em; }
  .word p { margin-top: 18px; max-width: 46ch; color: var(--soft); font-size: clamp(14.5px, .95vw, 17px); }

  .lines { position: absolute; right: var(--edge); bottom: 172px; width: clamp(372px, 31vw, 500px); }
  .lines button { display: grid; grid-template-columns: 8px auto minmax(0, 1fr) 18px; gap: 14px; align-items: center; width: 100%; min-height: 46px; border-top: 1px solid var(--line); transition: background .3s; }
  .lines li:last-child button { border-bottom: 1px solid var(--line); }
  .lines span { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .lines em { font-style: normal; color: var(--soft); text-align: right; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .lines i { width: 6px; height: 6px; border-radius: 50%; background: var(--faint); justify-self: center; }
  .lines .bad { background: var(--danger); box-shadow: 0 0 10px var(--danger); }
  .lines .warn { background: var(--ember); }
  .lines .good { background: #8fe0a8; }
  .lines :global(svg) { color: var(--faint); translate: -6px 0; opacity: 0; transition: .3s var(--ease); }
  .lines button:hover :global(svg) { opacity: 1; translate: 0 0; color: var(--accent); }
  .lines button:hover em { color: var(--paper); }

  .gauges { position: absolute; left: var(--edge); right: var(--edge); bottom: 30px; display: grid; grid-auto-flow: column; grid-auto-columns: 1fr; gap: clamp(18px, 2.2vw, 44px); }
  .gauge { position: relative; display: grid; grid-template-columns: auto 1fr; align-items: baseline; column-gap: 12px; padding: 10px 0 0; min-width: 0; }
  .name { grid-column: 1 / -1; font-size: 13px; color: var(--soft); }
  .big { font-size: clamp(24px, 1.9vw, 34px); font-weight: 300; letter-spacing: -.03em; line-height: 1.3; font-variant-numeric: tabular-nums; white-space: nowrap; }
  .big small { font-size: 14px; margin-left: 5px; color: var(--soft); letter-spacing: 0; font-weight: 400; }
  .gauge .mono { color: var(--faint); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; font-size: 12px; justify-self: end; }
  .spark { grid-column: 1 / -1; height: 30px; margin-top: 4px; }
  .fill { grid-column: 1 / -1; height: 30px; margin-top: 4px; position: relative; }
  .fill::before { content: ''; position: absolute; inset: 14px 0 auto; height: 2px; background: rgb(244 239 230 / .16); border-radius: 2px; }
  .fill i { position: absolute; inset: 14px 0 auto; height: 2px; background: var(--paper); transform-origin: left; border-radius: 2px; transition: scale 1.4s var(--ease); }
  .tight .fill i { background: var(--danger); box-shadow: 0 0 12px var(--danger); }
  .tight .big { color: var(--danger); }
  .gauge:hover .name { color: var(--paper); }
  @media (max-width: 1400px) { .disk .mono { display: none; } }
  @media (max-height: 800px) { .word, .lines { bottom: 142px; } .gauges { bottom: 18px; } .word p { margin-top: 10px; } .lines button { min-height: 40px; } }
</style>
