<script lang="ts">
  import { count, num } from '../../lib/format'
  import { app } from '../../lib/state.svelte'

  const SECONDS = 10
  const WHO: Record<string, string> = {
    'nvlddmkm.sys': 'драйвер видеокарты', 'dxgkrnl.sys': 'графика Windows', 'ndis.sys': 'сеть', 'tcpip.sys': 'сеть', 'ntoskrnl.exe': 'ядро Windows', 'storport.sys': 'диски', 'storahci.sys': 'диски SATA', 'stornvme.sys': 'NVMe',
    'hdaudbus.sys': 'звук', 'portcls.sys': 'звук', 'usbxhci.sys': 'USB', 'wdf01000.sys': 'USB и мышь', 'classpnp.sys': 'диски', 'ntfs.sys': 'файловая система', 'iorate.sys': 'учёт обращений к диску', 'acpi.sys': 'питание',
  }
  const x = $derived(app.latency), screen = $derived(app.machine?.screen)
  const frame = $derived(screen && !screen.remote && screen.hz > 1 ? 1e6 / screen.hz : null)
  const list = $derived((x?.drivers ?? []).filter(d => d.worst >= 5).slice(0, 9))
  const share = $derived(x && x.seconds > 0 && app.machine?.threads ? x.drivers.reduce((s, d) => s + d.micros, 0) / 1e6 / x.seconds / app.machine.threads : null)
  const verdict = $derived(!x ? '' : x.worst < 500 ? 'За время замера долгих задержек не видно.' : x.worst < 1000 ? 'Такая задержка может быть заметна в звуке.' : 'Драйвер занимал процессор дольше миллисекунды. Это может вызвать треск в наушниках или рывок в игре.')
</script>

<p class="lead">Драйверы имеют право прервать игру в любой момент. Диспетчер задач этого не показывает, я показываю.</p>
<div class="go">
  <button class="pill" disabled={!!app.job} onclick={() => app.listen(SECONDS)}>{app.job === 'xray' ? 'Слушаю ядро…' : x ? 'Послушать снова' : `Послушать ${SECONDS} секунд`}</button>
  {#if app.job === 'xray'}<i class="ear" style:--t="{SECONDS}s"></i>{/if}
</div>

{#if x && x.calls > 0 && x.seconds > 0}
  <div class="rise">
    <h2>Худший захват {num(x.worst)} мкс</h2>
    <p>{verdict}{#if frame} Интервал обновления монитора — {num(frame)} мкс.{/if}</p>
    <ul>
      {#each list as d, i (d.name)}
        <li class="rise" style:--i={i}><span>{d.name}<small>{WHO[d.name.toLowerCase()] ?? ''}</small></span><div><i class={{ hot: d.worst > 1000 }} style:scale="{Math.min(1, d.worst / Math.max(1000, x.worst))} 1"></i></div><b>{num(d.worst)} мкс</b></li>
      {/each}
    </ul>
    <p class="mono">{count(x.calls, 'прерывание', 'прерывания', 'прерываний')} за {num(x.seconds, 1)} с{#if share != null}, это {num(share * 100, 2)} % процессора{/if}</p>
  </div>
{:else if x && app.job !== 'xray'}
  <p role="status">Windows не передала данные о задержках. Повторите замер.</p>
{/if}

<style>
  .lead { padding: 14px 0 12px; color: var(--soft); max-width: 58ch; }
  .go { display: flex; align-items: center; gap: 20px; }
  .ear { flex: 1; height: 2px; border-radius: 2px; background: var(--accent); box-shadow: 0 0 12px var(--accent); transform-origin: left; animation: fill var(--t) linear both; }
  @keyframes fill { from { scale: 0 1; } }
  h2 { font-size: 26px; font-weight: 280; letter-spacing: -.02em; padding: 26px 0 6px; }
  p { font-size: 14px; color: var(--soft); max-width: 60ch; }
  ul { margin: 16px 0; }
  li { display: grid; grid-template-columns: 190px 1fr 70px; align-items: center; gap: 14px; min-height: 42px; font-size: 14px; }
  li small { display: block; font-size: 12px; color: var(--faint); line-height: 1.2; }
  li div { height: 3px; border-radius: 3px; background: rgb(244 239 230 / .13); }
  li i { display: block; height: 100%; border-radius: 3px; background: var(--paper); transform-origin: left; }
  li .hot { background: var(--danger); }
  li b { font-weight: 400; text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
  p.mono { color: var(--faint); font-size: 12px; }
</style>
