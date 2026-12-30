<script lang="ts">
  import { fade } from 'svelte/transition'
  import Digits from '../parts/Digits.svelte'
  import Flight from '../parts/Flight.svelte'
  import HoldButton from '../parts/HoldButton.svelte'
  import { ago, clock, day, hours, num } from '../lib/format'
  import { app } from '../lib/state.svelte'
  import { sound } from '../lib/sound'
  import type { Session, Verdict } from '../lib/types'

  /** Каким цветом отмечена заметка. Остальные нейтральны. */
  const TONE: Record<string, string> = { calm: 'good', heat: 'warn', vram: 'warn', ram: 'warn', hitch: 'warn' }
  let chosen = $state<string | null>(null)
  const id = $derived(app.sessions.some(s => s.id === chosen) ? chosen : app.sessions[0]?.id ?? null)
  let flight = $state.raw<{ session: Session; verdict: Verdict } | null>(null)
  $effect(() => {
    if (!id) { flight = null; return }
    let gone = false
    void app.session(id).then(f => { if (!gone && f) flight = f })
    return () => { gone = true }
  })
  const s = $derived(flight?.session), v = $derived(flight?.verdict)

  // Сравнение честное, если в той же игре налетали достаточно и с квазаром, и без него.
  const versus = $derived.by(() => {
    if (!s) return null
    const mean = (on: boolean) => {
      const list = app.sessions.filter(x => x.gameId === s.gameId && x.quasar === on), time = list.reduce((a, x) => a + x.seconds, 0)
      return time < 300 ? null : { fps: list.reduce((a, x) => a + x.summary.fps * x.seconds, 0) / time, low: list.reduce((a, x) => a + x.summary.low1 * x.seconds, 0) / time, time }
    }
    const lit = mean(true), dark = mean(false)
    return lit && dark ? { lit, dark, top: Math.max(lit.fps, dark.fps) } : null
  })
</script>

<section>
  {#if s && v}
    {#key s.id}
      <div class="word" in:fade={{ duration: 400 }}>
        <h1>{v.headline}.</h1>
        <p>{v.detail}</p>
        <ul>{#each v.notes as n (n.text)}<li class={TONE[n.kind]}>{n.text}</li>{/each}</ul>
      </div>
      <div class="score" in:fade={{ duration: 400 }}>
        <div class="main"><b class="thin"><Digits value={num(s.summary.fps)} /></b><span>кадров в секунду<br><small>в среднем за {hours(s.seconds)}</small></span></div>
        <dl class="mono">
          <div><dt>1 % медленных</dt><dd>{num(s.summary.low1)}</dd></div>
          <div><dt>0,1 % медленных</dt><dd>{num(s.summary.low01)}</dd></div>
          <div><dt>Рывков</dt><dd>{num(s.summary.stutters)}</dd></div>
          <div><dt>Худший кадр</dt><dd>{num(s.summary.worst, 1)} мс</dd></div>
        </dl>
        {#if versus}
          <div class="versus">
            {#each [['С квазаром', versus.lit, true], ['Без него', versus.dark, false]] as const as [name, x, on] (name)}
              <span>{name}</span><i class={{ on }}><u style:scale="{x.fps / versus.top} 1"></u><u class="low" style:scale="{x.low / versus.top} 1"></u></i><span class="mono">{num(x.fps)} и {num(x.low)}</span>
            {/each}
            <small>Средний FPS и 1 % медленных кадров по всем записям игры.</small>
          </div>
        {/if}
      </div>
      <div class="flight" in:fade={{ duration: 500, delay: 100 }}><Flight {s} /></div>
    {/key}
    <div class="log">
      <ul class="scroll">
        {#each app.sessions as x (x.id)}
          <li><button class={{ here: x.id === id }} aria-pressed={x.id === id} onclick={() => { chosen = x.id; sound.tick() }}>
            <span>{ago(x.started) === 'сегодня' ? `сегодня, ${clock(x.started)}` : day(x.started)}{#if x.quasar}<i title="С квазаром"></i>{/if}</span>
            <small class="mono">{app.games.length > 1 && app.sessions.some(o => o.gameId !== x.gameId) ? x.gameName + ', ' : ''}{num(x.summary.fps)} FPS, {hours(x.seconds)}</small>
          </button></li>
        {/each}
      </ul>
      {#key s.id}<HoldButton text="Стереть запись" danger disabled={app.preview || id !== s.id} done={() => app.forget(s.id)} />{/key}
    </div>
  {:else if !app.sessions.length}
    <div class="none">
      <h1 class="rise">Полётов ещё не было.</h1>
      <p class="rise" style:--i={2}>Запустите Genshin, поиграйте хотя бы минуту и закройте. Здесь появятся каждый кадр, температуры и частоты, а ещё ответ на главный вопрос: во что упирается игра на этом компьютере.</p>
      <p class="rise mono" style:--i={4}>{app.settings.quasar.record ? 'Запись включена, начнётся сама.' : 'Запись выключена.'}{#if !app.settings.quasar.record} <button class="link" onclick={() => app.change({ quasar: { record: true } })}>Включить</button>{/if}</p>
    </div>
  {/if}
</section>

<style>
  section { position: absolute; inset: 0; pointer-events: none; display: grid; grid-template: "word . score" minmax(300px, 35vh) "flight flight flight" minmax(0, 1fr) "log log log" auto / minmax(0, 1fr) clamp(300px, 24vw, 460px) minmax(0, 1fr); gap: 0 20px; padding: calc(var(--bar) + 20px) var(--edge) 22px; }
  section::before { content: ''; position: absolute; inset: 34% 0 0; z-index: -1; background: linear-gradient(to bottom, transparent, rgb(5 5 6 / .82) 24%, rgb(5 5 6 / .92)); }
  .word, .score { position: relative; }
  .word::before, .score::before { content: ''; position: absolute; inset: -90px -110px -70px; z-index: -1; background: radial-gradient(closest-side, rgb(5 5 6 / .82), rgb(5 5 6 / .6) 55%, transparent); }
  h1 { font-size: clamp(30px, 2.7vw, 54px); font-weight: 230; line-height: 1.08; letter-spacing: -.03em; }
  .word { grid-area: word; max-width: 560px; }
  .word > p { margin-top: 14px; color: var(--soft); font-size: 14.5px; }
  .word ul { margin-top: 12px; display: grid; gap: 5px; font-size: 13.5px; color: var(--soft); }
  .word li { position: relative; padding-left: 18px; }
  .word li::before { content: ''; position: absolute; left: 2px; top: .56em; width: 6px; height: 6px; border-radius: 50%; background: var(--faint); }
  .word .good::before { background: #8fe0a8; }
  .word .warn::before { background: var(--ember); }
  .word .bad::before { background: var(--danger); }

  .score { grid-area: score; justify-self: end; width: min(100%, 430px); }
  .main { display: flex; align-items: flex-end; gap: 16px; }
  .main b { font-size: clamp(72px, 6vw, 112px); font-weight: 170; margin-left: -.05em; }
  .main span { font-size: 15px; line-height: 1.35; padding-bottom: 6px; }
  .main small { font-size: 13.5px; color: var(--soft); }
  dl { display: grid; grid-template-columns: 1fr 1fr; gap: 6px 26px; margin-top: 18px; }
  dl div { display: flex; justify-content: space-between; gap: 10px; }
  dt { color: var(--soft); }
  dd { margin: 0; }
  .versus { display: grid; grid-template-columns: auto 1fr auto; gap: 7px 14px; align-items: center; margin-top: 20px; font-size: 13.5px; }
  .versus i { position: relative; height: 5px; border-radius: 3px; background: rgb(244 239 230 / .08); }
  .versus u { position: absolute; inset: 0; border-radius: 3px; transform-origin: left; background: rgb(244 239 230 / .30); }
  .versus .low { background: rgb(244 239 230 / .72); }
  .versus .on u { background: color-mix(in srgb, var(--quasar) 42%, transparent); }
  .versus .on .low { background: var(--quasar); }
  .versus small { grid-column: 1 / -1; color: var(--faint); font-size: 12.5px; }

  .flight { grid-area: flight; min-height: 0; padding-top: 22px; }
  .log { grid-area: log; display: flex; align-items: center; gap: 24px; margin-top: 14px; padding-top: 12px; border-top: 1px solid var(--line); }
  .log ul { display: flex; gap: 6px; overflow: auto hidden; margin-left: -16px; }
  .log :global(button), .none button { pointer-events: auto; }
  .log li button { padding: 7px 16px 8px; border-radius: 12px; white-space: nowrap; transition: background .25s; }
  .log li button:hover { background: rgb(244 239 230 / .06); }
  .log .here { background: rgb(244 239 230 / .10); }
  .log span { display: flex; align-items: center; gap: 8px; font-size: 14px; }
  .log span i { width: 6px; height: 6px; border-radius: 50%; background: var(--quasar); box-shadow: 0 0 8px var(--quasar); }
  .log small { color: var(--faint); font-size: 11.5px; }

  .none { grid-area: flight; align-self: center; justify-self: center; text-align: center; max-width: 660px; }
  .none p { margin-top: 18px; color: var(--soft); }
  .none .mono { color: var(--faint); }
  @media (max-height: 860px) { .versus small, .word li:nth-child(n + 3) { display: none; } }
</style>
