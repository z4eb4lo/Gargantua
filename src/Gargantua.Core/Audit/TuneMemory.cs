using System.Text;

namespace Gargantua.Core.Audit;

/// Первые два числа — пределы по прошлым зависаниям. Ещё два — незавершённая проба.
public sealed class TuneMemory(string path)
{
    public TuneLimits Limits { get; } = Read(path);

    static TuneLimits Read(string path)
    {
        if (!File.Exists(path)) return new();
        var values = File.ReadAllText(path).Split(' ').Select(s => int.TryParse(s, out var value) && value > 0 ? value : 0).ToArray();
        static int Lower(int a, int b) => a == 0 || b == 0 ? Math.Max(a, b) : Math.Min(a, b);
        return values switch
        {
            [var c, var m] => new() { FrozeAtCore = c, FrozeAtMemory = m },
            [var c, var m, var nextC, var nextM] => new() { FrozeAtCore = Lower(c, nextC), FrozeAtMemory = Lower(m, nextM) },
            _ => new(),
        };
    }

    string Previous => $"{Limits.FrozeAtCore} {Limits.FrozeAtMemory}";
    public void Trying(int core, int memory) => StateFile.Write(path, Encoding.UTF8.GetBytes($"{Previous} {core} {memory}"));

    public void Survived()
    {
        if (Limits is { FrozeAtCore: 0, FrozeAtMemory: 0 }) File.Delete(path);
        else StateFile.Write(path, Encoding.UTF8.GetBytes(Previous));
    }
}
