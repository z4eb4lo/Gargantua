<script lang="ts">
  // Чёрный круг в центре дыры: главный циферблат и главная кнопка программы.
  import { onMount } from 'svelte'
  import { fade } from 'svelte/transition'
  import { director } from '../lib/director'
  import { num, plural, span, split } from '../lib/format'
  import { eat, light } from '../lib/holds'
  import { sound } from '../lib/sound'
  import { app } from '../lib/state.svelte'
  import Digits from './Digits.svelte'

  let { flat }: { flat: boolean } = $props()
  let el: HTMLElement
  let was = { x: -1, y: -1, r: -1, free: -1 }
  onMount(() => director.onframe(s => {
    if (Math.abs(s.x - was.x) > 0.3 || Math.abs(s.y - was.y) > 0.3) { el.style.translate = `${s.x.toFixed(1)}px ${s.y.toFixed(1)}px`; was.x = s.x; was.y = s.y }
    if (Math.abs(s.r - was.r) > 0.4) { el.style.setProperty('--r', s.r.toFixed(1) + 'px'); el.toggleAttribute('data-tiny', s.r < 72); was.r = s.r }
    if (Math.abs(s.free - was.free) > 0.004) { el.style.setProperty('--free', s.free.toFixed(3)); was.free = s.free }
  }))

  const mode = $derived.by(() => {
    if (app.section === 'horizon') {
      if (app.job === 'scan' || app.job === 'devour') return 'summary'
      return app.burning ? 'lit' : app.meal || app.scan?.findings.length ? 'summary' : 'ask'
    }
    if (app.section === 'accretion') return app.job === 'scan' ? 'scan' : app.job === 'devour' ? (app.flying ? 'none' : 'eating') : app.meal ? 'meal' : app.scan ? 'hold' : 'ask'
    if (app.section === 'hawking') return app.batches.length ? 'held' : 'none'
    return app.section === 'quasar' ? 'light' : 'none'
  })
  const gain = $derived(split(app.gain)), eaten = $derived(split(app.eaten)), held = $derived(split(app.held))
  const heldOnly = $derived(!!app.meal?.held && app.meal.eaten === app.meal.held)
  const gained = $derived(app.meal && app.meal.eaten > app.meal.held && app.meal.drives.length && app.meal.freed > 0 ? app.meal.freed : 0)
  const result = $derived(split(gained || app.squeezed || app.meal?.eaten || 0))
  const scanning = $derived(mode === 'scan' || (mode === 'summary' && app.job === 'scan'))
  const share = $derived(mode === 'hold' ? eat.share : mode === 'light' ? light.share : scanning ? app.scanStep?.fraction ?? 0 : 0)
  const percent = $derived(Math.round(share * 100))

  let now = $state(Date.now())
  $effect(() => { if (!app.quasar.since) return; const t = setInterval(() => { now = Date.now() }, 1000); return () => clearInterval(t) })
  const lit = $derived(app.quasar.since ? span((now - +new Date(app.quasar.since)) / 1000) : '0:00')

  const hot = (on: boolean) => { director.warm(on); if (on) sound.tick() }
</script>

<div class={['hole', { flat, side: app.section === 'quasar' || app.section === 'hawking' || mode === 'hold' || mode === 'eating' }]} bind:this={el}>
  {#if share > 0}
    <!-- В мелких координатах Chromium оставляет разрыв даже при полном заполнении. -->
    <svg class="arc" viewBox="-120 -120 240 240" aria-hidden="true" transition:fade={{ duration: 200 }}>
      <circle r="105" pathLength="1" style:stroke-dasharray="{share} 1" />
    </svg>
  {/if}
  {#key mode}
    <div class="face" in:fade={{ duration: 420, delay: 160 }} out:fade={{ duration: 120 }}>
      {#if mode === 'ask'}
        <button disabled={!app.canScan} onclick={() => app.startScan()} onpointerenter={() => hot(true)} onpointerleave={() => hot(false)}>
          <b class="call">Найти мусор</b>
          <small class="mono">{app.quasar.game ? 'закройте игру' : app.job ? 'занят' : 'без удаления'}</small>
        </button>
      {:else if mode === 'summary'}
        <button onclick={() => app.go('accretion')} onpointerenter={() => hot(true)} onpointerleave={() => hot(false)}>
          {#if scanning}<b class="big thin"><Digits value={num(percent)} /></b><small class="mono">% · к поиску</small>
          {:else if app.job === 'devour'}<b class="call">К очистке</b>
          {:else if app.meal}<b class="call">К отчёту</b>
          {:else if app.gain}<b class="big thin"><Digits value={gain.n} /></b><small class="mono">{gain.unit} выбрано</small>
          {:else}<b class="call">К находкам</b>{/if}
        </button>
      {:else if mode === 'scan'}
        <div role="status"><b class="big thin"><Digits value={num(percent)} /></b><small class="mono">{plural(percent, 'процент', 'процента', 'процентов')}</small></div>
      {:else if mode === 'hold'}
        {#if app.quarantineIncomplete}<button onclick={() => app.go('hawking')} aria-label="К карантину"><b class="call">Карантин</b></button>
        {:else if app.preview}<div><b class="big thin"><Digits value={gain.n} /></b><small class="mono">{gain.unit} выбрано</small></div>
        {:else if app.needsReview}
          <button disabled={!app.canClean} onclick={() => app.review()} aria-label="Проверить выбор" aria-describedby="actions">
            <b class="verb">Проверить<br>выбор</b>
          </button>
        {:else if app.gain}
          <button {@attach eat.on} disabled={!app.canClean} onpointerenter={() => hot(true)} onpointerleave={() => hot(false)} aria-describedby="actions" aria-label={app.reviewing ? 'Держите, чтобы удалить навсегда' : `Держите, чтобы поглотить ${gain.n} ${gain.unit}`}>
            {#if app.reviewing}<b class="verb danger">Удалить</b><small class="mono">держите</small>
            {:else}<b class="big thin"><Digits value={gain.n} /></b><small class="mono">{gain.unit}<span class="rest">держите</span></small>{/if}
          </button>
        {:else}<div><small class="mono">отметьте,<br>что съесть</small></div>{/if}
      {:else if mode === 'eating'}
        <div role="status"><b class="big thin"><Digits value={eaten.n} /></b><small class="mono">{eaten.unit}<span class="rest">обработано</span></small></div>
      {:else if mode === 'meal'}
        <div class="result"><b class="big thin"><Digits value={result.n} /></b><small class="mono">{result.unit}<span class="rest">{heldOnly ? 'перенесено' : gained ? 'прибавилось' : app.squeezed ? 'от сжатия' : 'обработано'}</span></small></div>
      {:else if mode === 'held'}
        <div><b class="big thin"><Digits value={held.n} /></b><small class="mono">{held.unit}<span class="rest">{app.interrupted || app.quarantineIncomplete ? 'по описи' : 'в карантине'}</span></small></div>
      {:else if mode === 'light' || mode === 'lit'}
        {const live = $derived(app.pulse?.live)}
        {#snippet inside()}
          {#if app.quasar.mood === 'on'}
            {#if live && live.fps > 0}<b class="big thin"><Digits value={num(live.fps)} /></b><small class="mono">кадров в секунду</small>
            {:else}<b class="mid thin"><Digits value={lit} /></b><small class="mono">квазар горит</small>{/if}
            {#if mode === 'light' && app.canToggleQuasar}<small class="mono hint">держите, чтобы погасить</small>{/if}
          {:else if app.preview}<b class="call">Просмотр</b>
          {:else if app.job}<b class="call">{app.job === 'tune' ? 'Калибровка' : 'Занят'}</b>
          {:else if app.quasar.mood === 'off'}
            <b class="call">Зажечь</b><small class="mono">держите</small>
          {:else}<b class="call">{app.quasar.mood === 'igniting' ? 'Разгорается' : 'Гаснет'}</b>{/if}
        {/snippet}
        {#if mode === 'light' && !app.canToggleQuasar}<div>{@render inside()}</div>
        {:else if mode === 'light'}<button {@attach light.on} onpointerenter={() => hot(true)} onpointerleave={() => hot(false)} aria-label={app.quasar.mood === 'on' ? 'Держите, чтобы погасить квазар' : 'Держите, чтобы зажечь квазар'}>{@render inside()}</button>
        {:else}<button onclick={() => app.go('quasar')} onpointerenter={() => hot(true)} onpointerleave={() => hot(false)}>{@render inside()}</button>{/if}
      {/if}
    </div>
  {/key}
</div>

<style>
  .hole { --r: 200px; --free: .3; position: absolute; left: 0; top: 0; width: 0; height: 0; z-index: 2; }
  .flat { --r: min(16vh, 12vw); --free: 0; left: 50%; top: 37%; }
  .flat.side { left: calc((100% - var(--panel)) / 2); top: 50%; }
  .flat .face:has(> *)::before {
    content: ''; pointer-events: none; position: absolute; inset: -4%; border-radius: 50%; z-index: -1;
    background: var(--void); border: 1px solid var(--accent);
    box-shadow: 0 -3px 4px var(--paper), 0 -5px 16px var(--accent), 0 0 60px color-mix(in srgb, var(--accent) 26%, transparent), inset 0 0 30px color-mix(in srgb, var(--accent) 12%, transparent);
  }
  .face { position: absolute; width: max(86px, var(--r) * 1.86); aspect-ratio: 1; translate: -50% -50%; pointer-events: none; }
  .face > * { padding-bottom: calc(var(--r) * var(--free) * 1.9); width: 100%; height: 100%; border-radius: 50%; display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; gap: calc(var(--r) * .055); pointer-events: auto; }
  button:focus-visible { outline: 2px solid var(--accent); outline-offset: 1px; border-radius: 50%; box-shadow: 0 0 0 4px var(--void); }
  b { font-weight: 170; }
  .big { font-size: calc(var(--r) * .58); }
  .mid { font-size: calc(var(--r) * .32); }
  .call { font-size: clamp(19px, calc(var(--r) * .165), 40px); font-weight: 250; letter-spacing: -.02em; line-height: 1.15; }
  .verb { font-size: clamp(12px, calc(var(--r) * .23), 26px); font-weight: 400; line-height: 1.22; }
  .danger { color: var(--danger); }
  small { color: var(--soft); font-size: clamp(11.5px, calc(var(--r) * .066), 15px); line-height: 1.5; }
  .hint { max-width: 86%; color: var(--soft); text-wrap: balance; }
  .rest { display: block; }
  /* При отдалении надписи остаются у центра тени, даже когда кольцо уже кнопки. */
  .hole:global([data-tiny]) .face > * { gap: 1px; padding-bottom: calc(var(--r) * var(--free)); }
  .hole:global([data-tiny]) .call { font-size: clamp(12px, var(--r) * .27, 19px); font-weight: 400; }
  .hole:global([data-tiny]) small { font: 380 12px/1.15 var(--sans); color: var(--text); }
  .hole:global([data-tiny]) .big { font-size: max(17px, var(--r) * .52); font-weight: 320; }
  .hole .face > button:has(.mid, .hint) { padding-bottom: calc(var(--r) * var(--free) * .8); }
  /* Луч и диск могут проходить прямо за штрихами букв. */
  b, small {
    --shade: 0 0 2px var(--void), 0 0 5px var(--void);
    position: relative; text-shadow: var(--shade);
  }
  .hole:not(.flat) :is(b, small)::before {
    content: ''; position: absolute; inset: -10px -15px; z-index: -1; pointer-events: none;
    background: radial-gradient(ellipse closest-side, var(--veil) 58%, transparent);
  }
  button b { transition: text-shadow .5s; }
  button:hover b { text-shadow: var(--shade), 0 0 32px color-mix(in srgb, var(--accent) 75%, transparent); }
  .arc { position: absolute; width: max(120px, var(--r) * 2.4); aspect-ratio: 1; translate: -50% -50%; rotate: -90deg; pointer-events: none; overflow: visible; z-index: 1; }
  .flat .arc { width: calc(var(--r) * 2.6); }
  .arc circle { fill: none; stroke: var(--paper); stroke-width: 2.2px; stroke-linecap: round; filter: drop-shadow(0 0 6px var(--accent)) drop-shadow(0 0 2px var(--void)); }
</style>
