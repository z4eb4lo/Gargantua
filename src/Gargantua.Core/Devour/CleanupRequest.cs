using Gargantua.Core.Junk;

namespace Gargantua.Core.Devour;

/// Номер находки переживает повторный поиск. Согласие на удаление действует только для показанного скана.
public sealed record CleanupRequest(DateTime ScanAt, string[]? Ids, string[]? DeleteIds)
{
    public Finding[] Resolve(ScanResult scan)
    {
        if (ScanAt.Kind != DateTimeKind.Utc || ScanAt != scan.At)
            throw new InvalidOperationException("Список обновился. Проверьте выбор заново.");
        if (Ids is not { Length: > 0 } || DeleteIds is null)
            throw new InvalidOperationException("Нет полного списка подтверждённых действий.");

        var ids = Ids.ToHashSet();
        var chosen = scan.Findings.Where(f => ids.Contains(f.Id)).ToArray();
        if (ids.Count != Ids.Length || chosen.Length != ids.Count || chosen.Select(f => f.Id).Distinct().Count() != ids.Count ||
            chosen.Any(f => f.Method is not (Method.Delete or Method.Quarantine or Method.Squeeze)))
            throw new InvalidOperationException("Состав находок изменился. Проверьте выбор заново.");

        var deletions = DeleteIds.ToHashSet();
        var irreversible = chosen.Where(f => f.Method == Method.Delete).ToArray();
        if (deletions.Count != DeleteIds.Length || irreversible.Any(f => f.Tier != Tier.Falling) ||
            !deletions.SetEquals(irreversible.Select(f => f.Id)))
            throw new InvalidOperationException("Не совпал список файлов для безвозвратного удаления. Проверьте выбор заново.");
        return chosen;
    }
}
