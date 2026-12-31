# Задача 8. Возврат настроек GPU при отказе драйвера

`gargantua-release`: `7693c1e323560cbd210f61bf5b265a1d4bcf38fb` → `d43031f3d3250dfcacb09a072a742e775ca767b2`.

- `src/Gargantua.Core/Quasar/Stages/HardwareStages.cs`: только `GpuPowerStage.Revert` и `GpuClocksStage.Revert`.
- `tests/Gargantua.Tests/Quasar/HardwareStageTests.cs`: имитация отказов через `Card`, новый экземпляр `QuasarEngine` с реальным файловым `Journal`, 18 случаев в пяти тестах.

## Причина и исправление

Исключение при записи или проверке обходило `StageRetryException`. В `Undo` оставалась прежняя цель профиля. При повторном запуске движок пропускал возврат 128 → 130 Вт, 0 → −30 или +45 МГц, +60 → +75 МГц, а вручную выставленные 140 Вт или +105 МГц снимал. `finally` также записывал ядро после отказа чтения памяти до первой записи и мог скрыть первую ошибку второй.

После начала записи обе ступени сохраняют первую ошибку и проверяют фактический результат. При исключении или неверном показании допускается одно дополнительное контрольное чтение, для частот — всей пары. Проверяются диапазоны измерений и целей. Изменённое достоверное состояние передаётся через `StageRetryException` с целью возврата, учитывающей ручную настройку. При отсутствии надёжного изменения остаётся прежняя запись. Первая ошибка даёт `Failed` даже при последующем успешном чтении. До первой записи ошибка чтения прерывает возврат. После попытки записи памяти ядро возвращается и при отказе памяти. Повторных записей одного параметра в одной попытке нет. Формат журнала, применение и другие ступени сохранены.

## Тесты и результаты

| Тест | Отказы до правки / случаев | После |
|---|---:|---:|
| `Failed_core_write_remembers_the_reset_and_respects_later_edits` | 3/4 | 4 прошли |
| `Failed_memory_write_still_restores_core_and_reports_first_failure` | 2/2 | 2 прошли |
| `Failed_power_write_remembers_actual_limit_until_edited` | 2/3 | 3 прошли |
| `First_bad_verification_gets_one_more_read_for_recovery` | 3/3 | 3 прошли |
| `Unconfirmed_return_keeps_original_retry_and_never_writes_after_failed_precheck` | 3/6 | 6 прошли |

Проверены `FileShare.None`, ручные изменения до и после отказа, частичный возврат памяти, двойная ошибка, нулевой лимит, недоступные и недопустимые показания, отсутствие изменения и ошибка до записи. Проверялись первый отчёт, наличие журнала, восстановление и очистка каталога после перезапуска движка.

## Команды

Из `C:\Users\user\Gargantua` перед каждым из четырёх запусков:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Каждый раз: `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1.` Вывод `dotnet` сохранялся через `2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/<имя журнала>`, код возврата — `exit $LASTEXITCODE`.

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Quasar.HardwareStageTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

1. Первая команда до правки движка: `replay-fix-red.log`, 13 отказов из 83, код 1.
2. Та же команда после: `replay-fix-focused.log`, 83/83, код 0.
3. Список: `replay-fix-classes.log`, код 0. `MftReaderTests` отсутствует, проверено до запуска набора.
4. Набор без `MftReaderTests`: `replay-fix-suite.log`, 915/915, код 0. Ошибок и пропусков нет.

```powershell
git diff --check
git add -- src/Gargantua.Core/Quasar/Stages/HardwareStages.cs tests/Gargantua.Tests/Quasar/HardwareStageTests.cs
git diff --cached --check
git diff --cached --stat
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Сохранять измеренное состояние GPU после сбоя возврата настроек" -- src/Gargantua.Core/Quasar/Stages/HardwareStages.cs tests/Gargantua.Tests/Quasar/HardwareStageTests.cs
git rev-parse HEAD
git status -sb
```

Обе проверки diff прошли. В коммите только два указанных файла, после коммита рабочее дерево чистое.

## Границы

Два экземпляра движка в одном процессе, синтетическая карта и временный журнал. Если оба измерения недостоверны, установить промежуточную величину нельзя; сохраняется проверенный снимок. Внешний `ReplayProof` со сменой процессов и полный прогон оставлены ведущему. Реальная игра, видеокарта, данные пользователя, чтение реальной MFT, установка и публикация исключены. Использованы локальные API; повторного обращения к Context7 после указанного в задании 401 не было.
