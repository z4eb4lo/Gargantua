using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Корзины пользователей, которых больше нет: проводник их не показывает, «Очистка диска» не видит.
public sealed class DeadBins : IDetector
{
    public string Label => "Корзины исчезнувших пользователей";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        if (x.Facts.LiveSids.Count == 0) yield break;
        var dead = x.Volumes.Keys
            .Select(d => x.Find($@"{d}:\$RECYCLE.BIN")).OfType<Node>()
            .SelectMany(bin => bin.Children)
            .Where(n => n.IsDir && n.Name.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) && !x.Facts.LiveSids.Contains(n.Name))
            .Where(n => n.Files > 0)
            .OrderByDescending(n => n.Alloc).ToArray();
        if (dead.Length == 0) yield break;

        yield return x.Make("dead-bins", Family.Ghosts, "Корзины исчезнувших пользователей",
            "Остались от прошлых установок Windows. Хозяев этих корзин в системе больше нет, поэтому проводник их не показывает, а место они занимают.",
            "Исчезнет то, что уже было выброшено в корзину. Текущей корзины это не касается.",
            dead.Take(4).Select(n => $"{n.Ix.Drive}: …{n.Name[^Math.Min(12, n.Name.Length)..]}: {Say.Size(n.Alloc)}, {Say.Files(n.Files)}")
                .Append("Ни одного из этих SID нет среди учётных записей этого ПК"),
            Tier.Falling, 1, dead, selected: true);
    }
}

/// Своя корзина, но только то, что лежит там больше двух недель.
public sealed class ForgottenBin : IDetector
{
    const int KeepDays = 14;
    public string Label => "Забытое в корзине";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        var old = new List<Node>();
        var kept = 0;
        foreach (var drive in x.Volumes.Keys)
        {
            if (x.Find($@"{drive}:\$RECYCLE.BIN\{x.Facts.UserSid}") is not { } bin || x.Facts.UserSid == "") continue;
            foreach (var record in bin.Children.Where(n => n.Name.StartsWith("$I", StringComparison.Ordinal)))
            {
                // Файл $I создаётся в момент удаления, его дата и есть дата попадания в корзину.
                if (x.Days(record.Created) < KeepDays) { kept++; continue; }
                old.Add(record);
                if (bin.Child("$R" + record.Name[2..]) is { } body) old.Add(body);
            }
        }
        if (old.Count == 0) yield break;
        yield return x.Make("old-bin", Family.Ghosts, "Забытое в корзине",
            $"Выброшено больше {KeepDays} дней назад и с тех пор не понадобилось.",
            "Старое из корзины исчезнет насовсем, свежее останется.",
            [$"Самое старое лежит с {Say.Date(old.Min(n => n.Created))}", kept > 0 ? $"Не трогаю свежее: {kept}" : "Свежего в корзине нет"],
            Tier.Falling, 0.97, old, selected: true);
    }
}

/// Кэш установщиков Windows: файлы, на которые не ссылается ни один установленный продукт.
public sealed class OrphanInstallers : IDetector
{
    public string Label => "Осиротевшие установщики";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        if (x.Facts.MsiInUse is not { Count: > 0 } used || x.Find(Path.Combine(x.Facts.Windows, "Installer")) is not { } dir) yield break;
        var all = dir.Children.Where(n => !n.IsDir && Path.GetExtension(n.Name).ToLowerInvariant() is ".msi" or ".msp").ToArray();
        var orphans = all.Where(n => !used.Contains(n.Path)).ToArray();
        // Если «сирот» больше половины, врёт не папка, а список продуктов.
        if (orphans.Length * 2 > all.Length) yield break;
        orphans = [.. orphans.Where(n => x.Days(n.Created) > 7).OrderByDescending(n => n.Alloc)];
        if (orphans.Length == 0) yield break;

        yield return x.Make("orphan-msi", Family.Ghosts, "Осиротевшие установщики Windows",
            "Windows хранит копию установщика каждой программы, а при обновлениях забывает удалять старые. На эти не ссылается ни один продукт.",
            "Программы продолжат работать, обновляться и удаляться как раньше. На всякий случай файлы полежат в карантине.",
            [$"Проверено через базу Windows Installer: {all.Length - orphans.Length} из {all.Length} нужны, {orphans.Length} ничьи",
             .. orphans.Take(3).Select(n => $"{n.Name}: {Say.Size(n.Alloc)}, лежит с {Say.Date(n.Created)}")],
            Tier.Orbit, 0.95, orphans, selected: true);
    }
}

/// Скачанные и распакованные пакеты видеодрайвера, который уже установлен.
public sealed partial class DriverWrappers : IDetector
{
    public string Label => "Обёртки видеодрайвера";

    [GeneratedRegex(@"^(\d{3})\.(\d{2})(?!\d)")]
    private static partial Regex DriverVersion();

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        if (x.Facts.GpuDriver is not { } installed) yield break;
        var spent = new List<Node>();
        if (x.Find(Path.Combine(x.Facts.ProgramData, @"NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts\grd")) is { } grd)
        {
            var unpacked = grd.Child("post-processing");
            foreach (var pack in grd.Children.Where(n => n.IsDir && !n.Is("post-processing")))
            {
                var version = pack.Children.Select(f => VersionOf(f.Name)).FirstOrDefault(v => v is not null);
                if (version is null || version > installed) continue;
                spent.Add(pack);
                if (unpacked?.Child(pack.Name) is { } body) spent.Add(body);
            }
        }
        if (x.Find($@"{x.Facts.Windows[..2]}\NVIDIA\DisplayDriver") is { } old)
            spent.AddRange(old.Children.Where(n => n.IsDir && VersionOf(n.Name) is { } v && v <= installed));
        if (spent.Count == 0) yield break;

        yield return x.Make("driver-wrappers", Family.Wrappers, "Обёртки установленного драйвера",
            "NVIDIA App скачала пакет драйвера, распаковала, установила и оставила обе копии лежать.",
            "Драйвер уже стоит и файлы установщика не использует. Понадобится переустановка: скачается заново.",
            [$"Установлена версия {installed.Major}.{installed.Minor:00}, пакеты не новее её", $"Архивов и распакованных копий: {spent.Count}"],
            Tier.Falling, 0.98, spent, selected: true);
    }

    static Version? VersionOf(string name) =>
        DriverVersion().Match(name) is { Success: true } m ? new(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
}

/// Рабочая папка обновления среды восстановления, зависшая вместе с подключённым образом.
public sealed class StuckImage : IDetector
{
    public string Label => "Зависшие образы восстановления";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        if (x.Find($@"{x.Facts.Windows[..2]}\$WinREAgent") is not { } dir || dir.Files == 0 || x.Days(dir.Touched) < 7) yield break;
        var stuck = x.Facts.StuckMounts.Any(m => ScanContext.IsUnder(m, dir.Path));
        yield return x.Make("stuck-image", Family.Ghosts, "Зависший образ восстановления",
            "Обновление Windows чинило среду восстановления, оборвалось и бросило распакованный образ." +
            (stuck ? " Он до сих пор числится подключённым, поэтому обычная чистка об него спотыкается." : ""),
            "Временная папка исчезнет, сама среда восстановления лежит в другом месте и останется.",
            [$"Последнее движение {Say.Date(dir.Touched)}", stuck ? "Подключение образа повреждено: сниму его штатной командой DISM" : "К системе не подключён",
             Say.Files(dir.Files)],
            Tier.Falling, 0.95, [dir], selected: true) with { Prelude = stuck ? "dism.exe /English /Cleanup-Mountpoints" : null };
    }
}

/// Папки программ, о которых система больше ничего не знает.
public sealed class Leftovers : IDetector
{
    const long MinBytes = 50 << 20;
    const int QuietDays = 45;

    static readonly HashSet<string> Native = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Packages", "Programs", "Temp", "Package Cache", "CrashDumps", "D3DSCache", "Comms", "ConnectedDevicesPlatform",
        "VirtualStore", "Publishers", "PeerDistRepub", "Application Data", "History", "Common Files", "Windows Defender", "WindowsApps",
        "ModifiableWindowsApps", "Reference Assemblies", "Microsoft.NET", "dotnet", "USOShared", "USOPrivate", "SoftwareDistribution", "regid.1991-06.com.microsoft",
        "Desktop", "Documents", "Start Menu", "Templates", "ssh", "NVIDIA", "NVIDIA Corporation", "Intel", "AMD", "Realtek", "MSBuild", "Uninstall Information",
        "npm", "npm-cache", "uv", "pip", "pnpm", "NuGet", "Windows NT", "Windows Mail", "Windows Media Player", "Windows Photo Viewer", "Internet Explorer",
        "WindowsPowerShell", "Windows Kits", "Microsoft SDKs", "ms-playwright", "Backup", "Fonts", "cache", "Cache",
    };

    public string Label => "Следы удалённых программ";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        if (x.Facts.KnownNames.Count == 0) yield break;
        var known = x.Facts.KnownNames.Select(Squash).Where(s => s.Length >= 3).ToHashSet();
        var words = x.Facts.KnownNames.SelectMany(Words).ToHashSet();

        string[] homes = [x.Facts.LocalAppData, x.Facts.RoamingAppData, Path.Combine(x.Facts.UserProfile, @"AppData\LocalLow"),
            Path.Combine(x.Facts.LocalAppData, "Programs"), x.Facts.ProgramData, .. x.Facts.ProgramFiles];
        foreach (var home in homes)
        {
            if (x.Find(home) is not { } root) continue;
            foreach (var dir in root.Children.Where(n => n.IsDir && n.Alloc >= MinBytes && !Native.Contains(n.Name)))
            {
                if (dir.Name.StartsWith('.') || x.Days(dir.Modified) < QuietDays || x.Days(dir.Created) < QuietDays / 3.0) continue;
                if (IsKnown(dir.Name, known, words) || x.IsReferenced(dir.Path) || x.IsRunning(dir.Path)) continue;
                yield return x.Make("leftover", Family.Ghosts, $"След программы «{dir.Name}»",
                    "Папка осталась, а самой программы система не знает: её нет среди установленных, в автозапуске, службах и ярлыках.",
                    "Уйдёт в карантин. Если что-то всё же использовало эту папку, вернёшь одной кнопкой.",
                    [$"Последняя запись {Say.Date(dir.Modified)}", $"Нет совпадений среди {Say.Count(x.Facts.KnownNames.Count, "имени", "имён", "имён")} известных программ",
                     $"Нет ссылок среди {Say.Count(x.Facts.References.Count, "пути", "путей", "путей")} из реестра, служб и ярлыков"],
                    Tier.Orbit, 0.6, [dir], selected: false);
            }
        }
    }

    static bool IsKnown(string folder, HashSet<string> known, HashSet<string> words)
    {
        var name = Squash(folder);
        if (name.Length < 3) return true; // по двум буквам ничего не докажешь
        return known.Any(k => k.Contains(name) || (k.Length >= 4 && name.Contains(k))) || Words(folder).Any(words.Contains);
    }

    static string Squash(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    static readonly HashSet<string> Common = ["software", "corporation", "technologies", "limited", "studio", "studios", "games", "game",
        "tools", "desktop", "client", "server", "update", "driver", "windows", "microsoft", "runtime", "package", "language", "version", "application", "launcher", "service", "system", "project", "manager"];

    static IEnumerable<string> Words(string s) =>
        Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+|(?<=\p{L})(?=\p{N})").Where(w => w.Length >= 4 && !Common.Contains(w));
}
