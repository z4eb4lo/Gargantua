using System.Diagnostics;
using System.ServiceProcess;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;
using Gargantua.Core.Recorder;

/// Проверка игрового режима на настоящей системе: применить, прочитать обратно, откатить, прочитать обратно.
static partial class QuasarLive
{
    [System.Runtime.InteropServices.LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [System.Runtime.InteropServices.LibraryImport("user32")] [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint window);
    [System.Runtime.InteropServices.LibraryImport("user32")] private static partial void keybd_event(byte key, byte scan, uint flags, nuint extra);

    /// Windows отдаёт передний план только тому, у кого только что был ввод: имитируем нажатие Alt.
    public static void BringToFront(nint window) { keybd_event(0x12, 0, 0, 0); SetForegroundWindow(window); keybd_event(0x12, 0, 2, 0); }

    /// Полный путь: запуск игры, розжиг, заморозка, Alt+Tab, выход, запись сессии.
    public static void Controller(string fakeGame)
    {
        ProcessControl.RaisePrivileges();
        var clock = Stopwatch.StartNew();
        void Say(string text) => Console.WriteLine($"{clock.Elapsed.TotalSeconds,5:0.0} с  {text}");
        var home = Path.Combine(Path.GetTempPath(), "gargantua-probe", "controller");
        using var nv = Nvml.Open();
        using var sensors = new SensorHub(nv);
        var game = new Game("fake", "Подставная игра", Path.GetDirectoryName(fakeGame)!, [Path.GetFileName(fakeGame)], "тест");
        var watcher = new GameWatcher(() => [game]);
        var scout = new BackgroundScout(Environment.ProcessId, watcher.BelongsToGame);
        var engine = new QuasarEngine([new PowerStage(), new GpuPowerStage(nv), new GpuClocksStage(nv), new ConfineStage(scout), new FreezeStage(scout), new ServicesStage(), new ScreenStage()], new Journal(Path.Combine(home, "quasar.json")));
        var store = new SessionStore(Path.Combine(home, "sessions"));
        using var c = new QuasarController(engine, watcher, new(sensors, store, nv, 5), () => new QuasarSettings { Auto = ["fake"] });
        var mood = QuasarMood.Off;
        c.Changed += () => { if (c.Mood != mood) Say($"квазар: {mood = c.Mood}"); };
        watcher.Focus += f => Say($"игра {(f ? "на экране" : "свёрнута")}");
        Session? saved = null;
        c.Recorded += s => saved = s;

        var target = ProcessList.Snapshot().Where(p => p.Name == "chrome.exe").ToArray();
        long Cpu() => ProcessList.Snapshot().Where(p => target.Any(t => t.Id == p.Id)).Sum(p => p.CpuTicks);
        string Chrome() { var a = Cpu(); Thread.Sleep(1500); return $"{(Cpu() - a) / 10_000.0:0.0} мс процессора за 1,5 с у {target.Length} процессов Chrome"; }

        var before = GetForegroundWindow();
        c.Start();
        Say("жду игру; до неё: " + Chrome());
        using var p = Process.Start(new ProcessStartInfo(fakeGame, ["metronome", "4", "40", "24", "front"]) { UseShellExecute = false, CreateNoWindow = true })!;
        Thread.Sleep(9000);
        foreach (var r in c.Report) Say($"   {r.Status,-8} {r.Title}: {r.Detail}");
        Say("во время игры: " + Chrome());
        BringToFront(before);
        Thread.Sleep(400);
        Say("после Alt+Tab: " + Chrome());
        p.WaitForExit();
        Thread.Sleep(5000);
        Say($"игра закрыта; квазар {c.Mood}, план «{PowerPlans.Name(PowerPlans.Active())}», GPU {nv?.Power().CurrentWatts} Вт");
        if (saved is null) { Say("ЗАПИСЬ НЕ СОХРАНЕНА"); return; }
        Say($"запись {saved.Id}: {saved.Summary}, квазар {saved.Quasar}, замеров {store.Load(saved.Id)?.Samples.Count}");
        Say("вердикт: " + Verdict.Of(saved).Headline);
    }

    sealed record World(Guid Plan, bool OurPlan, int GpuWatts, int Core, int Memory, int Hz, string Services, Dictionary<(int, long), (uint, int, int)> Manners)
    {
        public static World Look(Nvml? nv)
        {
            var manners = new Dictionary<(int, long), (uint, int, int)>();
            foreach (var p in ProcessList.Snapshot())
                if (ProcessControl.Inspect(p) is { } m) manners[(p.Id, p.StartTicks)] = (m.Priority, m.Io, m.CpuSets.Length);
            var services = string.Join(" ", new[] { "WSearch", "UsoSvc", "wuauserv" }.Select(n => { using var s = new ServiceController(n); return $"{n}={s.Status}"; }));
            return new(PowerPlans.Active(), PowerPlans.Exists(new("b1ac4010-1e00-4b1d-9a4e-0051a5a20001")), nv?.Power().CurrentWatts ?? 0, nv?.Offset(false).Mhz ?? 0, nv?.Offset(true).Mhz ?? 0, Display.Current().Hz, services, manners);
        }

        public override string ToString() => $"план «{PowerPlans.Name(Plan)}», наша схема {(OurPlan ? "есть" : "нет")}, GPU {GpuWatts} Вт, смещение {Core}/{Memory}, {Hz} Гц, {Services}, " +
            $"прижатых процессов {Manners.Values.Count(m => m.Item3 > 0)}";
    }

    public static void Run()
    {
        ProcessControl.RaisePrivileges();
        using var nv = Nvml.Open();
        var scout = new BackgroundScout(Environment.ProcessId);
        var journal = Path.Combine(Path.GetTempPath(), "gargantua-probe", "quasar.json");
        var q = new QuasarEngine([new PowerStage(), new GpuPowerStage(nv), new GpuClocksStage(nv), new ConfineStage(scout), new FreezeStage(scout), new ServicesStage(), new ScreenStage()], new Journal(journal));

        var before = World.Look(nv);
        Console.WriteLine($"ДО:     {before}");
        var clock = Stopwatch.StartNew();
        foreach (var r in q.Ignite(new(GameLibrary.Find().FirstOrDefault(g => g.Id == "genshin"), 0, new QuasarSettings { CoreOffset = 15, MemoryOffset = 50, Off = [] })))
            Console.WriteLine($"  {r.Status,-8} {r.Title}: {r.Detail}");
        Console.WriteLine($"розжиг за {clock.ElapsedMilliseconds} мс, журнал на диске: {File.Exists(journal)}");
        Console.WriteLine($"ВО ВРЕМЯ: {World.Look(nv)}");
        clock.Restart();
        q.Tick();
        Console.WriteLine($"обход фона за {clock.ElapsedMilliseconds} мс");
        clock.Restart();
        foreach (var r in q.Extinguish()) if (r.Status != StageStatus.Reverted) Console.WriteLine($"  {r}");
        Console.WriteLine($"гашение за {clock.ElapsedMilliseconds} мс, журнал на диске: {File.Exists(journal)}");
        Thread.Sleep(4000);
        var after = World.Look(nv);
        Console.WriteLine($"ПОСЛЕ:  {after}");
        var wrong = before.Manners.Where(m => after.Manners.TryGetValue(m.Key, out var now) && now != m.Value).ToArray();
        Console.WriteLine($"процессов сверено {before.Manners.Keys.Count(after.Manners.ContainsKey)}, отличаются от исходного: {wrong.Length}");
        foreach (var w in wrong.Take(10)) Console.WriteLine($"   {w.Key} было {w.Value} стало {after.Manners[w.Key]}");
        var same = before with { Manners = [] } == after with { Manners = [] } || before.Plan == after.Plan && !after.OurPlan && before.GpuWatts == after.GpuWatts && before.Core == after.Core && before.Memory == after.Memory && before.Hz == after.Hz;
        Console.WriteLine(same && wrong.Length == 0 ? "ИТОГ: всё вернулось" : "ИТОГ: ЕСТЬ РАСХОЖДЕНИЯ");
    }

    /// Подопытный крутит цикл; замороженный не должен получать ни такта.
    public static void Freeze()
    {
        using var victim = Start("victim");
        Thread.Sleep(500);
        long Cpu() { Thread.Sleep(50); return ProcessList.Snapshot().First(p => p.Id == victim.Id).CpuTicks; }
        long Spent(int ms) { var a = Cpu(); Thread.Sleep(ms); return (Cpu() - a) / 10_000; }

        Console.WriteLine($"до заморозки за 500 мс потратил {Spent(500)} мс процессора");
        using (var ice = ProcessControl.Ice.Take(victim.Id)!)
        {
            var clock = Stopwatch.StartNew();
            var ok = ice.Freeze();
            Console.WriteLine($"заморозка {ok} за {clock.Elapsed.TotalMilliseconds:0.00} мс; потратил {Spent(500)} мс");
            clock.Restart();
            ice.Thaw();
            Console.WriteLine($"разморозка за {clock.Elapsed.TotalMilliseconds:0.00} мс; потратил {Spent(500)} мс");
        }

        // Утилита погибает, не успев разморозить.
        using var killer = Start("freezer", victim.Id.ToString());
        Thread.Sleep(1200);
        Console.WriteLine($"заморожен другим процессом; потратил {Spent(500)} мс");
        killer.Kill();
        killer.WaitForExit();
        Console.WriteLine($"тот процесс убит; потратил {Spent(500)} мс");
        victim.Kill();
    }

    public static void Victim() { var end = Environment.TickCount64 + 60_000; while (Environment.TickCount64 < end) { } }
    public static void Freezer(int id) { var ice = ProcessControl.Ice.Take(id)!; ice.Freeze(); Thread.Sleep(60_000); GC.KeepAlive(ice); }

    static Process Start(params string[] args) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false, CreateNoWindow = true })!;

    public static void Judge()
    {
        ProcessControl.RaisePrivileges();
        var scout = new BackgroundScout(Environment.ProcessId);
        var (all, verdicts) = scout.Look(new(null, 0, new QuasarSettings()));
        foreach (var fate in all.GroupBy(p => verdicts[p.Id].Fate).OrderByDescending(g => g.Key))
        {
            Console.WriteLine($"== {fate.Key}: процессов {fate.Count()}, {fate.Sum(p => p.PrivateBytes) / 1e9:0.0} ГБ");
            foreach (var g in fate.GroupBy(p => (p.ShortName, verdicts[p.Id].Reason)).OrderByDescending(g => g.Sum(p => p.PrivateBytes)))
                Console.WriteLine($"   {g.Key.ShortName} ×{g.Count()} {g.Sum(p => p.PrivateBytes) >> 20} МБ: {g.Key.Reason}");
        }
    }
}
