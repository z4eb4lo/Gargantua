<script lang="ts">
  import { fade } from 'svelte/transition'
  import Slider from '../../parts/Slider.svelte'
  import HoldButton from '../../parts/HoldButton.svelte'
  import { clamp, num, span } from '../../lib/format'
  import { app } from '../../lib/state.svelte'
  import type { TuneStep } from '../../lib/types'

  const q = $derived(app.settings.quasar)
  const power = $derived(app.gpuPower)
  const steps = $derived(app.tuneSteps.length ? app.tuneSteps : app.tuned?.steps ?? [])
  // На каждую частоту приходят два события. Первое, с ok=null, ещё не содержит замера.
  const last = $derived(steps.at(-1))
  const baseline = $derived(steps.filter(s => s.phase === 'baseline' && s.ok))
  const readings = $derived.by(() => {
    if (!last || last.ok === null || !last.trial) return ''
    const t = last.trial
    return [t.temperature > 0 && `${num(t.temperature)} °C`, t.watts > 0 && `${num(t.watts)} Вт`, t.mhz > 0 && `${num(t.mhz)} МГц`].filter(Boolean).join(', ')
  })
  const blocked = $derived(app.preview || app.job === 'tune' || !power)
  const mhz = (v: number) => v ? `+${num(v)} МГц` : 'заводская'
  const gain = (v: number) => `${v > 0 ? '+' : ''}${num(v * 100, 1)} %`
  const PHASES = { baseline: 'Замер без разгона', core: 'Поднимаю ядро', memory: 'Поднимаю память', proof: 'Долгая проверка', done: 'Готово' }

  // Два графика: насколько ускорились вычисления и память с каждым шагом прибавки.
  interface Dot { x: number; y: number; ok: boolean; at: number; won: number }
  const W = 260, H = 104
  function dots(phase: 'core' | 'memory'): Dot[] {
    const metric = phase === 'core' ? 'compute' : 'bandwidth'
    const base = Math.max(0, ...baseline.map(s => s.trial?.[metric] ?? 0))
    if (!base) return []
    const list = steps.filter((s): s is TuneStep & { trial: NonNullable<TuneStep['trial']> } => s.phase === phase && s.ok !== null && !!s.trial)
    const at = (s: TuneStep) => phase === 'core' ? s.core : s.memory
    const won = (s: (typeof list)[number]) => s.trial[metric] / base - 1
    const right = Math.max(phase === 'core' ? 240 : 1800, ...list.map(at)), top = Math.max(0.06, ...list.map(won))
    return [{ x: 0, y: H, ok: true, at: 0, won: 0 }, ...list.map(s => ({ x: at(s) / right * W, y: H - Math.max(0, won(s)) / top * (H - 12), ok: s.ok !== false, at: at(s), won: won(s) }))]
  }
  const charts = $derived([{ name: 'Ядро', list: dots('core') }, { name: 'Память', list: dots('memory') }])
</script>

{#if power}
  <div class="group">
    <Slider disabled={blocked || power.minWatts >= power.maxWatts} label="Лимит мощности карты в игре" value={clamp(q.gpuWatts || power.maxWatts, power.minWatts, power.maxWatts)} min={power.minWatts} max={power.maxWatts} home={power.defaultWatts} show={v => `${num(v)} Вт`} onset={v => app.change({ quasar: { gpuWatts: v === power.maxWatts ? 0 : v } })} />
    <p>Метка на шкале — заводские {num(power.defaultWatts)} Вт. Верхний предел карты — {num(power.maxWatts)} Вт.</p>
  </div>
{/if}

<div class="group">
  <h3>Калибровка частот</h3>
  <p>Отступаю на шаг от предела и проверяю выигрыш под нагрузкой 40 секунд. Затем повторяю замер без разгона. Даже удачный тест не гарантирует стабильности в игре.</p>
  {#if app.job === 'tune' || steps.length}
    <div class="charts" in:fade>
      {#each charts as c (c.name)}
        {const best = $derived(c.list.filter(d => d.ok).at(-1))}
        <figure>
          <svg viewBox="-4 -8 {W + 8} {H + 14}" aria-hidden="true">
            <path class="axis" d="M0 {H}H{W}" />
            {#if c.list.length > 1}<path class="curve" d="M{c.list.map(d => `${d.x.toFixed(1)} ${d.y.toFixed(1)}`).join('L')}" />{/if}
            {#each c.list.slice(1) as d (d.at)}<circle class={{ fail: !d.ok }} cx={d.x} cy={d.y} r="3.4" />{/each}
          </svg>
          <figcaption>{c.name}{#if best && best.at > 0}<span class="mono">{mhz(best.at)}: {gain(best.won)}</span>{/if}</figcaption>
        </figure>
      {/each}
    </div>
    {#if app.job === 'tune' && last}
      <div class="live" role="status">
        <span>{PHASES[last.phase]}{last.note ? `: ${last.note}` : '…'}</span>
        {#if readings}<span class="mono">{readings}</span>{/if}
        <i><u style:scale="{last.fraction} 1"></u></i>
      </div>
    {:else if app.tuned}
      <p class="won" role="status">
        Итог за {span(app.tuned.seconds)}:
        {#if app.tuned.core || app.tuned.memory}
          ядро {app.tuned.core ? mhz(app.tuned.core) : 'без прибавки'}, память {app.tuned.memory ? mhz(app.tuned.memory) : 'без прибавки'}.
          Скорость в тесте: вычисления {gain(app.tuned.computeGain)}, память {gain(app.tuned.bandwidthGain)}. Изменение FPS в игре можно проверить в «Чёрном ящике».
        {:else}
          выигрыш не подтверждён. Профиль сохранён без разгона.
        {/if}
        {#if app.tuned.resets}Перезапусков драйвера: {num(app.tuned.resets)}.{/if}
      </p>
    {/if}
  {/if}
  <div class="acts">
    {#if app.job === 'tune'}<button class="pill" onclick={() => app.stop()}>Прервать</button>
    {:else}<HoldButton seconds={2} danger text={q.coreOffset || q.memoryOffset ? 'Откалибровать заново' : 'Откалибровать карту'} disabled={blocked || !!app.job || !!app.saving || app.quasar.mood !== 'off' || !!app.quasar.game || !app.visible || app.section !== 'quasar'} done={() => app.tune()} />{/if}
    <span>{app.preview ? 'Режим просмотра' : !power ? 'Управление видеокартой недоступно.' : app.job === 'tune' ? 'После остановки верну исходные частоты.' : app.quasar.mood !== 'off' || app.quasar.game ? 'Сначала закройте игру и погасите квазар.' : 'Сохраните работу. Возможны сбой драйвера и зависание компьютера. Для запуска удерживайте кнопку 2 секунды.'}</span>
  </div>
</div>

<div class="group two">
  <Slider disabled={blocked} label="Ядро" value={q.coreOffset} min={0} max={Math.max(300, q.coreOffset)} step={5} show={mhz} onset={v => app.change({ quasar: { coreOffset: v } })} />
  <Slider disabled={blocked} label="Память" value={q.memoryOffset} min={0} max={Math.max(3000, q.memoryOffset)} step={50} show={mhz} onset={v => app.change({ quasar: { memoryOffset: v } })} />
  <p>{#if q.off.includes('gpu-clocks')}Ступень «Разгон видеокарты» выключена. Прибавка не применяется. <button class="link" disabled={blocked} onclick={() => app.flip('off', 'gpu-clocks')}>Включить</button>{:else}Прибавка применяется при следующем запуске квазара. При сбоях драйвера <button class="link" disabled={app.preview || app.job === 'tune'} onclick={() => app.flip('off', 'gpu-clocks')}>отключите разгон</button> и погасите квазар.{/if}</p>
</div>

<style>
  .group { padding: 18px 0; }
  .group + .group { border-top: 1px solid var(--line); }
  h3 { font-size: 15.5px; }
  p { font-size: 13.5px; color: var(--soft); max-width: 60ch; margin-top: 5px; }
  .two { display: grid; grid-template-columns: 1fr 1fr; gap: 8px 32px; }
  .two p { grid-column: 1 / -1; }
  .acts { display: flex; align-items: center; gap: 18px; margin-top: 16px; }
  .acts span { font-size: 13px; color: var(--faint); max-width: 36ch; }
  .charts { display: grid; grid-template-columns: 1fr 1fr; gap: 32px; margin-top: 20px; }
  figure { margin: 0; }
  svg { width: 100%; overflow: visible; display: block; }
  .axis { stroke: rgb(244 239 230 / .2); }
  .curve { fill: none; stroke: var(--accent); stroke-width: 1.5; stroke-linejoin: round; }
  circle { fill: var(--accent); }
  .fail { fill: var(--void); stroke: var(--danger); stroke-width: 1.8; }
  figcaption { display: flex; justify-content: space-between; gap: 10px; margin-top: 8px; font-size: 13.5px; }
  figcaption .mono { color: var(--soft); font-size: 11.5px; }
  .live { display: flex; justify-content: space-between; flex-wrap: wrap; gap: 6px 14px; margin-top: 16px; font-size: 14px; }
  .live .mono { color: var(--soft); }
  .live i { flex-basis: 100%; height: 2px; border-radius: 2px; background: rgb(244 239 230 / .16); }
  .live u { display: block; height: 100%; background: var(--accent); box-shadow: 0 0 10px var(--accent); transform-origin: left; transition: scale .5s; }
  .won { color: var(--paper); margin-top: 14px; }
</style>
