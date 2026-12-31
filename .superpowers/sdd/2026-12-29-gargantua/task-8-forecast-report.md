# Задача 8. Смешанный прогноз WOF

`gargantua-release`, фактический HEAD до изменений `b45c128ae0d41264219255d658c07b5569ab673e`, результат `6f08b046c5d10b38bb87d6b28c659b5ea51f0b34`. .NET 10.0.16, xUnit v3 In-Process Runner 4.0.4. Статус DONE_WITH_CONCERNS: исключены три проверки реальных томов.

## Регрессии и результат

До первого прогона добавлены тесты и только объявление `NamedData = 1024`. Из 83 тестов упали девять:

- Три теста FILE: отсутствовал флаг для резидентного `Zone.Identifier`, нерезидентного `notes` и продолжения с VCN 2. Теперь `Data` выставляет бит до ранних выходов. Проверены размер основного потока 7000, выделение 8192 и 12288 соответственно, нулевые размеры продолжения, отсутствие бита у обычных файлов. Существующие проверки WOF и ссылок проходят. По коду `MftReader.cs:161,184` исключает из дополнения только Exists и Directory и объединяет остальные флаги через `|=`. Структура индекса, опись и механизм переноса прежние.
- Два теста Scene: до изменения детектор считал 12 ГиБ вместо 4 и предлагал сжатие 9 395 240 960 → 2 348 810 240 байт при годных 768 МиБ. Теперь общий для `LooseBytes` и `Offer` фильтр `Fits` отбрасывает файлы с именованными DATA. При обычных 1 и 3 ГиБ и отмеченных 8 ГиБ проверены два разрешённых идентификатора, 4 → 1 ГиБ с коэффициентом 0,25 и ровно 3 + 9 образцов обычных файлов. При 768 МиБ порог 1 ГиБ не достигнут, вызовов прогноза нет.
- Четыре проверки `OnDisk`: раньше делились суммы байтов только прочитанных кусков. При одном отсутствующем или занятом из двух и при 11 повторениях отсутствующего из 12 выходило одинаково 0,00390625. Для 1 МиБ повторяющегося текста и 64 КиБ шума выходило 0,0625. Теперь каждое место выборки имеет собственный коэффициент, среднее берётся после `Parallel.For`, недоступные места учитываются как 1. Проверенные интервалы оставшейся доли соответственно [0,5; 0,75], [11/12; 11,5/12] и [0,5; 0,55]. Если список пуст или ни одна проба не состоялась, возвращается `null`. Сохранены проверки дескрипторов, защита временных файлов и точность сравнения с настоящим сжатием.

## Команды и журналы

Перед каждым запуском, включая получение списка:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit 1}
```

Четыре раза код 0: `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1.` Приложение не запускал, работающий экземпляр не трогал. Команды из корня проекта, вывод каждой через `2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/<журнал>`:

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Volume.MftRecordTests -class Gargantua.Tests.Junk.SqueezeTests -class Gargantua.Tests.Devour.SqueezerTests -class Gargantua.Tests.ReviewDisk
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

Первая до/после — `forecast-mixed-red.log` (74/83, код 1), `forecast-mixed-green.log` (83/83, код 0). Вторая — `forecast-mixed-list.log`, проверено исключение класса до запуска. Третья — `forecast-mixed-suite.log` (880/880, 0 ошибок, 0 пропусков внутри отбора, код 0).

Без фильтра `MftReaderTests.cs:18,32,45` вызывает чтение MFT реальных E: и C: при наличии прав. Из-за запрета сканирования машины эти три теста исключены из текущего прогона. Уточнение к предыдущему отчёту: тогда при 874/874 без пропусков эти тесты выполнялись, то есть прошлый общий прогон включал чтение MFT вопреки ограничению. В самих трёх тестах нет записи на тома.

Самопроверка: просмотрен diff, `git diff --cached --check` прошёл, проверен состав коммита.

```powershell
$paths = @('src/Gargantua.Core/Volume/MftRecord.cs','src/Gargantua.Core/Junk/Detectors/Giants.cs','src/Gargantua.Core/Devour/Squeezer.cs','tests/Gargantua.Tests/Volume/MftRecordTests.cs','tests/Gargantua.Tests/Junk/CacheAndTraceTests.cs','tests/Gargantua.Tests/Devour/DevourTests.cs')
git add -- $paths
git diff --cached --check
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Exclude named streams and weight WOF forecast samples equally" -- $paths
git log -1 --format='%H %P' --stat
```

## Ограничения

12 долей и куски до 1 МиБ дают приближение: малые файлы могут не попасть в выборку, содержимое внутри одного файла неоднородно, доступность и потоки могут измениться после описи. Фактическая экономия определяется при сжатии. Перенос флага дополнения проверен по коду и синтетической FILE-записи, без живой индексации.
