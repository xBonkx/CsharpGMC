using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Read-only draft regrouping. Complete existing draft groups only;
/// no signed acts, no number changes or duplicated membership. A common date
/// is required until persistent group dating is implemented.</summary>
public static class KsSelectedGroupPreview
{
    internal static bool IsValidGroupNumber(string? number) =>
        !string.IsNullOrWhiteSpace(number) && number == number.Trim() &&
        number.Length <= 40 && KsWorkspaceProjection.GroupKey(number) == number;

    public static SqlServerKsContractScope.Scope Create(SqlServerKsContractScope.Scope scope,
        IReadOnlyCollection<long> ids, string number)
    {
        if (ids.Count < 2 || ids.Count > 500 || ids.Distinct().Count() != ids.Count ||
            !IsValidGroupNumber(number))
            throw new InvalidOperationException("Выберите от 2 до 500 КС-2 и задайте номер КС-3 без точки.");
        var selected = ids.ToHashSet();
        if (scope.ExplicitGroups.Groups.Any(g => g.Deductions is { IsEmpty: false } &&
            g.Members.Any(m => selected.Contains(m.ActId))))
            throw new InvalidOperationException("Сначала обнулите удержания затронутых КС-3.");
        var acts = scope.Acts.Where(a => selected.Contains(a.Id)).ToArray();
        if (acts.Length != ids.Count || acts.Any(a => a.Signed) ||
            acts.Any(a => !scope.Documents.Any(d => d.Id == a.ContractId)))
            throw new InvalidOperationException("Можно объединить только черновики одного договора.");
        if (acts.Select(a => a.Date.Date).Distinct().Count() != 1)
            throw new InvalidOperationException("Для предварительной КС-3 выберите акты одной даты.");
        var keys = acts.Select(KsWorkspaceProjection.GroupKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (scope.Acts.Any(a => !selected.Contains(a.Id) &&
            (keys.Contains(KsWorkspaceProjection.GroupKey(a)) ||
             string.Equals(KsWorkspaceProjection.GroupKey(a), number, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("Выберите группы целиком и свободный номер КС-3.");
        return scope with { Acts = scope.Acts.Select(a => selected.Contains(a.Id)
            ? a with { PreviewKs3Group = number } : a).ToArray() };
    }
}
