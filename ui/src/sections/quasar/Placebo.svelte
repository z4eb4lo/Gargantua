<script lang="ts">
  import { knownBytes, num, size } from '../../lib/format'
  import { app } from '../../lib/state.svelte'

  const disk = $derived(app.bench[0]?.disks.find(d => d.letter === app.machine?.gameDrive))
  const read = $derived(disk ? `Genshin на ${disk.letter}: последний замер чтения — ${disk.sequential >= 1000 ? `${num(disk.sequential / 1000, 1)} ГБ/с` : `${num(disk.sequential)} МБ/с`}, отклик ${num(disk.random / 1000, 2)} мс. ` : '')
  const memory = $derived(app.pulse?.memory)
  const free = $derived(memory && knownBytes(memory.total, memory.available) ? `Сейчас доступно ${size(memory.available)}. ` : '')
  const list = $derived([
    ['Очистка оперативной памяти', `${free}Windows может отдать память кэша игре. После принудительной очистки часть файлов придётся читать с диска заново.`],
    ['Прогрев файлов игры в память', `${read}Чтение всей игры заранее нагружает диск и может вытеснить из памяти нужные файлы.`],
    ['Таймер на 0,5 мс', 'Более частые пробуждения могут увеличить расход энергии. По точности таймера нельзя предсказать плавность игры.'],
    ['bcdedit, HPET и «правильные» счётчики', 'Параметры загрузки действуют на всю систему. Оставляю выбор источника времени за Windows.'],
    ['Приоритет реального времени', 'Слишком высокий приоритет может мешать обработке звука и ввода. Квазар оставляет приоритеты всех программ без изменений.'],
    ['Твики MMCSS и SystemResponsiveness', 'Системные правила распределения времени процессора затрагивают и другие программы, в том числе обработку звука.'],
    ['Отключение SysMain', 'Служба помогает заранее загрузить часто используемые данные. После отключения запуск программ может замедлиться.'],
    ['Снятие защиты от Spectre и Meltdown', 'Отключение защиты повышает риск утечки данных. Настройки безопасности Windows остаются без изменений.'],
    ['Чистка реестра', 'По одному возрасту записи нельзя судить, нужна ли она. Удаление настроек может нарушить работу приложения.'],
  ])
</script>

<p class="lead">Эти советы часто встречаются в руководствах по ускорению игр. Квазар их не применяет.</p>
<dl>
  {#each list as [name, why], i (name)}<div class="rise" style:--i={i}><dt>{name}</dt><dd>{why}</dd></div>{/each}
</dl>

<style>
  .lead { padding: 14px 0 6px; color: var(--soft); }
  div { padding: 11px 0; }
  dt { font-size: 15.5px; color: var(--soft); text-decoration: line-through; text-decoration-thickness: 1.5px; text-decoration-color: var(--danger); }
  dd { margin: 3px 0 0; font-size: 13.5px; color: var(--soft); max-width: 62ch; text-wrap: pretty; }
</style>
