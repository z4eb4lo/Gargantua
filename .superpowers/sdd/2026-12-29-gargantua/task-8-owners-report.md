# Задача 8: владельцы занятого файла — DONE

`gargantua-release`: `a5e4f6a0dd6222477c9ec85a171a428ad42bef5d` → `c58cb952dd253c5dd1c7526ffafee21a25dd513e`. Рабочее дерево чистое до работы и после коммита.

## Причина и исправление

В `src/Gargantua.Core/Devour/Remover.cs` изменён только `FileOwners`. По данным из задания `long` сдвигал FILETIME и увеличивал шаг массива с 668 до 672 байт. Теперь время представлено двумя `uint` (младшая, старшая части). Для непустого результата берётся один `Platform.ProcessList.Snapshot()` без путей. Имена `ShortName` берутся по совпадению PID и полного времени создания, пустые отбрасываются, повторения без учёта регистра исключаются. `GetProcessById` удалён. Сохранены предел 8, завершение сеанса в `finally` и общий ответ при сбоях диагностики. `Reason`, мониторинг и действия очистки не менялись.

## Проверки и журналы

Перед каждым из семи запусков:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Каждый раз: `Games: 9, in session: none, pending hardware change: False, running Gargantua: 1.` Старую программу не трогал.

```powershell
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class Gargantua.Tests.Devour.RemoverTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -list classes -class- Gargantua.Tests.Volume.MftReaderTests
dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -class- Gargantua.Tests.Volume.MftReaderTests
```

Вывод `2>&1 | Tee-Object` сохранён рядом с отчётом:

| Журнал | Результат |
|---|---|
| `busy-owners-red.log` | Сборка теста остановлена xUnit1051. Передал `Stop` в чтение stdout. |
| `busy-owners-red2.log` | Исходный код: единственное падение из 20 — «занят: Gargantua.Tests», отсутствует `powershell`. |
| `busy-owners-layout.log` | Новый шаг и снимок, пока сопоставление по PID: 20/20. |
| `busy-owners-match-red.log` | Два новых теста из 22 упали: ошибочно найден `other`, получены оба варианта `Reader` и `READER`. |
| `busy-owners-green.log` | После сверки времени и исключения повторов 22/22. |
| `busy-owners-list.log` | Проверено по списку и `Select-String`: `MftReaderTests` отсутствует. |
| `busy-owners-suite.log` | 887/887, ошибок и пропусков нет, 26,592 с. |

В `tests/Gargantua.Tests/Devour/DevourTests.cs` оставлен тест одного владельца. Новый тест открывает файл `OnDisk` только для чтения двумя читателями после создания. Проверены путь пропуска, оба имени, нулевые файлы и байты, исходный текст. Собственный Windows PowerShell запущен без окна, профиля и интерактивного режима, с постоянным сценарием, путём через окружение и перенаправлением трёх потоков. Готовность по stdout за 15 с максимум. В `finally` закрывается stdin, ожидание до 5 с, при тайм-ауте предусмотрено завершение только помощника и повторное ожидание до 5 с. Выход подтверждён кодом 0, включая запуск с падением проверки имени. Потоки освобождаются, каталог убирает `OnDisk`.

Сверены diff и состав индекса, `git diff --cached --check` вернул 0. Выборочный коммит:

```powershell
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Исправить чтение нескольких владельцев файла и сверять время запуска по снимку" -- src/Gargantua.Core/Devour/Remover.cs tests/Gargantua.Tests/Devour/DevourTests.cs
```

Реальные MFT, UI, игры и внешний `OwnerCheck` не запускались. Внешняя проверка оставлена ведущему. При недоступности снимка или превышении лимита остаётся общая причина пропуска.
