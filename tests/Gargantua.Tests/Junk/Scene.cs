using Gargantua.Core.Junk;
using Gargantua.Core.Volume;

namespace Gargantua.Tests.Junk;

/// Небольшой вымышленный диск для проверки одного детектора.
sealed class Scene
{
    public static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
    public static DateTime Ago(double days) => Now.AddDays(-days);

    readonly Dictionary<char, IndexBuilder> _drives = [];
    readonly Dictionary<string, string> _texts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, FileIdentity> _identities = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ArchiveEntry[]> _zips = new(StringComparer.OrdinalIgnoreCase);

    public SystemFacts Facts { get; private set; } = new()
    {
        Now = Now, UserProfile = @"C:\Users\me", UserSid = "S-1-5-21-1-2-3-1001",
        LiveSids = new HashSet<string> { "S-1-5-21-1-2-3-1001" },
    };

    public Scene With(Func<SystemFacts, SystemFacts> change) { Facts = change(Facts); return this; }

    public Scene File(string path, long size, double days = 100, double? bornDays = null, double? readDays = null, NodeFlags flags = NodeFlags.None)
    {
        Drive(path).File(path[3..], size, Ago(days), Ago(bornDays ?? days), Ago(readDays ?? days), flags: flags);
        return this;
    }

    public Scene Dir(string path, double days = 100) { Drive(path).Dir(path[3..], Ago(days), Ago(days)); return this; }
    public Scene Link(string path, string existing) { Drive(path).Link(path[3..], existing[3..]); return this; }
    public Scene Text(string path, string text, double days = 100) { _texts[path] = text; return File(path, text.Length, days); }
    public Scene Exe(string path, long size, string product, string version, double days = 100)
    {
        _identities[path] = new(product, version, null);
        return File(path, size, days);
    }

    public Scene Zip(string path, long size, double days, params ArchiveEntry[] entries) { _zips[path] = entries; return File(path, size, days); }

    public ScanContext Build() => new(
        _drives.ToDictionary(d => d.Key, d => d.Value.Build()),
        Facts with { ReadText = p => _texts.GetValueOrDefault(p), Identify = p => _identities.GetValueOrDefault(p), ListZip = p => _zips.GetValueOrDefault(p) });

    public Finding[] Run(IDetector detector) => [.. detector.Detect(Build())];

    IndexBuilder Drive(string path) =>
        _drives.TryGetValue(char.ToUpperInvariant(path[0]), out var b) ? b : _drives[char.ToUpperInvariant(path[0])] = new(path[0]);
}

static class FindingAsserts
{
    public static string[] Paths(this Finding f) => [.. f.Targets.Select(t => t.Path).Order(StringComparer.OrdinalIgnoreCase)];
    public const long MB = 1 << 20, GB = 1 << 30;
}
