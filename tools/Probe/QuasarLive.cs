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

    public static void Controller(string fakeGame, bool simulateFocus)
    {
        var clock = Stopwatch.StartNew();
        void Say(string text) => Console.WriteLine($"{clock.Elapsed.TotalSeconds,5:0.0} с  {text}");
        var home = Path.Combine(Path.GetTempPath(), "gargantua-probe", "controller");
        using var nv = Nvml.Open();
        using var sensors = new SensorHub(nv);
        var game = new Game("fake", "Тестовая игра", Path.GetDirectoryName(fakeGame)!, [Path.GetFileName(fakeGame)], "тест");
        var watcher = new GameWatcher(() => [game]);
        var store = new SessionStore(Path.Combine(home, "sessions"));
        if (simulateFocus) Say("Имитируется только фокус окна. С 20 по 26 секунду окно считается свёрнутым.");
        int Focus() => clock.Elapsed.TotalSeconds is >= 20 and < 26 ? 0 : watcher.Now?.Pid ?? 0;
        var recorder = new SessionRecorder(sensors, store, nv, simulateFocus ? 60 : 5, simulateFocus ? Focus : null);
        using var c = new QuasarController(Engine(nv, home), watcher, recorder, () => new QuasarSettings { Auto = ["fake"] });
        var mood = QuasarMood.Off;
        c.Changed += () => { if (c.Mood != mood) Say($"квазар: {mood = c.Mood}"); };
        if (!simulateFocus) watcher.Focus += f => Say($"игра {(f ? "на экране" : "свёрнута")}");
        Session? saved = null;
        c.Recorded += s => saved = s;
        var before = World.Look(nv);
        Say($"До запуска: {before}");
        c.Start();
        using var p = Process.Start(new ProcessStartInfo(fakeGame, ["metronome", "4", "40", simulateFocus ? "76" : "18", simulateFocus ? "background" : "front"]) { UseShellExecute = false, CreateNoWindow = true })!;
        if (!SpinWait.SpinUntil(() => c.Mood == QuasarMood.On, 10000)) throw new InvalidOperationException("Пропущен запуск игры");
        foreach (var r in c.Report) Say($"   {r.Status,-8} {r.Title}: {r.Detail}");
        Say($"Во время игры: {World.Look(nv)}");
        p.WaitForExit();
        var recorded = SpinWait.SpinUntil(() => c.Mood == QuasarMood.Off && saved is not null, 10000);
        var after = World.Look(nv);
        Say($"После игры: {after}");
        if (after != before || c.Engine.HasLeftovers) throw new InvalidOperationException("Есть расхождения");
        if (!recorded || saved is null || store.Load(saved.Id) is not { } read)
            throw new InvalidOperationException("Проверьте журнал и видимость тестового окна");
        var front = read.Samples.Count(s => s.Front && s.Fps > 1);
        var hidden = read.Samples.Count(s => !s.Front && s.Fps > 1);
        Say($"Запись {read.Id}: {read.Summary}, квазар {read.Quasar}, с кадрами {front}, свёрнуто {hidden}, всего {read.Samples.Count}");
        if (!read.Quasar || read.Summary != saved.Summary || !read.Samples.SequenceEqual(saved.Samples)
            || simulateFocus && (front < 60 || hidden < 4 || read.Summary.Frames < 9000 || read.Summary.Fps is < 190 or > 255 || read.Summary.Stutters < 30))
            throw new InvalidOperationException("Расхождение при записи, проверьте график и свёрнутый интервал");
        Say("Вердикт: " + Verdict.Of(saved).Headline);
    }

    sealed record World(Guid Plan, int GpuWatts, int Core, int Memory, int Hz)
    {
        public static World Look(Nvml? nv) => new(PowerPlans.Active(), nv?.Power().CurrentWatts ?? 0,
            nv?.Offset(false).Mhz ?? 0, nv?.Offset(true).Mhz ?? 0, Display.Current().Hz);

        public override string ToString() => $"план «{PowerPlans.Name(Plan)}», GPU {GpuWatts} Вт, смещение {Core}/{Memory}, {(Hz > 1 ? $"{Hz} Гц" : "частота экрана недоступна")}";
    }

    /// Контроль независимо от рабочего процесса приложения и его журнала.
    public static void Snapshot()
    {
        using var nv = Nvml.Open();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(World.Look(nv)));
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
