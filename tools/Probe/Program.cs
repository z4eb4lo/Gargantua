using System.Diagnostics;
using System.Text;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;
using Gargantua.Core.Volume;

Console.OutputEncoding = Encoding.UTF8;
switch (args.FirstOrDefault())
{
    case "mft": Mft(args[1][0], args.ElementAtOrDefault(2)); break;
    case "ls": Ls(args[1..]); break;
    case "scan": Scan(args.Contains("-v"), args.Contains("--verify")); break;
    case "gpu": Hardware.Gpu(); break;
    case "metronome": Metronome.Run(double.Parse(args[1]), double.Parse(args[2]), int.Parse(args[3]), args.Contains("front")); break;
    case "controller": QuasarLive.Controller(args[1], args.Contains("--simulate-focus")); break;
    case "snapshot": QuasarLive.Snapshot(); break;
    case "verify-frames": Metronome.Verify(double.Parse(args[1]), double.Parse(args[2]), int.Parse(args[3])); break;
    case "sensors": Hardware.Sensors(); break;
    case "frames": Hardware.Frames(int.Parse(args[1]), int.Parse(args[2])); break;
    case "quasar": QuasarLive.Run(); break;
    case "hz": Hardware.IdleByHz([.. args[1..].Select(int.Parse)]); break;
    case "gpu-idle": Hardware.GpuIdle(); break;
    case "audit": Iron.Audit(); break;
    case "bench": Iron.Measure(); break;
    case "xray": Iron.Xray(int.Parse(args[1])); break;
    case "tune": Iron.Tune(int.Parse(args[1]), int.Parse(args[2])); break;
    default: Console.WriteLine("mft <диск> [wiztree.csv]"); break;
}

static void Scan(bool verbose, bool verify)
{
    var last = "";
    var r = new ScanEngine(Path.Combine(Path.GetTempPath(), "gargantua-probe")).Run(p => { if (p.Stage != last) { last = p.Stage; Console.Error.WriteLine($"{p.Fraction,5:P0} {p.Stage}"); } });
    Console.WriteLine($"{r.Files:N0} файлов за {r.Seconds:0.0} с; отмечено {Gb(r.Selected)}, всего {Gb(r.Everything)}, находок {r.Findings.Count}");
    foreach (var f in r.Findings)
    {
        Console.WriteLine($"{(f.Selected ? "[x]" : "[ ]")} {f.Tier,-8}{f.Method,-11}{Gb(f.Bytes),10}{(f.BytesAfter is { } a ? " → " + Gb(a) : "")} {f.Files,8:N0} ф. {f.Confidence:0.00} {f.Kind}: {f.Title}");
        if (verbose) { Console.WriteLine("      " + f.Why); foreach (var x in f.Facts) Console.WriteLine("      · " + x); Console.WriteLine("      цели: " + string.Join(" | ", f.Targets.Take(3).Select(t => t.Path)) + (f.Targets.Count > 3 ? $" … ещё {f.Targets.Count - 3}" : "")); }
    }
    if (!verify) return;
    // Проверяем только чтением: сверяем описи из MFT со всеми реальными объектами выбранных находок.
    var objects = 0;
    var failed = 0;
    foreach (var f in r.Findings.Where(f => f.Selected))
        foreach (var t in f.Targets)
        {
            try
            {
                if (!PathGuard.Allows(t.Path)) throw new IOException("защищённое место");
                using var parents = FileTree.PinParents(t.Path);
                FileTree.Verify(t, r.At, default, exclusive: true);
                if (TwinCheck.Refuse(t) is { } why) throw new IOException(why);
                objects += t.Snapshot!.Count;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++;
                Console.WriteLine($"Пропуск {f.Kind}: {e.Message}");
            }
        }
    using var process = Process.GetCurrentProcess();
    Console.WriteLine($"Проверено объектов: {objects}; пропущено целей: {failed}; пик рабочего набора: {process.PeakWorkingSet64 / (1 << 20)} МиБ");
    if (failed > 0) Environment.ExitCode = 1;
}

static string Gb(long b) => $"{b / 1e9:0.00} ГБ";

static void Mft(char drive, string? csv)
{
    var before = GC.GetTotalMemory(true);
    var sw = Stopwatch.StartNew();
    var ix = MftReader.Read(drive);
    sw.Stop();
    Console.WriteLine($"{drive}: {ix.Files(ix.Root):N0} файлов, {ix.DirCount:N0} папок, занято {Gb(ix.Alloc(ix.Root))}, " +
                      $"{sw.Elapsed.TotalSeconds:0.0} с, память {(GC.GetTotalMemory(true) - before) >> 20} МБ, доп. ссылок {ix.AllFiles().Sum(id => Math.Max(0, ix.Links(id) - 1)):N0}");
    if (csv is null) return;

    // Сверка с WizTree по папкам двух верхних уровней.
    var bad = 0;
    var checkedDirs = 0;
    var worst = new List<(long Diff, string Line)>();
    foreach (var line in File.ReadLines(csv).Skip(2))
    {
        var close = line.IndexOf('"', 1);
        var path = line[1..close];
        if (!path.EndsWith('\\') || path.Count(c => c == '\\') > 3) continue;
        var f = line[(close + 2)..].Split(',');
        long wizAlloc = long.Parse(f[1]), wizFiles = long.Parse(f[4]);
        if (wizAlloc < 50_000_000) continue;
        var id = ix.Find(path);
        checkedDirs++;
        var (alloc, files) = id < 0 ? (0, 0) : (ix.Alloc(id), ix.Files(id));
        var diff = Math.Abs(alloc - wizAlloc);
        if (diff > wizAlloc / 100) bad++;
        worst.Add((diff, $"{path,-70} WizTree {Gb(wizAlloc),12} {wizFiles,9:N0} | мы {Gb(alloc),12} {files,9:N0}"));
    }
    Console.WriteLine($"сверено папок: {checkedDirs}, расхождение больше 1 %: {bad}");
    foreach (var (_, l) in worst.OrderByDescending(w => w.Diff).Take(8)) Console.WriteLine("  " + l);
}

static void Ls(string[] paths)
{
    foreach (var group in paths.GroupBy(p => char.ToUpperInvariant(p[0])))
    {
        var ix = MftReader.Read(group.Key);
        foreach (var path in group)
        {
            var id = ix.Find(path);
            Console.WriteLine(id < 0 ? $"{path}: нет" : $"{path}: {Gb(ix.Alloc(id))}, {ix.Files(id):N0} файлов");
            if (id < 0) continue;
            foreach (var c in ix.Children(id).ToArray().OrderByDescending(ix.Alloc).Take(14))
                Console.WriteLine($"   {Gb(ix.Alloc(c)),11} {ix.Files(c),8:N0} изм {ix.Modified(c):dd.MM.yy} чт {ix.Accessed(c):dd.MM.yy} созд {ix.Created(c):dd.MM.yy} {(ix.IsDir(c) ? "[" + ix.Name(c) + "]" : ix.Name(c))}");
        }
    }
}
