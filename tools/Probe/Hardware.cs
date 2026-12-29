using Gargantua.Core.Platform;

static class Hardware
{
    public static void Sensors()
    {
        foreach (var d in Disks.All()) Console.WriteLine($"{d.Number} [{d.Letters}] {d.Model}, {d.Kind}, {d.Size / 1e9:0} ГБ, {d.Health}");
        using var cpu = new CpuMeter();
        using var gpu = new Counter(@"\GPU Engine(*engtype_3D)\Utilization Percentage");
        for (var i = 0; i < 4; i++) { Thread.Sleep(1000); var r = cpu.Read(); Console.WriteLine($"процессор {r.Load} %, пик {r.Peak} %, {r.Mhz} МГц (база {CpuMeter.BaseMhz}) [{string.Join(" ", r.Threads)}]"); }
        Console.WriteLine(Memory.Read());
        Console.WriteLine("рисуют: " + string.Join("; ", gpu.NextAll().Where(g => g.Value > 0.1).Select(g => $"{g.Key} {g.Value:0.0}%")));
        Console.WriteLine("звучат: " + string.Join(", ", AudioSessions.Active()));
    }

    /// Кадры любой программы по номеру процесса.
    public static void Frames(int process, int seconds)
    {
        using var trace = new FrameTrace(process);
        var all = new List<float>();
        for (var i = 0; i < seconds; i++)
        {
            Thread.Sleep(1000);
            var f = trace.Drain();
            all.AddRange(f);
            Console.WriteLine($"{i + 1} с: {f.Length} кадров{(f.Length > 0 ? $", средний {f.Average():0.00} мс, худший {f.Max():0.00} мс" : "")}");
        }
        Console.WriteLine(Gargantua.Core.Recorder.FrameStats.Of(all.ToArray()));
    }

    /// Влияет ли частота экрана на простой карты: перебирает частоты по несколько секунд и возвращает исходную.
    public static void IdleByHz(int[] rates)
    {
        using var nv = Nvml.Open()!;
        var was = Display.Current();
        Console.WriteLine($"экран {was}, лучшая частота {Display.BestHz(was)}");
        try
        {
            foreach (var hz in rates)
            {
                if (!Display.SetHz(hz)) { Console.WriteLine($"{hz} Гц: режим недоступен"); continue; }
                Thread.Sleep(7000);
                var r = nv.Read();
                Console.WriteLine($"{hz,4} Гц: {r.Watts:0.0} Вт, ядро {r.CoreMhz}, память {r.MemoryMhz}, P{r.PState}");
            }
        }
        finally { Console.WriteLine($"возвращаю {was.Hz}: {Display.SetHz(was.Hz)}, сейчас {Display.Current()}"); }
    }

    /// Снимает «максимальную производительность» в общем профиле, меряет простой и возвращает всё назад.
    public static void GpuIdle()
    {
        using var nv = Nvml.Open()!;
        using var drs = NvProfiles.Open()!;
        var root = drs.Base();
        var was = drs.Get(root, NvProfiles.PowerMode)!.Value;
        Console.WriteLine($"до: {was}, {nv.Read().Watts:0.0} Вт, {nv.Read().CoreMhz} МГц");
        try
        {
            drs.Set(root, NvProfiles.PowerMode, NvProfiles.PowerOptimal);
            drs.Save();
            for (var i = 0; i < 12; i++) { Thread.Sleep(1500); var r = nv.Read(); Console.WriteLine($"  {(i + 1) * 1.5,4:0.0} с: {r.Watts:0.0} Вт, ядро {r.CoreMhz}, память {r.MemoryMhz}, P{r.PState}, {r.Temperature} °C"); }
        }
        finally
        {
            drs.Set(root, NvProfiles.PowerMode, was.Value);
            drs.Save();
            Thread.Sleep(3000);
            Console.WriteLine($"возвращено: {drs.Get(root, NvProfiles.PowerMode)}, {nv.Read().Watts:0.0} Вт");
        }
    }

    public static void Gpu()
    {
        using var nv = Nvml.Open() ?? throw new InvalidOperationException("NVML недоступна");
        Console.WriteLine(nv.Card());
        Console.WriteLine(nv.Power());
        Console.WriteLine($"смещение: ядро {nv.Offset(false)}, память {nv.Offset(true)}");
        for (var i = 0; i < 3; i++) { Console.WriteLine(nv.Read()); Thread.Sleep(700); }

        using var drs = NvProfiles.Open() ?? throw new InvalidOperationException("NVAPI недоступен");
        var root = drs.Base();
        Console.WriteLine($"общий профиль «{drs.NameOf(root)}»: питание {drs.Get(root, NvProfiles.PowerMode)}, очередь {drs.Get(root, NvProfiles.QueuedFrames)}");
        foreach (var exe in new[] { "genshinimpact.exe", "dwm.exe", "chrome.exe", "explorer.exe" })
        {
            var p = drs.ForApp(exe);
            Console.WriteLine(p == 0 ? $"{exe}: профиля нет" : $"{exe} → «{drs.NameOf(p)}»: питание {drs.Get(p, NvProfiles.PowerMode)}, очередь {drs.Get(p, NvProfiles.QueuedFrames)}");
        }
    }
}
