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
    public string About => "На копии вашего плана ставит минимум процессора на 100 %, отключает парковку ядер и экономию PCIe и USB. Диску разрешает крутиться до конца игры.";

    public Plan Prepare(Ignition x)
    {
        var now = PowerPlans.Active();
        if (now == Ours || PowerPlans.Exists(Ours)) return Plan.Skip("схема с этим идентификатором уже существует");
        return Plan.With(now.ToString());
    }

    public string Apply(Ignition x, string snapshot)
    {
        var original = Guid.Parse(snapshot);
        if (PowerPlans.Active() != original) throw new StageChangedException("План питания уже сменился");
        PowerPlans.Duplicate(original, Ours, "Гаргантюа: квазар");
        var changed = 0;
        foreach (var (group, setting, value, why) in Tuning)
            try
            {
                PowerPlans.Write(Ours, group, setting, value);
                if (PowerPlans.Read(Ours, group, setting) == value) changed++;
            }
            catch (Win32Exception e) { Log.Write($"План питания, {why}: {e.Message}"); }
        if (changed == 0) throw new InvalidOperationException("Windows не приняла параметры питания");
        PowerPlans.Activate(Ours);
        if (PowerPlans.Active() != Ours) throw new InvalidOperationException("Windows не переключила план");
        return $"«{PowerPlans.Name(original)}» → «Квазар», параметров: {changed}/{Tuning.Length}";
    }

    public void Revert(string snapshot)
    {
        var was = Guid.Parse(snapshot);
        if (PowerPlans.Active() == Ours)
        {
            var target = PowerPlans.Exists(was) ? was : PowerPlans.Balanced;
            PowerPlans.Activate(target);
            if (PowerPlans.Active() != target) throw new InvalidOperationException("Не удалось вернуть план питания");
        }
        if (PowerPlans.Exists(Ours) && !PowerPlans.Delete(Ours)) throw new InvalidOperationException("Не удалось убрать временный план");
    }
}

public sealed class GpuPowerStage(IGpuControls? gpu) : IStage
{
    sealed record Power(int Before, int Target);
    public string Id => "gpu-power";
    public string Title => "Лимит видеокарты";
    public string About => "Разрешает карте брать максимум ватт, заложенный производителем. Держит частоту там, где раньше упиралась в лимит.";

    public Plan Prepare(Ignition x)
    {
        if (gpu is null) return Plan.Skip("нет карты NVIDIA");
        var p = gpu.Power();
        var goal = Goal(p, x);
        return p.CurrentWatts == goal ? Plan.Skip($"уже {p.CurrentWatts} Вт") : Plan.With(JsonSerializer.Serialize(new Power(p.CurrentWatts, goal)), p.CurrentWatts.ToString());
    }

    static int Goal(GpuPowerRange p, Ignition x) => x.Settings.GpuWatts == 0 ? p.MaxWatts : Math.Clamp(x.Settings.GpuWatts, p.MinWatts, p.MaxWatts);

    public string Apply(Ignition x, string snapshot)
    {
        var (before, goal) = JsonSerializer.Deserialize<Power>(snapshot)!;
        if (gpu!.Power().CurrentWatts != before) throw new StageChangedException("Лимит уже изменился");
        gpu.SetPower(goal);
        var now = gpu.Power().CurrentWatts;
        return now == goal ? $"{before} → {now} Вт" : throw new InvalidOperationException($"карта осталась на {now} Вт");
    }

    public void Revert(string snapshot)
    {
        if (gpu is null) throw new InvalidOperationException("Нет связи с видеокартой");
        var now = gpu.Power().CurrentWatts;
        var (before, target) = int.TryParse(snapshot, out var old) ? new Power(old, now) : JsonSerializer.Deserialize<Power>(snapshot)!;
        if (now != target || now == before) return;
        gpu.SetPower(before);
        if (gpu.Power().CurrentWatts != before) throw new InvalidOperationException("Карта не вернула прежний лимит");
    }
}

/// Разгон смещением частоты. Выключен, пока человек сам его не включит.
public sealed class GpuClocksStage(IGpuControls? gpu) : IStage
{
    sealed record Was(int Core, int Memory, int? AppliedCore = null, int? AppliedMemory = null);

    public string Id => "gpu-clocks";
    public string Title => "Разгон видеокарты";
    public string About => "Применяет выбранную прибавку к частотам ядра и памяти. Разгон может вызвать сбой драйвера. При нестабильности выключите эту ступень.";

    public Plan Prepare(Ignition x)
    {
        if (gpu is null) return Plan.Skip("нет карты NVIDIA");
        if (x.Settings is { CoreOffset: 0, MemoryOffset: 0 }) return Plan.Skip("прибавка не подобрана");
        var was = new Was(gpu.Offset(false).Mhz, gpu.Offset(true).Mhz);
        return Plan.With(JsonSerializer.Serialize(was with { AppliedCore = x.Settings.CoreOffset, AppliedMemory = x.Settings.MemoryOffset }), JsonSerializer.Serialize(was));
    }

    public static string Capture(IGpuControls gpu) => JsonSerializer.Serialize(new Was(gpu.Offset(false).Mhz, gpu.Offset(true).Mhz));

    public string Apply(Ignition x, string snapshot)
    {
        var was = JsonSerializer.Deserialize<Was>(snapshot)!;
        if (gpu!.Offset(false).Mhz != was.Core || gpu.Offset(true).Mhz != was.Memory) throw new StageChangedException("Частоты уже изменились");
        Set(false, x.Settings.CoreOffset);
        Set(true, x.Settings.MemoryOffset);
        var (core, memory) = (gpu!.Offset(false).Mhz, gpu.Offset(true).Mhz);
        return $"ядро {core:+0;-0;0} МГц, память {memory:+0;-0;0} МГц";
    }

    public void Revert(string snapshot)
    {
        var was = JsonSerializer.Deserialize<Was>(snapshot)!;
        if (gpu is null) throw new InvalidOperationException("Нет связи с видеокартой");
        try { if (was.AppliedCore is null || gpu.Offset(false).Mhz == was.AppliedCore) Set(false, was.Core); }
        finally { if (was.AppliedMemory is null || gpu.Offset(true).Mhz == was.AppliedMemory) Set(true, was.Memory); }
    }

    void Set(bool memory, int offset)
    {
        var now = gpu!.Offset(memory);
        if (now.Mhz == offset) return;
        if (offset < now.Min || offset > now.Max) throw new InvalidOperationException("Частота вне диапазона карты");
        gpu.SetOffset(memory, offset);
        if (gpu.Offset(memory).Mhz != offset) throw new InvalidOperationException("Карта не подтвердила частоту");
    }
}

public sealed class ScreenStage : IStage
{
    sealed record Change(ScreenMode Before, int Target);
    public string Id => "screen";
    public string Title => "Частота экрана";
    public string About => "Проверяет, что экран работает на своей лучшей частоте: Windows иногда молча сбрасывает её после обновлений и смены кабеля.";

    public Plan Prepare(Ignition x)
    {
        var now = Display.Current();
        if (now.Remote) return Plan.Skip("удалённый сеанс: монитор не переключаю");
        if (now.Hz <= 1) return Plan.Skip("нет данных об экране");
        var best = Display.BestHz(now);
        if (best <= 1) return Plan.Skip("нет данных о режимах экрана");
        return best <= now.Hz ? Plan.Skip($"уже {now.Hz} Гц") : Plan.With(JsonSerializer.Serialize(new Change(now, best)));
    }

    public string Apply(Ignition x, string snapshot)
    {
        var (before, best) = JsonSerializer.Deserialize<Change>(snapshot)!;
        if (Display.Current() != before) throw new StageChangedException("Режим экрана уже сменился");
        Switch(best);
        return $"{before.Hz} → {best} Гц";
    }

    public void Revert(string snapshot)
    {
        if (int.TryParse(snapshot, out var hz)) { Switch(hz); return; }
        var (before, goal) = JsonSerializer.Deserialize<Change>(snapshot)!;
        var now = Display.Current();
        if (now.Hz <= 1) throw new InvalidOperationException("Экран недоступен");
        if (now == (before with { Hz = goal })) Switch(before.Hz);
    }

    static void Switch(int hz)
    {
        if (!Display.SetHz(hz) || Display.Current().Hz != hz) throw new InvalidOperationException($"Экран не принял {hz} Гц");
    }
}
