# Задача 8 — диагностика завершения читателя: DONE

`gargantua-release`: `d64efbc2596d929a05c0a0a53b88d6f1ed024bf8` → `3b343aad88601994581bd6f998581708099a0c58`. Изменён только `Busy_file_reports_both_readers_without_counting_a_deletion` в `tests/Gargantua.Tests/Devour/DevourTests.cs`.

Прежде `Assert.Equal(0, reader.ExitCode)` в `finally` заменял исключение основной проверки. Теперь `finally` закрывает stdin и даже при исключении закрытия выполняет ожидание до 5 с. При тайм-ауте `Kill()` вызывается только на созданном тестом `reader`, затем ожидание до 5 с. Проверки завершения, отсутствия принудительной остановки и кода 0 выполняются после `finally` при успехе основной части. Сохранены `using`, ожидание `ready` до 15 с, проверка пути, обоих имён, нулевых счётчиков и содержимого.

## Запуски

Из `C:\Users\user\Gargantua` перед каждым из семи запусков:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Все семь раз код 0, `in session: none, pending hardware change: False, running Gargantua: 1`. Журналы рядом с отчётом содержат вывод dotnet через `2>&1 | Tee-Object`. Команды по порядку (первая выполнена четыре раза):

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -method Gargantua.Tests.Devour.RemoverTests.Busy_file_reports_both_readers_without_counting_a_deletion
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.RemoverTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

| Журнал | Условия и результат |
|---|---|
| `reader-finish-before.log` | Временный PowerShell выводил `primary-failure` вместо `ready`, ждал EOF, освобождал файл и выполнял `exit 37`. Видно только 0 / 37, строка 247. |
| `reader-finish-after.log` | Тот же отказ после правки: `Expected: "ready"`, `Actual: "primary-failure"`, строка 230. |
| `reader-finish-code.log` | Возвращён `ready`, оставлен `exit 37`: после проверки двух читателей виден отказ 0 / 37, строка 254. |
| `reader-finish-forced.log` | Вместо `exit 37` временный `Start-Sleep -Seconds 10` после освобождения файла. Через 5,420 с `Reader required forced termination.` на строке 253; предшествующая проверка выхода после Kill прошла. |
| `reader-finish-class.log` | Временные изменения удалены. Реальная пара читателей в тесте, 22/22, 0,756 с. |
| `reader-finish-list.log` | 64 строки, `RemoverTests` присутствует, поиск `MftReaderTests` не дал совпадений. Проверено до общего запуска. |
| `reader-finish-suite.log` | 897/897, 29,673 с, без MFT. |

Каждый из первых четырёх запусков: код 1, один ожидаемый отказ из одного теста. Остальные команды: код 0. Во всех прогонах Errors, Skipped, Not Run равны 0. Освобождение проверялось через ожидание своего процесса и результаты тестов, без внешнего обхода процессов. Тайм-аут чтения `ready` и исключения системных операций закрытия/остановки отдельно не моделировались; исключения самих операций в `finally` могут прервать передачу первичной ошибки.

Проверены `git diff`, `git add -- tests/Gargantua.Tests/Devour/DevourTests.cs`, `git diff --cached --stat` (+11/−5, один файл), `git diff --cached --check` (код 0). Коммит:

```powershell
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Preserve the two-reader test failure when the helper exits unsuccessfully" -- tests/Gargantua.Tests/Devour/DevourTests.cs
```

После коммита рабочее дерево чистое. Полный прогон с MFT оставлен ведущему. Реальный карантин, пользовательские приложения, игру, оборудование и UI не трогал, сканирование и публикацию не выполнял. Context7 после указанного 401 не повторял.
