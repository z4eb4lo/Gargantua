using Gargantua.Core.Audit;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;

/// Аудит, замеры, калибровка и рентген на живом железе.
static class Iron
{
    public static void Audit()
    {
        using var nv = Nvml.Open();
        var facts = MachineReader.Read(nv, GameLibrary.Find());
        Console.WriteLine($"{facts.CpuName}, {facts.Cores}/{facts.Threads}; {facts.Firmware.Board}, BIOS {facts.Firmware.BiosVersion} от {facts.Firmware.BiosDate}");
        foreach (var s in facts.Firmware.Memory) Console.WriteLine($"  {s}");
        foreach (var c in Auditor.Judge(facts)) Console.WriteLine($"{c.Grade,-5}[{c.Part}] {c.Title}: {c.Value}{(c.Fix is null ? "" : $"  <{c.Fix}{(c.Restart ? ", перезагрузка" : "")}>")}\n       {c.Why}{(c.Warning is null ? "" : "\n       ! " + c.Warning)}");
    }

    public static void Measure() => Console.WriteLine(Bench.Run(false, (s, f) => Console.Error.WriteLine($"{f:P0} {s}")) is var m
        ? $"{m.Memory}\n{m.Cpu}\n{string.Join("\n", m.Disks)}" : "");

    public static void Xray(int seconds)
    {
        var r = LatencyXray.Run(seconds);
        Console.WriteLine($"{r.Seconds:0} с, вызовов {r.Calls:N0}, худший {r.Worst:0} мкс");
        foreach (var d in r.Drivers.Take(12)) Console.WriteLine($"  {d.Name,-28} {d.Calls,8:N0} раз, всего {d.Micros / 1000,8:0.0} мс, худший {d.Worst,7:0.0} мкс");
    }

    public static void Tune(int core, int memory)
    {
        using var nv = Nvml.Open()!;
        using var rig = new GpuRig(nv);
        var r = new Tuner(rig, new() { MaxCore = core, MaxMemory = memory }).Run(s =>
        {
            if (s.Ok is not null) Console.WriteLine($"{s.Fraction,4:P0} {s.Phase,-8} ядро {s.Core,4} память {s.Memory,5}: {(s.Ok.Value ? "ок" : s.Note)} {s.Trial}");
        }, CancellationToken.None);
        Console.WriteLine($"итог: ядро +{r.Core}, память +{r.Memory}, вычисления {r.ComputeGain:+0.0%;-0.0%}, полоса {r.BandwidthGain:+0.0%;-0.0%}, перезапусков {r.Resets}, {r.Seconds:0} с");
        Console.WriteLine($"сейчас смещения: {nv.Offset(false)}, {nv.Offset(true)}");
    }
}
