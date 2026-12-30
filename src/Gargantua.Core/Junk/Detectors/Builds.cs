using System.Text;
using System.Text.RegularExpressions;

namespace Gargantua.Core.Junk.Detectors;

/// Всё, что проект умеет собрать заново: target, node_modules, виртуальные окружения Python.
/// Решает не название папки, а улики рядом: Cargo.toml, package.json, pyvenv.cfg.
public sealed partial class BuildLeftovers : IDetector
{
    const long MinBytes = 50 << 20;
    const int AliveDays = 5;

    sealed record Artifact(Node Dir, string What, string Rebuild, bool Exact, IReadOnlyList<Node> Targets, Node? Env = null);

    static readonly HashSet<string> EnvParts = new(StringComparer.OrdinalIgnoreCase)
        { "Lib", "Scripts", "Include", "share", "etc", "pyvenv.cfg", ".gitignore", ".lock", "CACHEDIR.TAG", "lib64", "bin", "man", "doc" };

    static readonly HashSet<string> WebCaches = new(StringComparer.OrdinalIgnoreCase)
        { ".next", ".nuxt", ".svelte-kit", ".turbo", ".parcel-cache", ".angular" };

    [GeneratedRegex(@"^([a-z0-9][a-z0-9._-]*?)-(\d[a-z0-9.+!_]*)(?:-py[\d.]+)?\.(?:dist|egg)-info$", RegexOptions.IgnoreCase)]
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

        foreach (var group in found.GroupBy(a => Project(a)))
        {
            var project = group.Key;
            if (project.IsRoot || x.IsRunning(project.Path)) continue;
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
                envs.Length > 0 ? "Перед переносом оставлю в проекте список обнаруженных пакетов. Точное окружение можно вернуть из карантина."
                    : exact ? $"Проверьте, нет ли внутри своих файлов. Вернуть можно из карантина. Для пересборки: {string.Join(", ", parts.Select(a => a.Rebuild).Distinct())}."
                    : "Внутри могут быть настройки и зависимости без сохранённых версий. Проверьте содержимое перед переносом в карантин.",
                [project.Path, $"{alive.What}: {Say.Date(alive.When)}",
                 .. nodes.OrderByDescending(n => n.Alloc).Take(4).Select(n => $"{Relative(project, n)}: {Say.Size(n.Alloc)}")],
                Tier.Orbit, exact ? 0.85 : 0.65, nodes, selected: false, anchor: project.Path);
            if (envs.Length > 0) finding = finding with { Recipe = PackageList(x, project, envs) };
            yield return finding;
        }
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
            case ".vs" when (dir.Parent.Has("CMakeLists.txt") || dir.Parent.Children.Any(c => c.Name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || c.Name.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))) &&
                !dir.Has("launch.vs.json") && !dir.Has("tasks.vs.json"):
                return new(dir, "рабочие файлы Visual Studio", "", false, [dir]);
            case "obj" when IsDotnet(dir.Parent):
                return new(dir, "промежуточные файлы .NET", "dotnet build", true, [dir]);
            case ".gradle" or "build" when dir.Parent.Has("build.gradle") || dir.Parent.Has("build.gradle.kts"):
                return new(dir, "сборка Gradle", "gradle build", true, [dir]);
            case var c when (c == "build" || c.StartsWith("cmake-build")) && dir.Has("CMakeCache.txt"):
                return new(dir, "сборка CMake", "cmake --build", true, [dir]);
        }
        if (!dir.Has("pyvenv.cfg") || dir.Child("Lib")?.Child("site-packages") is null) return null;
        var children = dir.Children.ToArray();
        var pure = children.All(c => EnvParts.Contains(c.Name) || c.Name.EndsWith(".dist-info", StringComparison.OrdinalIgnoreCase));
        // Окружение, созданное прямо в корне проекта: забираем только его части, файлы проекта не трогаем.
        Node[] targets = pure ? [dir] : [.. children.Where(c => c.IsDir && c.Name.ToLowerInvariant() is "lib" or "scripts" or "include" or "share")];
        return new(dir, "виртуальное окружение Python", "pip install -r requirements.gargantua.txt", false, targets, dir);
    }

    static bool IsDotnet(Node dir) => dir.Children.Any(c => !c.IsDir && Path.GetExtension(c.Name).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj");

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
                else
                {
                    if (n.Touched > when) (when, what) = (n.Touched, "Изменение или создание исходников");
                    if (n.Accessed > when) (when, what) = (n.Accessed, "Чтение исходников");
                }
            }
        foreach (var a in parts)
        {
            if (a.Dir.Touched > when) (when, what) = (a.Dir.Touched, "Изменение или создание сборки");
            if (a.Dir.Accessed > when) (when, what) = (a.Dir.Accessed, "Последнее чтение сборки");
        }
        return (when, what);
    }

    static Recipe PackageList(ScanContext x, Node project, Node[] envs)
    {
        var text = new StringBuilder($"# Пакеты окружений Python, снято Гаргантюа {x.Now.ToLocalTime():dd.MM.yyyy}.\n# Опись по именам каталогов. Источники и локальные установки могут отличаться. Для точного возврата используйте карантин.\n");
        foreach (var env in envs)
        {
            text.Append($"\n# {Relative(project, env)}");
            var python = Regex.Match(x.Facts.ReadText(Path.Combine(env.Path, "pyvenv.cfg")) ?? "", @"version(?:_info)?\s*=\s*([\d.]+)");
            text.Append(python.Success ? $", Python {python.Groups[1].Value}\n" : "\n");
            var packages = env.Child("Lib")!.Value.Child("site-packages")!.Value.Children
                .Select(c => DistInfo().Match(c.Name)).Where(m => m.Success)
                .Select(m => $"{m.Groups[1].Value}=={m.Groups[2].Value}").Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (packages.Any(p => p.StartsWith("torch==", StringComparison.OrdinalIgnoreCase) && p.Contains("+cu")))
                text.Append("# Для сборки PyTorch с CUDA проверьте исходный индекс пакетов (например, download.pytorch.org).\n");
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
