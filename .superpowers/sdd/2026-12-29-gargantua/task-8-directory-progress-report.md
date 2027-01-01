# Задача 8. Повтор и возврат после удаления вложенных каталогов

`%USERPROFILE%\Gargantua`, ветка `gargantua-release`. До: `c57519470098ac39d93f63622286d81a1cf5105d`. После: `0987d812e4601d4ad8c862418327a498be3d4ac5`. Родитель совпал с базой. До работы и после коммита `git status --short --branch` показал только ветку.

## Причина и изменения

В `finally` метода `Purge` запись о начатом удалении терялась, когда `total.Files` оставался равен нулю после успешного удаления каталогов. При повторе полная сверка обнаруживала расхождение количества записей, при возврате отсутствовало предупреждение.

- `src/Gargantua.Core/Devour/Remover.cs`: внутренний `RemovedDirectory` устанавливается после успешного `FileTree.Unlink` каталога и закрытия дескриптора. Ветка счётчиков и `onGone` осталась только для файлов.
- `src/Gargantua.Core/Devour/Quarantine.cs`: один `Remover` на вызов `Purge`. В `finally` для остатка сохраняется прежний `Partial` либо признак удаления хотя бы одного файла или каталога, включая выход по исключению. В `CheckStored` добавлена проверка отмены на каждой итерации существующего цикла (M1).
- `tests/Gargantua.Tests/Devour/ManifestTests.cs`: шесть случаев `Purge_records_actual_losses_even_when_no_bytes_were_removed`. Реальные образцы `OnDisk`, отдельные `state` и `vault`, свой файл `held` с содержимым `x` открыт с `FileShare.Read` на время первой попытки. Варианты: ветка `empty\nested`, только занятый файл, дополнительный пустой файл. Для каждого отдельно проверены повтор и возврат. Свойство `Q` создаёт новый экземпляр при каждом обращении. Проверены содержимое остатка, равенство обеих копий описи, повторное чтение, операция с прочитанной версией и удаление обеих описей после завершения. Порядок обхода не задан.

## Результаты

Во всех первых попытках один пропуск (`held`), 0 байтов. Для папок и единственного занятого файла 0 файлов и 0 вызовов `onGone`; для пустого файла 1 файл и 1 вызов с размером 0. После снятия блокировки:

| Образец | Partial до → после | Повтор: файлы/байты/пропуски до → после | Возврат: возвращено/предупреждений до → после |
|---|---|---|---|
| Папки | false → true | 0/0/1 → 1/1/0 | 1/0 → 1/1 |
| Без дополнений | false → false | 1/1/0 → 1/1/0 | 1/0 → 1/0 |
| Пустой файл | true → true | 1/1/0 → 1/1/0 | 1/1 → 1/1 |

После правки каждый успешный повтор сообщил ровно один файл `held` длиной 1 через `onGone`. При возврате прочитано `x`, предупреждение в частичных случаях содержит «прервано».

Перед каждой из четырёх команд `dotnet` отдельно выполнено:

```powershell
. 'D:\AppCaches-user\Temp\opencode\g2.ps1'
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Четырежды: `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1.` Вывод команд сохранён через `2>&1 | Tee-Object` рядом с отчётом.

```powershell
# До продуктовой правки и после неё
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.ManifestTests
# После успешной проверки класса
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
# После проверки списка
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

- `directory-progress-red1.log`: 68/70, 2 отказа только `folders` (оба значения `restore`), код 1, 10,555 с.
- `directory-progress-green1.log`: 70/70, 0 отказов, код 0, 10,391 с.
- `directory-progress-list1.log`: 62 класса, `ManifestTests` присутствует, `MftReaderTests` отсутствует, код 0.
- `directory-progress-suite1.log`: 935/935, 0 отказов, код 0, 36,697 с.

Во всех трёх запусках тестов Errors, Skipped, Not Run равны 0. Предупреждений сборки и раннера в четырёх журналах нет.

## Самопроверка и границы

Просмотрен `git diff`: признак устанавливается только после удаления, попытка без изменений не даёт разрешения продолжать как частичная. Сверка версии, снимка, `CheckMissing`, NTFS, потоков, ссылок, прав, корня и пути, условия возврата и форматы не менялись. Перенос извне сам по себе признак не устанавливает. Отдельно момент отмены внутри `CheckStored` и сбой питания не моделировались; проверено по коду. Без полного прогона с MFT, индексации и внешнего стенда; подтверждение отсутствия по отдельным номерам собственных образцов штатное. Полный прогон и внешний стенд остаются ведущему.

```powershell
git add -- src/Gargantua.Core/Devour/Quarantine.cs src/Gargantua.Core/Devour/Remover.cs tests/Gargantua.Tests/Devour/ManifestTests.cs
git diff --cached --stat
git diff --cached --check
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Сохранять признак частичного удаления после удаления только каталогов" -- src/Gargantua.Core/Devour/Quarantine.cs src/Gargantua.Core/Devour/Remover.cs tests/Gargantua.Tests/Devour/ManifestTests.cs
git --no-pager log -1 --format="%H %P" --stat
git status --short --branch
```

`--check`: код 0 без замечаний. В коммите только три указанных файла, +59/−2. Журналы и отчёт вне коммита. Без публикации, отправки и слияния.
