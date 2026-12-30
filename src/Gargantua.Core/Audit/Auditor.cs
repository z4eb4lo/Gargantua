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
        if (g.PcieMaxWidth <= 0 || g.PcieWidth <= 0 || g.PcieMaxGen <= 0)
            return new("gpu-link", "gpu", "Шина видеокарты", Grade.Note, "нет данных", "Драйвер не сообщил ширину или поколение шины PCIe.");
        // У младших карт дорожек восемь физически, хотя драйвер рапортует о шестнадцати.
        var lanes = g.PcieMaxWidth;
        foreach (var name in (string[])["5050", "5060", "4060", "3050", "7600", "6600"]) if (g.Name.Contains(name)) lanes = Math.Min(lanes, 8);
        var full = g.PcieWidth >= lanes;
        return new("gpu-link", "gpu", "Шина видеокарты", full ? Grade.Good : Grade.Bad, $"PCIe {g.PcieMaxGen}.0 ×{g.PcieWidth}",
            full ? "Полная ширина для этой карты, поколение ограничено платой. Узкого места здесь нет."
                 : $"Карта умеет ×{lanes}, а работает на ×{g.PcieWidth}. Обычно помогает переставить её в верхний слот и почистить контакты.");
    }

    static Check? ReBar(MachineFacts m)
    {
        if (m.Gpu is not { } g) return null;
        if (g.Bar1 <= 0 || g.Vram <= 0)
            return new("rebar", "gpu", "Resizable BAR", Grade.Note, "нет данных", "Драйвер не сообщил размер окна BAR1 или объём видеопамяти.");
        var on = g.Bar1 >= g.Vram * 9 / 10;
        return new("rebar", "gpu", "Resizable BAR", on ? Grade.Good : Grade.Bad, on ? "включён" : "выключен",
            on ? $"Процессор видит всю видеопамять сразу: {Say.Size(g.Bar1)}."
               : "Процессор видит видеопамять через окно в 256 МБ. Включается в BIOS: Above 4G Decoding и Re-Size BAR Support. Даёт несколько процентов кадров.");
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
        var channels = sticks.GroupBy(s => s.Slot.Contains("ChannelB", StringComparison.OrdinalIgnoreCase) || s.Slot.Contains("B", StringComparison.Ordinal) && !s.Slot.Contains("ChannelA", StringComparison.OrdinalIgnoreCase)).Select(g => g.Sum(s => s.Bytes)).ToArray();
        var value = $"{sticks.Sum(s => s.Bytes) >> 30} ГБ, {actual} МТ/с";

        if (channels.Length == 1)
            return new("ram", "ram", "Оперативная память", Grade.Bad, value + ", один канал", "Все модули стоят в одном канале, и процессор получает половину скорости памяти. Переставьте один модуль во второй канал: A2 и B2.");
        if (rated > 0 && actual < rated * 95 / 100)
            return new("ram", "ram", "Оперативная память", Grade.Bad, $"{value} из {rated}", "Память работает медленнее паспорта: в BIOS не включён профиль XMP.");
        if (kits.Length > 1)
            return new("ram", "ram", "Оперативная память", Grade.Note, value,
                $"Двухканальный режим работает. Модули от разных комплектов: {string.Join(" и ", kits.Select(k => $"{k.Maker} {k.Part}"))}. " +
                (actual > rated ? $"Паспорт у них {rated}, а работают на {actual}: память уже разогнана, и четыре модуля дальше почти не гонятся." : "Четыре разных модуля выше паспорта почти не гонятся."));
        return new("ram", "ram", "Оперативная память", Grade.Good, value, "Два канала, скорость паспортная или выше.");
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
        var free = volume.Total > 0 ? volume.Free * 100.0 / volume.Total : 100;
        var name = $"{(d.Letters.Length > 0 ? d.Letters[0] + ": " : "")}{d.Model}";

        if (h is { LifeLeft: < 10 } or { Bad: >= 20 })
            return new(id, id, name, Grade.Bad, h.LifeLeft is { } l and < 10 ? $"ресурс {l} %" : $"сбойных блоков: {h.Bad}", story + " Диск на исходе: перенесите важное и замените его.");
        if (free < 10)
            return new(id, id, name, Grade.Bad, $"свободно {Say.Size(volume.Free)} ({free.ToString("0.#", Ru)} %)",
                story + (d.Kind == DiskKind.Hdd ? " На почти полном жёстком диске файлы рвутся на куски, и он теряет скорость в разы." : " Почти полный SSD пишет медленнее и быстрее изнашивается.")) { Goto = "accretion" };
        if (h is { Bad: > 0 } || h?.PowerOnHours > 60_000)
            return new(id, id, name, Grade.Warn, h!.LifeLeft is { } v ? $"ресурс {v} %, {(h.PowerOnHours / 8766.0).ToString("0.0", Ru)} года работы" : $"{(h.PowerOnHours / 8766.0).ToString("0.0", Ru)} года работы",
                story + (d.Letters.Contains('C') ? " На нём живёт Windows. Работает, но возраст почтенный: держите копию важного и планируйте переезд на NVMe." : " Работает, но держать на нём единственную копию важного не стоит."));
        return new(id, id, name, Grade.Good, h?.LifeLeft is { } ok ? $"ресурс {ok} %" : $"свободно {Say.Size(volume.Free)}", story);
    }

    static Check? NvmeSlot(MachineFacts m)
    {
        if (m.NvmeLinks.Count == 0 || m.Disks.FirstOrDefault(d => d.Kind == DiskKind.Nvme) is not { } disk) return null;
        var l = m.NvmeLinks.MinBy(l => l.Gen * l.Width);
        var part = "disk-" + (disk.Letters.Length > 0 ? disk.Letters : disk.Number.ToString());
        return l.Gen >= l.MaxGen && l.Width >= l.MaxWidth
            ? new("nvme-slot", part, "Слот NVMe", Grade.Good, $"PCIe {l.Gen}.0 ×{l.Width}", "Диск стоит в самом быстром слоте и работает на полной скорости.")
            : new("nvme-slot", part, "Слот NVMe", Grade.Warn, $"PCIe {l.Gen}.0 ×{l.Width} из {l.MaxGen}.0 ×{l.MaxWidth}", "Диск умеет быстрее, чем даёт слот. Переставьте его в верхний разъём M.2, он подключён прямо к процессору.");
    }

    static Check? GameDisk(MachineFacts m)
    {
        if (m.GameDrive is not { } letter || m.Disks.FirstOrDefault(d => d.Letters.Contains(letter)) is not { } d) return null;
        return d.Kind switch
        {
            DiskKind.Hdd => new("game-disk", "disk-" + d.Letters, "Где живёт Genshin", Grade.Warn, $"жёсткий диск {letter}:", "Мир подгружается на ходу, и медленный диск даёт рывки при беге и телепортах. Перенесите игру на SSD через HoYoPlay."),
            _ => new("game-disk", "disk-" + d.Letters, "Где живёт Genshin", Grade.Good, d.Kind == DiskKind.Nvme ? $"NVMe {letter}:" : $"SSD {letter}:", "Подгрузка мира упирается не в диск."),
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
