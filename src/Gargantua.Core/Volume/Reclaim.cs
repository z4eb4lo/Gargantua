namespace Gargantua.Core.Volume;

/// Сколько места освободится на самом деле, если удалить эти узлы.
public static class Reclaim
{
    public static long Of(VolumeIndex ix, IEnumerable<int> roots)
    {
        var total = 0L;
        var seen = new HashSet<int>();                 // узлы, уже учтённые через вложенные корни
        var links = new Dictionary<int, int>();        // файл с несколькими именами -> сколько имён попало в набор

        void Take(int id)
        {
            if (ix.IsDir(id)) return;
            var names = ix.Links(id);
            if (names <= 1) { total += ix.Alloc(id); return; }
            var target = ix.Target(id);
            var n = links[target] = links.GetValueOrDefault(target) + 1;
            if (n == names) total += ix.Alloc(id);
        }

        var all = roots.ToHashSet();
        foreach (var root in all)
        {
            if (HasAncestorIn(ix, root, all) || !seen.Add(root)) continue;
            Take(root);
            if (ix.IsDir(root)) foreach (var id in ix.Walk(root)) Take(id);
        }
        return total;
    }

    static bool HasAncestorIn(VolumeIndex ix, int id, HashSet<int> set)
    {
        for (var at = id; at != ix.Root && ix.Parent(at) != at;)
        {
            at = ix.Parent(at);
            if (set.Contains(at)) return true;
        }
        return false;
    }
}
