<script lang="ts">
  import Switch from '../../parts/Switch.svelte'
  import { hours } from '../../lib/format'
  import { app } from '../../lib/state.svelte'
</script>

<p class="lead">Отмеченная игра зажигает квазар сама, как только её процесс появился. Закрылась, и всё вернулось.</p>
<ul>
  {#each app.games as g, i (g.id)}
    <li class="rise" style:--i={i}>
      <Switch disabled={app.preview} on={app.settings.quasar.auto.includes(g.id)} label="Зажигать квазар для {g.name}" onflip={() => app.flip('auto', g.id)} />
      <h3>{g.name}</h3>
      <span class="mono">{g.seconds ? `${hours(g.seconds)} в записях` : g.source}</span>
    </li>
  {/each}
</ul>
<div class="extra">
  <Switch disabled={app.preview} on={app.settings.quasar.record} label="Записывать сессии" onflip={() => app.change({ quasar: { record: !app.settings.quasar.record } })} />
  <div><h3>Вести чёрный ящик</h3><p>Кадры, температуры и частоты каждую секунду игры. Игру не трогаю: кадры считает сама Windows.</p></div>
  <Switch disabled={app.preview || app.settingAutostart} on={app.autostart} label="Запускаться вместе с Windows" onflip={() => app.setAutostart(!app.autostart)} />
  <div><h3>Запускаться вместе с Windows</h3><p>Сижу в трее и жду игру. Без этого квазар зажжётся сам, только если программа уже открыта.</p></div>
</div>

<style>
  .lead { padding: 14px 0 8px; color: var(--soft); max-width: 56ch; }
  li { display: grid; grid-template-columns: 44px 1fr auto; gap: 20px; align-items: center; min-height: 48px; }
  h3 { font-size: 15.5px; }
  .mono { color: var(--faint); }
  .extra { display: grid; grid-template-columns: 44px 1fr; gap: 20px; margin-top: 16px; padding-top: 22px; border-top: 1px solid var(--line); }
  .extra p { font-size: 13.5px; color: var(--soft); max-width: 56ch; }
</style>
