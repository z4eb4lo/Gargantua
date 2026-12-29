<script lang="ts">
  import { num } from '../../lib/format'
  import { app } from '../../lib/state.svelte'

  const nvme = $derived(app.bench[0]?.disks.reduce((a, b) => a.sequential > b.sequential ? a : b))
  const free = $derived(app.pulse ? num(app.pulse.memory.available / 1024 ** 3) : '20')
  const list = $derived([
    ['Очистка оперативной памяти', `Свободно и так ${free} ГБ. «Занятое» кэшем Windows отдаёт игре мгновенно, а после очистки те же файлы придётся читать с диска заново.`],
    ['Прогрев файлов игры в память', nvme ? `Genshin лежит на NVMe: я намерил ${num(nvme.sequential / 1000, 1)} ГБ/с и ${num(nvme.random / 1000, 2)} мс задержки. Диск здесь не узкое место, греть нечего.` : 'Genshin лежит на NVMe. Диск здесь не узкое место, греть нечего.'],
    ['Таймер на 0,5 мс', 'С 2020 года Windows меняет точность таймера только для той программы, которая попросила. Чужая утилита игре ничего не ускорит.'],
    ['bcdedit, HPET и «правильные» счётчики', 'Windows уже берёт самый быстрый счётчик процессора. Эти команды переключают на медленный.'],
    ['Приоритет реального времени', 'Он вытесняет драйверы звука и мыши: вместо кадров получаются рывки. Когда фон прижат, соревноваться игре и так не с кем.'],
    ['Твики MMCSS и SystemResponsiveness', 'Действуют на потоки, которые сами записались в мультимедийный планировщик. Обычно это звук, а не отрисовка.'],
    ['Отключение SysMain', 'Служба работает с фоновым приоритетом и молчит, когда диск занят. Отключите, и программы просто станут дольше открываться.'],
    ['Снятие защиты от Spectre и Meltdown', 'У 11-го поколения Intel главное исправлено в самом кристалле. Выигрыш теряется в погрешности, а дыра настоящая.'],
    ['Чистка реестра', 'Поиск в нём идёт по дереву: тысяча лишних ключей не стоит ни миллисекунды. Сломать систему можно, ускорить нельзя.'],
  ])
</script>

<p class="lead">Всё это советуют чаще всего, и ничего из этого я не делаю.</p>
<dl>
  {#each list as [name, why], i (name)}<div class="rise" style:--i={i}><dt>{name}</dt><dd>{why}</dd></div>{/each}
</dl>

<style>
  .lead { padding: 14px 0 6px; color: var(--soft); }
  div { padding: 11px 0; }
  dt { font-size: 15.5px; color: var(--soft); text-decoration: line-through; text-decoration-thickness: 1.5px; text-decoration-color: var(--danger); }
  dd { margin: 3px 0 0; font-size: 13.5px; color: var(--soft); max-width: 62ch; text-wrap: pretty; }
</style>
