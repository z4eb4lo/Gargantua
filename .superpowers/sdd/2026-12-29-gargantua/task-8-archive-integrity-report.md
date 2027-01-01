# Задача 8. Полное чтение архива — DONE

База `e60f7414702dabb906b018a1c9ee329423dea8fb`, коммит `a6f671336e64dc77e9525e0f20bb14e2e1b0785b`. Каталог `%USERPROFILE%\Gargantua`.

## Проверки и результат

1. Расширен `Impossible_sample_count_cannot_inflate_legacy_time`. До изменения Core список показывал 0, но `Load("old", out revision)` вернул `Session` с `Seconds = 1`, `ActiveSeconds = 3`. RED: упал именно `Assert.Null` на строке 610, остальные 119 тестов прошли.
2. Причина: ветка полного чтения выходила до проверки результата `WithActivity()`. Теперь при превышении `(long)head.Seconds + 1` обе ветки возвращают `fallback`: список сохраняет проверенный заголовок с нулём, полное чтение возвращает null. Тест подтвердил пустую версию и побайтовую неизменность файла.
3. Новый `Legacy_activity_can_include_one_initial_sample_before_the_first_second` подтверждает допустимость двух активных отсчётов при `Seconds = 1` в списке и при загрузке, включая выдачу непустой версии. Существующий `Verified_nonzero_activity_needs_only_the_header_for_listing` прошёл без изменений: для списка с подтверждённым временем вторая строка не обязательна.

| Журнал рядом с отчётом | Результат | Код |
|---|---|---|
| `archive-integrity-red.log` | Recorder: 1 отказ из 120, 0,363 с | 1 |
| `archive-integrity-green.log` | Recorder: 120/120, 0,311 с | 0 |
| `archive-integrity-full.log` | Полный набор: 867/867, 29,403 с | 0 |

Ошибок раннера, пропусков и незапущенных тестов нет. Перед каждым прогоном `idle` вернул 0: `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1`.

## Команды

Перед каждой из трёх команд `dotnet` отдельно:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit 1}
```

Последовательно, с проверкой `exit $LASTEXITCODE` после каждого запуска:

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -namespace Gargantua.Tests.Recorder 2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/archive-integrity-red.log
# После исправления Session.cs
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -namespace Gargantua.Tests.Recorder 2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/archive-integrity-green.log
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor 2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/archive-integrity-full.log
```

```powershell
git rev-parse HEAD
git diff -- src/Gargantua.Core/Recorder/Session.cs tests/Gargantua.Tests/Recorder/RecorderTests.cs
git diff --cached --name-only
git add -- src/Gargantua.Core/Recorder/Session.cs tests/Gargantua.Tests/Recorder/RecorderTests.cs
git diff --cached --stat
git diff --cached --check
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Отклонять невозможное активное время при полном чтении записи" -- src/Gargantua.Core/Recorder/Session.cs tests/Gargantua.Tests/Recorder/RecorderTests.cs
git log -1 --format='%H %P' --name-only
git diff --cached --name-only
```

Самопроверка diff: изменены только две строки логики чтения и добавлены 18 строк тестов. Проверка индекса без замечаний, родитель и оба пути подтверждены, после коммита индекс пуст.

## Ограничения

Только синтетические архивы в изолированных каталогах тестов. Отказ в выдаче версии проверен через `Load`, удаление тестового архива через `Delete` для этой проверки не запрашивалось. API, формат, `Delete`, настройки и быстрый путь списка не менялись. Реальный архив не открывал, хост не запускал, уже работавший экземпляр не трогал.
