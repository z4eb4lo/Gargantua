<script lang="ts">
  import { fade } from 'svelte/transition'
  import Switch from '../../parts/Switch.svelte'
  import { app } from '../../lib/state.svelte'

  const report = $derived(new Map(app.quasar.report.map(r => [r.id, r])))
</script>

<ul>
  {#each app.quasar.stages as s, i (s.id)}
    {const r = $derived(report.get(s.id))}
    {const off = $derived(app.settings.quasar.off.includes(s.id))}
    {const missing = $derived((s.id === 'gpu-power' || s.id === 'gpu-clocks') && !app.gpuPower)}
    <li class={['rise', { off, lit: app.burning && r?.status === 'applied', bad: r?.status === 'failed' }]} style:--i={i}>
      <Switch disabled={app.preview || app.job === 'tune' || (off && missing)} on={!off} label={s.title} onflip={() => app.flip('off', s.id)} />
      <div>
        <h3>{s.title}{#if r}<span class="mono" in:fade={{ duration: 300 }}>{r.detail}</span>{/if}</h3>
        <p>{missing ? 'Нет данных о лимитах видеокарты. Включение недоступно.' : s.about}</p>
      </div>
    </li>
  {/each}
</ul>
{#if app.burning}<p class="note">Переключатели подействуют при следующем зажигании.</p>{/if}

<style>
  li { display: grid; grid-template-columns: 44px 1fr; gap: 20px; padding: 15px 0; }
  h3 { display: flex; flex-wrap: wrap; align-items: baseline; gap: 2px 14px; font-size: 15.5px; line-height: 1.5; transition: color .4s; }
  h3 span { color: var(--soft); }
  .lit h3 span { color: var(--accent); }
  .bad h3 span { color: var(--danger); }
  p { font-size: 13.5px; color: var(--soft); max-width: 58ch; margin-top: 2px; transition: opacity .3s; }
  .off h3 { color: var(--soft); }
  .off p { opacity: .62; }
  .note { color: var(--faint); padding: 12px 0 0 64px; }
</style>
