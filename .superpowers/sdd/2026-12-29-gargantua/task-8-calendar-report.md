# Задача 8 — календарная граница, M1

DONE. `gargantua-release`, чистый `783e9a0dad80d296cb9e081d150e903175c152bb` → `65644a9cbc5f019a858ca9d70b381642543224cb`.

`future-date-cause.log` фиксирует переход 30 → 31 декабря 2026 года. В `ago()` разность местных дат для завтрашней полуночи равна −1. Условие `days < 1` относило её к сегодняшнему дню. Замеры напрямую показывали ответ `ago()`, архив по нему выбирал подпись. Теперь для отрицательной разности вызывается `day(iso)`, для нуля возвращается «сегодня». Расчёт дней, вчерашние и более старые даты, локаль и пробелы сохранены.

## Порядок и результаты

Перед каждым из четырёх запусков из `%USERPROFILE%\Gargantua`:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE) {exit $LASTEXITCODE}
```

Везде код 0, `in session: none, pending hardware change: False, running Gargantua: 1`. Сценарий дополнительно проверял idle перед каждым тестом. Вывод сохранялся через `Tee-Object`, журналы рядом с отчётом.

1. Добавил только проверки в `tools/check-ui.mjs` и `tools/check-blackbox.mjs`. Дата строится из местных года, месяца и числа плюс один. Для сравнения использован свой список месяцев, при смене года добавляется год. Проверяется вся видимая строка замера и первой сессии с нормализацией пробелов, включая 00:00 и отсутствие «сегодня». Старые данные и проверки сохранены.
2. `& 'D:\AppCaches-user\Temp\opencode\live7f246\accept-ui.ps1' -Run 'future-red' -Scenarios @('ui','blackbox')` — код 1. `ui exit=1 count=80`: вместо «31 декабря в 00:00» получено «сегодня в 00:00» (AssertionError). `blackbox exit=1 count=114`: вместо «31 декабря, 00:00» получено «сегодня, 00:00» во всех трёх размерах окна. Других проблем в результатах нет. Журналы `future-red-ui.log`, `future-red-blackbox.log`, `future-red-summary.log`.
3. Исправил `ui/src/lib/format.ts`. `& 'D:\AppCaches-user\Temp\opencode\live7f246\accept-ui.ps1' -Run 'future-green' -Scenarios @('ui','blackbox')` — код 0. `ui exit=0 count=80`, `blackbox exit=0 count=114` (по 38 при 1100×700, 1704×1032, 2560×1440). `Checks in passing scenarios: 194. Failed scenarios: 0.` Все `problems` пусты. Журналы `future-green-ui.log`, `future-green-blackbox.log`, `future-green-summary.log`.
4. Из `ui` последовательно: `npm run check --silent` — код 0, `svelte-check found 0 errors and 0 warnings` (`future-check.log`); `npm run build` — код 0, 221 модуль, 573 мс (`future-build.log`). Консоль также сообщила об экспериментальной поддержке TypeScript 7 и стандартной конфигурации Svelte.

## Самопроверка и ограничения

Просмотрен diff. `git diff --cached --check` — код 0. `git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m "Show calendar dates for future measurements and sessions" -- tools/check-ui.mjs tools/check-blackbox.mjs ui/src/lib/format.ts`. `git show -1 --stat` подтвердил родителя и только эти три файла (+20/−1).

Только изолированный стенд 9333/5199, синтетические записи. Системное время, рабочие данные и запущенную программу не менял. Переход года, сутки в 23/25 часов и полный набор остаются за ведущим. Запрос Context7 по Date после указанного в задании отказа 401 не повторял.
