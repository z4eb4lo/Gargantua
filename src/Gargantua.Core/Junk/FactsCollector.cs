using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Gargantua.Core.Devour;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Microsoft.Win32;

namespace Gargantua.Core.Junk;

/// Собирает SystemFacts с этого компьютера. Только чтение.
public static unsafe partial class FactsCollector
{
    [GeneratedRegex(@"[A-Za-z]:\\[^""|<>*?\r\n]+?\.(?:exe|dll|sys|ocx|com|bat|cmd|ps1|vbs|jar|ico|lnk)", RegexOptions.IgnoreCase)]
    private static partial Regex AnyPath();

    [LibraryImport("netapi32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int NetUserEnum(string? server, int level, int filter, out nint buffer, int max, out int read, out int total, nint resume);

    [LibraryImport("netapi32")]
    private static partial int NetApiBufferFree(nint buffer);

    static FactsCollector() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static SystemFacts Collect(string scratch)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var running = ProcessList.Snapshot(paths: true);
        var apps = Apps();
        var games = GameLibrary.Find();
        var (references, names) = References();
        names.UnionWith(apps.Select(a => a.Name));
        names.UnionWith(apps.Select(a => a.Publisher).OfType<string>());
        names.UnionWith(running.Select(p => p.ShortName));
        names.UnionWith(games.Select(g => g.Name));
        references.UnionWith(apps.Select(a => a.Location).OfType<string>().Where(l => l.Length > 3));

        return new SystemFacts
        {
            Now = DateTime.UtcNow,
            UserProfile = profile,
            Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ProgramFiles = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)],
            TempDirs = [.. new[] { Env("TEMP"), Path.Combine(profile, @"AppData\Local\Temp"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), @"C:\Temp" }
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            UserSid = WindowsIdentity.GetCurrent().User?.Value ?? "",
            LiveSids = LiveSids(),
            MsiInUse = Msi.PackagesInUse(),
            Apps = apps,
            Running = [.. running.Select(p => p.Path).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            References = [.. references],
            KnownNames = [.. names],
            CacheRoots = CacheRoots(profile),
            GpuDriver = GpuDriver(),
            Games = [.. games.Select(g => new GameFolder(g.Name, g.Folder))],
            StuckMounts = StuckMounts(),
            ReadText = ReadText,
            Identify = Identify,
            ListZip = ListZip,
            Fingerprint = Fingerprint,
            PredictRatio = samples => samples.Count == 0 ? null : Squeezer.Predict(samples, scratch),
        };
    }

    /// Переменная из настроек пользователя: у запущенного процесса они могли устареть.
    static string? Env(string name)
    {
        var value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : Environment.ExpandEnvironmentVariables(value);
    }

    static IReadOnlySet<string> LiveSids()
    {
        var sids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
            foreach (var name in list?.GetSubKeyNames() ?? []) sids.Add(name);
        if (NetUserEnum(null, 0, 0, out var buffer, -1, out var read, out _, 0) == 0)
        {
            for (var i = 0; i < read; i++)
                if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, i * nint.Size)) is { } user)
                    try { sids.Add(new NTAccount(Environment.MachineName, user).Translate(typeof(SecurityIdentifier)).Value); }
                    catch (IdentityNotMappedException) { }
            NetApiBufferFree(buffer);
        }
        else return new HashSet<string>(); // без списка учётных записей никого мёртвым не объявляем
        return sids;
    }

    static List<InstalledApp> Apps()
    {
        var apps = new List<InstalledApp>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var app = list!.OpenSubKey(name);
                if (app?.GetValue("DisplayName") is string title)
                    apps.Add(new(title, app.GetValue("DisplayVersion") as string, app.GetValue("Publisher") as string, (app.GetValue("InstallLocation") as string)?.Trim('"', ' ')));
            }
        }
        return apps;
    }

    /// Все пути, на которые ссылается система, и все имена, которые она знает.
    static (HashSet<string> Paths, HashSet<string> Names) References()
    {
        var paths = new ConcurrentBag<string>();
        var names = new ConcurrentBag<string>();
        void Add(object? value)
        {
            if (value is not string s || s.Length < 4) return;
            s = Environment.ExpandEnvironmentVariables(s).Replace(@"\SystemRoot\", @"C:\Windows\").Replace(@"\??\", "");
            foreach (Match m in AnyPath().Matches(s)) paths.Add(m.Value);
        }

        Parallel.Invoke(
            () => // автозапуск, пути программ, деинсталляторы
            {
                foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    foreach (var key in new[] { "Run", "RunOnce" })
                    {
                        using var run = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\{key}");
                        foreach (var v in run?.GetValueNames() ?? []) { Add(run!.GetValue(v)); names.Add(v); }
                    }
                    foreach (var key in new[] { "App Paths", "Uninstall" })
                    {
                        using var list = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\{key}");
                        foreach (var n in list?.GetSubKeyNames() ?? [])
                        {
                            using var app = list!.OpenSubKey(n);
                            Add(app?.GetValue("")); Add(app?.GetValue("DisplayIcon")); Add(app?.GetValue("UninstallString"));
                            if (key == "App Paths") names.Add(n);
                        }
                    }
                }
            },
            () => // службы и драйверы
            {
                using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
                foreach (var n in services?.GetSubKeyNames() ?? [])
                {
                    using var s = services!.OpenSubKey(n);
                    if (s?.GetValue("ImagePath") is not string image) continue;
                    Add(image); names.Add(n);
                    if (s.GetValue("DisplayName") is string title && !title.StartsWith('@')) names.Add(title);
                }
            },
            () => // протоколы и типы файлов
            {
                foreach (var n in Registry.ClassesRoot.GetSubKeyNames())
                {
                    if (n.StartsWith('.') || n is "CLSID" or "Interface" or "TypeLib" or "WOW6432Node") continue;
                    try
                    {
                        using var command = Registry.ClassesRoot.OpenSubKey($@"{n}\shell\open\command");
                        Add(command?.GetValue(""));
                    }
                    catch (System.Security.SecurityException) { }
                }
                using var packages = Registry.ClassesRoot.OpenSubKey(@"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                foreach (var n in packages?.GetSubKeyNames() ?? []) names.Add(n.Split('_')[0]);
            },
            () => // планировщик
            {
                var tasks = Path.Combine(Environment.SystemDirectory, "Tasks");
                foreach (var file in Files(tasks, "*"))
                    try { Add(File.ReadAllText(file)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            },
            () => // ярлыки: меню «Пуск», рабочие столы, панель задач
            {
                var places = new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory }
                    .Select(Environment.GetFolderPath)
                    .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch"));
                foreach (var lnk in places.SelectMany(p => Files(p, "*.lnk")))
                {
                    names.Add(Path.GetFileNameWithoutExtension(lnk));
                    if (ShellLink.Target(lnk) is { } target) paths.Add(target);
                }
            });
        return (new(paths, StringComparer.OrdinalIgnoreCase), new(names.Where(n => n.Length > 2), StringComparer.OrdinalIgnoreCase));
    }

    static IEnumerable<string> Files(string dir, string mask) => !Directory.Exists(dir) ? [] :
        Directory.EnumerateFiles(dir, mask, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });

    static Dictionary<string, string> CacheRoots(string profile)
    {
        var local = Path.Combine(profile, @"AppData\Local");
        return new Dictionary<string, string>
        {
            ["NuGet"] = Env("NUGET_PACKAGES") ?? Path.Combine(profile, @".nuget\packages"),
            ["npm"] = Env("npm_config_cache") ?? Path.Combine(local, "npm-cache"),
            ["pip"] = Env("PIP_CACHE_DIR") ?? Path.Combine(local, @"pip\cache"),
            ["uv"] = Env("UV_CACHE_DIR") ?? Path.Combine(local, @"uv\cache"),
            ["Cargo"] = Path.Combine(Env("CARGO_HOME") ?? Path.Combine(profile, ".cargo"), "registry"),
            ["Gradle"] = Path.Combine(profile, @".gradle\caches"),
            ["Maven"] = Path.Combine(profile, @".m2\repository"),
        };
    }

    public static Version? GpuDriver()
    {
        using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var n in adapters?.GetSubKeyNames() ?? [])
        {
            if (!n.All(char.IsDigit)) continue;
            using var a = adapters!.OpenSubKey(n);
            if (a?.GetValue("ProviderName") is not string p || !p.Contains("NVIDIA") || a.GetValue("DriverVersion") is not string v) continue;
            // 32.0.16.2140: последние пять цифр и есть 621.40.
            var digits = new string([.. v.Where(char.IsDigit)]);
            if (digits.Length >= 5) return new(int.Parse(digits[^5..^2]), int.Parse(digits[^2..]));
        }
        return null;
    }

    static List<string> StuckMounts()
    {
        var stuck = new List<string>();
        using var images = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WIMMount\Mounted Images");
        foreach (var n in images?.GetSubKeyNames() ?? [])
        {
            using var image = images!.OpenSubKey(n);
            if (image?.GetValue("Mount Path") is string path) stuck.Add(path);
        }
        return stuck;
    }

    static string? ReadText(string path)
    {
        try { return new FileInfo(path) is { Exists: true, Length: < 4 << 20 } ? File.ReadAllText(path) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static FileIdentity? Identify(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            return new(v.ProductName?.Trim() is { Length: > 0 } p ? p : v.FileDescription?.Trim(), v.ProductVersion ?? v.FileVersion, v.CompanyName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static IReadOnlyList<ArchiveEntry>? ListZip(string path)
    {
        try
        {
            // Старые архивы с русскими именами пишут их в кодировке DOS.
            using var zip = ZipFile.Open(path, ZipArchiveMode.Read, Encoding.GetEncoding(866));
            return zip.Entries.Count > 200_000 ? null : [.. zip.Entries.Select(e => new ArchiveEntry(e.FullName, e.Length))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { return null; }
    }

    static ulong? Fingerprint(string path)
    {
        const int piece = 64 << 10;
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = RandomAccess.GetLength(file);
            var hash = new XxHash3();
            var buffer = new byte[piece];
            foreach (var at in new[] { 0, length / 2, length - piece })
                hash.Append(buffer.AsSpan(0, RandomAccess.Read(file, buffer, Math.Max(0, at))));
            hash.Append(BitConverter.GetBytes(length));
            return hash.GetCurrentHashAsUInt64();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
