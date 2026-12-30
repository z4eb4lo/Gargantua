<script lang="ts">
  import { app, SECTIONS } from '../lib/state.svelte'
  import { sound } from '../lib/sound'
  import Icon from './Icon.svelte'
  import Wordmark from './Wordmark.svelte'

  const tabs: Record<string, HTMLElement> = $state({})
  let width = $state(0)
  // Метка под разделом летит вместе с камерой.
  const mark = $derived.by(() => { void width; void app.batches.length; const t = tabs[app.section]; return t ? { x: t.offsetLeft, w: t.offsetWidth } : null })

  function toggleSound() {
    const on = !app.settings.sound
    void app.change({ sound: on }).then(() => { if (on) sound.tap() })
  }
</script>

<svelte:window bind:innerWidth={width} />

<header>
  <button class="brand" onclick={() => app.go('horizon')} aria-label="Гаргантюа, на главную"><Wordmark height={17} /></button>
  <nav aria-label="Разделы">
    {#each SECTIONS as s, i (s.id)}
      <button bind:this={tabs[s.id]} class={{ here: app.section === s.id }} aria-current={app.section === s.id ? 'page' : undefined} aria-keyshortcuts={String(i + 1)} onclick={() => app.go(s.id)} onpointerenter={() => sound.tick()} title="Клавиша {i + 1}">
        {s.name}{#if s.id === 'hawking' && app.batches.length}<i class="mono">{app.batches.length}</i>{/if}
      </button>
    {/each}
    {#if mark}<span class="mark" style:translate="{mark.x}px 0" style:width="{mark.w}px"></span>{/if}
  </nav>
  <div class="tools">
    <button class="motion" disabled={app.preview || app.systemCalm} onclick={() => app.change({ reducedMotion: !app.settings.reducedMotion })} aria-pressed={app.calm} aria-label="Уменьшить движение" title={app.systemCalm ? 'Движение ограничено в Windows' : app.preview ? 'Режим просмотра' : app.calm ? 'Вернуть движение' : 'Уменьшить движение'}><Icon name={app.calm ? 'still' : 'motion'} /></button>
    <button disabled={app.preview} onclick={toggleSound} aria-pressed={app.settings.sound} aria-label="Звук" title={app.preview ? 'Режим просмотра' : app.settings.sound ? 'Выключить звук' : 'Включить звук'}><Icon name={app.settings.sound ? 'sound' : 'mute'} /></button>
    <button onclick={() => app.window('minimize')} aria-label="Свернуть"><Icon name="min" /></button>
    <button onclick={() => app.window('maximize')} aria-label={app.maximized ? 'Восстановить' : 'Развернуть'}><Icon name={app.maximized ? 'restore' : 'max'} /></button>
    <button class="close" onclick={() => app.window('close')} aria-label="Спрятать в трей" title="Спрятать в трей"><Icon name="close" /></button>
  </div>
</header>

<style>
  header {
    position: absolute; inset: 0 0 auto; height: var(--bar); z-index: 5; display: grid; grid-template-columns: 1fr auto 1fr; align-items: center; padding: 0 0 0 var(--edge); app-region: drag;
    background: linear-gradient(to bottom, rgb(5 5 6 / .55), transparent);
  }
  .brand { justify-self: start; padding: 8px 0; color: var(--paper); }
  button { app-region: no-drag; }
  nav { position: relative; display: flex; gap: clamp(2px, .6vw, 12px); }
  nav button { position: relative; padding: 10px 12px; font-size: 14.5px; color: var(--soft); transition: color .3s; white-space: nowrap; }
  nav button:hover, nav .here { color: var(--paper); }
  nav i { font-style: normal; font-size: 11px; color: var(--accent); margin-left: 6px; vertical-align: 2px; }
  .mark { position: absolute; left: 0; bottom: 2px; height: 9px; pointer-events: none; transition: translate .9s cubic-bezier(.3, 1.15, .4, 1), width .9s cubic-bezier(.3, 1.15, .4, 1); }
  .mark::before { content: ''; position: absolute; left: 12px; right: 12px; bottom: 3px; height: 1.5px; border-radius: 2px; background: linear-gradient(to right, transparent, var(--accent) 30% 70%, transparent); filter: drop-shadow(0 0 5px var(--accent)) drop-shadow(0 0 9px var(--accent)); }
  .tools { justify-self: end; align-self: start; display: flex; height: 44px; }
  .tools button { width: 46px; height: 44px; display: grid; place-items: center; color: var(--soft); transition: background .2s, color .2s; }
  .tools button:hover:not(:disabled) { background: rgb(244 239 230 / .09); color: var(--paper); }
  .tools button:disabled { opacity: .6; }
  .tools .motion[aria-pressed='true'] { color: var(--accent); }
  .tools .close:hover:not(:disabled) { background: #c42b1c; color: #fff; }
  .tools button:focus-visible { outline-offset: -4px; }
  @media (max-width: 1240px) { nav button { padding: 10px 8px; font-size: 13.5px; } .mark::before { left: 8px; right: 8px; } .tools button { width: 42px; } }
</style>
