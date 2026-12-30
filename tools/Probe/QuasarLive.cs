using System.Diagnostics;
using System.Runtime.InteropServices;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;
using Gargantua.Core.Recorder;

/// Проверка аппаратного профиля на своей программе с управляемой частотой кадров.
static partial class QuasarLive
{
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    public static void BringToFront(nint window) => SetForegroundWindow(window);

    static QuasarEngine Engine(Nvml? nv, string home) => new(
        [new PowerStage(), new GpuPowerStage(nv), new GpuClocksStage(nv), new ScreenStage()],
        new Journal(Path.Combine(home, "quasar.json")));

    public static void Controller(string fakeGame)
    {
        var clock = Stopwatch.StartNew();
        void Say(string text) => Console.WriteLine($"{clock.Elapsed.TotalSeconds,5:0.0} с  {text}");
        var home = Path.Combine(Path.GetTempPath(), "gargantua-probe", "controller");
        using var nv = Nvml.Open();
        using var sensors = new SensorHub(nv);
        var game = new Game("fake", "Подставная игра", Path.GetDirectoryName(fakeGame)!, [Path.GetFileName(fakeGame)], "тест");
        var watcher = new GameWatcher(() => [game]);
        var store = new SessionStore(Path.Combine(home, "sessions"));
        using var c = new QuasarController(Engine(nv, home), watcher, new(sensors, store, nv, 5), () => new QuasarSettings { Auto = ["fake"] });
        var mood = QuasarMood.Off;
        c.Changed += () => { if (c.Mood != mood) Say($"квазар: {mood = c.Mood}"); };
        watcher.Focus += f => Say($"игра {(f ? "на экране" : "свёрнута")}");
        Session? saved = null;
        c.Recorded += s => saved = s;
        var before = World.Look(nv);
        Say($"До запуска: {before}");
        c.Start();
        using var p = Process.Start(new ProcessStartInfo(fakeGame, ["metronome", "4", "40", "18", "front"]) { UseShellExecute = false, CreateNoWindow = true })!;
        if (!SpinWait.SpinUntil(() => c.Mood == QuasarMood.On, 10000)) throw new InvalidOperationException("Пропущен запуск игры");
        foreach (var r in c.Report) Say($"   {r.Status,-8} {r.Title}: {r.Detail}");
        Say($"Во время игры: {World.Look(nv)}");
        p.WaitForExit();
        if (!SpinWait.SpinUntil(() => c.Mood == QuasarMood.Off && saved is not null, 10000))
            throw new InvalidOperationException("Проверьте журнал и видимость тестового окна");
        var after = World.Look(nv);
        Say($"После игры: {after}");
        if (after != before || c.Engine.HasLeftovers) throw new InvalidOperationException("Есть расхождения");
        Say($"Запись {saved!.Id}: {saved.Summary}, квазар {saved.Quasar}, замеров {store.Load(saved.Id)?.Samples.Count}");
        Say("Вердикт: " + Verdict.Of(saved).Headline);
    }

    sealed record World(Guid Plan, int GpuWatts, int Core, int Memory, int Hz)
    {
        public static World Look(Nvml? nv) => new(PowerPlans.Active(), nv?.Power().CurrentWatts ?? 0,
            nv?.Offset(false).Mhz ?? 0, nv?.Offset(true).Mhz ?? 0, Display.Current().Hz);

        public override string ToString() => $"план «{PowerPlans.Name(Plan)}», GPU {GpuWatts} Вт, смещение {Core}/{Memory}, {Hz} Гц";
    }

    public static void Run()
    {
        using var nv = Nvml.Open();
        var q = Engine(nv, Path.Combine(Path.GetTempPath(), "gargantua-probe"));
        q.Recover();
        var before = World.Look(nv);
        Console.WriteLine($"ДО: {before}");
        try
        {
            foreach (var r in q.Ignite(new(GameLibrary.Find().FirstOrDefault(g => g.Id == "genshin"), 0, new())))
                Console.WriteLine($"  {r.Status,-8} {r.Title}: {r.Detail}");
            Console.WriteLine($"ВО ВРЕМЯ: {World.Look(nv)}");
        }
        finally { q.Extinguish(); }
        var after = World.Look(nv);
        Console.WriteLine($"ПОСЛЕ: {after}");
        if (after != before || q.HasLeftovers) throw new InvalidOperationException("Есть расхождения");
    }
}
