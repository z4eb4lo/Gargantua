using System.Globalization;
using Gargantua.Core.Junk;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Audit;

public enum Grade { Good, Note, Warn, Bad }

/// Одна проверка железа. Part: узел на модели компьютера, к которому она относится.
public sealed record Check(string Id, string Part, string Title, Grade Grade, string Value, string Why)
{
    /// Надпись на кнопке починки. null, если чинить нечего или это не дело программы.
    public string? Fix { get; init; }
    public string? Warning { get; init; }
    /// Подействует после перезагрузки.
    public bool Restart { get; init; }
    /// Уже исправлено нами, можно вернуть как было.
    public bool CanUndo { get; init; }
    /// Раздел программы, где эту находку решают.
    public string? Goto { get; init; }
}

/// Судит железо по фактам. Чистая логика: всё, что нужно знать, лежит в MachineFacts.
public static class Auditor
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static IReadOnlyList<Check> Judge(MachineFacts m)
    {
        var all = new List<Check>();
        void Add(Check? c) { if (c is not null) all.Add(c); }

        Add(GpuIdle(m));
        Add(GpuLink(m));
        Add(ReBar(m));
        Add(Scheduling(m));
        Add(Interrupts(m));
        Add(Integrity(m));
        Add(Ram(m));
        Add(Screen(m));
        foreach (var d in m.Disks) Add(Disk(d, m));
        Add(NvmeSlot(m));
        Add(GameDisk(m));
        Add(Trim(m));
        Add(GameMode(m));
        Add(Capture(m));
        Add(Sandbox(m));
        return [.. all.OrderByDescending(c => c.Grade)];
    }

    static Check? GpuIdle(MachineFacts m)
    {
        if (m.Gpu is null) return null;
        if (m.GlobalPowerMode is null)
            return new("gpu-idle", "gpu", "Питание видеокарты", Grade.Note, "нет данных",
                "Не удалось прочитать общий профиль NVIDIA. Проверьте режим питания в панели управления драйвера.");
        var resting = m.GpuLoad is >= 0 and < MachineReader.Resting && m.GpuWatts > 0 && double.IsFinite(m.GpuWatts);
        var sample = $"{m.GpuWatts:0} Вт при {m.GpuLoad} %";
        var context = resting ? "Это замер при малой загрузке. Текущие показания видны на «Горизонте». " : "";
        var pinned = m.GlobalPowerMode is { Value: NvProfiles.PowerMax, Own: true, Factory: false };
        const int restWatts = 30;
        if (pinned)
            return new("gpu-idle", "gpu", "Питание видеокарты", Grade.Bad, resting ? sample : "максимум для всех программ",
                context + "В общем профиле NVIDIA выбрана «Максимальная производительность». Это может повышать расход энергии в простое. " +
                (m.GameDrive is null ? "Genshin не найдена. Проверьте режим в панели управления NVIDIA." :
                    "Можно вернуть общий режим по умолчанию и оставить максимум в профиле Genshin Impact."))
            {
                Fix = m.GameDrive is null ? null : "Дать карте отдыхать", Restart = true,
                Warning = m.GameDrive is null ? null : "Изменение останется после выхода. Другие игры и программы без своего режима питания перейдут на общий режим по умолчанию.",
            };
        return resting && m.GpuWatts > restWatts
            ? new("gpu-idle", "gpu", "Отдых видеокарты", Grade.Note, sample,
                context + "Потребление выше 30 Вт. Проверьте открытые программы и частоту монитора. Если недавно меняли режим питания, повторите замер после перезагрузки.")
            : new("gpu-idle", "gpu", "Отдых видеокарты", Grade.Good, resting ? sample : "разрешён", context + "В общем профиле не обнаружен принудительный максимум. Потребление зависит от нагрузки и режима монитора.");
    }

    static Check? GpuLink(MachineFacts m)
    {
        if (m.Gpu is not { } g) return null;
        if (g.PcieMaxWidth <= 0 || g.PcieWidth <= 0 || g.PcieMaxGen <= 0 || g.PcieGen <= 0)
            return new("gpu-link", "gpu", "Шина видеокарты", Grade.Note, "нет данных", "Драйвер не сообщил ширину или поколение шины PCIe.");
        // У младших карт дорожек восемь физически, хотя драйвер рапортует о шестнадцати.
        var lanes = g.PcieMaxWidth;
        foreach (var name in (string[])["5050", "5060", "4060", "3050", "7600", "6600"]) if (g.Name.Contains(name)) lanes = Math.Min(lanes, 8);
        var full = g.PcieWidth >= lanes;
        var grade = !full ? Grade.Bad : g.PcieGen < g.PcieMaxGen ? Grade.Note : Grade.Good;
        return new("gpu-link", "gpu", "Шина видеокарты", grade, $"PCIe {g.PcieGen}.0 ×{g.PcieWidth}",
            $"Максимум по данным драйвера — PCIe {g.PcieMaxGen}.0. Под нагрузкой режим может измениться. " +
            (full ? "Ширина шины соответствует карте." : $"Карта поддерживает ×{lanes}. Проверьте ширину слота по инструкции к плате."));
    }

    static Check? ReBar(MachineFacts m)
    {
        if (m.Gpu is not { } g) return null;
        if (g.Bar1 <= 0 || g.Vram <= 0)
            return new("rebar", "gpu", "Resizable BAR", Grade.Note, "нет данных", "Драйвер не сообщил размер окна BAR1 или объём видеопамяти.");
        var on = g.Bar1 >= g.Vram * 9 / 10;
        return new("rebar", "gpu", "Resizable BAR", on ? Grade.Good : Grade.Note, on ? "вероятно включён" : "малое окно",
            $"Размер окна BAR1 по данным драйвера: {Say.Size(g.Bar1)}." +
            (on ? "" : " Проверьте в BIOS настройки Above 4G Decoding и Re-Size BAR Support."));
    }

    static Check? Scheduling(MachineFacts m) => m.HardwareScheduling switch
    {
        null => null,
        true => new("hags", "gpu", "Аппаратный планировщик", Grade.Good, "включён", "Карта сама управляет своей очередью. Нужен для генерации кадров DLSS."),
        false when m.HardwareSchedulingWanted => new("hags", "gpu", "Аппаратный планировщик", Grade.Note, "включится после перезагрузки", "Настройка записана."),
        false => new("hags", "gpu", "Аппаратный планировщик", Grade.Warn, "выключен", "Без него недоступна генерация кадров DLSS, а очередью кадров занимается процессор.") { Fix = "Включить", Restart = true },
    };

    static Check? Interrupts(MachineFacts m) => m.GpuMessageInterrupts switch
    {
        null => null,
        true => new("msi", "gpu", "Прерывания видеокарты", Grade.Good, "MSI", "Карта сообщает о себе напрямую, без общей линии прерываний."),
        false => new("msi", "gpu", "Прерывания видеокарты", Grade.Warn, "общая линия", "Карта делит линию прерываний с другими устройствами, отсюда лишние задержки. Лечится чистой установкой драйвера."),
    };

    static Check Integrity(MachineFacts m)
    {
        const string title = "Целостность памяти";
        return (m.MemoryIntegrity, m.MemoryIntegrityWanted) switch
        {
            (true, true) => new("hvci", "cpu", title, Grade.Good, "включена", "Windows проверяет код ядра с помощью виртуализации. Игровой режим сохраняет эту защиту."),
            (true, false) => new("hvci", "cpu", title, Grade.Note, "выключится после перезагрузки", "Настройка записана, старая ещё действует."),
            (false, true) => new("hvci", "cpu", title, Grade.Note, "включится после перезагрузки", "Настройка записана, старая ещё действует."),
            _ => new("hvci", "cpu", title, Grade.Note, "выключена", "Windows не проверяет код ядра с помощью виртуализации. Игровой режим не меняет эту настройку."),
        };
    }

    static Check? Ram(MachineFacts m)
    {
        var sticks = m.Firmware.Memory;
        if (sticks.Count == 0) return null;
        var (actual, rated) = (sticks.Min(s => s.ActualMts), sticks.Min(s => s.RatedMts));
        var kits = sticks.Select(s => (s.Maker, s.Part)).Distinct().ToArray();
        var channels = sticks.Select(s => s.Slot.Contains("ChannelA-", StringComparison.OrdinalIgnoreCase) ? "A"
            : s.Slot.Contains("ChannelB-", StringComparison.OrdinalIgnoreCase) ? "B" : null).Distinct().ToArray();
        var value = $"{sticks.Sum(s => s.Bytes) >> 30} ГБ" + (actual > 0 ? $", {actual} МТ/с" : ", скорость неизвестна");
        var mixed = kits.Length > 1 ? $" Разные комплекты: {string.Join(" и ", kits.Select(k => $"{k.Maker} {k.Part}"))}." : "";

        if (channels.Length == 1 && channels[0] is not null)
            return new("ram", "ram", "Оперативная память", Grade.Bad, value + ", один канал", "Все модули стоят в одном канале. Проверьте расположение модулей по инструкции к плате." + mixed);
        if (actual > 0 && rated > 0 && actual < rated * 95 / 100)
            return new("ram", "ram", "Оперативная память", Grade.Bad, $"{value} из {rated}", "Память работает медленнее паспорта. Проверьте настройки XMP в BIOS." + mixed);
        var known = !channels.Contains(null);
        var grade = known && actual > 0 && rated > 0 && kits.Length == 1 ? Grade.Good : Grade.Note;
        return new("ram", "ram", "Оперативная память", grade, value,
            (known ? "Модули установлены в каналах A и B." : "По обозначениям слотов каналы определить не удалось.") + mixed);
    }

    static Check Screen(MachineFacts m)
    {
        var (now, best) = (m.Screen.Hz, m.BestHz);
        if (m.Screen.Remote)
            return new("screen", "screen", "Частота экрана", Grade.Note, "удалённый сеанс", "Windows показывает виртуальный экран. Чтобы проверить частоту монитора, откройте программу за этим компьютером.");
        if (now <= 1 || best <= 1)
            return new("screen", "screen", "Частота экрана", Grade.Note, "нет данных", "Windows не сообщила частоту монитора. Проверьте её в дополнительных параметрах дисплея.");
        return now >= best
            ? new("screen", "screen", "Частота экрана", Grade.Good, $"{now} Гц", $"Лучшая частота для {m.Screen.Width}×{m.Screen.Height}.")
            : new("screen", "screen", "Частота экрана", Grade.Bad, $"{now} из {best} Гц", "Экран работает медленнее, чем умеет: лишние кадры просто не видны.") { Fix = $"Включить {best} Гц" };
    }

    static Check Disk(DiskInfo d, MachineFacts m)
    {
        var id = "disk-" + (d.Letters.Length > 0 ? d.Letters : d.Number.ToString());
        var h = d.Health;
        var facts = new List<string>();
        if (h is not null)
        {
            facts.Add(h.PowerOnHours > 20_000 ? $"отработал {(h.PowerOnHours / 8766.0).ToString("0.0", Ru)} года чистого времени" : $"отработал {Say.Count(h.PowerOnHours, "час", "часа", "часов")}");
            if (h.LifeLeft is { } left) facts.Add($"ресурс {left} %");
            if (h.WrittenBytes is { } w) facts.Add($"записано {(w / 1e12).ToString("0", Ru)} ТБ");
            if (h.Bad > 0) facts.Add($"сбойных блоков: {h.Bad}");
        }
        var story = facts.Count > 0 ? char.ToUpper(facts[0][0]) + string.Join(", ", facts)[1..] + "." : "Диск не сообщает о своём здоровье.";
        var volume = m.Volumes.FirstOrDefault(v => d.Letters.Contains(v.Letter));
        double? free = volume.Total > 0 ? volume.Free * 100.0 / volume.Total : null;
        var name = $"{(d.Letters.Length > 0 ? d.Letters[0] + ": " : "")}{d.Model}";

        if (h is { LifeLeft: < 10 } or { Bad: >= 20 })
            return new(id, id, name, Grade.Bad, h.LifeLeft is { } l and < 10 ? $"ресурс {l} %" : $"сбойных блоков: {h.Bad}", story + " Диск на исходе: перенесите важное и замените его.");
        if (free is < 10)
            return new(id, id, name, Grade.Bad, $"свободно {Say.Size(volume.Free)} ({free.Value.ToString("0.#", Ru)} %)",
                story + " На томе осталось меньше 10 % свободного места.") { Goto = "accretion" };
        if (h is { Bad: > 0 } || h?.PowerOnHours > 60_000)
            return new(id, id, name, Grade.Warn, h!.LifeLeft is { } v ? $"ресурс {v} %, {(h.PowerOnHours / 8766.0).ToString("0.0", Ru)} года работы" : $"{(h.PowerOnHours / 8766.0).ToString("0.0", Ru)} года работы",
                story + (d.Letters.Contains('C') ? " На нём живёт Windows. Работает, но возраст почтенный: держите копию важного и планируйте переезд на NVMe." : " Работает, но держать на нём единственную копию важного не стоит."));
        if (free is null)
            return new(id, id, name, Grade.Note, h?.LifeLeft is { } life ? $"ресурс {life} %" : "нет данных о месте", story + " Свободное место определить не удалось.");
        return new(id, id, name, h is null ? Grade.Note : Grade.Good, h?.LifeLeft is { } ok ? $"ресурс {ok} %" : $"свободно {Say.Size(volume.Free)}", story);
    }

    static Check? NvmeSlot(MachineFacts m)
    {
        if (m.NvmeLinks.Count != 1 || m.Disks.Where(d => d.Kind == DiskKind.Nvme).ToArray() is not [var disk]) return null;
        var l = m.NvmeLinks[0];
        var part = "disk-" + (disk.Letters.Length > 0 ? disk.Letters : disk.Number.ToString());
        if (l.Gen <= 0 || l.Width <= 0 || l.MaxGen <= 0 || l.MaxWidth <= 0)
            return new("nvme-slot", part, "Слот NVMe", Grade.Note, "нет данных", "Не удалось сравнить текущий и максимальный режимы PCIe.");
        return l.Gen >= l.MaxGen && l.Width >= l.MaxWidth
            ? new("nvme-slot", part, "Слот NVMe", Grade.Good, $"PCIe {l.Gen}.0 ×{l.Width}", "Режим PCIe соответствует заявленному максимуму.")
            : new("nvme-slot", part, "Слот NVMe", Grade.Warn, $"PCIe {l.Gen}.0 ×{l.Width} из {l.MaxGen}.0 ×{l.MaxWidth}", "Режим PCIe ниже заявленного максимума. Проверьте характеристики разъёма M.2 по инструкции к плате.");
    }

    static Check? GameDisk(MachineFacts m)
    {
        if (m.GameDrive is not { } letter || m.Disks.FirstOrDefault(d => d.Letters.Contains(letter)) is not { } d) return null;
        return d.Kind switch
        {
            DiskKind.Hdd => new("game-disk", "disk-" + d.Letters, "Где живёт Genshin", Grade.Warn, $"жёсткий диск {letter}:", "При подгрузке мира возможны задержки. Игру можно перенести на SSD через HoYoPlay."),
            _ => new("game-disk", "disk-" + d.Letters, "Где живёт Genshin", Grade.Good, d.Kind == DiskKind.Nvme ? $"NVMe {letter}:" : $"SSD {letter}:", "Игра установлена на твердотельном накопителе. Скорость подгрузки не измерялась."),
        };
    }

    static Check Trim(MachineFacts m) => m.Trim
        ? new("trim", "system", "TRIM", Grade.Good, "включён", "SSD знают, какие блоки свободны, и не теряют скорость записи.")
        : new("trim", "system", "TRIM", Grade.Bad, "выключен", "SSD не знают, какие блоки свободны, и со временем пишут всё медленнее.") { Fix = "Включить" };

    static Check GameMode(MachineFacts m) => m.GameMode
        ? new("game-mode", "system", "Игровой режим Windows", Grade.Good, "включён", "Windows не ставит обновления и отдаёт игре приоритет.")
        : new("game-mode", "system", "Игровой режим Windows", Grade.Note, "выключен", "Настройка Windows действует независимо от квазара.");

    static Check Capture(MachineFacts m) => m.BackgroundCapture
        ? new("capture", "gpu", "Фоновая запись игр", Grade.Note, "включена", "Запись последних минут игры в Xbox Game Bar может занимать кодировщик, диск и видеопамять.")
        : new("capture", "gpu", "Фоновая запись игр", Grade.Good, "выключена", "Xbox Game Bar не пишет видео в фоне.");

    static Check? Sandbox(MachineFacts m) => m.SandboxBytes <= 0 ? null
        : new("sandbox", "ram", "Песочница Windows", Grade.Note, $"{Say.Size(m.SandboxBytes)} ОЗУ", "Компонент держит наготове виртуальную машину, даже если вы её не открываете. Если песочница не нужна, её убирают в «Компонентах Windows».")
        { Goto = "features" };
}
