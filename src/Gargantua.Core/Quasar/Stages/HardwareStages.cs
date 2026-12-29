using System.ComponentModel;
using System.Text.Json;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Quasar.Stages;

/// Собственная схема питания: процессор не сбрасывает частоту между кадрами. После игры схема удаляется без следа.
public sealed class PowerStage : IStage
{
    static readonly Guid Ours = new("b1ac4010-1e00-4b1d-9a4e-0051a5a20001");
    static readonly Guid Cpu = new("54533251-82be-4824-96c1-47b60b740d00"), Pcie = new("501a4d13-42af-4429-9fd1-a8218c268e20"),
        Usb = new("2a737441-1930-4402-8d77-b2bebba308a3"), Disk = new("0012ee47-9041-4b5d-9b77-535fba8b1442");

    static readonly (Guid Group, Guid Setting, uint Value, string Why)[] Tuning =
    [
        (Cpu, new("893dee8e-2bef-41e0-89c6-b55d0929964c"), 100, "нижняя частота 100 %"),
        (Cpu, new("bc5038f7-23e0-4960-96da-33abaf5935ec"), 100, "верхняя частота 100 %"),
        (Cpu, new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"), 0, "Speed Shift: только скорость"),
        (Cpu, new("be337238-0d82-4146-a960-4f3749d470c7"), 2, "агрессивный Turbo Boost"),
        (Cpu, new("0cc5b647-c1df-4637-891a-dec35c318583"), 100, "ядра не паркуются"),
        (Cpu, new("5d76a2ca-e8c0-402f-a133-2158492d58ad"), 0, "сон простаивающих ядер оставлен: без него Turbo ниже"),
        (Pcie, new("ee12f906-d277-404b-b6da-e5fa1a576df5"), 0, "PCIe без экономии"),
        (Usb, new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), 0, "USB без засыпания"),
        (Disk, new("6738e2c4-e8a5-4a42-b16a-e040e769756e"), 0, "HDD не останавливается посреди боя"),
    ];

    public string Id => "power";
    public string Title => "План питания";
    public string About => "Процессор держит полную частоту и не засыпает между кадрами, PCIe и USB не экономят, жёсткий диск не останавливается.";

    public Plan Prepare(Ignition x)
    {
        var now = PowerPlans.Active();
        return Plan.With((now == Ours ? PowerPlans.Balanced : now).ToString());
    }

    public string Apply(Ignition x, string snapshot)
    {
        if (PowerPlans.Exists(Ours) && PowerPlans.Active() != Ours) PowerPlans.Delete(Ours);
        if (!PowerPlans.Exists(Ours)) PowerPlans.Duplicate(PowerPlans.Exists(PowerPlans.HighPerformance) ? PowerPlans.HighPerformance : PowerPlans.Balanced, Ours, "Гаргантюа: квазар");
        foreach (var (group, setting, value, why) in Tuning)
            try { PowerPlans.Write(Ours, group, setting, value); }
            catch (Win32Exception e) { Log.Write($"План питания, {why}: {e.Message}"); }
        PowerPlans.Activate(Ours);
        if (PowerPlans.Active() != Ours) throw new InvalidOperationException("Windows не переключила план");
        return $"«{PowerPlans.Name(Guid.Parse(snapshot))}» → «Квазар»";
    }

    public void Revert(string snapshot)
    {
        var was = Guid.Parse(snapshot);
        PowerPlans.Activate(PowerPlans.Exists(was) ? was : PowerPlans.Balanced);
        PowerPlans.Delete(Ours);
    }
}

public sealed class GpuPowerStage(Nvml? gpu) : IStage
{
    public string Id => "gpu-power";
    public string Title => "Лимит видеокарты";
    public string About => "Разрешает карте брать максимум ватт, заложенный производителем. Держит частоту там, где раньше упиралась в лимит.";

    public Plan Prepare(Ignition x)
    {
        if (gpu is null) return Plan.Skip("нет карты NVIDIA");
        var p = gpu.Power();
        return p.CurrentWatts == Goal(p, x) ? Plan.Skip($"уже {p.CurrentWatts} Вт") : Plan.With(p.CurrentWatts.ToString());
    }

    static int Goal(GpuPowerRange p, Ignition x) => x.Settings.GpuWatts == 0 ? p.MaxWatts : Math.Clamp(x.Settings.GpuWatts, p.MinWatts, p.MaxWatts);

    public string Apply(Ignition x, string snapshot)
    {
        var goal = Goal(gpu!.Power(), x);
        gpu.SetPower(goal);
        var now = gpu.Power().CurrentWatts;
        return now == goal ? $"{snapshot} → {now} Вт" : throw new InvalidOperationException($"карта осталась на {now} Вт");
    }

    public void Revert(string snapshot) => gpu?.SetPower(int.Parse(snapshot));
}

/// Разгон смещением частоты. Выключен, пока человек сам его не включит.
public sealed class GpuClocksStage(Nvml? gpu) : IStage
{
    sealed record Was(int Core, int Memory);

    public string Id => "gpu-clocks";
    public string Title => "Разгон видеокарты";
    public string About => "Сдвигает частоты ядра и памяти относительно заводских. Это разгон: прибавку подбирает калибровка, при сбое драйвера он отключается сам.";

    public Plan Prepare(Ignition x)
    {
        if (gpu is null) return Plan.Skip("нет карты NVIDIA");
        if (x.Settings is { CoreOffset: 0, MemoryOffset: 0 }) return Plan.Skip("прибавка не подобрана");
        return Plan.With(JsonSerializer.Serialize(new Was(gpu.Offset(false).Mhz, gpu.Offset(true).Mhz)));
    }

    public string Apply(Ignition x, string snapshot)
    {
        Set(x.Settings.CoreOffset, x.Settings.MemoryOffset);
        var (core, memory) = (gpu!.Offset(false).Mhz, gpu.Offset(true).Mhz);
        return $"ядро {core:+0;-0;0} МГц, память {memory:+0;-0;0} МГц";
    }

    public void Revert(string snapshot)
    {
        var was = JsonSerializer.Deserialize<Was>(snapshot)!;
        Set(was.Core, was.Memory);
    }

    void Set(int core, int memory)
    {
        gpu!.SetOffset(false, core);
        gpu.SetOffset(true, memory);
    }
}

public sealed class ScreenStage : IStage
{
    public string Id => "screen";
    public string Title => "Частота экрана";
    public string About => "Проверяет, что экран работает на своей лучшей частоте: Windows иногда молча сбрасывает её после обновлений и смены кабеля.";

    public Plan Prepare(Ignition x)
    {
        var now = Display.Current();
        return Display.BestHz(now) <= now.Hz ? Plan.Skip($"уже {now.Hz} Гц") : Plan.With(now.Hz.ToString());
    }

    public string Apply(Ignition x, string snapshot)
    {
        var best = Display.BestHz(Display.Current());
        return Display.SetHz(best) ? $"{snapshot} → {best} Гц" : throw new InvalidOperationException($"экран не принял {best} Гц");
    }

    public void Revert(string snapshot) => Display.SetHz(int.Parse(snapshot));
}
