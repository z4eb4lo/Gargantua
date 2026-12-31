# Задача 8. Повтор удаления папки

DONE. `gargantua-release`: `3a3fa19d7bcdd11e4b3ecd630cf2b9e90231b738` → `5ac267abae5c5561e6eaffb14b1b4738a1c79d91`. До работы и после коммита `git status -sb` чист. Выборочно включены `src/Gargantua.Core/Devour/Quarantine.cs` и `tests/Gargantua.Tests/Devour/ManifestTests.cs` (+147/−5). `git diff --cached --stat` сверен, `git diff --cached --check` успешен. Коммит локальный:

```powershell
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Сохранять описи до подтверждения удаления всех пропавших потомков" -- src/Gargantua.Core/Devour/Quarantine.cs tests/Gargantua.Tests/Devour/ManifestTests.cs
```

## Причина и самопроверка

`CheckStored` допускал любое подмножество снимка после обрыва. `AlreadyPurged` считал исчезновение корня достаточным. Теперь после успешной сверки текущих объектов неполного дерева при расхождении количества `CheckMissing` проверяет отсутствующие ключи всех уровней и типов. При исчезнувшем корне после `FileTree.ConfirmGone` проверяются все потомки для обоих действий. Сохранены закрепление родителей и проверка отсутствия пути. Ключи служат только для поиска в словаре. `MftReader.ConfirmedAbsent` получает букву тома проверенного адреса, серийный номер и ссылку с поколением из записи. При полном совпадении дополнительного обхода нет. Проверки версий, старых описей и уже выполненного возврата сохранены.

При `false` выдаётся `IOException` с причиной. Обычные ошибки открытия тома, чтения и доступа попадают в существующую обработку отказов: дерево остаётся в описях, до `EraseRecorded` дело не доходит. `Purge` проверяет отмену перед каждой записью и после цикла. `OperationCanceledException` выходит через `finally`, родители освобождаются, незавершённый объект не попадает в `gone`. Синхронный запрос к тому сам по себе не прерывается. Внутри запроса отмену и отказ устройства специально не вызывал; эти ветви проверены по коду. В тестах реальны обрыв из `onGone` и отрицательный результат проверки существующего объекта.

Если папка существует, `Restore` после проверки идентичности корня возвращает остаток с предупреждением о потерях. Успешный перенос завершает запись; вынесенный файл остаётся на месте. При отсутствующем корне и живом потомке к предупреждению добавляется отказ по адресу, записи сохраняются.

## Проверки

Из корня, офлайн. Перед каждым из четырёх запусков:

```powershell
. 'D:\AppCaches-user\Temp\opencode\g2.ps1'
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Все четыре раза: `in session: none`, `pending hardware change: False`. Команды (вывод `2>&1 | Tee-Object` в журналы рядом с отчётом):

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.ManifestTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

- Первая команда до правки: `partial-tree-red1.log`, 60/64. Четыре отказа: удалён ещё один файл вместо нуля; при исчезнувшем корне `Purge` не сообщил пропуск, `Restore` дал лишь общее предупреждение; при перенесённой пустой подпапке пропуск отсутствовал.
- Та же команда после: `partial-tree-green1.log`, 64/64. Семь новых случаев на `OnDisk` с явными `state` и `vault`: настоящий `Swallow`, обрыв после первого из трёх файлов, выбор из двух оставшихся без привязки к порядку, повтор через новые экземпляры. Проверены обе копии и перечитывание, номер, том и содержимое вынесенного файла, сохранность остатка, возврат, повтор после освобождения номеров, завершение обоими действиями при исчезновении дерева.
- `partial-tree-classes1.log`: список просмотрен, `MftReaderTests` отсутствует. Затем `partial-tree-suite1.log`: 928/928.
- Во всех тестовых запусках Errors, Skipped, Not Run — 0, предупреждений сборки нет. Полный набор с MFT, внешние стенды, UI и приложение не запускал. Рецензента не привлекал.
