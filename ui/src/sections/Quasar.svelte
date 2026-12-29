<script lang="ts">
  import { fade } from 'svelte/transition'
  import Switch from '../parts/Switch.svelte'
  import Tabs from '../parts/Tabs.svelte'
  import { clock, count } from '../lib/format'
  import { app } from '../lib/state.svelte'
  import Background from './quasar/Background.svelte'
  import Games from './quasar/Games.svelte'
  import Placebo from './quasar/Placebo.svelte'
  import Stages from './quasar/Stages.svelte'
  import Tuning from './quasar/Tuning.svelte'

  const TABS = [{ id: 'stages', name: 'Ступени' }, { id: 'background', name: 'Фон' }, { id: 'games', name: 'Игры' }, { id: 'tuning', name: 'Разгон' }, { id: 'placebo', name: 'Плацебо' }] as const
  let tab = $state<(typeof TABS)[number]['id']>('stages')

  const q = $derived(app.quasar), genshin = $derived(app.games.find(g => g.id === 'genshin'))
  const done = $derived(q.report.filter(r => r.status === 'applied').length), broken = $derived(q.report.filter(r => r.status === 'failed').length)
  const word = $derived(
    q.mood === 'igniting' ? { head: 'Разгорается.', text: 'Каждое прежнее значение сначала записываю на диск и только потом меняю.' }
    : q.mood === 'extinguishing' ? { head: 'Гаснет.', text: 'Возвращаю всё на свои места в обратном порядке.' }
    : q.mood === 'on' ? { head: q.game ? `Горит для ${q.game.name}.` : 'Квазар горит.', text: `${count(done, 'ступень работает', 'ступени работают', 'ступеней работают')}${broken ? `, ${broken} не вышло` : ''}${q.since ? ` с ${clock(q.since)}` : ''}. ${q.byHand ? 'Зажгли вручную, погаснет тоже вручную.' : 'Закроете игру, и всё вернётся как было.'}` }
    : { head: 'Всё железо одной игре.', text: 'Держите дыру, чтобы зажечь квазар. Прежние значения запоминаю на диске: вернутся, даже если посреди игры выключат свет.' })
</script>

<section class="panel" in:fade={{ duration: 500, delay: 260 }}>
  <div class="top">
    {#key word.head}<h1 in:fade={{ duration: 400 }}>{word.head}</h1>{/key}
    <p>{word.text}</p>
    {#if genshin}
      <div class="auto">
        <Switch on={app.settings.quasar.auto.includes('genshin')} label="Зажигать самому, когда запускается Genshin Impact" onflip={() => app.flip('auto', 'genshin')} />
        <span>Зажигать самому, когда запускается Genshin Impact{#if app.settings.quasar.auto.includes('genshin') && !app.autostart}. <button class="link" onclick={() => app.setAutostart(true)}>Запускаться с Windows</button>, чтобы не проспать{/if}</span>
      </div>
    {/if}
    <Tabs tabs={TABS} bind:at={tab} label="Настройки квазара" />
  </div>
  <div class="scroll fade" role="tabpanel">
    {#if tab === 'stages'}<Stages />
    {:else if tab === 'background'}<Background />
    {:else if tab === 'games'}<Games />
    {:else if tab === 'tuning'}<Tuning />
    {:else}<Placebo />{/if}
  </div>
</section>

<style>
  .top { padding-top: 20px; }
  h1 { font-size: clamp(30px, 2.7vw, 54px); font-weight: 230; line-height: 1.08; letter-spacing: -.03em; }
  .top > p { margin-top: 12px; color: var(--soft); max-width: 54ch; min-height: 3em; }
  .auto { display: flex; align-items: center; gap: 20px; margin: 18px 0 16px; font-size: 15px; }
  .scroll { margin: 0 calc(var(--edge) * -1 + 10px) 0 -8px; padding: 10px calc(var(--edge) - 16px) 34px 8px; }
</style>
