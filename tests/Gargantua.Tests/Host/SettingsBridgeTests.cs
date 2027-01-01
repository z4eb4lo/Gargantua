using System.Runtime.ExceptionServices;
using System.Text.Json;
using Gargantua.Core;
using Gargantua.Core.Audit;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Recorder;
using Gargantua.Tests.Devour;

namespace Gargantua.Tests.Host;

[CollectionDefinition("Изолированный агент", DisableParallelization = true)]
public sealed class AgentCollection;

[Collection("Изолированный агент")]
public class SettingsBridgeTests : OnDisk
{
    // У агента собственный каталог и пустая библиотека. Наблюдатель игр не запускаем.
    async Task Isolated(Func<Agent, Task> test, MonitorFake? monitor = null,
        Func<bool, CancellationToken, Measurement>? bench = null, bool standIn = true)
    {
        var saved = Home.Folder;
        try
        {
            Home.Folder = At("state");
            using var agent = new Agent(standIn ? At("Game.exe") : null, monitor is null ? null : [monitor], monitor is null ? null : [monitor])
                { Quarantine = new(At("state"), Scanned, At("vault")),
                    RunBench = (on, _, stop) => (bench ?? throw new InvalidOperationException())(on, stop) };
            await test(agent);
        }
        finally { Home.Folder = saved; }
    }

    static async Task<JsonElement> Ask(Agent agent, string command, bool preview = false, object? args = null)
    {
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var bridge = new Bridge(agent, json =>
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("reply", out _)) reply.TrySetResult(doc.RootElement.Clone());
        }, _ => { }, preview);
        bridge.Receive(JsonSerializer.Serialize(new { id = 1, cmd = command, args = args ?? new { } }));
        return await reply.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
    }

    [Fact]
    public async Task Every_quarantined_root_can_be_read_in_preview_only_for_the_version_on_screen()
    {
        var names = Enumerable.Range(1, 123).Select(i => $"Копия {i}.bin").ToArray();
        foreach (var name in names) Put(name);
        var q = new Quarantine(At("state"), Scanned, At("vault"));
        var batch = q.Swallow(Of(Method.Quarantine, [.. names.Select(n => Aim(n))]), out var tally, stop: Stop);
        Assert.Empty(tally.Skipped);
        Assert.Equal(123, batch.Items.Count);
        await Isolated(async agent =>
        {
            var shown = (await Ask(agent, "quarantine", true)).GetProperty("data")[0];
            var first = shown.GetProperty("items").EnumerateArray().Select(p => p.GetString()).ToArray();
            Assert.Equal(120, first.Length);
            Assert.Equal(123, shown.GetProperty("count").GetInt32());
            var id = batch.Id;
            var revision = shown.GetProperty("revision").GetString();
            var more = await Ask(agent, "batchItems", true, new { id, revision, offset = 120 });
            Assert.Null(more.GetProperty("error").GetString());
            Assert.Equal(batch.Items.Select(i => i.From), first.Concat(more.GetProperty("data").EnumerateArray().Select(p => p.GetString())));
            foreach (var invalid in new object[] { new { id, offset = 120 }, new { id, revision = "old", offset = 120 },
                         new { id, revision, offset = -1 }, new { id, revision, offset = 123 } })
                Assert.NotNull((await Ask(agent, "batchItems", true, invalid)).GetProperty("error").GetString());
            Assert.Equal(revision, Assert.Single(agent.Quarantine.List()).Revision);
            Assert.All(batch.Items, i => Assert.True(File.Exists(i.At)));
        });
    }

    [Fact]
    public async Task Finding_pages_preserve_the_size_order_ties_and_twin_of_the_exact_scan()
    {
        await Isolated(async agent =>
        {
            var targets = Enumerable.Range(0, 242).Select(i =>
                new Target(At($"файл-{i}"), false, i / 2, 1, i / 2, 0) { Twin = At($"оригинал-{i}") }).ToArray();
            var f = Of(Method.Quarantine, targets);
            var scan = new ScanResult(Scanned, 1, 242, 0, [], [f]);
            // Снимок выдачи без индексации дисков пользователя.
            typeof(Agent).GetProperty(nameof(Agent.Scan))!.SetValue(agent, scan);
            var hello = (await Ask(agent, "hello", true)).GetProperty("data").GetProperty("scan");
            var first = hello.GetProperty("findings")[0].GetProperty("targets");
            Assert.Equal(120, first.GetArrayLength());
            Assert.Equal(At("файл-123"), first[119].GetProperty("path").GetString());
            var scanAt = hello.GetProperty("at").GetString();
            var id = f.Id;
            var second = await Ask(agent, "targets", true, new { id, scanAt, offset = 120 });
            Assert.Null(second.GetProperty("error").GetString());
            var page = second.GetProperty("data");
            Assert.Equal(120, page.GetArrayLength());
            Assert.Equal(At("файл-120"), page[0].GetProperty("path").GetString());
            Assert.Equal(At("файл-121"), page[1].GetProperty("path").GetString());
            var last = (await Ask(agent, "targets", false, new { id, scanAt, offset = 240 })).GetProperty("data");
            Assert.Equal(2, last.GetArrayLength());
            Assert.Equal(At("оригинал-1"), last[1].GetProperty("twin").GetString());
            foreach (var invalid in new object[] { new { id, scanAt = Scanned.AddTicks(1), offset = 120 },
                         new { id = "other", scanAt, offset = 120 }, new { id, scanAt, offset = -1 },
                         new { id, scanAt = DateTime.SpecifyKind(Scanned, DateTimeKind.Unspecified), offset = 120 } })
                Assert.NotNull((await Ask(agent, "targets", true, invalid)).GetProperty("error").GetString());
            Assert.Same(scan, agent.Scan);
        });
    }

    [Theory]
    [InlineData("restore", "возврат")]
    [InlineData("purge", "удаление")]
    public async Task Quarantine_logs_only_confirmed_actions_with_batch_and_process(string command, string action)
    {
        const string personal = "личный-дневник.txt";
        Put(personal);
        await Isolated(async agent =>
        {
            var log = Home.At("log.txt");
            string[] Starts() => File.Exists(log)
                ? File.ReadAllLines(log).Where(line => line.Contains("Карантин: начало")).ToArray() : [];
            var batch = agent.Quarantine.Swallow(Of(Method.Quarantine, Aim(personal)), out _, stop: Stop);
            var id = batch.Id;
            var revision = Assert.Single(agent.Quarantine.List()).Revision;
            var denied = await Ask(agent, command, args: new { id, revision = revision + "0" });
            Assert.NotEmpty(denied.GetProperty("data").GetProperty(command == "purge" ? "skipped" : "failed").EnumerateArray());
            Assert.DoesNotContain(Starts(), line => line.Contains(action));

            var reply = await Ask(agent, command, args: new { id, revision });
            Assert.Equal(1, reply.GetProperty("data").GetProperty(command == "purge" ? "files" : "returned").GetInt32());
            var starts = Starts();
            Assert.Equal(2, starts.Length);
            var suffix = $"порция {id}, процесс {Environment.ProcessId}";
            Assert.EndsWith($"Карантин: начало, перенос, {suffix}", starts[0]);
            Assert.EndsWith($"Карантин: начало, {action}, {suffix}", starts[1]);
            Assert.All(starts, line => Assert.DoesNotContain(personal, line));
        });
    }

    [Theory]
    [InlineData("purge", false)]
    [InlineData("purge", true)]
    [InlineData("restore", false)]
    [InlineData("restore", true)]
    public async Task Quarantine_requires_the_version_that_was_shown(string command, bool stale)
    {
        Put("one", "first");
        Put("two", "second");
        var q = new Quarantine(At("state"), Scanned, At("vault"));
        var batch = q.Swallow(Of(Method.Quarantine, Aim("one"), Aim("two")), out _, stop: Stop);
        var id = batch.Id;
        var record = At($@"state\quarantine\{id}.json");
        await Isolated(async agent =>
        {
            var before = (await Ask(agent, "quarantine")).GetProperty("data")[0];
            object input = new { id };
            if (stale)
            {
                var revision = before.TryGetProperty("revision", out var field) ? field.GetString() : "previous";
                input = new { id, revision };
                // Номер и все счётчики прежние. Другой путь одного из файлов требует нового подтверждения.
                var changed = batch with { Items = [batch.Items[0], batch.Items[1] with { From = At("different") }] };
                foreach (var path in new[] { record, record + ".bak" }) File.WriteAllText(path, JsonSerializer.Serialize(changed));
            }
            var denied = await Ask(agent, command, args: input);
            Assert.All(batch.Items, i => Assert.True(File.Exists(i.At)));
            Assert.True(denied.GetProperty("error").ValueKind == JsonValueKind.String ||
                denied.GetProperty("data").GetProperty(command == "purge" ? "skipped" : "failed").GetArrayLength() > 0);
            var current = (await Ask(agent, "quarantine")).GetProperty("data")[0].GetProperty("revision").GetString();
            Assert.False(string.IsNullOrEmpty(current));
            var result = await Ask(agent, command, args: new { id, revision = current });
            Assert.Equal(2, result.GetProperty("data").GetProperty(command == "purge" ? "files" : "returned").GetInt32());
            Assert.Empty(q.List());
            if (command == "restore") Assert.Equal("second", File.ReadAllText(At(stale ? "different" : "two")));
        });
    }

    [Fact]
    public async Task Hello_uses_the_same_recordings_for_the_archive_and_game_time()
    {
        await Isolated(async agent =>
        {
            const string id = "20261230-113012-genshin";
            var saved = agent.Sessions.Save(new()
            {
                Id = id, GameId = "genshin", GameName = "Тестовая игра", Started = DateTime.UtcNow, Seconds = 1,
                Summary = new(200, 200, 200, 200, 5, 0), Samples = [new() { T = 1, Fps = 200, Front = true }],
            });
            Assert.Equal(1, saved.ActiveSeconds);
            using var file = File.OpenHandle(At($@"state\test-sessions\{id}.json.gz"), FileMode.Open, FileAccess.Read, FileShare.None);
            // Снимаем блокировку до того, как хранилище пропустит недоступную запись.
            void Unlock(object? sender, FirstChanceExceptionEventArgs e)
            {
                if (e.Exception is IOException { HResult: unchecked((int)0x80070020) } io
                    && io.TargetSite?.DeclaringType == typeof(FileTree))
                    file.Dispose();
            }

            JsonElement first;
            AppDomain.CurrentDomain.FirstChanceException += Unlock;
            try { first = (await Ask(agent, "hello")).GetProperty("data"); }
            finally { AppDomain.CurrentDomain.FirstChanceException -= Unlock; }
            Assert.True(file.IsClosed);

            static long Seconds(JsonElement games) => games.EnumerateArray()
                .Single(g => g.GetProperty("id").GetString() == "genshin").GetProperty("seconds").GetInt64();
            Assert.Empty(first.GetProperty("sessions").EnumerateArray());
            Assert.Equal(0, Seconds(first.GetProperty("games")));
            var next = (await Ask(agent, "hello")).GetProperty("data");
            Assert.Equal(id, Assert.Single(next.GetProperty("sessions").EnumerateArray()).GetProperty("id").GetString());
            Assert.Equal(1, Seconds(next.GetProperty("games")));
            Assert.Equal(1, Seconds((await Ask(agent, "games")).GetProperty("data")));
        });
    }

    [Fact]
    public async Task Forget_only_erases_the_recording_opened_in_the_window()
    {
        await Isolated(async agent =>
        {
            const string id = "20261230-113012-test";
            var file = At($@"state\test-sessions\{id}.json.gz");
            var first = new Session
            {
                Id = id, GameId = "test", GameName = "Проба", Started = DateTime.UtcNow, Seconds = 1,
                Summary = new(200, 200, 200, 200, 5, 0), Samples = [new() { T = 1, Fps = 200, Front = true }],
            };
            agent.Sessions.Save(first);
            async Task<string?> Revision()
            {
                var data = (await Ask(agent, "session", args: new { id })).GetProperty("data");
                return data.TryGetProperty("revision", out var value) ? value.GetString() : null;
            }
            var old = await Revision();
            var time = File.GetLastWriteTimeUtc(file);
            File.Move(file, At("first.json.gz"));
            agent.Sessions.Save(first with { GameName = "Вторая" });
            File.SetLastWriteTimeUtc(file, time);
            var bytes = File.ReadAllBytes(file);
            var changed = await Ask(agent, "forget", args: new { id, revision = old });
            Assert.True(File.Exists(file), "Стерта запись, появившаяся после открытия предыдущей");
            Assert.Equal(JsonValueKind.String, changed.GetProperty("error").ValueKind);
            var missing = await Ask(agent, "forget", args: new { id });
            Assert.Equal(JsonValueKind.String, missing.GetProperty("error").ValueKind);
            Assert.Equal(bytes, File.ReadAllBytes(file));
            var revision = await Revision();
            Assert.False(string.IsNullOrEmpty(revision));
            Assert.NotEqual(old, revision);
            Assert.Empty((await Ask(agent, "forget", args: new { id, revision })).GetProperty("data").EnumerateArray());
            Assert.False(File.Exists(file));
            Assert.True(File.Exists(At("first.json.gz")));
        });
    }

#if WINDOWS
    [Fact]
    public async Task Extra_NTFS_data_in_a_recording_is_preserved_even_if_it_was_there_before_opening()
    {
        await Isolated(async agent =>
        {
            const string id = "stream";
            var file = At($@"state\test-sessions\{id}.json.gz");
            agent.Sessions.Save(new()
            {
                Id = id, GameId = "test", GameName = "Проба", Started = DateTime.UtcNow, Seconds = 1,
                Summary = new(200, 200, 200, 200, 5, 0), Samples = [new() { T = 1, Fps = 200, Front = true }],
            });
            File.WriteAllText(file + ":notes", "заметки");
            var opened = (await Ask(agent, "session", args: new { id })).GetProperty("data");
            Assert.Equal(id, opened.GetProperty("session").GetProperty("id").GetString());
            var revision = opened.TryGetProperty("revision", out var value) ? value.GetString() : null;
            var response = await Ask(agent, "forget", args: new { id, revision });
            Assert.True(File.Exists(file));
            Assert.Equal("заметки", File.ReadAllText(file + ":notes"));
            Assert.Equal(JsonValueKind.String, response.GetProperty("error").ValueKind);
        });
    }
#endif

    [Fact]
    public async Task Forget_never_removes_an_unreadable_file_with_an_archive_name()
    {
        await Isolated(async agent =>
        {
            var file = Put(@"state\test-sessions\unrelated.json.gz", "не запись");
            await Ask(agent, "forget", args: new { id = "unrelated", revision = "?" });
            Assert.True(File.Exists(file));
            Assert.Equal("не запись", File.ReadAllText(file));
        });
    }

    [Fact]
    public async Task Game_during_capture_cancels_the_repair_before_the_first_write() => await Race(false);

    [Fact]
    public async Task Game_during_write_waits_for_the_repair_without_blocking_observation() => await Race(true);

    sealed class MonitorFake(bool writing, Action pause) : IRepair, IStage
    {
        public readonly List<string> Calls = [];
        public string Id => "monitor-test";
        public string Title => "Экран";
        public string About => "";
        public string Capture()
        {
            if (!writing) pause();
            return "60";
        }
        public void Apply(string snapshot, Action begin)
        {
            begin();
            Calls.Add("начало");
            if (writing) pause();
            Calls.Add("конец");
        }
        public void Undo(string was, CancellationToken stop = default) => throw new NotSupportedException();
        public Plan Prepare(Ignition x) => Plan.With("60");
        public string Apply(Ignition x, string snapshot) { Calls.Add("игра"); return "120"; }
        public void Revert(string snapshot) { }
    }

    static Measurement Sample(bool on) => new(DateTime.UtcNow, new(1, 2, 3, 4, 5), new(1, 2, 3, 4), [], on);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Emergency_stop_interrupts_measurement_without_mixing_history(bool bridge)
    {
        using ManualResetEventSlim arrived = new(), resume = new();
        CancellationToken load = default;
        await Isolated(async agent =>
        {
            agent.Ignite();
            Assert.Equal(QuasarMood.On, agent.Quasar.Mood);
            agent.Measurements.Add(Sample(false));
            var before = File.ReadAllBytes(Home.At("bench.json"));
            var task = Ask(agent, "bench");
            try
            {
                Assert.True(arrived.Wait(TimeSpan.FromSeconds(3), Stop));
                if (bridge) Assert.Null((await Ask(agent, "extinguish")).GetProperty("error").GetString());
                else await Task.Run(agent.Quasar.Extinguish, Stop).WaitAsync(TimeSpan.FromSeconds(2), Stop);
                Assert.True(load.IsCancellationRequested);
            }
            finally { resume.Set(); await task; }
            Assert.NotNull((await task).GetProperty("error").GetString());
            Assert.Equal(before, File.ReadAllBytes(Home.At("bench.json")));
        }, new(true, () => { }), (on, token) =>
        {
            load = token;
            arrived.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(6), Stop)) throw new TimeoutException();
            return Sample(on);
        }, false);
    }

    [Theory]
    [InlineData("preview")]
    [InlineData("standIn")]
    [InlineData("lost")]
    [InlineData("normal")]
    [InlineData("on")]
    public async Task Diagnostic_measurements_never_evict_saved_history(string mode)
    {
        new AppSettings().Save(At(@"state\settings.json"));
        await Isolated(async agent =>
        {
            if (mode == "on") agent.Ignite();
            for (int i = 0; i < 20; i++) agent.Measurements.Add(Sample(false) with { At = DateTime.UtcNow.AddDays(-1) });
            var before = File.ReadAllBytes(Home.At("bench.json"));
            var reply = await Ask(agent, "bench", mode == "preview");
            Assert.Null(reply.GetProperty("error").GetString());
            var rows = reply.GetProperty("data");
            Assert.Equal(mode == "on", rows[0].GetProperty("quasar").GetBoolean());
            Assert.True(rows[0].GetProperty("at").GetDateTime() > DateTime.UtcNow.AddMinutes(-1));
            Assert.Equal(20, agent.Measurements.List().Count);
            Assert.Equal(mode is "normal" or "on", !before.SequenceEqual(File.ReadAllBytes(Home.At("bench.json"))));
        }, new(true, () => { }), (on, _) =>
        {
            if (mode == "lost") File.Delete(Home.At("settings.json"));
            return Sample(on);
        }, mode == "standIn");
    }

    [Fact]
    public async Task Game_copy_cannot_start_profile_and_manual_mode_survives_exit()
    {
        new AppSettings { Quasar = new() { Auto = ["genshin"], Record = false } }.Save(At(@"state\settings.json"));
        var fake = new MonitorFake(true, () => { });
        await Isolated(agent =>
        {
            var game = new ProcessInfo(123, 1, "Game.exe", 0, 0, 0, 1, 1, WindowsSession.Id, At("Game.exe"));
            agent.Watcher.Observe([game with { Path = At(@"backup\Game.exe") }]);
            agent.Watcher.Observe([game with { Session = WindowsSession.Id + 1 }]);
            Assert.Empty(fake.Calls);
            agent.Watcher.Observe([game]);
            Assert.Single(fake.Calls);
            agent.Watcher.Observe([]);
            Assert.Equal(QuasarMood.Off, agent.Quasar.Mood);
            agent.Ignite();
            agent.Watcher.Observe([game]);
            agent.Watcher.Observe([]);
            Assert.True(agent.Quasar.ByHand);
            Assert.Equal(QuasarMood.On, agent.Quasar.Mood);
            Assert.Equal(2, fake.Calls.Count);
            return Task.CompletedTask;
        }, fake);
    }

    async Task Race(bool writing)
    {
        new AppSettings { Quasar = new() { Auto = ["genshin"], Record = false,
            Off = ["power", "gpu-power", "gpu-clocks", "screen"] } }.Save(At(@"state\settings.json"));
        using ManualResetEventSlim arrived = new(), resume = new();
        var fake = new MonitorFake(writing, () =>
        {
            arrived.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(5), Stop)) throw new TimeoutException();
        });
        await Isolated(async agent =>
        {
            var game = new ProcessInfo(123, 1, "Game.exe", 0, 0, 0, 1, 1, WindowsSession.Id, At("Game.exe"));
            var repair = Task.Run(() =>
            {
                try { agent.Repair(fake.Id, false); return true; }
                catch (OperationCanceledException) { return false; }
            }, Stop);
            Assert.True(arrived.Wait(TimeSpan.FromSeconds(3), Stop));
            var observe = Task.Run(() => agent.Watcher.Observe([game]), Stop);
            try
            {
                await observe.WaitAsync(TimeSpan.FromSeconds(2), Stop);
                Assert.NotNull(agent.Watcher.Now);
                if (writing) Assert.Equal(["начало"], fake.Calls);
            }
            finally { resume.Set(); await repair; await observe; }
            agent.Watcher.Observe([game]);
            Assert.Equal(writing, await repair);
            Assert.Equal(writing ? ["начало", "конец", "игра"] : new[] { "игра" }, fake.Calls);
            Assert.Equal(writing, agent.Repairs.CanUndo(fake.Id));
        }, fake);
    }

    [Fact]
    public async Task Game_blocks_disk_cleanup_but_allows_returning_quarantined_files()
    {
        new AppSettings { Quasar = new() { Auto = [], Record = false } }.Save(At(@"state\settings.json"));
        Put("save", "только для проверки");
        await Isolated(async agent =>
        {
            var q = agent.Quarantine;
            var batch = q.Swallow(Of(Method.Quarantine, Aim("save")), out var tally, stop: Stop);
            Assert.Empty(tally.Skipped);
            var args = new { id = batch.Id, revision = Assert.Single(q.List()).Revision };
            // События только в памяти. Запись кадров и все автоматические переключения отключены.
            agent.Watcher.Observe([new(123, 1, "Game.exe", 0, 0, 0, 1, 1, WindowsSession.Id, At("Game.exe"))]);
            Assert.NotNull(agent.Watcher.Now);
            Assert.Equal(QuasarMood.Off, agent.Quasar.Mood);
            var response = await Ask(agent, "purge", args: args);
            Assert.True(File.Exists(batch.Items[0].At));
            Assert.Contains("игру", response.GetProperty("error").GetString());
            Assert.False(agent.IsBusy);
            Assert.Equal(1, (await Ask(agent, "restore", args: args)).GetProperty("data").GetProperty("returned").GetInt32());
            Assert.Equal("только для проверки", File.ReadAllText(At("save")));
        });
    }

    [Fact]
    public async Task Guard_protects_the_current_and_default_data_folders_regardless_of_first_use()
    {
        Assert.False(PathGuard.Allows(Home.At("settings.json")));
        await Isolated(_ =>
        {
            var normal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gargantua");
            Assert.False(PathGuard.Allows(Home.At("settings.json")));
            Assert.False(PathGuard.Allows(Home.Folder));
            Assert.False(PathGuard.Allows(Path.Combine(normal, "quarantine", "record.json")));
            Assert.True(PathGuard.Allows(At("save")));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Game_is_checked_before_the_selected_list_and_a_closed_game_allows_review_again()
    {
        new AppSettings { Quasar = new() { Auto = [], Record = false } }.Save(At(@"state\settings.json"));
        await Isolated(agent =>
        {
            var p = new ProcessInfo(123, 1, "Game.exe", 0, 0, 0, 1, 1, WindowsSession.Id, At("Game.exe"));
            string Refusal() => Assert.Throws<InvalidOperationException>(() => agent.Devour(new(default, [], []), _ => { })).Message;
            agent.Watcher.Observe([p]);
            Assert.Contains("игру", Refusal());
            Assert.False(agent.IsBusy);
            agent.Watcher.Observe([]);
            Assert.Contains("скан", Refusal());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Live_sensors_report_the_current_display_even_without_a_new_inspection()
    {
        await Isolated(async agent =>
        {
            var pulse = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var bridge = new Bridge(agent, json =>
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("event", out var tag) && tag.GetString() == "pulse")
                    pulse.TrySetResult(doc.RootElement.GetProperty("data").Clone());
            }, _ => { }, preview: true);
            var data = await pulse.Task.WaitAsync(TimeSpan.FromSeconds(6), Stop);
            Assert.True(data.TryGetProperty("screen", out var screen));
            Assert.True(screen.GetProperty("width").GetInt32() >= 0);
            Assert.True(screen.GetProperty("height").GetInt32() >= 0);
            var hz = screen.GetProperty("hz").GetInt32();
            if (screen.GetProperty("remote").GetBoolean()) Assert.Equal(0, hz);
            else Assert.True(hz == 0 || hz > 1);
        });
    }

    [Fact]
    public async Task Reopening_the_audit_cannot_reuse_the_power_sample_from_before_the_first_window()
    {
        await Isolated(async agent =>
        {
            // Датчик может отсутствовать или быть занят. Подставляем только исходный замер перед открытием окна.
            var saved = typeof(Agent).GetField("_quiet", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            saved.SetValue(agent, new GpuReading(40, 51, 1600, 9000, 0, 0, 0, 8L << 30, 0, 30, GpuBrake.None));
            var response = await Ask(agent, "machine", true);
            Assert.Null(response.GetProperty("error").GetString());
            Assert.Null(saved.GetValue(agent));
        });
    }

    [Fact]
    public async Task Broken_journal_is_visible_at_startup_and_blocks_permanent_changes()
    {
        var path = Put(@"state\quasar.json", "{");
        await Isolated(async agent =>
        {
            var q = (await Ask(agent, "hello")).GetProperty("data").GetProperty("quasar");
            Assert.Contains(q.GetProperty("report").EnumerateArray(),
                r => r.GetProperty("status").GetString() == "failed" && r.GetProperty("detail").GetString()!.Contains("quasar.json"));
            // Намеренно несуществующее устройство: запрет должен сработать ещё до поиска починки.
            Assert.Contains("quasar.json", Assert.Throws<InvalidOperationException>(() => agent.Repair("absent", false)).Message);
        });
        Assert.Equal("{", File.ReadAllText(path));
    }

    [Fact]
    public async Task Replaced_journal_blocks_a_repair_before_looking_up_the_device()
    {
        await Isolated(agent =>
        {
            var path = Put(@"state\quasar.json", "обрыв");
            var refusal = Assert.Throws<InvalidOperationException>(() => agent.Repair("absent", false));
            Assert.Contains("quasar.json", refusal.Message);
            Assert.Equal("обрыв", File.ReadAllText(path));
            Assert.False(File.Exists(At(@"state\repairs.json")));
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("repair")]
    [InlineData("undo")]
    [InlineData("tune")]
    [InlineData("devour")]
    public async Task Agent_rechecks_preferences_before_an_operation_even_without_a_window(string command)
    {
        // Ни одного объекта очистки или устройства для починки. Оборванная заметка исключает саму калибровку.
        Put(@"state\tuning.txt", "обрыв");
        await Isolated(agent =>
        {
            var path = Put(@"state\settings.json", "обрыв");
            var refusal = Assert.Throws<InvalidOperationException>(() =>
            {
                if (command == "tune") agent.Tune(_ => throw new InvalidOperationException("Не должно быть проб"));
                else if (command == "devour") agent.Devour(new(default, [], []), _ => { });
                else agent.Repair("absent", command == "undo");
            });
            Assert.Contains("settings.json", refusal.Message);
            Assert.Equal("обрыв", File.ReadAllText(path));
            Assert.False(File.Exists(At(@"state\quasar.json")));
            Assert.False(agent.IsBusy);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Broken_repair_history_is_explained_before_offering_irreversible_edits()
    {
        var path = Put(@"state\repairs.json", """{"screen":null}""");
        await Isolated(async agent =>
        {
            var checks = (await Ask(agent, "machine")).GetProperty("data").GetProperty("checks").EnumerateArray().ToArray();
            Assert.Contains(checks, c => c.GetProperty("why").GetString()!.Contains("repairs.json"));
            Assert.All(checks, c =>
            {
                Assert.False(c.GetProperty("canUndo").GetBoolean());
                Assert.Equal(JsonValueKind.Null, c.GetProperty("fix").ValueKind);
            });
        });
        Assert.Equal("""{"screen":null}""", File.ReadAllText(path));
    }

    [Fact]
    public async Task Broken_preferences_put_the_normal_window_into_preview_and_explain_recovery()
    {
        Put(@"state\settings.json", "{");
        await Isolated(async agent =>
        {
            var hello = (await Ask(agent, "hello")).GetProperty("data");
            Assert.True(hello.GetProperty("preview").GetBoolean());
            Assert.Contains("settings.json", hello.GetProperty("settingsError").GetString());
            Assert.False(hello.GetProperty("settings").GetProperty("quasar").GetProperty("record").GetBoolean());
        });
    }

    [Fact]
    public async Task Broken_preferences_block_even_direct_requests_before_cleanup_or_editing()
    {
        var path = Put(@"state\settings.json", "null");
        await Isolated(async agent =>
        {
            foreach (var cmd in new[] { "devour", "ignore", "forgive", "settings" })
            {
                var response = await Ask(agent, cmd);
                Assert.Contains("settings.json", response.GetProperty("error").GetString());
            }
        });
        Assert.Equal("null", File.ReadAllText(path));
    }

    [Fact]
    public async Task Ignition_from_the_tray_is_blocked_when_preferences_are_unavailable()
    {
        Put(@"state\settings.json", "{}");
        await Isolated(agent =>
        {
            Assert.All(agent.Quasar.Engine.Stages, s => Assert.Contains(s.Id, agent.Settings.Quasar.Off));
            Assert.Throws<InvalidOperationException>(agent.Ignite);
            Assert.Equal(QuasarMood.Off, agent.Quasar.Mood);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Preferences_lost_after_launch_block_new_edits_without_overwriting_the_evidence()
    {
        var path = At(@"state\settings.json");
        new AppSettings { Ignored = ["0123456789abcdef"] }.Save(path);
        await Isolated(async agent =>
        {
            Assert.Null(agent.Settings.Error);
            File.WriteAllText(path, "{ обрыв");
            var hello = (await Ask(agent, "hello")).GetProperty("data");
            Assert.True(hello.GetProperty("preview").GetBoolean());
            Assert.Empty(agent.Settings.Quasar.Auto);
            Assert.False(agent.Settings.Quasar.Record);
            Assert.Contains("settings.json", (await Ask(agent, "forgive")).GetProperty("error").GetString());
            Assert.Equal("{ обрыв", File.ReadAllText(path));
        });
    }

    [Fact]
    public async Task An_open_window_is_notified_when_its_settings_become_unavailable()
    {
        var path = At(@"state\settings.json");
        new AppSettings { ReducedMotion = true }.Save(path);
        await Isolated(async agent =>
        {
            var lost = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var bridge = new Bridge(agent, json =>
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("event", out var tag) && tag.GetString() == "settingsLost")
                    lost.TrySetResult(doc.RootElement.GetProperty("data").Clone());
            }, _ => { }, preview: false);
            File.WriteAllText(path, "{");
            var data = await lost.Task.WaitAsync(TimeSpan.FromSeconds(5), Stop);
            Assert.Contains("settings.json", data.GetProperty("settingsError").GetString());
            var safe = data.GetProperty("settings");
            Assert.Empty(safe.GetProperty("quasar").GetProperty("auto").EnumerateArray());
            Assert.False(safe.GetProperty("quasar").GetProperty("record").GetBoolean());
            Assert.True(safe.GetProperty("reducedMotion").GetBoolean());
            Assert.Equal("{", File.ReadAllText(path));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_trusted_window_can_still_request_rollback_after_settings_loss(bool debug)
    {
        Put(@"state\settings.json", "{");
        await Isolated(async agent =>
        {
            var hello = (await Ask(agent, "hello", debug)).GetProperty("data");
            Assert.True(hello.GetProperty("preview").GetBoolean());
            // С выключенным профилем команда ничего не записывает.
            var response = await Ask(agent, "extinguish", debug);
            Assert.Equal(!debug, response.GetProperty("error").ValueKind == JsonValueKind.Null);
            Assert.Equal(!debug, hello.GetProperty("canExtinguish").GetBoolean());
        });
    }

    [Fact]
    public async Task Resetting_exclusions_waits_for_an_idle_agent_and_preserves_every_other_setting()
    {
        var path = At(@"state\settings.json");
        new AppSettings { Ignored = ["6543210987654321"], Sound = false }.Save(path);
        await Isolated(async agent =>
        {
            var denied = await Ask(agent, "forgive", preview: true);
            Assert.Contains("просмотра", denied.GetProperty("error").GetString());
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var finish = new ManualResetEventSlim();
            var busy = Task.Run(() => agent.Alone("скан", _ =>
            {
                started.SetResult();
                return finish.Wait(TimeSpan.FromSeconds(15), Stop);
            }), Stop);
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Stop);
                var blocked = await Ask(agent, "forgive");
                Assert.Contains("скан", blocked.GetProperty("error").GetString());
                Assert.Single(AppSettings.Load(path).Ignored);
            }
            finally { finish.Set(); await busy; }
            var ok = await Ask(agent, "forgive");
            Assert.Empty(ok.GetProperty("data").GetProperty("ignored").EnumerateArray());
            Assert.Empty(AppSettings.Load(path).Ignored);
            Assert.False(AppSettings.Load(path).Sound);
        });
    }
}
