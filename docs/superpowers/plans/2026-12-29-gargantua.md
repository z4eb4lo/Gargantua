# Гаргантюа Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Утилита под конкретный ПК: умная чистка дисков, обратимый игровой режим с автозапуском на Genshin, аудит железа и запись игровых сессий в кинематографичном интерфейсе.

**Architecture:** `Gargantua.Core` (движок без UI) → `Gargantua` (WinForms-хост с WebView2 и треем) → `ui` (Svelte 5 + Three.js, встроен в exe ресурсами). Детекторы работают по индексу тома в памяти, а не по файловой системе, поэтому тестируются на синтетике.

**Tech Stack:** .NET 10, WebView2 1.0.4443, xUnit v3, Svelte 5.63, Three.js 0.188, Vite 8.4.

**Spec:** `docs/DESIGN.md`

## Global Constraints

- Никаких изменений сети; процессы VPN/прокси не трогаются никогда.
- Ни одного хендла в процесс игры; FPS только через ETW.
- Удаление только через `Remover` с `PathGuard`; junction удаляется как ссылка, содержимое цели не трогается.
- Эвристические находки только в карантин; сразу удаляется лишь пересоздаваемое.
- Каждая ступень квазара: Capture → Apply → Verify → Revert, запись в журнал до применения.
- Тексты интерфейса на русском, без эмодзи.
- На реальных данных пользователя во время разработки выполняются только чтение и обратимые действия.

## Review Focus

- Junction внутри удаляемого дерева: цель ссылки остаётся целой.
- Сбой питания в квазаре: следующий запуск возвращает исходные значения.
- Файл занят или нет прав: пропуск, честный отчёт, в счётчик не попадает.
- Файл изменился между сканом и чисткой: не удаляется.
- Жёсткие ссылки: объём не завышается; длинные и кириллические пути работают.

## Tasks

### Task 1: Индекс тома
**Files:** `src/Gargantua.Core/Volume/{MftRecord,VolumeIndex,IndexBuilder,MftReader}.cs`, тесты `VolumeIndexTests.cs`, `MftRecordTests.cs`
**Produces:** `VolumeIndex` (`Find(path)`, `PathOf(id)`, `Children(id)`, `TreeAlloc(id)`, `TreeFiles(id)`, `NewestWrite(id)`), `IndexBuilder.Add(...)`, `MftReader.Read(char drive, IProgress<double>)`, `Reclaim.Of(index, roots)`
- [ ] тест: дерево из синтетических записей даёт верные пути, суммы, даты
- [ ] тест: файл с двумя ссылками освобождает место, только если обе в наборе
- [ ] тест: разбор байтов FILE-записи (fixup, resident/non-resident, sparse, WOF, alias)
- [ ] проверка на C:, D:, E: против WizTree: расхождение по объёму < 1 %

### Task 2: Детекторы
**Files:** `src/Gargantua.Core/Junk/**`, тесты `Detectors/*.cs`
**Produces:** `IDetector.Detect(ScanContext)`, `Finding`, `ScanEngine.RunAsync`
- [ ] по тесту «находит» и «не трогает живое» на каждый детектор
- [ ] прогон на реальных дисках, список находок просмотрен глазами

### Task 3: Поглощение
**Files:** `src/Gargantua.Core/Devour/**`, тесты `RemoverTests`, `QuarantineTests`, `SqueezerTests`, `PathGuardTests`
**Produces:** `Remover.Delete`, `Quarantine.{Swallow,Restore,Purge}`, `Squeezer.{Predict,Compress}`, `DevourEngine.RunAsync`
- [ ] junction, занятый файл, read-only, длинный путь, изменившийся файл
- [ ] карантин: туда и обратно байт в байт
- [ ] сжатие: содержимое не меняется, место на диске уменьшается

### Task 4: Квазар
**Files:** `src/Gargantua.Core/Quasar/**`, `Gauge/**`, тесты `JournalTests`, `QuasarEngineTests`, `BackgroundPolicyTests`
**Produces:** `IStage`, `QuasarEngine.{IgniteAsync,ExtinguishAsync,RecoverAsync}`, `GameWatcher`, `GameLibrary`, `Nvml`, `NvApi`, `SensorHub`
- [ ] сбой ступени не мешает остальным, откат в обратном порядке, восстановление после краха
- [ ] на железе: применить → прочитать обратно → откатить → прочитать обратно

### Task 5: Чёрный ящик и аудит
**Files:** `src/Gargantua.Core/Recorder/**`, `Audit/**`, тесты `FrameStatsTests`, `VerdictTests`
- [ ] статистика кадров на известных рядах, вердикты на синтетических сессиях
- [ ] ETW ловит кадры реального D3D-приложения

### Task 6: Хост
**Files:** `src/Gargantua/**`
- [ ] окно без рамки, трей, один экземпляр, мост команд, выгрузка интерфейса, автозапуск

### Task 7: Интерфейс
**Files:** `ui/**`
- [ ] сцена, пять разделов, звук, комета; снимки экрана каждого раздела просмотрены

### Task 8: Сборка и приёмка
- [ ] publish одним exe, ярлык, README, полный прогон тестов, живая проверка, независимое ревью
