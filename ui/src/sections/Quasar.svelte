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
  const panel = $props.id()

  const q = $derived(app.quasar), genshin = $derived(app.games.find(g => g.id === 'genshin'))
  const done = $derived(q.report.filter(r => r.status === 'applied').length), broken = $derived(q.report.filter(r => r.status === 'failed').length)
  const word = $derived(
    app.job === 'tune' ? { head: 'Проверяю видеокарту.', text: '3D на паузе, чтобы не влиять на замер. Калибровку можно прервать во вкладке «Разгон».' }
    : q.mood === 'igniting' ? { head: 'Разгорается.', text: 'Каждое прежнее значение сначала записываю на диск и только потом меняю.' }
    : q.mood === 'extinguishing' ? { head: 'Гаснет.', text: 'Возвращаю всё на свои места в обратном порядке.' }
    : q.mood === 'on' && app.settingsError ? { head: 'Квазар горит.', text: app.settingsError }
    : q.mood === 'on' ? { head: q.game ? `Горит для ${q.game.name}.` : 'Квазар горит.', text: `${count(done, 'ступень работает', 'ступени работают', 'ступеней работают')}${q.since ? ` с ${clock(q.since)}` : ''}. ${broken ? `Не удалось применить ${count(broken, 'ступень', 'ступени', 'ступеней')}. ` : ''}${q.byHand ? 'Вы включили профиль вручную. Выключите его, чтобы вернуть настройки.' : 'После выхода из игры верну исходные настройки.'}` }
    : broken ? { head: 'Проверьте настройки.', text: q.report.find(r => r.status === 'failed')?.detail ?? 'Не все настройки удалось вернуть. Подробности в журнале.' }
    : app.settingsError ? { head: 'Профиль недоступен.', text: app.settingsError }
    : q.report.length && q.report.every(r => r.status === 'skipped') ? { head: 'Железо без изменений.', text: 'Все ступени пропущены. Причины указаны рядом с их названиями. После настройки можно повторить запуск.' }
    : { head: 'Железо готово к игре.', text: app.preview ? 'Режим просмотра. Для настройки игрового профиля откройте программу без отладки.' : 'Удерживайте чёрную дыру, чтобы зажечь квазар. Исходные значения сохраняются на диске. После сбоя попробую вернуть их при следующем запуске.' })
</script>

<section class="panel" in:fade={{ duration: 500, delay: 260 }}>
  <div class="top">
    {#key word.head}<h1 in:fade={{ duration: 400 }}>{word.head}</h1>{/key}
    <p role={app.settingsError ? 'alert' : undefined}>{word.text}</p>
    {#if genshin}
      <div class="auto">
        <Switch disabled={app.preview} on={app.settings.quasar.auto.includes('genshin')} label="Зажигать квазар при запуске {genshin.name}" onflip={() => app.flip('auto', 'genshin')} />
        <span>Зажигать квазар при запуске {genshin.name}{#if app.settings.quasar.auto.includes('genshin') && !app.autostart && !app.preview}. <button class="link" disabled={app.settingAutostart} onclick={() => app.setAutostart(true)}>Запускаться с Windows</button>, чтобы не пропустить игру{/if}</span>
      </div>
    {/if}
    <Tabs tabs={TABS} bind:at={tab} label="Настройки квазара" {panel} />
  </div>
  <div class="scroll fade" role="tabpanel" id={panel} aria-labelledby="{panel}-{tab}" tabindex="0">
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
