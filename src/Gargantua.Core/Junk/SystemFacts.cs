namespace Gargantua.Core.Junk;

public sealed record InstalledApp(string Name, string? Version, string? Publisher, string? Location);

public sealed record GameFolder(string Name, string Folder);

public sealed record FileIdentity(string? Product, string? Version, string? Company);

public sealed record ArchiveEntry(string Name, long Size);

/// Всё, что детекторам нужно знать о системе помимо файлов. Собирается один раз за скан.
public sealed record SystemFacts
{
    public required DateTime Now { get; init; }
    public required string UserProfile { get; init; }
#if WINDOWS
    public string LocalAppData => Path.Combine(UserProfile, @"AppData\Local");
    public string RoamingAppData => Path.Combine(UserProfile, @"AppData\Roaming");
#else
    public string LocalAppData => Path.Combine(UserProfile, ".local/share");
    public string RoamingAppData => Path.Combine(UserProfile, ".config");
#endif
    public string Windows { get; init; } = @"C:\Windows";
    public string ProgramData { get; init; } = @"C:\ProgramData";
    public IReadOnlyList<string> ProgramFiles { get; init; } = [@"C:\Program Files", @"C:\Program Files (x86)"];
    public IReadOnlyList<string> TempDirs { get; init; } = [];

    public string UserSid { get; init; } = "";
    public IReadOnlySet<string> LiveSids { get; init; } = new HashSet<string>();
    /// Установщики из C:\Windows\Installer, на которые ссылается хоть один продукт. null: узнать не удалось.
    public IReadOnlySet<string>? MsiInUse { get; init; }
    public IReadOnlyList<InstalledApp> Apps { get; init; } = [];
    /// Полные пути запущенных программ.
    public IReadOnlyList<string> Running { get; init; } = [];
    /// Любые пути, на которые ссылается система: автозапуск, службы, ярлыки, обработчики протоколов.
    public IReadOnlyList<string> References { get; init; } = [];
    /// Имена, по которым система знает свои программы: продукты, издатели, пакеты магазина, файлы ярлыков.
    public IReadOnlyList<string> KnownNames { get; init; } = [];
    public IReadOnlyDictionary<string, string> CacheRoots { get; init; } = new Dictionary<string, string>();
    public Version? GpuDriver { get; init; }
    public IReadOnlyList<GameFolder> Games { get; init; } = [];
    public IReadOnlyList<string> StuckMounts { get; init; } = [];

    public Func<string, string?> ReadText { get; init; } = _ => null;
    public Func<string, FileIdentity?> Identify { get; init; } = _ => null;
    public Func<string, IReadOnlyList<ArchiveEntry>?> ListZip { get; init; } = _ => null;
    /// Отпечаток начала, середины и конца файла.
    public Func<string, ulong?> Fingerprint { get; init; } = _ => null;
    /// Во сколько раз сожмутся эти файлы: 0,25 значит вчетверо. Меряется настоящим сжатием образцов.
    public Func<IReadOnlyList<string>, double?> PredictRatio { get; init; } = _ => null;
}
