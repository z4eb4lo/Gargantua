# Задача 8 — точность аппаратного отчёта

**DONE.** Ветка `gargantua-release`, база `76b621ab35811c4eb1d7e3f89e8961622ca2cfef`, локальный коммит `cfe62907da40fed3457a600f5caafa2e03542c4e`. Первая проверка перед полным прогоном обнаружила `in session: genshin, pending hardware change: True`. Работу приостановили до сообщения координатора о завершении игры. После повторного `idle` с кодом 0 полный набор выполнен один раз.

## Журнал

`git -C Gargantua status -sb`, `git -C Gargantua rev-parse HEAD`: на старте изменены только чужие файлы UI и tools. Сверены `task-8-devices.md`, `task-8-brief.md`, `docs/DESIGN.md:114–126`, исходники и потребители. Перед тестами каждый раз:

```powershell
. D:\AppCaches-user\Temp\opencode\g2.ps1
& 'D:\AppCaches-user\Temp\opencode\live7f246\ReadState\bin\Release\net10.0-windows\ReadState.exe' idle
if ($LASTEXITCODE -ne 0) { exit 1 }
```

Для журналирования использован `Tee-Object .superpowers/sdd/2026-12-29-gargantua/devices-<этап>.log`, для тестов объединены потоки `2>&1`. Перед RED дополнительно перепроверен код `idle` (0). Логи находятся рядом с отчётом.

| Этап | Команда / файл | Результат |
|---|---|---|
| Проверка RED | `devices-idle-red.log` | Нет игровой сессии, нет ожидающего изменения |
| RED | `dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor -namespace Gargantua.Tests.Audit` → `devices-red.log` | Код 1; 181, из них 14 отказов, 0 ошибок, 0 пропусков |
| Проверка GREEN | `devices-idle-green.log` | Нет игровой сессии, нет ожидающего изменения |
| GREEN | Та же целевая команда → `devices-green.log` | Код 0; 181/181, 0 ошибок, 0 пропусков |
| Самопроверка | `git -C Gargantua diff --check -- src/Gargantua.Core/Audit tests/Gargantua.Tests/Audit` | Код 0 |
| Проверка перед полным набором | `devices-idle-full.log` | Остановка: Genshin, ожидающее изменение |
| Повторная проверка | `devices-idle-resume.log` | Код 0, `in session: none, pending hardware change: False` |
| Полный набор | `dotnet run --project tests/Gargantua.Tests -c Release --no-restore -- -noColor` → `devices-full.log` | Код 0; 818/818, 0 ошибок, отказов, пропусков и незапущенных, 28,658 с |

После паузы сверены HEAD, `git diff --stat` относительно базы и изменения четырёх файлов через `git diff -U0`. Проверены условия обработки пропусков, приоритет предупреждений и соответствие добавленных тестов исходным отказам. Код после GREEN не менялся. Из корня репозитория выполнены:

```powershell
git add -- src/Gargantua.Core/Audit/Auditor.cs src/Gargantua.Core/Audit/MachineFacts.cs src/Gargantua.Core/Audit/Firmware.cs tests/Gargantua.Tests/Audit/AuditTests.cs
git --no-pager diff --cached --check
git --no-pager diff --cached --stat
git -c user.name=Gargantua -c user.email=gargantua@localhost commit -m 'Различать текущие, предельные и отсутствующие показания при аудите железа' -- src/Gargantua.Core/Audit/Auditor.cs src/Gargantua.Core/Audit/MachineFacts.cs src/Gargantua.Core/Audit/Firmware.cs tests/Gargantua.Tests/Audit/AuditTests.cs
git --no-pager show -1 --format='%H %P' --name-only cfe6290
git status -sb
```

Проверка индекса: код 0, замечаний нет. Коммит содержит только четыре указанных файла, +145/−32, родитель совпадает с базой. Изменения README, docs, tools и UI остались в рабочем дереве координатора. Отчёт и журналы в коммит не включены. Отправки в удалённый репозиторий не было.

## Воспроизведение и исправления

Сначала изменён только `tests/Gargantua.Tests/Audit/AuditTests.cs`. Все 14 новых случаев упали на исходной логике. Существующие проверки сохранены. После изменений в трёх производственных файлах все случаи прошли.

| Тест | Причина RED и проверка GREEN |
|---|---|
| `FirmwareTests.Missing_configured_speed_is_not_the_rated_speed` | Для нулевого и отсутствующего поля SMBIOS возвращалось 3200 вместо 0. `Firmware.Parse` сохраняет отдельно паспорт и фактическое поле. |
| `QuietCardTests.Missing_load_rules_out_a_quiet_window` | Вместо отсутствующего замера получалось 51 Вт при 0 %. `MachineReader.Quiet` требует все значения загрузки в диапазоне 0–4; проверены замер перед сценой, пара при 5 % и отсутствие всех пар. Существующий тест пропуска мощности при известной загрузке прошёл. |
| `AuditorTests.Gpu_link_separates_current_generation_from_limit` | PCIe 4.0 вместо 1.0. Теперь 1.0 ×8, Note, максимум отдельно и пояснение о нагрузке; 4.0 ×8 у RTX 5050 остаётся Good. |
| `AuditorTests.Missing_current_generation_is_unknown` | Good при нуле сменился на Note без PCIe 0. |
| `AuditorTests.Small_bar_reports_measured_size_without_promising_frames` | Для 512 МБ выводилось 256 МБ с обещанием прироста. Теперь показан измеренный размер, состояние ReBAR по BAR1 остаётся оценкой. |
| `AuditorTests.Unknown_speed_does_not_diagnose_xmp` | Bad при пропуске скорости, теперь Note без нулевой скорости и вывода о XMP. При известной низкой скорости предложена проверка XMP. |
| `AuditorTests.Unlabelled_slots_do_not_prove_single_channel` | BANK 0/1 ошибочно давали Bad. Неясная маркировка даёт Note. |
| `AuditorTests.Two_mixed_sticks_are_not_four` | Два модуля назывались четырьмя. Сохраняются названия комплектов, распознаются `Controller0-ChannelA-DIMM0`, `ChannelB-DIMM1`. |
| `AuditorTests.Missing_volume_and_smart_do_not_imply_zero_free_bytes` | Good и вымышленные 0 Б заменены на Note. Подтверждённые нулевой остаток места и низкий ресурс по-прежнему дают Bad. |
| `AuditorTests.Partial_nvme_link_cannot_grade_the_slot` (3 случая) | Нет ширины → Warn, нет максимального поколения или максимальной ширины → Good. Теперь Note без ×0. |
| `AuditorTests.Unmapped_links_are_not_assigned_to_the_first_nvme` | Медленная линия ошибочно присваивалась E. Проверка слота выводится только для одного NVMe и одной линии. |
| `AuditorTests.Nvme_alone_does_not_rule_out_a_bottleneck` | По типу диска исключалось ограничение скорости. Теперь указаны тип и отсутствие измерения. |

## Ограничения

Сверка статическая: `ui/src/lib/hardware.ts` использует `pcieGen` и скрывает нулевой `actualMts` первого модуля, `ui/src/sections/iron/Checks.svelte` использует `part`, `grade`, `value`, `why`. Идентификаторы и модель сохранены. Отдельная подпись NVMe в `hardware.ts:29` фиксирована как «NVMe, PCIe 4.0»; скорость памяти в модели берётся с первого модуля, в отчёте — минимум по всем. UI вне области изменений. Для NVMe нет идентификатора соответствия линии диску. Вывод о каналах основан на маркировке слотов. Новые тесты синтетические; целевой набор включает существующие чтения оборудования. Приложение, Probe, нагрузочные пробы, npm, браузер, установка и внешние сервисы не запускались. Состояние пользователя не менялось вручную.
