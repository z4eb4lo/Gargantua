using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gargantua.Core;
using Gargantua.Core.Audit;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;
using Gargantua.Core.Recorder;

namespace Gargantua;

/// Переводчик между интерфейсом и агентом: команда приходит как JSON, ответ и события уходят так же.
public sealed class Bridge : IDisposable
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DictionaryKeyPolicy = null,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    const int TargetsShown = 120;

    readonly Agent _agent;
    readonly Action<string> _send;
    readonly Action<string> _window;
    readonly IDisposable _pulse;
    readonly Dictionary<string, Func<JsonElement, object?>> _commands;
    readonly bool _preview;

    public Bridge(Agent agent, Action<string> send, Action<string> window, bool preview)
    {
        (_agent, _send, _window) = (agent, send, window);
        _preview = preview;
        _commands = new()
        {
            ["hello"] = _ => Hello(),
            ["scan"] = _ => { var r = agent.RunScan(p => Event("scan", new { p.Fraction, p.Stage, p.Files, Drives = p.Drives.ToDictionary(d => d.Key.ToString(), d => d.Value), Found = p.Found is { } f ? Show(f) : null })); return Show(r); },
            ["devour"] = x =>
            {
                var request = x.Deserialize<CleanupRequest>(Json) ?? throw new InvalidOperationException("Сначала выберите находки");
                var r = agent.Devour(request, p => Event("devour", p));
                return new { Report = Show(r), Scan = agent.Scan is { } s ? Show(s) : null, Quarantine = Batches(out var incomplete), QuarantineIncomplete = incomplete };
            },
            ["stop"] = _ => { agent.StopCurrent(); return null; },
            ["ignore"] = x => { agent.Ignore(Text(x, "id")); return agent.Settings; },
            ["forgive"] = _ => agent.Alone("сброс исключений", _ =>
            {
                agent.Change(s => s with { Ignored = [] });
                return agent.Settings;
            }),
            ["reveal"] = x => { Reveal(Text(x, "path")); return null; },
            ["quarantine"] = _ => agent.Quarantine.List().Select(Show),
            ["targets"] = x =>
            {
                var at = x.GetProperty("scanAt").GetDateTime();
                var id = Text(x, "id");
                if (agent.Scan is not { } scan || at.Kind != DateTimeKind.Utc || scan.At != at ||
                    scan.Findings.SingleOrDefault(f => f.Id == id) is not { } finding)
                    throw new InvalidOperationException("Список обновился. Откройте находку заново.");
                return Targets(finding, Offset(x, finding.Targets.Count));
            },
            ["batchItems"] = x =>
            {
                var id = Text(x, "id");
                var revision = Revision(x);
                if (revision.Length == 0 || agent.Quarantine.List().SingleOrDefault(b => b.Id == id) is not { } batch || batch.Revision != revision)
                    throw new InvalidOperationException("Опись изменилась или недоступна. Проверьте карантин заново.");
                return Items(batch, Offset(x, batch.Items.Count));
            },
            ["restore"] = x =>
            {
                var r = agent.Alone("возврат из карантина", _ => agent.Quarantine.Restore(Text(x, "id"), Revision(x)));
                Log.Write($"Возврат из карантина: возвращено {r.Returned}, переименовано {r.Renamed}, отказов {r.Failed.Count}");
                return new { r.Returned, r.Renamed, r.FirstRename, r.Failed, Quarantine = Batches(out var incomplete), QuarantineIncomplete = incomplete, Drives = Drives() };
            },
            ["purge"] = x =>
            {
                var t = agent.DiskWork("удаление из карантина", stop => agent.Quarantine.Purge(Text(x, "id"), null, stop, Revision(x)));
                Log.Write($"Удаление из карантина: файлов {t.Files}, пропущено {t.SkippedCount}");
                return new { t.Bytes, t.Files, t.SkippedCount, t.Skipped, Quarantine = Batches(out var incomplete), QuarantineIncomplete = incomplete, Drives = Drives() };
            },
            ["ignite"] = _ => { agent.Ignite(); return Quasar(); },
            ["extinguish"] = _ => { agent.Quasar.Extinguish(); return Quasar(); },
            ["settings"] = x => { agent.Change(s => Merge(s, x)); return agent.Settings; },
            ["autostart"] = x => { Autostart.Set(x.GetProperty("on").GetBoolean()); return Autostart.IsOn; },
            ["games"] = _ => Games(),
            ["background"] = _ => BackgroundScout.Look(agent.Watcher.Now?.Pid ?? 0),
            ["machine"] = _ => Machine(),
            ["repair"] = x => { agent.Repair(Text(x, "id"), false); return Machine(); },
            ["unrepair"] = x => { agent.Repair(Text(x, "id"), true); return Machine(); },
            ["bench"] = _ => agent.Measure((stage, fraction) => Event("bench", new { stage, fraction }), _preview),
            ["tune"] = _ => { var r = agent.Tune(s => Event("tune", s)); return new { Result = r, agent.Settings }; },
            ["xray"] = x => agent.Xray(x.GetProperty("seconds").GetInt32(), r => Event("xray", Show(r))) is var r ? Show(r) : null,
            ["sessions"] = _ => agent.Sessions.List(),
            ["session"] = x => agent.Sessions.Load(Text(x, "id"), out var revision) is { } s ? new { Session = s, Verdict = Verdict.Of(s), Revision = revision } : null,
            ["forget"] = x => { agent.Sessions.Delete(Text(x, "id"), Revision(x)); return agent.Sessions.List(); },
            ["open"] = x => { Open(Text(x, "what")); return null; },
            ["window"] = x => { _window(Text(x, "action")); return null; },
        };
        agent.Quasar.Changed += OnQuasar;
        agent.Quasar.Recorded += OnRecorded;
        var notified = false;
        _pulse = agent.Sensors.Listen(p =>
        {
            if (!notified && agent.Settings is { Error: { } error } safe)
            {
                Event("settingsLost", new { SettingsError = error, Settings = safe });
                notified = true;
            }
            Event("pulse", new { p.Cpu, p.Gpu, p.Memory, Screen = Display.Current(), Live = agent.Recorder.Live });
        });
    }

    public void Dispose()
    {
        _agent.Quasar.Changed -= OnQuasar;
        _agent.Quasar.Recorded -= OnRecorded;
        _pulse.Dispose();
    }

    void OnQuasar() => Event("quasar", Quasar());
    void OnRecorded(Session s) => Event("session", s with { Samples = [] });

    void Event(string name, object? data) => _send(JsonSerializer.Serialize(new { Event = name, Data = data }, Json));

    /// Команды выполняются в стороне, чтобы окно не замирало. Ошибка возвращается текстом, понятным человеку.
    public void Receive(string message)
    {
        using var doc = JsonDocument.Parse(message);
        var (id, name) = (doc.RootElement.GetProperty("id").GetInt32(), doc.RootElement.GetProperty("cmd").GetString() ?? "");
        var args = doc.RootElement.TryGetProperty("args", out var a) ? a.Clone() : default;
        if (!_commands.TryGetValue(name, out var run)) { Reply(id, null, $"Неизвестная команда {name}"); return; }
        // Даже при прямом обращении из отладчика доступны только просмотр, поиск и замеры.
        var changes = name is not ("hello" or "scan" or "stop" or "quarantine" or "targets" or "batchItems" or "machine" or "games" or "background"
            or "sessions" or "session" or "bench" or "xray" or "window");
        Task.Factory.StartNew(() =>
        {
            try
            {
                if (changes && _preview) { Reply(id, null, "Режим просмотра. Для изменений откройте программу без отладки."); return; }
                // Даже при потере settings.json доверенное окно должно позволять погасить уже работающий профиль.
                if (changes && name != "extinguish" && _agent.Settings.Error is { } error) { Reply(id, null, error); return; }
                Reply(id, run(args), null);
            }
            catch (OperationCanceledException) { Reply(id, null, "остановлено"); }
            catch (Exception e)
            {
                Log.Write($"Команда {name}: {e}");
                Reply(id, null, e.Message);
            }
        }, TaskCreationOptions.LongRunning);
    }

    void Reply(int id, object? data, string? error) => _send(JsonSerializer.Serialize(new { Reply = id, Data = data, Error = error }, Json));

    static string Text(JsonElement x, string name) => x.GetProperty(name).GetString() ?? "";
    static string Revision(JsonElement x) => x.TryGetProperty("revision", out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString() ?? "" : "";
    static int Offset(JsonElement x, int count) => x.TryGetProperty("offset", out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var n) && n >= 0 && n < count ? n : throw new InvalidOperationException("В списке нет такой страницы.");

    object Hello()
    {
        var settings = _agent.Settings;
        var sessions = _agent.Sessions.List();
        return new
        {
            Version = typeof(Bridge).Assembly.GetName().Version?.ToString(3), Preview = _preview || settings.Error is not null,
            CanExtinguish = !_preview, Settings = settings, SettingsError = settings.Error,
            Autostart = Autostart.IsOn, Quasar = Quasar(), Scan = _agent.Scan is { } s ? Show(s) : null,
            Sessions = sessions, Quarantine = Batches(out var incomplete), QuarantineIncomplete = incomplete,
            Games = Games(_agent.Library(), sessions), Bench = _agent.Measurements.List(),
            Drives = Drives(), LastMeal = _agent.LastMeal is { } meal ? Show(meal) : null,
        };
    }

    static object Drives() => DevourEngine.ReadSpace().Select(d => new { Letter = d.Key.ToString(), d.Value.Total, d.Value.Free });

    object Batches(out bool incomplete)
    {
        var failed = false;
        var batches = _agent.Quarantine.List(() => failed = true);
        incomplete = failed;
        return batches.Select(Show);
    }

    object Machine()
    {
        var f = _agent.Facts();
        var error = _agent.Quasar.Engine.JournalError ?? _agent.Repairs.Error;
        var checks = Auditor.Judge(f).Select(c => c with { Fix = error is null ? c.Fix : null, CanUndo = error is null && _agent.Repairs.CanUndo(c.Id) });
        if (error is not null)
            checks = checks.Prepend(new Check("rollback", "system", "Возврат настроек", Grade.Bad, "правки заблокированы", error));
        return new { f.CpuName, f.Cores, f.Threads, f.Firmware, f.Gpu, f.GpuPower, f.Screen, f.BestHz, f.Disks, f.GameDrive, Checks = checks };
    }

    object Quasar()
    {
        var q = _agent.Quasar;
        return new
        {
            q.Mood, q.ByHand, q.Since, Game = q.Game is { } g ? new { g.Game.Id, g.Game.Name } : null, q.Report,
            Stages = q.Engine.Stages.Select(s => new { s.Id, s.Title, s.About }),
        };
    }

    object Games() => Games(_agent.Library(), _agent.Sessions.List());

    internal static object Games(IReadOnlyList<Game> games, IReadOnlyList<Session> sessions)
    {
        var played = sessions.GroupBy(s => s.GameId).ToDictionary(g => g.Key, g => g.Sum(s => (long)s.ActiveSeconds));
        // Установок может быть несколько, правило автозапуска общее.
        return games.DistinctBy(g => g.Id).Select(g => new { g.Id, g.Name, g.Source, Seconds = played.GetValueOrDefault(g.Id) });
    }

    /// Интерфейс присылает только изменившиеся поля.
    static AppSettings Merge(AppSettings s, JsonElement x)
    {
        bool Has(JsonElement e, string name, out JsonElement v) { v = default; return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v); }
        if (Has(x, "sound", out var sound)) s = s with { Sound = sound.GetBoolean() };
        if (Has(x, "reducedMotion", out var calm)) s = s with { ReducedMotion = calm.GetBoolean() };
        if (!Has(x, "quasar", out var q)) return s;
        var z = s.Quasar;
        if (Has(q, "off", out var off)) z = z with { Off = off.Deserialize<HashSet<string>>(Json)! };
        if (Has(q, "auto", out var auto)) z = z with { Auto = auto.Deserialize<HashSet<string>>(Json)! };
        if (Has(q, "gpuWatts", out var watts)) z = z with { GpuWatts = watts.GetInt32() };
        if (Has(q, "coreOffset", out var core)) z = z with { CoreOffset = Math.Clamp(core.GetInt32(), 0, 600) };
        if (Has(q, "memoryOffset", out var memory)) z = z with { MemoryOffset = Math.Clamp(memory.GetInt32(), 0, 4000) };
        if (Has(q, "record", out var record)) z = z with { Record = record.GetBoolean() };
        return s with { Quasar = z };
    }

    static object Show(ScanResult r) => new
    {
        r.At, r.Seconds, r.Files, r.Folders, r.Selected, r.Everything, Drives = r.Drives.Select(d => new { Letter = d.Letter.ToString(), d.Total, d.Free, d.Files }), Findings = r.Findings.Select(Show),
    };

    // У hello и продолжения списка одинаковая сортировка, в том числе при равных размерах.
    static object Targets(Finding f, int offset) => f.Targets.OrderByDescending(t => t.Bytes).Skip(offset).Take(TargetsShown)
        .Select(t => new { t.Path, t.IsDir, t.Bytes, t.Twin });
    static object Items(Batch b, int offset) => b.Items.Skip(offset).Take(TargetsShown).Select(i => i.From);

    static object Show(Finding f) => new
    {
        f.Id, f.Kind, f.Family, f.Title, f.Why, f.After, f.Facts, f.Tier, f.Confidence, f.Bytes, Gain = ScanResult.Gain(f), f.Files, f.Touched, f.Method, f.Selected, f.BytesAfter, f.Anchor,
        Recipe = f.Recipe?.Path, TargetCount = f.Targets.Count, Targets = Targets(f, 0),
    };

    static object Show(DevourReport r) => new
    {
        r.At, r.Seconds, r.Freed, r.Held, r.Outcomes, Eaten = r.Outcomes.Sum(o => o.Bytes),
        Drives = r.Drives.Select(d => new { Letter = d.Key.ToString(), d.Value.Before, d.Value.After, d.Value.Total }),
    };

    static object Show(Batch b) => new { b.Id, b.Revision, b.Kind, b.Title, b.At, b.Pending, b.Partial, b.Bytes, b.Files, Items = Items(b, 0), Count = b.Items.Count };

    static object Show(LatencyReport r) => new { r.Seconds, r.Calls, r.Worst, Drivers = r.Drivers.Take(14) };

    static void Reveal(string path)
    {
        while (path.Length > 3 && !File.Exists(path) && !Directory.Exists(path)) path = Path.GetDirectoryName(path) ?? "";
        if (path.Length == 0) return;
#if WINDOWS
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
#else
        // Проводника на Linux нет: открываем папку, где лежит находка.
        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (folder is { Length: > 0 }) Process.Start("xdg-open", $"\"{folder}\"")?.Dispose();
#endif
    }

    static void Open(string what)
    {
        var target = what switch
        {
#if WINDOWS
            "features" => Path.Combine(Environment.SystemDirectory, "OptionalFeatures.exe"),
#else
            "features" => "/usr/share/applications",
#endif
            "log" => Home.At("log.txt"),
            "home" => Home.Folder,
            _ => throw new InvalidOperationException("Открыть нечего"),
        };
#if WINDOWS
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
#else
        Process.Start("xdg-open", $"\"{target}\"")?.Dispose();
#endif
    }
}
