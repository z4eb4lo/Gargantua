using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Неизвестный SID не доказывает, что корзина никому не нужна.
public sealed class DeadBins : IDetector
{
    public string Label => "Старые корзины на системном диске";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
#if WINDOWS
        if (x.Facts.LiveSids.Count == 0) yield break;
        if (x.Find($@"{x.Facts.Windows[..2]}\$RECYCLE.BIN") is not { } bin) yield break;
        var dead = bin.Children
            .Where(n => n.IsDir && n.Name.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) && !x.Facts.LiveSids.Contains(n.Name))
            .Where(n => n.Files > 0 && x.Days(n.Touched) >= 30 && !n.Is(x.Facts.UserSid))
            .OrderByDescending(n => n.Alloc).ToList();
#else
        // Linux: корзины других пользователей /home, заброшенные больше месяца.
        List<Node> found = [];
        if (x.Find("/home") is { } homes)
            foreach (var user in homes.Children.Where(n => n.IsDir && !n.Path.Contains(x.Facts.UserProfile, StringComparison.Ordinal)))
                if (x.Find(Path.Combine(user.Path, ".local/share/Trash/files")) is { } bin)
                    found.AddRange(bin.Children.Where(n => n.Files > 0 && x.Days(n.Touched) >= 30));
        var dead = found.OrderByDescending(n => n.Alloc).ToList();
#endif
        if (dead.Count == 0) yield break;

        yield return x.Make("dead-bins", Family.Ghosts, "Корзины без локального профиля",
            "На системном диске есть старые корзины, которым не соответствует ни один зарегистрированный профиль Windows.",
            "Там могут оставаться чужие файлы. Гаргантюа только показывает объём.",
            dead.Take(4).Select(n => $"{n.Ix.Drive}: …{n.Name[^Math.Min(12, n.Name.Length)..]}: {Say.Size(n.Alloc)}, {Say.Files(n.Files)}")
                .Append("Проверены профили этой установки Windows"),
            Tier.Distant, 0.6, dead, selected: false, anchor: "");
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
#if WINDOWS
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
#else
        // Linux: корзина — ~/.local/share/Trash/files, дата файла и есть дата удаления.
        if (x.Find(Path.Combine(x.Facts.UserProfile, ".local/share/Trash/files")) is { } bin)
            foreach (var n in bin.Children)
            {
                if (x.Days(n.Touched) < KeepDays) { kept++; continue; }
                old.Add(n);
            }
#endif
        if (old.Count == 0) yield break;
        yield return x.Make("old-bin", Family.Ghosts, "Забытое в корзине",
            $"Эти файлы переместили в корзину больше {KeepDays} дней назад.",
            "Проверьте содержимое в корзине Windows. Гаргантюа оставит файлы на месте.",
            [$"Самое старое лежит с {Say.Date(old.Min(n => n.Created))}", kept > 0 ? $"Не трогаю свежее: {kept}" : "Свежего в корзине нет"],
            Tier.Distant, 0.97, old, selected: false, anchor: "");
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

        yield return x.Make("orphan-msi", Family.Ghosts, "Кэш Windows Installer",
            "В списке установленных продуктов нет прямых ссылок на эти пакеты. Отдельные обновления всё ещё могут зависеть от них.",
            "Оставьте их на месте для ремонта и удаления программ. Гаргантюа их не перемещает.",
            [$"Старых пакетов без найденных ссылок: {orphans.Length} из {all.Length}",
             .. orphans.Take(3).Select(n => $"{n.Name}: {Say.Size(n.Alloc)}, лежит с {Say.Date(n.Created)}")],
            Tier.Distant, 0.5, orphans, selected: false, anchor: dir.Path);
    }
}

/// Скачанные и распакованные пакеты видеодрайвера, который уже установлен.
public sealed partial class DriverWrappers : IDetector
{
    public string Label => "Обёртки видеодрайвера";

    [GeneratedRegex(@"^(\d{3})\.(\d{2})(?!\d)")]
    private static partial Regex DriverVersion();

    static readonly HashSet<string> Parts = new(StringComparer.OrdinalIgnoreCase)
        { "Display.Driver", "HDAudio", "NVI2", "NVPCF", "PhysX", "PPC", "EULA.txt", "ListDevices.txt", "setup.cfg", "setup.exe" };

    static bool Installer(Node dir) => dir.IsDir && dir.Child("setup.exe") is { IsDir: false } &&
        dir.Children.All(c => Parts.Contains(c.Name) && !c.Ix.IsLink(c.Id));

    public IEnumerable<Finding> Detect(ScanContext x)
    {
#if WINDOWS
        if (x.Facts.GpuDriver is not { } installed) yield break;
        var spent = new List<Node>();
        var extracted = new List<Node>();
        if (x.Find(Path.Combine(x.Facts.ProgramData, @"NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts\grd")) is { } grd)
        {
            var unpacked = grd.Child("post-processing");
            foreach (var pack in grd.Children.Where(n => n.IsDir && !n.Is("post-processing")))
            {
                if (pack.Children.ToArray() is not [{ IsDir: false } exe] || exe.Ix.IsLink(exe.Id) ||
                    !exe.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !exe.Name.Contains("-desktop-win", StringComparison.OrdinalIgnoreCase)) continue;
                var version = VersionOf(exe.Name);
                if (version is null || version > installed || x.Days(pack.Touched) < 7 || x.IsRunning(pack.Path)) continue;
                spent.Add(pack);
                if (unpacked?.Child(pack.Name) is { } body && Installer(body) && x.Days(body.Touched) >= 7 && !x.IsRunning(body.Path)) extracted.Add(body);
            }
        }
        if (x.Find($@"{x.Facts.Windows[..2]}\NVIDIA\DisplayDriver") is { } old)
            extracted.AddRange(old.Children.Where(n => n.IsDir && VersionOf(n.Name) is { } v && v <= installed && Installer(n) && x.Days(n.Touched) >= 7 && !x.IsRunning(n.Path)));

        var versionInfo = $"Установлена версия {installed.Major}.{installed.Minor:00}, пакеты не новее неё";
#else
        // Linux: кэш .deb-пакетов apt и распакованные драйверы NVIDIA в /opt.
        var spent = new List<Node>();
        var extracted = new List<Node>();
        if (x.Find("/var/cache/apt/archives") is { } cache)
            spent.AddRange(cache.Children.Where(n => !n.IsDir && n.Name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase) &&
                x.Days(n.Touched) > 7 && !x.IsRunning(n.Path)));
        if (x.Find("/opt/nvidia") is { } opt)
            extracted.AddRange(opt.Children.Where(n => n.IsDir && x.Days(n.Touched) > 7 && !x.IsRunning(n.Path)));
        var versionInfo = "Пакеты apt и распакованные драйверы не новее установленной версии";
#endif
        if (spent.Count > 0)
            yield return x.Make("driver-wrappers", Family.Wrappers, "Скачанные установщики NVIDIA",
                "В кэше NVIDIA App остались установщики уже выпущенных версий драйвера.",
                "Установленный драйвер останется на месте. Для переустановки может потребоваться новая загрузка.",
                [versionInfo, $"Установщиков: {spent.Count}"], Tier.Falling, 0.98, spent, selected: true, anchor: "");
        if (extracted.Count > 0)
            yield return x.Make("driver-unpacked", Family.Wrappers, "Распакованные пакеты NVIDIA",
                "В папках установки остались модули драйвера. Внутри могут лежать и другие файлы.",
                "Проверьте содержимое. Если файлы понадобятся, верните их из карантина.",
                [versionInfo, $"Папок установки: {extracted.Count}"], Tier.Orbit, 0.9, extracted, selected: false, anchor: "");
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
        yield return x.Make("stuck-image", Family.Ghosts, "Файлы среды восстановления",
            "Здесь Windows готовит обновления среды восстановления. Давность файлов не гарантирует, что обновление завершилось.",
            "Сначала проверьте состояние обновлений Windows. Гаргантюа оставит файлы и подключения образов без изменений.",
            [$"Последнее движение {Say.Date(dir.Touched)}", stuck ? "Образ числится подключённым" : "Данных о подключении нет",
             Say.Files(dir.Files)],
            Tier.Distant, 0.5, [dir], selected: false);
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
                    "Внутри могут остаться настройки и документы. Проверьте содержимое перед переносом в карантин.",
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
