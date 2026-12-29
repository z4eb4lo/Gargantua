using System.Text;
using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Всё, что проект умеет собрать заново: target, node_modules, виртуальные окружения Python.
/// Решает не название папки, а улики рядом: Cargo.toml, package.json, pyvenv.cfg.
public sealed partial class BuildLeftovers : IDetector
{
    const long MinBytes = 50 << 20, OwnCard = 300 << 20;
    const int AliveDays = 5, QuietDays = 21;

    sealed record Artifact(Node Dir, string What, string Rebuild, bool Exact, IReadOnlyList<Node> Targets, Node? Env = null);

    static readonly HashSet<string> EnvParts = new(StringComparer.OrdinalIgnoreCase)
        { "Lib", "Scripts", "Include", "share", "etc", "pyvenv.cfg", ".gitignore", ".lock", "CACHEDIR.TAG", "lib64", "bin", "man", "doc" };

    static readonly HashSet<string> WebCaches = new(StringComparer.OrdinalIgnoreCase)
        { ".next", ".nuxt", ".svelte-kit", ".turbo", ".parcel-cache", ".angular" };

    [GeneratedRegex(@"^(.+?)-(\d[^-]*)\.dist-info$", RegexOptions.IgnoreCase)]
    private static partial Regex DistInfo();

    public string Label => "Сборки заброшенных проектов";

    public IEnumerable<Finding> Detect(ScanContext x)
    {
        var found = new List<Artifact>();
        foreach (var ix in x.Volumes.Values)
        {
            var taken = new HashSet<int>();
            foreach (var id in ix.Dirs())
            {
                if (id == ix.Root || Classify(new(ix, id)) is not { } a) continue;
                if (InsideTaken(ix, id, taken) || IsSomebodyElses(x, a.Dir.Path)) continue;
                taken.Add(id);
                found.Add(a);
            }
            // Номера записей не гарантируют «родитель раньше ребёнка», поэтому вложенные отсеиваем ещё раз.
            found.RemoveAll(a => a.Dir.Ix == ix && InsideTaken(ix, a.Dir.Id, taken));
        }

        var small = new List<Finding>();
        foreach (var group in found.GroupBy(a => Project(a)))
        {
            var project = group.Key;
            var parts = group.Where(a => !a.Targets.Any(t => x.IsRunning(t.Path) || x.IsReferenced(t.Path))).ToArray();
            if (parts.Length == 0) continue;
            var nodes = parts.SelectMany(a => a.Targets).ToArray();
            if (ScanContext.Reclaim(nodes) < MinBytes) continue;

            var alive = LastSign(project, parts);
            var idle = x.Days(alive.When);
            if (idle < AliveDays) continue;

            var exact = parts.All(a => a.Exact);
            var envs = parts.Where(a => a.Env is not null).Select(a => a.Env!.Value).ToArray();
            var what = string.Join(", ", parts.Select(a => a.What).Distinct());
            var finding = x.Make("build", Family.Builds, $"Сборка проекта «{Say.Place(project.Path)}»",
                $"{Capital(what)}. Проект стоит без движения {Say.Days(idle)}, а результаты сборки лежат.",
                exact ? $"Исходники остаются. Вернуть: {string.Join(", ", parts.Select(a => a.Rebuild).Distinct())}."
                      : "Исходники остаются. Окружение уйдёт в карантин, рядом с проектом останется точный список пакетов, чтобы собрать его заново.",
                [project.Path, $"{alive.What}: {Say.Date(alive.When)}",
                 .. nodes.OrderByDescending(n => n.Alloc).Take(4).Select(n => $"{Relative(project, n)}: {Say.Size(n.Alloc)}")],
                exact ? Tier.Falling : Tier.Orbit, exact ? 0.95 : 0.85, nodes, selected: idle >= QuietDays, anchor: project.Path);
            if (envs.Length > 0) finding = finding with { Recipe = PackageList(x, project, envs) };
            if (finding.Bytes < OwnCard && exact && finding.Selected) small.Add(finding);
            else yield return finding;
        }

        if (small.Count == 1) yield return small[0];
        else if (small.Count > 1)
            yield return small[0] with
            {
                Anchor = "", Title = $"Мелкие сборки, {Say.Count(small.Count, "проект", "проекта", "проектов")}",
                Why = $"Промежуточные файлы проектов, которые стоят без движения дольше трёх недель. По отдельности мелочь, вместе уже нет.",
                After = "Исходники остаются. При следующей сборке всё создастся заново.",
                Facts = [.. small.OrderByDescending(f => f.Bytes).Take(5).Select(f => $"{f.Facts[0]}: {Say.Size(f.Bytes)}"), .. small.Count > 5 ? new[] { $"и ещё {small.Count - 5}" } : []],
                Targets = [.. small.SelectMany(f => f.Targets)], Bytes = small.Sum(f => f.Bytes), Files = small.Sum(f => f.Files), Touched = small.Max(f => f.Touched),
            };
    }

    /// Пакеты внутри установленной или переносной программы: часть программы, а не чей-то проект.
    static bool IsSomebodyElses(ScanContext x, string path) =>
        x.IsForeign(path) || x.IsInstalled(path) || path.Contains(@"\site-packages\", StringComparison.OrdinalIgnoreCase) || x.Facts.TempDirs.Any(t => ScanContext.IsUnder(path, t));

    static Artifact? Classify(Node dir)
    {
        switch (dir.Name.ToLowerInvariant())
        {
            case "target" when dir.Parent.Has("Cargo.toml") || dir.Has("CACHEDIR.TAG") && (dir.Has("debug") || dir.Has("release")):
                return new(dir, "промежуточные файлы компилятора Rust", "cargo build", true, [dir]);
            case "node_modules" when dir.Parent.Has("package.json"):
                var locked = dir.Parent.Has("package-lock.json") || dir.Parent.Has("pnpm-lock.yaml") || dir.Parent.Has("yarn.lock") || dir.Parent.Has("bun.lock");
                return new(dir, "пакеты Node.js", locked ? "npm ci" : "npm install", locked, [dir]);
            case var web when WebCaches.Contains(web) && dir.Parent.Has("package.json"):
                return new(dir, "кэш веб-сборки", "сборка создаст сама", true, [dir]);
            case ".vs":
                return new(dir, "кэш Visual Studio", "студия создаст сама", true, [dir]);
            case "obj" when IsDotnet(dir.Parent):
                return new(dir, "промежуточные файлы .NET", "dotnet build", true, [dir]);
            case ".gradle" or "build" when dir.Parent.Has("build.gradle") || dir.Parent.Has("build.gradle.kts"):
                return new(dir, "сборка Gradle", "gradle build", true, [dir]);
            case var c when (c == "build" || c.StartsWith("cmake-build")) && dir.Has("CMakeCache.txt"):
                return new(dir, "сборка CMake", "cmake --build", true, [dir]);
        }
        if (!dir.Has("pyvenv.cfg") || dir.Child("Lib")?.Child("site-packages") is null) return null;
        var children = dir.Children.ToArray();
        var pure = dir.Name.Contains("env", StringComparison.OrdinalIgnoreCase) || children.All(c => EnvParts.Contains(c.Name) || c.Name.EndsWith(".dist-info", StringComparison.OrdinalIgnoreCase));
        // Окружение, созданное прямо в корне проекта: забираем только его части, файлы проекта не трогаем.
        Node[] targets = pure ? [dir] : [.. children.Where(c => c.IsDir && c.Name.ToLowerInvariant() is "lib" or "scripts" or "include" or "share")];
        return new(dir, "виртуальное окружение Python", "pip install -r requirements.gargantua.txt", false, targets, dir);
    }

    static bool IsDotnet(Node dir) => dir.Children.Any(c => !c.IsDir && Path.GetExtension(c.Name).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj" or ".vcxproj");

    static bool InsideTaken(Volume.VolumeIndex ix, int id, HashSet<int> taken)
    {
        for (var at = ix.Parent(id); at != ix.Root; at = ix.Parent(at))
            if (taken.Contains(at)) return true;
        return false;
    }

    /// Проект = ближайшая папка с .git, иначе та, где лежит сборка.
    static Node Project(Artifact a)
    {
        var home = a.Env is { } env && !a.Targets.Contains(env) ? env : a.Dir.Parent;
        var at = home;
        for (var i = 0; i < 6 && !at.IsRoot; i++, at = at.Parent)
            if (at.Has(".git")) return at;
        return home;
    }

    /// Последний признак жизни: правка исходников, свежая сборка или запуск Python из окружения.
    static (DateTime When, string What) LastSign(Node project, Artifact[] parts)
    {
        var skip = parts.SelectMany(a => a.Targets).Select(t => t.Id).ToHashSet();
        var (when, what) = (DateTime.UnixEpoch, "Последняя правка исходников");
        var stack = new Stack<Node>([project]);
        while (stack.Count > 0)
            foreach (var n in stack.Pop().Children)
            {
                if (skip.Contains(n.Id) || n.Is(".git") || n.Is("pyvenv.cfg") || n.Is("requirements.gargantua.txt")) continue;
                if (n.IsDir) stack.Push(n);
                else if (n.Modified > when) when = n.Modified;
            }
        foreach (var a in parts)
        {
            // Python читает pyvenv.cfg при каждом запуске, поэтому дата чтения и есть дата последнего запуска.
            if (a.Env?.Child("pyvenv.cfg") is { } cfg) { if (cfg.Accessed > when) (when, what) = (cfg.Accessed, "Последний запуск окружения"); }
            else if (a.Dir.Modified > when) (when, what) = (a.Dir.Modified, "Последняя сборка");
        }
        return (when, what);
    }

    static Recipe PackageList(ScanContext x, Node project, Node[] envs)
    {
        var text = new StringBuilder($"# Пакеты окружений Python, снято Гаргантюа {x.Now.ToLocalTime():dd.MM.yyyy}.\n# Восстановить: python -m venv venv, затем pip install -r requirements.gargantua.txt\n");
        foreach (var env in envs)
        {
            text.Append($"\n# {Relative(project, env)}");
            var python = Regex.Match(x.Facts.ReadText(Path.Combine(env.Path, "pyvenv.cfg")) ?? "", @"version(?:_info)?\s*=\s*([\d.]+)");
            text.Append(python.Success ? $", Python {python.Groups[1].Value}\n" : "\n");
            var packages = env.Child("Lib")!.Value.Child("site-packages")!.Value.Children
                .Select(c => DistInfo().Match(c.Name)).Where(m => m.Success)
                .Select(m => $"{m.Groups[1].Value}=={m.Groups[2].Value}").Order(StringComparer.OrdinalIgnoreCase);
            foreach (var p in packages) text.Append(p).Append('\n');
        }
        return new(Path.Combine(project.Path, "requirements.gargantua.txt"), text.ToString());
    }

    static string Relative(Node project, Node n)
    {
        var (root, path) = (project.Path.TrimEnd('\\'), n.Path);
        return path.Length > root.Length ? path[(root.Length + 1)..] : n.Name;
    }

    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
