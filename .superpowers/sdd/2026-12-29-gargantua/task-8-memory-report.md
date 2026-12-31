# Задача 8: ОЗУ и время старых записей — DONE

30.12.2026, `C:\Users\user\Gargantua`, ветка `gargantua-release`, база `804f6f22d0fff494ce4f9275127ad1ec727527fa`.

## 1. `41ef1162a550eeb6dd43e0e7cc429e94cdee8540`

`Memory.Read` проверяет основной вызов, при отказе возвращает `(0, 0, null)`. Отдельный отказ чтения кэша оставляет Total и Available. Внутреннее свойство `AvailableMb` отсеивает невозможные значения, включая переполнение int после перевода. `SessionRecorder.Take` пишет его в `int? FreeRam`. Старый пропуск неизвестен, новый ноль сохраняется; восстановить пропущенный старым сериализатором ноль невозможно. Проверка отрицательных значений при загрузке сохранена.

Дефицит: 0–2047 МБ более чем в 5 % всех активных секунд. Проверены 0, 5 и 6 из 100, граница 2048 МБ. Для предположения о подгрузке нужны одновременные показания вне зон высокой нагрузки более чем в 60 % секунд с рывками (проверены 7 и 8 из 12). Явные совпадения пика ЦП или заполнения видеопамяти имеют прежний приоритет. При смешанной нагрузке с известными показаниями причина остаётся неопределённой.

## 2. `e60f7414702dabb906b018a1c9ee329423dea8fb`

Список сохраняет быстрый путь проверенного ненулевого `ActiveSeconds` даже без второй строки. При нуле или отсутствии поля проходит обычную проверку отсчётов и `WithActivity`, затем возвращает заголовок с пустыми `Samples`. Синтетический архив: 18000 / 60 давало 300 с; фактически 2 активные секунды со смешанным профилем, одна наследует режим заголовка. Проверены совпадение `List` и `Load`, неизменность байтов и отдельный случай явного нуля. Отсутствие второй строки, битый JSON и отрицательная ОЗУ оставляют в списке заголовок с нулём, `Load` возвращает null. Восстановленное время сверх `Seconds + 1` отбрасывается только в списке; исходные условия `Load` не ужесточались. Для старых заголовков без времени список теперь читает и распаковывает отсчёты.

## Проверки и журналы в этой папке

Перед каждым запуском выполнялись первые три строки. Последние две команды — варианты для Recorder и полного набора; вывод `2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/<имя>` с проверкой `$LASTEXITCODE`.

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) { exit 1 }
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -namespace Gargantua.Tests.Recorder
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor
```

`idle` каждый раз: код 0, `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1`. Уже работавшее приложение не трогал.

| Журнал | Результат |
|---|---|
| `ram-reading-baseline.log` | Recorder до изменений 93/93 |
| `ram-reading-red.log` | Анализатор xUnit2003 остановил сборку тестов |
| `ram-reading-red-behavior.log` | Анализатор xUnit2002 остановил сборку тестов; перешёл к сравнению последовательности показаний |
| `ram-reading-red-tests.log` | Поведенческий RED до правок Core: 8 из 104 упали — 3 случая доли ОЗУ, 2 случая рывков с пропуском/дефицитом, 1 смешанная нагрузка, 2 архива |
| `ram-reading-green.log` | Recorder 112/112, включая 8 границ MemoryState; после RED тесты используют nullable напрямую |
| `ram-reading-full.log` | Полный 859/859, 28,602 с |
| `archive-seconds-red.log` | RED 6 из 119: 300 с вместо 2, 1 и трёх нулей; 1 с вместо 0 при невозможной длительности |
| `archive-seconds-green.log` | Recorder 119/119 |
| `archive-seconds-full.log` | Полный 866/866, 28,609 с |

Поведенческие RED — код 1. Все зелёные прогоны — код 0, ошибок, пропусков и незапущенных тестов нет.

## Контроль состава

Для каждого коммита выполнены выборочное добавление, проверка имён и самостоятельное чтение индексированного diff. Эквивалентные команды с перечнями путей:

```powershell
$first = @('src/Gargantua.Core/Platform/Memory.cs','src/Gargantua.Core/Recorder/Session.cs','src/Gargantua.Core/Recorder/SessionRecorder.cs','tests/Gargantua.Tests/Recorder/RecorderTests.cs')
$second = @('src/Gargantua.Core/Recorder/Session.cs','tests/Gargantua.Tests/Recorder/RecorderTests.cs')
# По очереди для $paths = $first и $paths = $second
git add -- $paths
git diff --cached --check
git diff --cached --name-only
git diff --cached -U0 -- $paths
# В соответствующем цикле:
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Различать пропуски ОЗУ и ноль, учитывать одновременные показания при рывках" -- $first
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Считать активное время старых записей по проверенным отсчётам" -- $second
git log -2 --format='%H %P' --name-only
git diff --cached --name-only
git diff --check 804f6f22d0fff494ce4f9275127ad1ec727527fa HEAD
```

Проверки diff без замечаний. Родители и состав обоих коммитов подтверждены, итоговый индекс пуст. Чужие изменения, удаление, карантин, журнал приложения, UI и документацию не менял. Ветка не переключалась, публикации и установки не было.

## Ограничения

Имитированы результаты отказов `GlobalMemoryStatusEx` и `NtQuerySystemInformation` через синтетические `MemoryState(0, 0, null)` и корректные объёмы при `Standby = null`. Нативные вызовы не подменялись, фактические отказы ОС не провоцировались; ветви проверены чтением diff. Новые проверки архива использовали только отдельные временные каталоги тестов. Реальный архив и его копия, UI, игра, аппаратные пробы и сравнительные запуски вне этой проверки.
