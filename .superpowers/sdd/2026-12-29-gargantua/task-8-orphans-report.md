# Задача 8 — остатки карантина: DONE

Ветка `gargantua-release`, до `c58cb952dd253c5dd1c7526ffafee21a25dd513e`, после `c39afc4a14dc5b1b91a58ebf994b9330190e3e2a`. Исходное дерево и дерево после коммита чистые. `git diff --check` и `git diff --cached --check` без замечаний. Выборочные `git add --` и `git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Блокировать очистку и удаление программы при потере описей карантина" --` с шестью путями ниже. `git show --format='%H %P' --name-only HEAD` подтвердил родителя и полный состав:

- `src/Gargantua.Core/Devour/Quarantine.cs` — при отсутствии папки описей проверка продолжается. На переданном пути либо доступных фиксированных NTFS сопоставляются адреса целей с `Held.At` без учёта регистра. Закрепляются служебные папки `FileTree.PinParents`, перечисление включает скрытые элементы, внутрь целей не заходит. При сомнениях единый признак неполноты, строгий отказ `Reserved`, блокировка `Purge`, доступный возврат по однозначным записям. Новых сообщений с путями и записей в журнал при обходе нет.
- `tests/Gargantua.Tests/Devour/ManifestTests.cs` — временные файлы `OnDisk`, потеря всех копий одной порции и каталога описей целиком после `Swallow`, отказ новой очистки и удаления известной порции, её возврат, возврат исходных описей с той же ревизией. Скрытый файл и пустая цель при совпадающих описях, старое имя, пустые служебные папки, отсутствие корня, junction к пустой группе.
- `tools/Deployment.ps1` — до переноса файлов и изменения задачи проверяются корни даже без состояния. Остановка при любом элементе корня, переходе вместо корня, ошибке доступа. Вложенные папки не открываются.
- `tools/check-install.ps1` — подмена перечисления только на временный корень, проверка двух вариантов потери состояния, скрытых данных, перехода и пустого корня. Контроль содержимого, хешей двух файлов и двух временных ярлыков, задачи в памяти.
- `README.md`, `docs/DESIGN.md` — правило удаления, подключение исходных дисков, сохранение данных и копий, ограничения возврата.

## Проверки

Перед каждым запуском тестов и проверкой PowerShell:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Каждый раз `in session: none`, `pending hardware change: False`, `running Gargantua: 1`. Команды (первые две проверки выполнены до и после изменения производственного кода):

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.ManifestTests
$env:npm_config_offline='true'
& '.\tools\check-install.ps1' -Published 'C:\Users\user\Gargantua\bin\loadercheck-8d69406'
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

| Журнал рядом с отчётом | Результат |
|---|---|
| `orphan-fix-red-net.log` | 6 из 47 упали: 4 раза отсутствовал флаг, 2 раза не было ожидаемого строгого отказа (старое имя и переход). Код 1. |
| `orphan-fix-red-ps.log` | 21 прошла, 3 ошибочно разрешили удаление (нет состояния, нет описей, переход). Исключение, код 1. |
| `orphan-fix-green-net.log` | 47/47, код 0. |
| `orphan-fix-ps-syntax.log` | PowerShell 5.1.26100.10248, `Parser.ParseFile` без ошибок, первые три байта обоих файлов `EF-BB-BF`. |
| `orphan-fix-green-ps.log` | 24/24, код 0. |
| `orphan-fix-classes.log` | `Select-String` по `MftReaderTests` дал 0 совпадений; проверено до общего прогона. |
| `orphan-fix-suite.log` | 893/893, ошибок и пропусков нет, код 0. |

## Границы

Реальное перечисление хранилищ, отказ ACL на реальном диске и отключённые диски не проверялись. На отключённых носителях остатки не обнаруживаются. Пустая служебная папка разрешена движком, но блокирует удаление программы. В PowerShell проверка типа корня и чтение его списка выполняются раздельно, без закрепления от конкурентной подмены. Проверка размещения использовала копии старой сборки без запуска приложения. `install.ps1` только читался. Реальная установка, реальный карантин, процессы и настройки не изменялись. Внешний OrphanProof и ревью оставлены ведущему по заданию.

## Раунд 4 — task-8-findings-8.md

`gargantua-release`: `c39afc4a14dc5b1b91a58ebf994b9330190e3e2a` → `d64efbc2596d929a05c0a0a53b88d6f1ed024bf8`. `git diff --cached --check` чисто. Выборочный локальный коммит пяти разрешённых файлов, рабочее дерево чистое. Отчёт и журналы в игнорируемой папке задания.

- I1. В `Deployment.ps1` каталог состояния, его `quarantine` и каждый корень хранилища открываются через `CreateFileW` с `OPEN_REPARSE_POINT`, `BACKUP_SEMANTICS` и `FileShare.Read`. Тип проверяется по удерживаемому дескриптору. Пропускаются только ошибки открытия 2 и 3. Дескрипторы освобождаются и при отказе. В `check-install.ps1` тест «Корень закреплён при перечислении и освобождён после отказа» в копии тела функции вставляет попытку `Directory.Move` в вычисление аргумента `GetFileSystemEntries`. Проверяет блокировку, последующее переименование, содержимое, хеши и задачу. «Запрет чтения хранилища не равен отсутствию» проверяет отказ при Deny ListDirectory и успешный повтор после снятия правила.
- I2. В `Quarantine.cs` оба пути закрепляют родителей до `AlreadyPurged`, обращения к цели и диагностики занятости. При отказе закрепления диагностика по адресу исключена. `FileTree.PinExistingParents` нужен для удержания существующего префикса при отсутствии следующего компонента (только ошибка 2): прежний метод освобождал все дескрипторы при любой ошибке. Возврат сверяет идентичность исходного объекта; при прерванном удалении и отсутствующем родителе описи сохраняются. `Restore_keeps_both_records_when_a_returned_items_parent_is_a_junction` проверяет корень, порцию и группу, ревизию обеих копий и повтор после снятия перехода. `Restore_recognizes_the_original_before_creation_of_the_group` проверяет прерванный перенос.

Перед каждым запуском выполнялись первые три строки, код idle 0, `in session: none`, `pending hardware change: False`. Команды проверок:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.ManifestTests
& '.\tools\check-install.ps1' -Published 'C:\Users\user\Gargantua\bin\loadercheck-8d69406'
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

Журналы `orphan-round4-*.log`:

| Суффикс | Результат |
|---|---|
| `red-net`, `red-ps3` | До исправлений 3/51 отказа (пустой `Failed` при junction), 1/25 отказ («Корень удалось переименовать перед чтением»). Код 1 в обоих случаях. |
| `green-net`, `green-ps`, `green-ps3` | 51/51; 25/25, затем 26/26 с ACL. Код 0. |
| `syntax2`, `syntax3` | Windows PowerShell 5.1.26100.10248, `Parser.ParseFile` 0 ошибок, `EF-BB-BF` у обоих файлов; повторное подключение и открытие каталога проверены в `syntax2`. |
| `classes`, `suite` | Перед прогоном `Select-String` по `MftReaderTests`: 0 совпадений. 897/897, ошибок и пропусков нет, код 0. Включены регрессии `ReviewDisk` и `ManifestTests` для отсутствующего хранилища, прерываний, конфликтов и повторного возврата. |

Промежуточные сбои проверки: `red-ps` — относительный путь лога при смене папки, `red-ps2` — лишний `param` при инструментировании, `syntax` — не инициализирована переменная `[ref]`. Повторены после исправления команд и теста. `green-ps2` — исходный ACL без отметки изменения не снял тестовый запрет; правило снято явно, оставшиеся три пустые временные папки удалены без рекурсии (`cleanup`: `exists=False`), тест теперь снимает правило в `finally`.

Границы: проверка переименования синхронная, защищает на время чтения; содержимое после освобождения дескриптора может измениться. Родители системного пути LocalApplicationData выше каталога состояния отдельно не закрепляются. Использовались собственные временные данные, копии старой сборки и имитация планировщика. Реальные хранилища, установка, игра, аппаратные настройки и сканирование томов не использовались. Внешний OrphanProof остаётся ведущему.
