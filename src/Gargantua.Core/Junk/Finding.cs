using System.IO.Hashing;
using System.Text;

namespace Gargantua.Core.Junk;

/// Насколько близко к горизонту событий лежит находка.
public enum Tier
{
    /// Пересоздаётся само или доказанно мертво: удаляется сразу.
    Falling,
    /// Почти наверняка мусор, но вывод сделан по косвенным уликам: уходит в карантин.
    Orbit,
    /// Решать только человеку: показываем и ничего не трогаем.
    Distant,
}

public enum Method { Delete, Quarantine, Squeeze, Advice }

public enum Family { Ghosts, Drafts, Builds, Twins, Wrappers, Caches, Traces, Squeeze, Giants }

/// Что именно трогаем. Modified и Size запоминаются, чтобы не удалить файл, изменившийся после скана.
public sealed record Target(string Path, bool IsDir, long Bytes, int Files, long Size, uint Modified)
{
    internal Dictionary<string, Devour.FileStamp>? Snapshot { get; init; }
    internal IReadOnlySet<ulong>? Compressible { get; init; }
    /// Копия, которая остаётся. Если к моменту поглощения её нет или она изменилась, цель не трогаем.
    public string? Twin { get; init; }
    /// Для ZIP сохраняем пути распакованных объектов. Папка с архивом может содержать и его самого.
    internal string[]? Unpacked { get; init; }
    internal IEnumerable<string> Keep => Unpacked ?? (Twin is null ? [] : [Twin]);
}

public sealed record Finding
{
    public required string Kind { get; init; }
    public required Family Family { get; init; }
    public required string Title { get; init; }
    /// Почему это мусор: одно-два предложения человеческим языком.
    public required string Why { get; init; }
    /// Что изменится после поглощения.
    public required string After { get; init; }
    public required IReadOnlyList<string> Facts { get; init; }
    public required Tier Tier { get; init; }
    public required double Confidence { get; init; }
    public required IReadOnlyList<Target> Targets { get; init; }
    public required long Bytes { get; init; }
    public required int Files { get; init; }
    public DateTime? Touched { get; init; }
    public Method Method { get; init; } = Method.Delete;
    /// Отмечено ли сразу. Всё спорное ждёт решения человека.
    public bool Selected { get; init; }
    /// Текст, который ляжет рядом после удаления: например список пакетов, чтобы собрать окружение заново.
    public Recipe? Recipe { get; init; }
    /// Для сжатия: ожидаемый размер после.
    public long? BytesAfter { get; init; }

    /// О чём находка: папка проекта, корень копии, имя программы. От состава целей не зависит.
    public required string Anchor { get; init; }

    /// Различает группы с одной привязкой независимо от текущего выбора.
    internal string? IdSuffix { get; init; }

    /// Устойчивый номер: переживает повторный скан, по нему работает «это не мусор».
    public string Id => Convert.ToHexStringLower(XxHash64.Hash(Encoding.UTF8.GetBytes($"{Kind}|{Anchor.ToUpperInvariant()}{IdSuffix}")));
}

public sealed record Recipe(string Path, string Text);
