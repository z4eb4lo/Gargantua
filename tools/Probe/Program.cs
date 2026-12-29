using System.Diagnostics;
using System.Text;
using Gargantua.Core.Volume;

Console.OutputEncoding = Encoding.UTF8;
switch (args.FirstOrDefault())
{
    case "mft": Mft(args[1][0], args.ElementAtOrDefault(2)); break;
    default: Console.WriteLine("mft <РґРёСЃРє> [wiztree.csv]"); break;
}

static string Gb(long b) => $"{b / 1e9:0.00} Р“Р‘";

static void Mft(char drive, string? csv)
{
    var before = GC.GetTotalMemory(true);
    var sw = Stopwatch.StartNew();
    var ix = MftReader.Read(drive);
    sw.Stop();
    Console.WriteLine($"{drive}: {ix.Files(ix.Root):N0} С„Р°Р№Р»РѕРІ, {ix.DirCount:N0} РїР°РїРѕРє, Р·Р°РЅСЏС‚Рѕ {Gb(ix.Alloc(ix.Root))}, " +
                      $"{sw.Elapsed.TotalSeconds:0.0} СЃ, РїР°РјСЏС‚СЊ {(GC.GetTotalMemory(true) - before) >> 20} РњР‘, РґРѕРї. СЃСЃС‹Р»РѕРє {ix.Limit - ix.AllFiles().Count():N0}");
    if (csv is null) return;

    // РЎРІРµСЂРєР° СЃ WizTree РїРѕ РїР°РїРєР°Рј РґРІСѓС… РІРµСЂС…РЅРёС… СѓСЂРѕРІРЅРµР№.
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
        worst.Add((diff, $"{path,-70} WizTree {Gb(wizAlloc),12} {wizFiles,9:N0} | РјС‹ {Gb(alloc),12} {files,9:N0}"));
    }
    Console.WriteLine($"СЃРІРµСЂРµРЅРѕ РїР°РїРѕРє: {checkedDirs}, СЂР°СЃС…РѕР¶РґРµРЅРёРµ Р±РѕР»СЊС€Рµ 1 %: {bad}");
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