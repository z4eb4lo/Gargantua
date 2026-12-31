# Задача 8 — сохранность при сжатии

База `gargantua-release`, `e5d926daf9014af0c06a00a26694db25251c027b`.

## До изменения исходников

`squeeze-proof-red.log`: 68 тестов, 6 отказов. В обеих строках `Forecast_preserves_an_existing_probe` каталог оказался пуст. Старое имя создавалось в индексаторе на фактическом рабочем потоке до открытия источника. `WriteAllBytes` заменял содержимое при успехе, а `finally` удалял файл по пути даже при отсутствующем источнике.

`Forecast_refuses_junctions`: создан подкаталог в цели junction, а чтение через junction дало долю 0,01707. Причины — создание каталога без проверки родителей и обычное открытие источника с переходом через ссылку. `Home.At` также вызывает `CreateDirectory` при построении пути.

`Forecast_skips_named_streams`: доля 0,01707 вместо отсутствия оценки. `Squeeze_preserves_named_streams_and_accepts_a_plain_neighbor`: обработан один файл вместо нуля. Ни проба, ни путь `SqueezeFolder` → `Squeeze(handle)` не проверяли потоки.

## Результат — b45c128

- `Agent.cs`: путь строится через `Path.Combine`, создание каталогов отложено до `PinParents(create: true)`. `Squeezer.cs`: источник под закреплёнными родителями открывается через `FileTree.Open`; `Read` и `VerifyStreams` отсеивают ссылки, каталоги и дополнительные потоки до чтения. Ошибка доступа исключает только текущий образец.
- GUID, `CreateNew`, `ReadWrite`, `FileShare.Read`, `DeleteOnClose`: запись и WOF на одном дескрипторе. Размер измеряется по имени при открытом файле и закреплённых родителях. Повторное открытие для WOF и удаление по имени не понадобились. Реальная проба на сжимаемом тексте дала долю менее 0,5, совпадение с настоящим сжатием в прежнем допуске 0,03, сохранены исходники, временный каталог пуст. При совпадении прежнего имени остался ровно исходный файл с текстом `keep` в обоих сценариях.
- `FileTree.cs`: существующая `VerifyStreams` доступна внутри сборки. Обе перегрузки `Squeeze` сходятся в проверке непосредственно перед WOF. `DevourEngine.SqueezeFolder` уже передаёт проверенный дескриптор и записывает сообщение `IOException`, поэтому правка движка не нужна. Файл с потоком до описи: нет прогноза, 0 файлов и байтов, причина «есть дополнительные потоки данных NTFS», прямой вызов возвращает `Skipped`, оба содержимых и `SizeOnDisk` сохранены. Обычный сосед по той же описи сжат отдельным вызовом. `Release`, публичный API, индекс и опись без изменений.

## Прогоны

Перед каждым из трёх запусков отдельно:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit 1}
```

Каждый раз код 0: `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1.` Уже работающий экземпляр не трогал. Команды (вывод `2>&1 | Tee-Object` в указанный рядом журнал):

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.SqueezerTests -class Gargantua.Tests.ReviewDisk -class Gargantua.Tests.Devour.DevourEngineTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor
```

Первая команда до/после: `squeeze-proof-red.log` — 62/68, код 1; `squeeze-proof-handle.log` — 68/68, код 0. Вторая после: `squeeze-proof-full.log` — 874/874, код 0. Пропусков нет. Release-сборка тестов включает `Agent.cs`. Просмотрен diff, `git diff --cached --check` прошёл, выборочный коммит с `-c user.name=Gargantua -c user.email=gargantua@localhost` только пяти файлов (три указанных исходника, `CleaningRegressionTests.cs`, `DevourTests.cs`).

## Ограничения

В `Giants.cs:93–97` коэффициент годных образцов применяется ко всему объёму кандидатов. В смешанной группе пропущенные файлы с потоками или недоступные файлы могут завысить ожидаемую экономию. Без годных образцов прогноза нет. Не моделировались аварийное завершение, одновременная подмена путей и другие конфигурации WOF. Проверки на собственных временных объектах `OnDisk`; приложение, индексирование дисков и отдельную сборку интерфейса не запускал. После указанного в задании 401 запрос Context7 не повторял; проверка API — сборкой и выполнением на .NET 10.0.16.
