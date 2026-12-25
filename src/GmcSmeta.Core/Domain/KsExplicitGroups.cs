using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Versioned, explicit membership of a legal agreement. Original act numbers
/// remain immutable by regrouping. No implicit membership from a matching number.</summary>
public sealed record KsExplicitGroupMember(long ActId, long ContractId);
public sealed record Ks3Deductions(decimal Advance, decimal Warranty)
{
    public bool IsEmpty => Advance == 0m && Warranty == 0m;
    public decimal Payable(decimal gross) => gross - Advance - Warranty;
    public void Validate()
    {
        if (Advance < 0m || Warranty < 0m || Advance > 999999999999999m || Warranty > 999999999999999m ||
            Advance != decimal.Round(Advance, 2) || Warranty != decimal.Round(Warranty, 2))
            throw new InvalidOperationException("Удержания должны быть неотрицательными денежными суммами с точностью до копеек.");
    }
}
public sealed record KsExplicitGroup(string Number, KsExplicitGroupMember[] Members, DateTime? Date = null)
{
    public Ks3Deductions? Deductions { get; init; }
}
public sealed record KsExplicitGroups(int Version, KsExplicitGroup[] Groups)
{
    public static KsExplicitGroups Empty => new(1, Array.Empty<KsExplicitGroup>());

    private SqlServerKsContractScope.Scope Reproject(SqlServerKsContractScope.Scope source) =>
        Apply(source with { Acts = source.Acts.Select(a => a with
            { ExplicitKs3Group = null, PreviewKs3Group = null, ExplicitKs3Date = null }).ToArray() });

    // Structural ledger validation is also used by lifecycle operations:
    // an old document id in a stored group is a real reference even if the
    // old act no longer joins a live row.
    internal (HashSet<string> Keys, Dictionary<long, (long ContractId, string Number, DateTime? Date)> Members) ValidatedMembership()
    {
        if (Version != 1 || Groups is null || Groups.Length > 500)
            throw new InvalidOperationException("Неизвестный формат сохранённых групп КС-3.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var memberships = new Dictionary<long, (long ContractId, string Number, DateTime? Date)>();
        foreach (var group in Groups)
        {
            if (group is null || string.IsNullOrWhiteSpace(group.Number) ||
                group.Number.Length > 40 || KsWorkspaceProjection.GroupKey(group.Number) != group.Number ||
                !keys.Add(group.Number) || group.Members is null ||
                group.Members.Length is < 1 or > 500)
                throw new InvalidOperationException("Повреждён состав сохранённой КС-3.");
            group.Deductions?.Validate();
            foreach (var member in group.Members)
                if (member is null || member.ActId <= 0 || member.ContractId <= 0 ||
                    !memberships.TryAdd(member.ActId, (member.ContractId, group.Number, group.Date)))
                    throw new InvalidOperationException("КС-2 входит в несколько сохранённых групп.");
        }
        return (keys,memberships);
    }

    public SqlServerKsContractScope.Scope Apply(SqlServerKsContractScope.Scope source)
    {
        var (keys,memberships)=ValidatedMembership();
        var matched = new HashSet<long>();
        var next = source.Acts.Select(act =>
        {
            if (!memberships.TryGetValue(act.Id, out var membership))
            {
                if (keys.Contains(KsWorkspaceProjection.GroupKey(act)))
                    throw new InvalidOperationException("Номер сохранённой КС-3 совпал с номером несвязанного акта. Проверьте состав.");
                return act;
            }
            if (act.ContractId != membership.ContractId || !matched.Add(act.Id))
                throw new InvalidOperationException("Состав сохранённой КС-3 изменился.");
            return act with { ExplicitKs3Group = membership.Number, ExplicitKs3Date = membership.Date?.Date };
        }).ToArray();
        if (matched.Count != memberships.Count)
            throw new InvalidOperationException("В сохранённой КС-3 отсутствует акт. Проверьте договор и состав.");
        if (next.Where(a => a.ExplicitKs3Group is not null).GroupBy(a => a.ExplicitKs3Group)
            .Any(g => g.First().ExplicitKs3Date is DateTime date
                ? g.Any(a => a.Date.Date > date)
                : g.Select(a => a.Date.Date).Distinct().Count() != 1))
            throw new InvalidOperationException("Даты актов сохранённой КС-3 изменились. Проверьте состав.");
        return source with { Acts = next, ExplicitGroups = this };
    }

    public KsExplicitGroups WithDeductions(SqlServerKsContractScope.Scope source, string number,
        IReadOnlyCollection<long> ids, Ks3Deductions value) =>
        PrepareDeductions(source, number, ids, value).ExplicitGroups;

    internal SqlServerKsContractScope.Scope PrepareDeductions(SqlServerKsContractScope.Scope source, string number,
        IReadOnlyCollection<long> ids, Ks3Deductions value)
    {
        value.Validate();
        var group = KsWorkspaceProjection.Build(source.Acts).SingleOrDefault(g => g.Key == number)
            ?? throw new InvalidOperationException("КС-3 не найдена.");
        if (group.Acts.Any(a => a.Signed) || ids.Count != group.Acts.Count ||
            !group.Acts.Select(a => a.Id).ToHashSet().SetEquals(ids))
            throw new InvalidOperationException("КС-3 подписана или её состав изменился.");
        var existing = Groups.SingleOrDefault(g => g.Number == number);
        var date = existing is not null ? existing.Date : group.Acts.Select(a => a.Date.Date).Distinct().Count() == 1
            ? (DateTime?)null : group.Date;
        var entry = new KsExplicitGroup(number, group.Acts.Select(a =>
            new KsExplicitGroupMember(a.Id, a.ContractId)).ToArray(), date)
            { Deductions = value };
        var result = new KsExplicitGroups(1, Groups.Where(g => g.Number != number).Append(entry).ToArray());
        var proposed = result.Reproject(source);
        if (!KsWorkspaceProjection.Build(source.Acts).Select(g => (g.Key, g.Date))
            .SequenceEqual(KsWorkspaceProjection.Build(proposed.Acts).Select(g => (g.Key, g.Date))))
            throw new InvalidOperationException("Сначала согласуйте дату КС-3: сохранение удержаний не должно менять порядок актов.");
        RequireSignedHistoryUnchanged(source, proposed);
        return proposed;
    }

    public KsExplicitGroups Merge(SqlServerKsContractScope.Scope source,
        IReadOnlyCollection<long> ids, string number) =>
        PrepareMerge(source, ids, number).ExplicitGroups;

    internal SqlServerKsContractScope.Scope PrepareMerge(SqlServerKsContractScope.Scope source,
        IReadOnlyCollection<long> ids, string number)
    {
        _ = KsSelectedGroupPreview.Create(source, ids, number);
        var selected = ids.ToHashSet();
        RequireExactProjectedMembership(source.Acts.Where(a => selected.Contains(a.Id)).ToArray());
        if (source.Acts.Any(a => selected.Contains(a.Id) && a.ExplicitKs3Date is not null))
            throw new InvalidOperationException("Для КС-3 с заданной датой используйте перенос в дереве.");
        var result = new KsExplicitGroups(1, Groups.Where(g => !g.Members.Any(m => selected.Contains(m.ActId)))
            .Append(new KsExplicitGroup(number, source.Acts.Where(a => selected.Contains(a.Id))
                .Select(a => new KsExplicitGroupMember(a.Id, a.ContractId)).ToArray())).ToArray());
        var proposed = result.Reproject(source);
        RequireSignedHistoryUnchanged(source, proposed);
        return proposed;
    }

    /// <summary>Move selected draft acts between complete group snapshots, or rename
    /// a complete group. Residual groups and singleton groups remain explicit.
    /// The original KS-2 numbers and dates are never rewritten.</summary>
    public KsExplicitGroups Reassign(SqlServerKsContractScope.Scope source, string from,
        string to, IReadOnlyCollection<long> ids, bool rename, DateTime? date = null) =>
        ReassignCore(source, from, to, ids, rename, date).ExplicitGroups;

    // Properties and grouping are planned against the same original snapshot.
    public KsExplicitGroups PlanDraftTransfer(SqlServerKsContractScope.Scope source,
        long actId, SqlServerActs.ActDraftEdit edit)
    {
        var move = edit.GroupTransfer ?? throw new InvalidOperationException("Не выбрана КС-3.");
        var act = source.Acts.SingleOrDefault(a => a.Id == actId)
            ?? throw new InvalidOperationException("КС-2 не найдена.");
        var origin = KsWorkspaceProjection.Build(source.Acts).Single(g => g.Key == KsWorkspaceProjection.GroupKey(act));
        if (origin.Key != move.From)
            throw new InvalidOperationException("Исходная КС-3 изменилась.");
        var target = KsWorkspaceProjection.Build(source.Acts)
            .SingleOrDefault(g => string.Equals(g.Key, move.To, StringComparison.OrdinalIgnoreCase));
        if (move.IsNew ? target is not null || move.NewDate is null : target is null || move.NewDate is not null)
            throw new InvalidOperationException("КС-3 изменилась или номер уже занят.");
        var replacement = act with { Number = edit.Number, Date = edit.Date,
            PeriodFrom = edit.PeriodFrom, PeriodTo = edit.PeriodTo };
        var keep = move.From == move.To;
        if (keep && move.IsNew) throw new InvalidOperationException("Укажите другой номер новой КС-3.");
        return ReassignCore(source, move.From, move.To,
            keep ? origin.Acts.Select(a => a.Id).ToArray() : new[] { actId },
            keep, keep ? origin.Date : move.NewDate, replacement).ExplicitGroups;
    }

    internal SqlServerKsContractScope.Scope ReassignCore(SqlServerKsContractScope.Scope source, string from,
        string to, IReadOnlyCollection<long> ids, bool rename, DateTime? date, SqlServerActs.ActInfo? replacement=null)
    {
        if (string.IsNullOrWhiteSpace(to) || to.Length > 40 ||
            KsWorkspaceProjection.GroupKey(to) != to || to == "Без номера" ||
            (string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && (!rename || date is null || from != to)) ||
            ids.Count == 0 || ids.Count != ids.Distinct().Count())
            throw new InvalidOperationException("Укажите другой корректный номер КС-3 без точки.");
        var groups = KsWorkspaceProjection.Build(source.Acts);
        var origin = groups.SingleOrDefault(g => g.Key == from)
            ?? throw new InvalidOperationException("Исходная КС-3 не найдена.");
        var target = from == to ? null : groups.SingleOrDefault(g => string.Equals(g.Key, to, StringComparison.OrdinalIgnoreCase));
        if (target is not null && (rename || target.Key != to))
            throw new InvalidOperationException("Номер КС-3 уже занят.");
        var selected = ids.ToHashSet();
        if (origin.Acts.Count(a => selected.Contains(a.Id)) != ids.Count ||
            (rename && origin.Acts.Count != ids.Count))
            throw new InvalidOperationException("Состав исходной КС-3 изменился.");
        var affected = origin.Acts.Concat(target?.Acts ?? Array.Empty<SqlServerActs.ActInfo>()).ToArray();
        RequireExactProjectedMembership(affected);
        var originEntry = rename ? Groups.SingleOrDefault(g => g.Number == from) : null;
        if (affected.Any(a => a.Signed))
            throw new InvalidOperationException("Нельзя менять состав или номер КС-3, содержащей подписанные акты.");
        var remainder = origin.Acts.Where(a => !selected.Contains(a.Id)).ToArray();
        SqlServerActs.ActInfo Edited(SqlServerActs.ActInfo a) =>
            replacement is not null && a.Id == replacement.Id ? replacement : a;
        var destination = affected.Where(a => selected.Contains(a.Id) ||
            (target is not null && KsWorkspaceProjection.GroupKey(a) == target.Key)).Select(Edited).ToArray();
        var destinationDate = (date ?? target?.Date ?? (rename ? origin.Date : destination.Max(a => a.Date))).Date;
        if (destination.Length > 500 || destination.Any(a => a.Date.Date > destinationDate))
            throw new InvalidOperationException("Дата КС-3 не может быть раньше даты включённой КС-2.");
        var affectedIds = affected.Select(a => a.Id).ToHashSet();
        if (!rename && Groups.Any(g => g.Deductions is { IsEmpty: false } &&
            g.Members.Any(m => affectedIds.Contains(m.ActId))))
            throw new InvalidOperationException("Сначала обнулите удержания затронутых КС-3, затем измените состав.");
        var ledger = Groups.Where(g => !g.Members.Any(m => affectedIds.Contains(m.ActId))).ToList();
        KsExplicitGroup Entry(string key, IReadOnlyCollection<SqlServerActs.ActInfo> acts, DateTime groupDate) =>
            new(key, acts.Select(a => new KsExplicitGroupMember(a.Id, a.ContractId)).ToArray(),
                groupDate.Date);
        if (remainder.Length != 0) ledger.Add(Entry(from, remainder, origin.Date));
        var destinationEntry = Entry(to, destination, destinationDate);
        if (rename)
            destinationEntry = destinationEntry with { Deductions = originEntry?.Deductions };
        else if (target is not null)
            destinationEntry = destinationEntry with { Deductions = Groups.SingleOrDefault(g => g.Number == to)?.Deductions };
        ledger.Add(destinationEntry);
        var result = new KsExplicitGroups(1, ledger.ToArray());
        var unassigned = source with { Acts = source.Acts.Select(Edited).Select(a => a with
            { ExplicitKs3Group = null, PreviewKs3Group = null, ExplicitKs3Date = null }).ToArray() };
        var proposed = result.Apply(unassigned);
        RequireSignedHistoryUnchanged(source, proposed);
        return proposed;
    }

    // Never reconstruct a saved group from only the visible subset or a
    // coincidentally matching number. Validate every affected persisted group
    // before replacing its ledger entry, including a split into a new KS-3.
    internal void RequireExactProjectedMembership(SqlServerActs.ActInfo[] affected)
    {
        var ids = affected.Select(a => a.Id).ToHashSet();
        if (ids.Count != affected.Length || affected.Any(a => a.PreviewKs3Group is not null))
            throw new InvalidOperationException("Состав или дата сохранённой КС-3 изменились.");
        var projected = affected.GroupBy(KsWorkspaceProjection.GroupKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Groups)
        {
            if (!projected.TryGetValue(entry.Number, out var acts))
            {
                if (entry.Members.Any(m => ids.Contains(m.ActId)))
                    throw new InvalidOperationException("Состав или дата сохранённой КС-3 изменились.");
                continue;
            }
            if (entry.Members.Length != acts.Length ||
                !entry.Members.ToHashSet().SetEquals(acts.Select(a => new KsExplicitGroupMember(a.Id, a.ContractId))) ||
                acts.Any(a => a.ExplicitKs3Group != entry.Number || a.ExplicitKs3Date != entry.Date?.Date))
                throw new InvalidOperationException("Состав или дата сохранённой КС-3 изменились.");
            projected.Remove(entry.Number);
        }
        if (projected.Values.SelectMany(a => a).Any(a => a.ExplicitKs3Group is not null || a.ExplicitKs3Date is not null))
            throw new InvalidOperationException("Состав или дата сохранённой КС-3 изменились.");
    }

    /// <summary>Remove exactly one draft from its persisted group. A surviving
    /// singleton keeps its explicit group number/date. Never change signed
    /// membership or silently discard deductions.</summary>
    public KsExplicitGroups RemoveDraft(SqlServerKsContractScope.Scope source, long actId, long contractId)
    {
        var group = Groups.SingleOrDefault(g => g.Members.Any(m => m.ActId == actId && m.ContractId == contractId))
            ?? throw new InvalidOperationException("Сохранённая привязка КС-2 не найдена.");
        var members = group.Members.Select(m => m.ActId).ToHashSet();
        var acts = source.Acts.Where(a => members.Contains(a.Id)).ToArray();
        if (acts.Length != members.Count || acts.Any(a => a.Signed))
            throw new InvalidOperationException("Нельзя удалить акт из КС-3, содержащей подписанные акты.");
        if (group.Deductions is { IsEmpty: false })
            throw new InvalidOperationException("Сначала обнулите удержания этой КС-3.");
        var remaining = group.Members.Where(m => m.ActId != actId).ToArray();
        var ledger = Groups.Where(g => g != group).ToList();
        if (remaining.Length != 0) ledger.Add(group with { Members = remaining });
        var result = new KsExplicitGroups(1, ledger.ToArray());
        var unassigned = source with { Acts = source.Acts.Where(a => a.Id != actId).Select(a => a with
            { ExplicitKs3Group = null, PreviewKs3Group = null, ExplicitKs3Date = null }).ToArray() };
        RequireSignedHistoryUnchanged(source, result.Apply(unassigned));
        return result;
    }

    public KsExplicitGroups Dissolve(SqlServerKsContractScope.Scope source, IReadOnlyCollection<long> ids, string number) =>
        PrepareDissolve(source, ids, number).ExplicitGroups;

    internal SqlServerKsContractScope.Scope PrepareDissolve(SqlServerKsContractScope.Scope source, IReadOnlyCollection<long> ids, string number)
    {
        var group = Groups.SingleOrDefault(g => g.Number == number)
            ?? throw new InvalidOperationException("Сохранённая группа не найдена.");
        if (group.Deductions is { IsEmpty: false })
            throw new InvalidOperationException("Сначала обнулите удержания этой КС-3.");
        var memberIds = group.Members.Select(m => m.ActId).ToHashSet();
        var acts = source.Acts.Where(a => memberIds.Contains(a.Id)).ToArray();
        if (ids.Count != group.Members.Length || !memberIds.SetEquals(ids) ||
            acts.Length != group.Members.Length ||
            !group.Members.ToHashSet().SetEquals(acts.Select(a => new KsExplicitGroupMember(a.Id, a.ContractId))) ||
            acts.Any(a => a.Signed || a.ExplicitKs3Group != number))
            throw new InvalidOperationException("Нельзя разъединить подписанную или изменившуюся группу.");
        var result = new KsExplicitGroups(1, Groups.Where(g => g.Number != number).ToArray());
        var proposed = result.Reproject(source);
        // A restored legacy number must not pull a signed act into a different group.
        RequireSignedHistoryUnchanged(source, proposed);
        return proposed;
    }

    internal static void RequireSignedHistoryUnchanged(SqlServerKsContractScope.Scope before,
        SqlServerKsContractScope.Scope after)
    {
        var old = new KsGroupReport.Prepared(before);
        var next = new KsGroupReport.Prepared(after);
        foreach (var group in old.Groups.Where(g => g.Acts.Any(a => a.Signed)))
        {
            var a = old.Group(group.Key);
            var b = next.Group(group.Key);
            if (!a.Acts.Select(x => x.Id).SequenceEqual(b.Acts.Select(x => x.Id)) ||
                a.Date != b.Date || a.PeriodGross != b.PeriodGross || a.YearNet != b.YearNet || a.SinceStartNet != b.SinceStartNet ||
                !a.Previous.SequenceEqual(b.Previous))
                throw new InvalidOperationException("Объединение изменит историю уже подписанной КС-3.");
        }
    }

    public bool Contains(long actId) => Groups.Any(g => g.Members.Any(m => m.ActId == actId));
    public bool Reserves(string number) => Groups.Any(g => string.Equals(g.Number, number, StringComparison.OrdinalIgnoreCase));
}
