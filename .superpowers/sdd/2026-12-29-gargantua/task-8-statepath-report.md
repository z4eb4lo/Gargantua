# Задача 8. Проверка предков каталога описей

`gargantua-release`: `d43031f3d3250dfcacb09a072a742e775ca767b2` → `7b2431660f35d846825823d156315afe0897deb4`. До работы и после коммита `git status -sb` чист. Изменены только четыре файла.

## Причина и исправление

- `src/Gargantua.Core/Devour/Quarantine.cs`: запрос атрибутов конечного пути до закрепления родителей и общий перехват исключений отсутствия позволяли принять непроходимый путь за пустой карантин. Теперь `PinExistingParents(Record("list"), out …)` проверяет также `quarantine`. Только подтверждённое отсутствие даёт пустой список имён с дальнейшей проверкой `AllTargetsRecorded`. Ошибки проверки и перечисления прерывают строгое чтение, в свободном вызывают сигнал неполноты и выход без повторного обращения.
- `tests/Gargantua.Tests/Devour/ManifestTests.cs`: шесть вариантов на `OnDisk` с отдельным `vault`: файл и junction на трёх уровнях, чтение до создания, отказ, сохранность цели, освобождение и повтор после восстановления.
- `tools/Deployment.ps1`: открытие только конечной папки с допуском кодов 2 и 3 пропускало файл или переход выше неё. Теперь от корня локального диска каждый компонент проверяется по удерживаемому дескриптору. Только код 2 под закреплённым родителем означает отсутствие. Для состояния и описей удержание продолжается до конца проверки журналов, для хранилища — до конца перечисления. Освобождение при отказе открытия и в `finally`.
- `tools/check-install.ps1`: четыре сценария для предков состояния и хранилища. На копиях проверены отказ, совпадение хешей файлов и двух ярлыков, сохранность подставной задачи и образцов, переименование родителя и успешное удаление при его отсутствии.

## Испытания

Из `C:\Users\user\Gargantua` перед запусками:

```powershell
. 'D:\AppCaches-user\Temp\opencode\g2.ps1'
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Сеанс игры отсутствовал, ожидающих изменений оборудования не было. Один запущенный экземпляр Gargantua оставлен без изменений.

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.ManifestTests
$env:npm_config_offline='true'
& '.\tools\check-install.ps1' -Published 'C:\Users\user\Gargantua\bin\loadercheck-8d69406'
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

Журналы рядом, префикс `statepath-fix-`:

| Журналы | Результат |
|---|---|
| `red-net.log`, `green-net.log` | До исправления 4/57 отказа: ноль сигналов вместо одного на двух верхних уровнях. После 57/57. |
| `red-ps.log`, `green-ps.log` | До исправления 4/30 отказа: тестовые копии удалялись во всех новых сценариях. После 30/30. |
| `classes.log`, `suite.log` | До общего запуска проверено отсутствие `MftReaderTests` в списке. 921/921, ошибок и пропусков нет. |
| `syntax.log` | Windows PowerShell 5.1.26100.10248: `Parser.ParseFile` без ошибок, первые три байта обоих файлов 239,187,191. Два подключения `Deployment.ps1` с открытием и освобождением каталога в одной сессии. |

`git diff --check`, выборочный `git add -- <четыре пути>`, `git diff --cached --check` успешны. Выполнен `git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Проверять предков карантина до вывода об отсутствии описей и удаления программы" -- <четыре пути>`.

## Границы

Испытания на рабочем дереве перед коммитом. Независимая пересборка и `StatePathProof` на итоговом SHA остаются ведущему. Реальный `install.ps1`, планировщик, индексация томов и UI не запускались. Внешняя документация не запрашивалась. Проверены последствия отказов без сплошной трассировки файловых операций. Конкурентное изменение атрибутов при совместной записи `FileTree.Open` и изменения после освобождения дескрипторов не проверялись.

## Раунд 5/5 — I1, повторное подключение после обновления

`gargantua-release`: `7b2431660f35d846825823d156315afe0897deb4` → `b7ce98c5163dbe897212848072e9c5e59ee9d954`. В `tools/Deployment.ps1` тип цепочки получил имя `Gargantua.DeploymentDirectoryChain`. Ранее проверка имени находила уже загруженный `DeploymentDirectory`, чей `Open` возвращал `SafeFileHandle` без `Exists`. Из-за этого удаление пропускало проверки содержимого.

В `tools/check-install.ps1` добавлены три проверки: `Старый тип: опись`, `Старый тип: журнал`, `Старый тип: хранилище`. Все каталоги существуют, в каждом опыте только одна причина отказа. Проверяются сообщение, хеши EXE, DLL и обоих ярлыков, подставная задача, настройки и содержимое образца. В чистой сессии три проверки запускаются в отдельном Windows PowerShell с минимальным типом, возвращающим пустой `SafeFileHandle` до подключения нового скрипта. Если старый тип уже загружен, проверки используют его в текущем процессе.

Из корня перед каждым прогоном:

```powershell
$env:npm_config_offline='true'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

До исправления запуск с `-LegacyDirectoryOnly`, после — без ключа в двух отдельных процессах. Только во втором перед обычным запуском:

```powershell
$hash=(Get-FileHash 'D:\AppCaches-user\Temp\opencode\live7f246\Deployment-d43031f.ps1' -Algorithm SHA256).Hash
if ($hash -ne 'F296FEB10E2FDDD8D1E013198DB71CFF87ADBFFE4AA8FFB328616E617B3422CB') {throw 'hash'}
. 'D:\AppCaches-user\Temp\opencode\live7f246\Deployment-d43031f.ps1'
$handle=Open-GargantuaDirectory 'D:\AppCaches-user\Temp\opencode\live7f246'
try {
    if ($handle -isnot [Microsoft.Win32.SafeHandles.SafeFileHandle] -or $handle.IsInvalid) {throw 'handle'}
} finally {$handle.Dispose()}
```

Общая команда: `& '.\tools\check-install.ps1' -Published 'C:\Users\user\Gargantua\bin\loadercheck-8d69406'`.

| Журнал | Вывод |
|---|---|
| `statepath-round5-red.log` | 0/3, трижды «Удаление разрешено», код 1. |
| `statepath-round5-clean.log` | PID 26612: отдельно 3/3, затем исходные 30/30. |
| `statepath-round5-old.log` | PID 27904: SHA-256 совпал, получен `SafeFileHandle`, 33/33 в той же сессии. |
| `statepath-round5-syntax.log` | Windows PowerShell 5.1.26100.10248, `Parser.ParseFile` без ошибок, UTF-8 BOM 239,187,191 у обоих файлов; два подключения, открытия и освобождения цепочки. |

`git diff --check`, `git add -- tools/Deployment.ps1 tools/check-install.ps1`, `git diff --cached --check` успешны. Выборочный `git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Отделить тип цепочки каталогов от прежнего дескриптора при обновлении" -- tools/Deployment.ps1 tools/check-install.ps1`. До изменений и после коммита дерево чистое.

Проверки перед коммитом на копиях. `ReadState` каждый раз показал отсутствие игровой сессии и ожидающих изменений оборудования. Работающий экземпляр оставлен без изменений. Без прогонов .NET, реального планировщика, установки, пользовательского карантина и сети. Минимальный тип моделирует только форму результата; подлинный старый скрипт проверен отдельно.
