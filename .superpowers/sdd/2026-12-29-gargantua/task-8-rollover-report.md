# Задача 8: граница года — DONE

`%USERPROFILE%\Gargantua`, ветка `gargantua-release`. До: `b7ce98c5163dbe897212848072e9c5e59ee9d954`. После: `fadaa0a0f0ef548a83abe5d60fb5c136b3903751`. Дерево чистое до и после коммита.

## Причина и изменение

Тест вычислял полночь 31 декабря. При переходе через полночь до отрисовки `ago` уже считал сегодняшним днём 1 января. Из-за этого 30 декабря перестало быть вчерашним днём, а 1 января — будущей датой. Код приложения работал правильно.

В `tools/check-ui.mjs` и `tools/check-blackbox.mjs` каждая автономная `check()` фиксирует `new Date()` и `Date.now()` в тестовой странице на 31.12.2026 23:59:59,999 местного времени только на время проверок календаря. Конструктор с аргументами передаёт их исходному конструктору страницы. Сохранены `setHours(0, 0, 0, 0)`, вычитание 1 мс и календарное прибавление дня. Проверяются видимые подписи за 30 декабря в 23:59, сегодня в 00:00 и 1 января 2027 в 00:00. Ожидания заданы независимо от `format.ts`. `finally` возвращает исходный `window.Date`, в истории замеров также восстанавливает `app.bench`.

## Стенд и команды

`Get-NetTCPConnection -State Listen -LocalPort 5199,9333` и `Get-CimInstance Win32_Process` по владельцам: Vite PID 12428, Chrome PID 420 `--headless=new --remote-debugging-port=9333`, профиль `chrome-lab`. Проверка `/json` на `127.0.0.1:9333` в диагностике, перед живым прогоном и после него: одна страница `about:blank`.

Перед каждым запуском из корня:

```powershell
[Console]::OutputEncoding=[Text.Encoding]::UTF8
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

`Games: 9, in session: none, pending hardware change: False, running Gargantua: 1.` Код 0. Для `node --check` вывод кириллицы не требовался.

```powershell
git status -sb
git rev-parse HEAD
node 'D:\AppCaches-user\Temp\opencode\live7f246\date-rollover.mjs'
# После правок
node --check tools/check-ui.mjs
node --check tools/check-blackbox.mjs
node 'D:\AppCaches-user\Temp\opencode\live7f246\date-rollover.mjs'
& 'D:\AppCaches-user\Temp\opencode\live7f246\accept-ui.ps1' -Run 'rollover-fix-live' -Scenarios @('ui','blackbox')
git diff -w -U1
git add -- tools/check-ui.mjs tools/check-blackbox.mjs
git diff --cached --check
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Зафиксировать местное время на границе года в проверках замеров и полётов" -- tools/check-ui.mjs tools/check-blackbox.mjs
git log -1 --format='%H %P' --name-only
git status -sb
```

Оба `node --check` и `git diff --cached --check`: код 0, без сообщений. Коммит содержит только указанные два файла.

## Диагностика

Полный вывод через `Tee-Object` рядом с отчётом: `rollover-fix-before.log` (код 1, `Calendar scenarios with failed checks: 2 / 4.`), `rollover-fix-after.log` (код 0, `Calendar scenarios with failed checks: 0 / 4.`).

| Сценарий | changed до/после | Успех до | Успех после | restored до/после |
|---|---|---:|---:|---|
| ui, контроль | 0/0 | 80/80 | 80/80 | true/true |
| blackbox, контроль | 0/0 | 38/38 | 38/38 | true/true |
| ui, переход | 1/1 | 77/80 | 80/80 | true/true |
| blackbox, переход | 1/1 | 36/38 | 38/38 | true/true |

До исправления при переходе отказали проверки вчерашнего вечернего замера, истории вокруг полуночи и соседних записей полётов. Для будущего замера вместо «1 января 2027 в 00:00» получено «сегодня в 00:00», для полёта вместо «1 января 2027, 00:00» — «сегодня, 00:00». После исправления все `problems:[]`. После восстановления время страницы в контроле 31.12.2026 23:59:59, при переходе 01.01.2027 00:00:00, GMT+0200.

`rollover-fix-live-summary.log`:

```text
ui exit=0 count=80
blackbox exit=0 count=114
Checks in passing scenarios: 194. Failed scenarios: 0.
```

`rollover-fix-live-ui.log`: 80; `rollover-fix-live-blackbox.log`: по 38 на 1100×700, 1704×1032, 2560×1440. Все `problems:[]`, ошибок и предупреждений нет.

## Ограничения

Проверены два запрошенных сценария. Полный прогон остаётся ведущему. Исключение внутри `try` отдельно не провоцировалось; восстановление на этом пути проверено по коду. Выбрана постоянная граница года; эти фрагменты всегда проверяют будущую дату с годом. Context7 после указанного в задании 401 не повторялся. Системные часы, приложение, настройки и внешний стенд не менялись. Серверы оставлены запущенными. Без .NET-сборки, публикации, отправки или слияния.
