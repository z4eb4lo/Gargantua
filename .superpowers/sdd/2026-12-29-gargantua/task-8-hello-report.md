# Задача 8: единый снимок архива в hello — DONE

`gargantua-release`, база `a6f671336e64dc77e9525e0f20bb14e2e1b0785b`, коммит `dcfaaf2`.

В `src/Gargantua/Bridge.cs` метод `Hello()` один раз получает локальный список сессий и передаёт его в `Sessions` и `Games(_agent.Library(), sessions)`. Отдельная команда `games`, формат архива, чтение и контракты команд сохранены.

В `tests/Gargantua.Tests/Host/SettingsBridgeTests.cs` добавлен `Hello_uses_the_same_recordings_for_the_archive_and_game_time`. В непараллельной коллекции `Isolated` сохраняет синтетическую запись `genshin` с одной активной секундой. Дескриптор открыт только на чтение с `FileShare.None`. Обработчик `FirstChanceException` закрывает его при `IOException` с `0x80070020` из `FileTree`. Подписка ограничена первым запросом, отписка в `finally`. Проверка `IsClosed` выполняется после отписки. Таймеры и изменения рабочего кода для тестирования не потребовались.

## Проверки

Перед каждым из трёх прогонов отдельно выполнялось:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit 1}
```

Все три раза код 0: `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1.` Уже запущенный хост не трогал.

Команды в порядке выполнения (между RED и GREEN внесена правка `Hello()`):

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Host.SettingsBridgeTests 2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/hello-archive-red.log
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Host.SettingsBridgeTests 2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/hello-archive-green.log
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor 2>&1 | Tee-Object .superpowers/sdd/2026-12-29-gargantua/hello-archive-full.log
```

| Журнал рядом с отчётом | Результат |
|---|---|
| `hello-archive-red.log` | Код 1, одно падение из 34, строка 206: ожидалось 0 секунд, получено 1. Проверки активной секунды, закрытия дескриптора и пустого архива прошли. |
| `hello-archive-green.log` | Код 0, 34/34. Первый ответ: пустой архив, 0 секунд. Следующий: одна запись с ожидаемым ID, 1 секунда. Отдельный `games`: 1 секунда. Между запросами пустой снимок не сохраняется. |
| `hello-archive-full.log` | Код 0, 868/868, ошибок и пропусков нет. |

Самопроверка: просмотрен diff, в индексе только два заданных файла, `git diff --cached --check` завершился с кодом 0.

```powershell
git add -- src/Gargantua/Bridge.cs tests/Gargantua.Tests/Host/SettingsBridgeTests.cs
git diff --cached --check
git diff --cached --stat
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Use one session snapshot for the archive and game time in hello" -- src/Gargantua/Bridge.cs tests/Gargantua.Tests/Host/SettingsBridgeTests.cs
```

Ограничения: тест зависит от кода ошибки Windows и места исключения в `FileTree`. Проверка выполнена на .NET 10.0.16 в рабочем дереве с существующими сторонними изменениями. Игру и хост не запускал, живых проверок и изменений стенда не проводил. По указанию задания после 401 Context7 повторно не запрашивал.
