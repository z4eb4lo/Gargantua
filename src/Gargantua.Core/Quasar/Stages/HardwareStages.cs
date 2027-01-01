using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Quasar.Stages;

/// Собственная схема питания: процессор не сбрасывает частоту между кадрами. После игры схема удаляется без следа.
public sealed class PowerStage : IStage
{
    static readonly Guid Ours = new("b1ac4010-1e00-4b1d-9a4e-0051a5a20001");
    const string Temporary = "Гаргантюа: квазар";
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

    public string Apply(Ignition x, string snapshot) => Apply(x, snapshot, () => { });
    public string Apply(Ignition x, string snapshot, Action begin)
    {
        var original = Guid.Parse(snapshot);
        if (Plan.Recheck(PowerPlans.Active) != original || Plan.Recheck(() => PowerPlans.Exists(Ours)))
            throw new StageChangedException("Состав планов питания уже изменился");
        begin();
        try { PowerPlans.Duplicate(original, Ours, Temporary); }
        catch (Win32Exception e) when (e.NativeErrorCode == 183) { throw new StageChangedException("Временная схема уже занята"); }
        CheckName();
        var changed = 0;
        foreach (var (group, setting, value, why) in Tuning)
            try
            {
                PowerPlans.Write(Ours, group, setting, value);
                if (PowerPlans.Read(Ours, group, setting) == value) changed++;
            }
            catch (Win32Exception e) { Log.Write($"План питания, {why}: {e.Message}"); }
        if (changed == 0) throw new InvalidOperationException("Windows не приняла параметры питания");
        if (PowerPlans.Active() != original) throw new InvalidOperationException("Во время настройки сменился план питания");
        CheckName();
        PowerPlans.Activate(Ours);
        if (PowerPlans.Active() != Ours) throw new InvalidOperationException("Windows не переключила план");
        return $"«{PowerPlans.Name(original)}» → «Квазар», параметров: {changed}/{Tuning.Length}";
    }

    public void Revert(string snapshot)
    {
        if (!Guid.TryParse(snapshot, out var was) || was == Guid.Empty || was == Ours)
            throw new InvalidDataException("В quasar.json неверно указан прежний план питания.");
        if (PowerPlans.Active() == Ours)
        {
            CheckName();
            var target = PowerPlans.Exists(was) ? was : PowerPlans.Balanced;
            PowerPlans.Activate(target);
            if (PowerPlans.Active() != target) throw new InvalidOperationException("Не удалось вернуть план питания");
        }
        if (!PowerPlans.Exists(Ours)) return;
        CheckName();
        if (!PowerPlans.Delete(Ours) || PowerPlans.Exists(Ours)) throw new InvalidOperationException("Не удалось убрать временный план");
    }

    static void CheckName()
    {
        if (PowerPlans.Name(Ours) != Temporary) throw new InvalidOperationException("Временный план питания переименован или недоступен");
    }
}

public sealed class GpuPowerStage(IGpuControls? gpu) : IStage
{
    sealed record Power(int Before, int Target)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Unverified { get; init; }
    }
    public string Id => "gpu-power";
    public string Title => "Лимит видеокарты";
    public string About => "Разрешает карте брать максимум ватт, заложенный производителем. Держит частоту там, где раньше упиралась в лимит.";

    public Plan Prepare(Ignition x)
    {
        if (gpu is null) return Plan.Skip("нет карты NVIDIA");
        var p = Current(gpu);
        var goal = Goal(p, x);
        return p.CurrentWatts == goal ? Plan.Skip($"уже {p.CurrentWatts} Вт") : Plan.With(JsonSerializer.Serialize(new Power(p.CurrentWatts, goal)), p.CurrentWatts.ToString());
    }

    static int Goal(GpuPowerRange p, Ignition x) => x.Settings.GpuWatts == 0 ? p.MaxWatts : Math.Clamp(x.Settings.GpuWatts, p.MinWatts, p.MaxWatts);

    internal static GpuPowerRange Current(IGpuControls gpu)
    {
        var p = gpu.Power();
        if (!p.Valid) throw new InvalidOperationException("Карта не сообщила допустимый лимит мощности");
        return p;
    }

    public string Apply(Ignition x, string snapshot) => Apply(x, snapshot, () => { });
    public string Apply(Ignition x, string snapshot, Action begin)
    {
        var (before, goal) = Journal.ReadSnapshot<Power>(snapshot);
        var p = Plan.Recheck(() => Current(gpu!));
        if (p.CurrentWatts != before || !p.Contains(goal))
            throw new StageChangedException("Лимит мощности или его диапазон уже изменился");
        begin();
        gpu!.SetPower(goal);
        var now = gpu.Power().CurrentWatts;
        return now == goal ? $"{before} → {now} Вт" : throw new InvalidOperationException($"карта осталась на {now} Вт");
    }

    public void Revert(string snapshot)
    {
        if (gpu is null) throw new InvalidOperationException("Нет связи с видеокартой");
        var range = gpu.Power();
        var now = range.CurrentWatts;
        if (!range.Contains(now)) throw new InvalidOperationException("Карта не сообщила текущий лимит мощности");
        var legacy = int.TryParse(snapshot, out var old);
        var saved = legacy ? new Power(old, now) : Journal.ReadSnapshot<Power>(snapshot);
        var (before, target) = saved;
        var check = legacy
            ? $"Проверьте лимит: цель — исходные {before} Вт из старой записи; верните их и дождитесь повторной проверки или перезапустите программу."
            : $"Проверьте лимит: верните {before} Вт и дождитесь повторной проверки или перезапустите программу.";
        if (saved.Unverified && now != before && now != target) throw new InvalidOperationException(check);
        if (!range.Contains(before) || !range.Contains(target))
            throw new InvalidDataException("Лимит мощности из quasar.json вне диапазона карты.");
        if (now != target || now == before) return;
        Exception? failure = null;
        try { gpu.SetPower(before); }
        catch (Exception e) { failure = e; }

        // Даже при отказе драйвер мог изменить лимит. Повторяем только недостоверное чтение.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            GpuPowerRange after;
            try
            {
                after = gpu.Power();
                if (!after.Contains(after.CurrentWatts) || !after.Contains(before) || !range.Contains(after.CurrentWatts))
                    throw new InvalidOperationException("Карта не сообщила текущий лимит мощности");
            }
            catch (Exception e) { failure ??= e; continue; }
            if (after.CurrentWatts == before && failure is null) return;
            if (after.CurrentWatts != now)
                throw new StageRetryException(failure?.Message ?? "Карта не вернула прежний лимит",
                    JsonSerializer.Serialize(new Power(before, after.CurrentWatts)));
            throw failure ?? new InvalidOperationException("Карта не вернула прежний лимит");
        }
        // Без подтверждённой цели прежней версии допустимо только наблюдать возврат.
        throw new StageRetryException($"{failure!.Message}. {check}",
            JsonSerializer.Serialize(new Power(before, legacy ? before : target) { Unverified = true }));
    }
}

/// Разгон смещением частоты. Выключен, пока человек сам его не включит.
public sealed class GpuClocksStage(IGpuControls? gpu) : IStage
{
    sealed record Was(int Core, int Memory, int? AppliedCore = null, int? AppliedMemory = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Unverified { get; init; }
    }

    public string Id => "gpu-clocks";
    public string Title => "Разгон видеокарты";
    public string About => "Применяет выбранную прибавку к частотам ядра и памяти. Разгон может вызвать сбой драйвера. При нестабильности выключите эту ступень.";

    public Plan Prepare(Ignition x)
    {
        if (gpu is null) return Plan.Skip("нет карты NVIDIA");
        if (x.Settings is { CoreOffset: 0, MemoryOffset: 0 }) return Plan.Skip("прибавка не подобрана");
        GpuPowerStage.Current(gpu);
        var (core, memory) = Current(gpu);
        var was = new Was(core.Mhz, memory.Mhz);
        if (was.Core == x.Settings.CoreOffset && was.Memory == x.Settings.MemoryOffset) return Plan.Skip("смещения уже выставлены");
        return Plan.With(JsonSerializer.Serialize(was with { AppliedCore = x.Settings.CoreOffset, AppliedMemory = x.Settings.MemoryOffset }), JsonSerializer.Serialize(was));
    }

    static bool Outside(int mhz, GpuOffset range) => mhz < range.Min || mhz > range.Max;

    static (GpuOffset Core, GpuOffset Memory) Current(IGpuControls gpu)
    {
        var core = gpu.Offset(false);
        var memory = gpu.Offset(true);
        if (Outside(core.Mhz, core) || Outside(memory.Mhz, memory))
            throw new InvalidOperationException("Карта не сообщила допустимые смещения частот");
        return (core, memory);
    }

    public static string Capture(IGpuControls gpu)
    {
        GpuPowerStage.Current(gpu);
        var (core, memory) = Current(gpu);
        return JsonSerializer.Serialize(new Was(core.Mhz, memory.Mhz));
    }

    public string Apply(Ignition x, string snapshot) => Apply(x, snapshot, () => { });
    public string Apply(Ignition x, string snapshot, Action begin)
    {
        var was = Journal.ReadSnapshot<Was>(snapshot);
        Plan.Recheck(() => GpuPowerStage.Current(gpu!));
        var (currentCore, currentMemory) = Plan.Recheck(() => Current(gpu!));
        if (currentCore.Mhz != was.Core || currentMemory.Mhz != was.Memory) throw new StageChangedException("Частоты уже изменились");
        if (was.AppliedCore is not int targetCore || was.AppliedMemory is not int targetMemory ||
            Outside(targetCore, currentCore) || Outside(targetMemory, currentMemory))
            throw new InvalidOperationException("Выбранные частоты вне диапазона карты");
        begin();
        if (currentCore.Mhz != targetCore)
        {
            gpu!.SetOffset(false, targetCore);
            if (gpu.Offset(false).Mhz != targetCore) throw new InvalidOperationException("Карта не подтвердила частоту ядра");
        }
        Set(true, targetMemory);
        var actual = Current(gpu!);
        if (actual.Core.Mhz != targetCore || actual.Memory.Mhz != targetMemory)
            throw new InvalidOperationException("Карта не подтвердила обе частоты одновременно");
        return $"ядро {targetCore:+0;-0;0} МГц, память {targetMemory:+0;-0;0} МГц";
    }

    public void Revert(string snapshot)
    {
        var was = Journal.ReadSnapshot<Was>(snapshot);
        if (gpu is null) throw new InvalidOperationException("Нет связи с видеокартой");
        // Сначала проверяем обе частоты, чтобы неполный снимок не изменил только одну.
        var (core, memory) = Current(gpu);
        if (was.AppliedCore.HasValue != was.AppliedMemory.HasValue || Outside(was.Core, core) || Outside(was.Memory, memory)
            || was.AppliedCore is int c && Outside(c, core) || was.AppliedMemory is int m && Outside(m, memory))
            throw new InvalidDataException("Проверьте смещения частот в quasar.json: неполная пара или значение вне диапазона карты.");
        // Запись памяти может сбросить ядро. Сохраняем и ручную правку, замеченную до начала возврата.
        static string Check(int core, int memory) =>
            $"Проверьте смещения: верните ядро {core} МГц, память {memory} МГц и дождитесь повторной проверки или перезапустите программу.";
        if (was.Unverified)
        {
            if (core.Mhz == was.Core && memory.Mhz == was.Memory) return;
            if (core.Mhz != was.AppliedCore || memory.Mhz != was.AppliedMemory)
                throw new InvalidOperationException(Check(was.Core, was.Memory));
        }
        var targetCore = was.AppliedCore is null || core.Mhz == was.AppliedCore ? was.Core : core.Mhz;
        var targetMemory = was.AppliedMemory is null || memory.Mhz == was.AppliedMemory ? was.Memory : memory.Mhz;
        Exception? failure = null;
        var started = false;
        void Restore(bool isMemory, int target)
        {
            var current = gpu.Offset(isMemory);
            if (Outside(current.Mhz, current) || Outside(target, current))
                throw new InvalidOperationException("Частота вне диапазона карты");
            if (current.Mhz == target) return;
            started = true;
            gpu.SetOffset(isMemory, target);
        }

        try { Restore(true, targetMemory); }
        catch (Exception e) when (started) { failure = e; }
        // После попытки записи памяти возвращаем ядро даже при исключении драйвера.
        try { Restore(false, targetCore); }
        catch (Exception e) when (started) { failure ??= e; }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            (GpuOffset Core, GpuOffset Memory) actual;
            try
            {
                actual = Current(gpu);
                if (Outside(targetCore, actual.Core) || Outside(targetMemory, actual.Memory)
                    || Outside(actual.Core.Mhz, core) || Outside(actual.Memory.Mhz, memory))
                    throw new InvalidOperationException("Частота вне диапазона карты");
            }
            catch (Exception e) when (started) { failure ??= e; continue; }
            if (actual.Core.Mhz == targetCore && actual.Memory.Mhz == targetMemory && failure is null) return;
            if (actual.Core.Mhz != core.Mhz || actual.Memory.Mhz != memory.Mhz)
                throw new StageRetryException(failure?.Message ?? "Карта не вернула обе частоты",
                    JsonSerializer.Serialize(new Was(targetCore, targetMemory, actual.Core.Mhz, actual.Memory.Mhz)));
            throw failure ?? new InvalidOperationException("Карта не вернула обе частоты");
        }
        // Если пользователь уже изменил одно из смещений, прежняя пара больше не подтверждает наш профиль.
        var retry = core.Mhz == was.AppliedCore && memory.Mhz == was.AppliedMemory
            ? was : new Was(targetCore, targetMemory);
        throw new StageRetryException($"{failure!.Message}. {Check(targetCore, targetMemory)}",
            JsonSerializer.Serialize(retry with { Unverified = true }));
    }

    void Set(bool memory, int offset)
    {
        var now = gpu!.Offset(memory);
        if (now.Mhz == offset) return;
        if (Outside(offset, now)) throw new InvalidOperationException("Частота вне диапазона карты");
        gpu.SetOffset(memory, offset);
    }
}

public sealed class ScreenStage : IStage
{
    sealed record Change(ScreenMode Before, int Target, bool Pending = false, int? RetryAt = null);
    public string Id => "screen";
    public string Title => "Частота экрана";
    public string About => "Проверяет, что экран работает на своей лучшей частоте: Windows иногда молча сбрасывает её после обновлений и смены кабеля.";

    public Plan Prepare(Ignition x)
    {
        var now = Display.Current();
        if (now.Remote) return Plan.Skip("удалённый сеанс: монитор не переключаю");
        if (!Display.Supports(now)) return Plan.Skip("не удалось подтвердить исходный режим экрана");
        var best = Display.BestHz(now);
        if (best <= 1) return Plan.Skip("нет данных о режимах экрана");
        if (best <= now.Hz) return Plan.Skip($"уже {now.Hz} Гц");
        var change = new Change(now, best);
        return Plan.With(JsonSerializer.Serialize(change), JsonSerializer.Serialize(change with { Pending = true }));
    }

    public string Apply(Ignition x, string snapshot) => Apply(x, snapshot, () => { });
    public string Apply(Ignition x, string snapshot, Action begin)
    {
        var (before, best, _, _) = Journal.ReadSnapshot<Change>(snapshot);
        if (Display.Current() != before || Display.BestHz(before) != best || !Display.Supports(before))
            throw new StageChangedException("Режим экрана уже сменился");
        begin();
        if (!Display.SetHz(best, expected: before) || Display.Current() != (before with { Hz = best }))
            throw new InvalidOperationException($"Экран не принял {best} Гц");
        return $"{before.Hz} → {best} Гц";
    }

    public void Revert(string snapshot)
    {
        var change = int.TryParse(snapshot, out var hz) ? null : Journal.ReadSnapshot<Change>(snapshot);
        if (change is { } c && (!c.Before.Valid || c.Target <= c.Before.Hz || c.Target > ushort.MaxValue ||
            c.RetryAt is <= 1 or > ushort.MaxValue || c.Pending && c.RetryAt.HasValue))
            throw new InvalidDataException("В quasar.json неверно указан режим экрана.");
        var now = Display.Current();
        if (!now.Valid) throw new InvalidOperationException("Экран недоступен");
        var before = change?.Before ?? now with { Hz = hz };
        if (now == before) return;
        if (change is { Pending: false } && now != (before with { Hz = change.RetryAt ?? change.Target })) return;
        if (now.Width != before.Width || now.Height != before.Height)
            throw new InvalidOperationException("Для возврата частоты верните прежнее разрешение экрана");
        var ok = Display.SetHz(before.Hz, expected: now);
        var after = Display.Current();
        if (ok && after == before) return;
        var message = $"Экран не принял {before.Hz} Гц";
        if (change is not null && after.Valid && after.Width == before.Width && after.Height == before.Height && after != before)
            throw new StageRetryException(message, JsonSerializer.Serialize(change with { Pending = false, RetryAt = after.Hz }));
        throw new InvalidOperationException(message);
    }
}
