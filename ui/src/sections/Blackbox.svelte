<script lang="ts">
  import { fade } from 'svelte/transition'
  import Digits from '../parts/Digits.svelte'
  import Flight from '../parts/Flight.svelte'
  import HoldButton from '../parts/HoldButton.svelte'
  import { ago, clock, day, hours, num, span } from '../lib/format'
  import { app } from '../lib/state.svelte'
  import { sound } from '../lib/sound'
  import type { Session, Verdict } from '../lib/types'

  /** Каким цветом отмечена заметка. Остальные нейтральны. */
  const TONE: Record<string, string> = { calm: 'good', heat: 'warn', slowdown: 'warn', vram: 'warn', ram: 'warn', hitch: 'warn' }
  let chosen = $state<string | null>(null)
  const header = $derived(app.sessions.find(s => s.id === chosen) ?? app.sessions[0])
  const id = $derived(header?.id)
  let retry = $state(0), erasing = $state(false)
  let flight = $state.raw<{ session: Session; verdict: Verdict; revision: string } | null>()
  $effect(() => {
    void retry
    const key = header?.id
    flight = undefined
    if (!key) return
    let gone = false
    void app.session(key).then(f => { if (!gone) flight = f?.session.id === key ? f : null })
    return () => { gone = true }
  })
  const s = $derived(flight?.session), v = $derived(flight?.verdict)
  async function erase() {
    if (erasing || !flight?.revision || id !== flight.session.id) return
    erasing = true
    try { if (!await app.forget(flight.session.id, flight.revision)) retry++ }
    finally { erasing = false }
  }
  const profile = (x: Session) => x.mixed ? 'Смена режима' : x.quasar ? 'С квазаром' : 'Без квазара'
  const several = $derived(app.sessions.some(x => x.gameId !== app.sessions[0]?.gameId))

  // Сравнение честное, если в той же игре налетали достаточно и с квазаром, и без него.
  const versus = $derived.by(() => {
    if (!s) return null
    const mean = (on: boolean) => {
      const list = app.sessions.filter(x => x.gameId === s.gameId && !x.mixed && x.quasar === on)
      const time = list.reduce((a, x) => a + x.activeSeconds, 0)
      const average = (key: 'fps' | 'low1') => list.reduce((a, x) => a + x.summary[key] * x.activeSeconds, 0) / time
      return time >= 300 ? { fps: average('fps'), low: average('low1'), time } : null
    }
    const lit = mean(true), dark = mean(false)
    return lit && dark ? { lit, dark, top: Math.max(lit.fps, dark.fps) } : null
  })
</script>

<section>
  {#if s && v}
    {#key s.id}
      <div class="word scroll" in:fade={{ duration: 400 }}>
        <div class="game mono"><strong title={s.gameName}>{s.gameName}</strong> · {profile(s)}</div>
        <h1>{v.headline}.</h1>
        <p>{v.detail}</p>
        <ul>{#each v.notes as n (n.text)}<li class={TONE[n.kind]}>{n.text}</li>{/each}</ul>
      </div>
      <div class="score" in:fade={{ duration: 400 }}>
        <div class="main"><b class="thin"><Digits value={num(s.summary.fps)} /></b><span>кадров в секунду<br><small>в игре {span(s.activeSeconds)} из {span(s.seconds)}</small></span></div>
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
            <small>Средний FPS и 1 % медленных по записям без смены режима. В игре: {hours(versus.lit.time)} и {hours(versus.dark.time)}.</small>
          </div>
        {/if}
      </div>
      <div class="flight" in:fade={{ duration: 500, delay: 100 }}><Flight {s} /></div>
    {/key}
  {:else if app.sessions.length}
    <div class="none">
      {#if flight === null}
        <h1 role="alert">Не удалось прочитать запись.</h1>
        <p>Файл может быть занят, перемещён или повреждён.</p>
        <p><button class="link" onclick={() => retry++}>Попробовать ещё раз</button></p>
      {:else}
        <p role="status">Открываю запись…</p>
      {/if}
    </div>
  {/if}
  {#if app.sessions.length}
    <div class="log">
      <ul class="scroll">
        {#each app.sessions as x (x.id)}
          <li><button class={{ here: x.id === id }} title="{x.gameName} · {profile(x)}" aria-pressed={x.id === id} onclick={() => { chosen = x.id; sound.tick() }}>
            <span>{ago(x.started) === 'сегодня' ? 'сегодня' : day(x.started)}, {clock(x.started)}{#if x.quasar}<i class={{ mixed: x.mixed }} title={profile(x)}></i>{/if}</span>
            <small class="mono">{several ? x.gameName + ', ' : ''}{num(x.summary.fps)} FPS, {x.activeSeconds > 0 ? hours(x.activeSeconds) : 'время —'}</small>
          </button></li>
        {/each}
      </ul>
      {#if s}{#key s.id}<HoldButton text="Стереть запись" target={flight} danger disabled={erasing || !flight?.revision || app.preview || id !== s.id || !app.visible || app.section !== 'blackbox'} done={erase} />{/key}{/if}
    </div>
  {:else}
    <div class="none">
      <h1 class="rise">Полётов ещё не было.</h1>
      <p class="rise" style:--i={2}>Оставьте Гаргантюа в трее и запустите игру из библиотеки. После выхода здесь появятся график FPS, показания датчиков и разбор рывков. Для записи нужна минута с кадрами игры на переднем плане.</p>
      <p class="rise mono" style:--i={4}>{app.settings.quasar.record ? 'Запись включена, начнётся сама.' : 'Запись выключена.'}{#if !app.settings.quasar.record && !app.preview} <button class="link" onclick={() => app.change({ quasar: { record: true } })}>Включить</button>{/if}</p>
    </div>
  {/if}
</section>

<style>
  section { position: absolute; inset: 0; pointer-events: none; display: grid; grid-template: "word . score" minmax(300px, 35vh) "flight flight flight" minmax(0, 1fr) "log log log" auto / minmax(0, 1fr) clamp(300px, 24vw, 460px) minmax(0, 1fr); gap: 0 20px; padding: calc(var(--bar) + 20px) var(--edge) 22px; }
  section::before { content: ''; position: absolute; inset: 34% 0 0; z-index: -1; background: linear-gradient(to bottom, transparent, rgb(5 5 6 / .82) 24%, rgb(5 5 6 / .92)); }
  .word, .score { position: relative; }
  section::after, .score::before { content: ''; position: absolute; inset: -90px -110px -70px; z-index: -1; background: radial-gradient(closest-side, rgb(5 5 6 / .82), rgb(5 5 6 / .6) 55%, transparent); }
  section::after { grid-area: word; }
  .score::before { right: calc(-1 * var(--edge)); }
  h1 { font-size: clamp(30px, 2.7vw, 54px); font-weight: 230; line-height: 1.08; letter-spacing: -.03em; }
  .word { grid-area: word; max-width: 560px; padding-right: 10px; pointer-events: auto; }
  .game { display: flex; align-items: baseline; gap: .75em; margin-bottom: 10px; white-space: nowrap; color: var(--soft); }
  .game strong { color: var(--accent); font-weight: 400; overflow: hidden; text-overflow: ellipsis; }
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
  .log span i.mixed { background: linear-gradient(90deg, var(--quasar) 50%, var(--ember) 50%); }
  .log small { display: block; max-width: 260px; overflow: hidden; text-overflow: ellipsis; color: var(--soft); font-size: 11.5px; }
  .log button:focus-visible { outline-offset: -2px; }

  .none { grid-area: flight; align-self: center; justify-self: center; text-align: center; max-width: 660px; }
  .none p { margin-top: 18px; color: var(--soft); }
  .none .mono { color: var(--faint); }
  @media (max-height: 860px) {
    .word > p, .word ul { margin-top: 9px; }
    .game { margin-bottom: 6px; }
    .versus { margin-top: 14px; }
  }
</style>
