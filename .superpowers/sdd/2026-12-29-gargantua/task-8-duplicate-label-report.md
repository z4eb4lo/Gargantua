# Задача 8. Путь группы дубликатов — DONE

Ветка `gargantua-release`, чистое дерево до и после выборочного коммита.
До: `65644a9cbc5f019a858ca9d70b381642543224cb`. После: `a5e4f6a0dd6222477c9ec85a171a428ad42bef5d`.

## Причина и совместимость

`DuplicateFiles` добавлял `|review` прямо к `Anchor` ручной группы. Это различало номера двух групп в одной папке, но метка попадала в путь. В `Twins.cs` обе группы получают `place`. Ручная группа сохраняет `|REVIEW` во внутреннем `Finding.IdSuffix` в том же регистре, который прежде давал `ToUpperInvariant`. В `Finding.cs` хеширование остаётся общим; у остальных находок суффикс пуст. При изменении `Selected` номер сохраняется. Группировка, приоритеты, цели и выбор остались прежними.

Фактические ID до правки получены через `Scene` → `DuplicateFiles` → `ScanEngine.Untangle` (журнал `duplicate-label-ids.log`), закреплены литералами в `CleaningRegressionTests.cs`:

- `b62961e0e65dae73` — выбрана `C:\Users\me\Downloads\lab.zip`, остаётся `D:\uni\lab.zip`.
- `640864479a319d73` — ручная `C:\Users\me\Downloads\cam2\clip.mov`, остаётся `C:\Users\me\Downloads\cam1\clip.mov`.
- `777a990b621c5d14` — ручная группа `D:\Media\Clips`.

Оба старых исключения Downloads проверены по отдельности: каждый раз остаётся другая карточка. Обе привязки совпадают с первой строкой фактов. По коду `DevourEngine.cs` использует `Anchor` для хода и пропусков при отмене или ошибке, `Bridge.cs` передаёт `Anchor` в представление находки, `Finding.svelte` использует его для пути и фильтра фактов. Внутренний суффикс в представление не передаётся.

## Проверки

Перед каждым запуском выполнялось:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Игра не активна, ожидающего изменения профиля нет, старый экземпляр работал. Команды из `%USERPROFILE%\Gargantua`:

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.ReviewDetectors
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

Первая команда выполнена трижды. Диагностический запуск с выводом ID: 2 ожидаемых падения из 43. Окончательные тесты до исправления (`duplicate-label-red.log`): 2 из 43 упали только на лишнем `|review` в Downloads и Clips; предшествующие проверки прошли. После исправления (`duplicate-label-green.log`) — 43/43. В `duplicate-label-classes.log` проверено отсутствие `MftReaderTests` до расширенного запуска. `duplicate-label-suite.log` — 884/884, ошибок и пропусков нет.

Самопроверка: `git diff --cached --check` без замечаний, `git --no-pager diff --cached -U1` содержит только три файла. После выборочного коммита `git status --porcelain=v2 --branch` показал чистое дерево.

Реальные тома не сканировались, пользовательские данные и процессы не изменялись. Интерфейс, диагностика, игра и нагрузочные проверки не запускались. Проверка потребителей пути статическая. Полный прогон с `MftReaderTests` и живая приёмка остаются ведущему.
