# Задача 8. Переполнение FPS длинной записи

Ветка `gargantua-release`, корень `C:\Users\user\Gargantua`.

- До: `5ac267abae5c5561e6eaffb14b1b4738a1c79d91`.
- После: `b71d1f0ca87421c95ff9dbcfa190bdb10844ad99`, родитель совпадает с базой.
- `git status -sb -- src/Gargantua.Core/Recorder/Session.cs tests/Gargantua.Tests/Recorder/RecorderTests.cs` до начала и после коммита: оба пути чистые. `git rev-parse HEAD` перед правкой и коммитом подтвердил базу.

## Причина и изменения

1. `tests/Gargantua.Tests/Recorder/RecorderTests.cs`: добавлен один тест `Long_stream_keeps_correct_stats_when_frame_count_times_1000_exceeds_int_range`. Настоящий `FrameStats.Of` получает 2 147 484 интервала по 4 мс. Это 8 589,936 с; при постоянном времени кадра в секунду укладывается 250 кадров в любой выборке. Сравнение всей `FrameSummary` точное. Существующие проверки коротких и смешанных потоков сохранены.
2. После падения теста изменён `src/Gargantua.Core/Recorder/Session.cs`: в `Of` и `Slowest` множитель `1000` заменён на `1000.0`, как в `SessionRecorder.Take`. Ранее 2 147 484 × 1000 = 2 147 484 000 превышало максимум `int` 2 147 483 647 до деления на `double`. Теперь само умножение выполняется в `double`. Проценты, выборка, сортировка, рывки, запись, формат и проверки чтения не менялись.

## Проверки и журналы

Перед каждой из пяти команд отдельно выполнено:

```powershell
. 'D:\AppCaches-user\Temp\opencode\g2.ps1'
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Все пять раз код 0, `in session: none`, `pending hardware change: False`. Вывод каждой команды сохранён через `2>&1 | Tee-Object` рядом с отчётом.

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Recorder.FrameStatsTests
# После исправления:
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Recorder.FrameStatsTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -namespace Gargantua.Tests.Recorder
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
# После проверки списка через Select-String:
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

| Журнал | Результат |
|---|---|
| `long-session-red.log` | Код 1, 7/8. Упал только новый тест: FPS −249,99991804362688 вместо 250. |
| `long-session-green.log` | Код 0, 8/8. FPS 250. До и после: 2 147 484 кадра, Low1 и Low01 по 250 FPS, худший кадр 4 мс, 0 рывков. |
| `long-session-recorder.log` | Код 0, 124/124. |
| `long-session-classes.log` | Код 0. `FrameStatsTests` присутствует, `MftReaderTests` отсутствует. |
| `long-session-filtered.log` | Код 0, 929/929, 37,029 с. |

Предупреждений в выводе нет. Во всех запусках тестов Errors, Skipped и Not Run равны 0. Единственный Failed указан в первой строке.

## Самопроверка и коммит

Просмотрен `git diff` по двум путям. `git diff --cached --check` завершился с кодом 0. `git diff --cached --stat` и `git show -1 --format="%H %P" --stat` подтвердили два файла, +12/−2.

```powershell
git add -- src/Gargantua.Core/Recorder/Session.cs tests/Gargantua.Tests/Recorder/RecorderTests.cs
git diff --cached --check
git diff --cached --stat
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Исправить переполнение при расчёте FPS длинных записей" -- src/Gargantua.Core/Recorder/Session.cs tests/Gargantua.Tests/Recorder/RecorderTests.cs
```

## Границы проверки

Только синтетические интервалы. В тесте проверены обе медленные выборки, но их собственное переполнение на гигантских массивах не воспроизводилось. Старые архивы не переписывались. Исходный `marathon-proof-red.log` (2/6) прочитан как свидетельство прежнего сбоя; внешний `MarathonProof`, проверку длинных архивов и полный прогон с `MftReaderTests` выполняет ведущий. Живую запись, публикацию, установку и отправку коммита не выполнял.
