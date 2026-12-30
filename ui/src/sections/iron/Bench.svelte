<script lang="ts">
  import { ago, clamp, clock, count, num } from '../../lib/format'
  import { app } from '../../lib/state.svelte'
  import Digits from '../../parts/Digits.svelte'

  const now = $derived(app.bench[0]), was = $derived(app.bench[1])
  /** Логарифм: между кэшем и жёстким диском семь порядков, на прямой шкале видно было бы только диск. */
  const log = (x: number, from: number, to: number) => clamp(Math.log(x / from) / Math.log(to / from), 0.015)
  const steps = $derived(now ? [
    { name: 'Кэш L1', v: now.memory.l1, w: was?.memory.l1 }, { name: 'Кэш L2', v: now.memory.l2, w: was?.memory.l2 }, { name: 'Кэш L3', v: now.memory.l3, w: was?.memory.l3 }, { name: 'Память', v: now.memory.ram, w: was?.memory.ram },
  ] : [])
  const us = (x: number) => x >= 1000 ? `${num(x / 1000, 1)} мс` : `${num(x)} мкс`
  const speed = (x: number) => x >= 1000 ? `${num(x / 1000, 1)} ГБ/с` : `${num(x)} МБ/с`
  const insight = $derived.by(() => {
    if (!now?.disks.length) return ''
    const by = [...now.disks].sort((a, b) => a.random - b.random), [fast, slow] = [by[0], by[by.length - 1]]
    const ratio = slow.random / fast.random
    return ratio > 3 ? `Задержка при чтении случайного блока 4 КБ на диске ${fast.letter} примерно в ${count(Math.round(ratio), 'раз', 'раза', 'раз')} меньше, чем на диске ${slow.letter}.` : ''
  })
  const dip = $derived(now && now.cpu.dip < now.cpu.mhz * 0.97)
</script>

<div class="go">
  {#if app.job === 'bench'}
    <div class="run"><p>{app.benchStep?.stage}</p><i><u style:scale="{app.benchStep?.fraction ?? 0} 1"></u></i></div>
    <button class="link" onclick={() => app.stop()}>Остановить</button>
  {:else}
    <button class="pill" disabled={!!app.job || !!app.quasar.game} onclick={() => app.measure()}>{now ? 'Измерить снова' : 'Измерить'}</button>
    <p class="mono">{app.quasar.game ? 'Перед замером закройте игру' : now ? `${ago(now.at)} в ${clock(now.at)}${now.quasar ? ', с квазаром' : ''}` : 'Около 30 секунд. Полная нагрузка на процессор, диски только читаются.'}</p>
  {/if}
</div>

{#if now}
  <section class="rise" style:--i={1}>
    <h2>Сколько процессор ждёт данных</h2>
    <ul>
      {#each steps as s (s.name)}
        <li><span>{s.name}</span><div>{#if s.w}<s style:left="{log(s.w, 0.5, 100) * 100}%"></s>{/if}<i style:scale="{log(s.v, 0.5, 100)} 1"></i></div><b><Digits value={num(s.v, s.v < 10 ? 1 : 0)} /> нс</b></li>
      {/each}
    </ul>
    <p>Читать подряд память успевает {num(now.memory.bandwidth)} ГБ в секунду.</p>
  </section>

  <section class="rise" style:--i={3}>
    <h2>Диски</h2>
    <ul class="disks">
      {#each now.disks as d (d.letter)}
        <li><span>{d.letter}:</span><div><i style:scale="{log(d.sequential, 20, 9000)} 1"></i></div><b>{speed(d.sequential)}</b><small class="mono">отклик {us(d.random)}</small></li>
      {/each}
    </ul>
    {#if !now.disks.length}<p>Нет замеров дисков.</p>{:else if insight}<p>{insight}</p>{/if}
  </section>

  <section class="rise" style:--i={5}>
    <h2>Процессор под полной нагрузкой</h2>
    <p>В среднем <strong>{num(now.cpu.mhz)} МГц</strong>{dip ? `, минимум ${num(now.cpu.dip)} МГц. Причину снижения по этому замеру определить нельзя.` : ', без заметных просадок.'} Скорость во всех потоках относительно одного: {num(now.cpu.multi / now.cpu.single, 1)}×.</p>
  </section>
  {#if was}<p class="legend mono">засечка на шкале: прошлый замер, {ago(was.at)}</p>{/if}
{/if}

<style>
  .go { display: flex; align-items: center; gap: 20px; padding: 16px 0 4px; min-height: 60px; }
  .go > p { color: var(--faint); }
  .run { flex: 1; }
  .run p { font-size: 14.5px; margin-bottom: 8px; }
  .run i { display: block; height: 2px; border-radius: 2px; background: rgb(244 239 230 / .16); }
  .run u { display: block; height: 100%; border-radius: 2px; background: var(--accent); box-shadow: 0 0 12px var(--accent); transform-origin: left; transition: scale .4s var(--ease); }
  section { padding-top: 24px; }
  h2 { font-size: 17px; margin-bottom: 8px; }
  li { display: grid; grid-template-columns: 74px 1fr 84px; align-items: center; gap: 14px; min-height: 34px; font-size: 14px; }
  li span { color: var(--soft); }
  li div { position: relative; height: 3px; border-radius: 3px; background: rgb(244 239 230 / .13); }
  li i { position: absolute; inset: 0; border-radius: 3px; background: linear-gradient(to right, var(--paper), var(--accent)); transform-origin: left; transition: scale .9s var(--ease); }
  li s { position: absolute; top: -5px; width: 1.5px; height: 13px; background: var(--soft); }
  li b { font-weight: 400; text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
  .disks li { grid-template-columns: 24px 1fr 84px 130px; }
  .disks small { text-align: right; color: var(--faint); }
  section > p { margin-top: 8px; font-size: 14px; color: var(--soft); max-width: 60ch; }
  strong { font-weight: 450; color: var(--paper); }
  .legend { margin-top: 20px; color: var(--faint); font-size: 11.5px; }
</style>
