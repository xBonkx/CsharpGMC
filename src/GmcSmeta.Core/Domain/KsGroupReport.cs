using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// One KS-3 for all KS-2 with the same group key, across annexes of one legal
/// agreement. Every amount is calculated from FULL Act.total, not lines only.
/// </summary>
public sealed record KsPreviousGroup(string Key, DateTime Date,
    decimal Net, decimal Vat, decimal Gross);

public sealed record KsGroupReport(
    string Key, string AgreementNumber, DateTime Date,
    DateTime? PeriodFrom, DateTime? PeriodTo,
    decimal PeriodNet, decimal PeriodVat, decimal PeriodGross,
    decimal YearNet, decimal SinceStartNet,
    IReadOnlyList<SqlServerActs.ActInfo> Acts,
    IReadOnlyList<KsPreviousGroup> Previous, bool GrossCumulative = false)
{
    public Ks3Deductions? Deductions { get; init; }

    public static KsGroupReport Calculate(SqlServerKsContractScope.Scope scope,
        string groupKey, bool selectedDocumentOnly = false) =>
        new Prepared(scope).Group(groupKey, selectedDocumentOnly);

    public static KsGroupReport CalculateSingle(SqlServerKsContractScope.Scope scope, long actId) =>
        new Prepared(scope).Single(actId);

    /// <summary>One read-only report context per accepted SQL snapshot.
    /// Batch export reuses ordering, group membership and previous-group totals.
    /// No financial result is shared across different snapshots or VAT rates.</summary>
    public sealed class Prepared
    {
        private readonly SqlServerKsContractScope.Scope _scope;
        private readonly IReadOnlyList<KsWorkspaceProjection.Ks3Group> _groups;
        private readonly Dictionary<string, int> _groupIndexes;
        private readonly KsPreviousGroup?[] _previousGroups;
        private readonly Lazy<LocalActs> _local;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Key,bool Local),KsGroupReport> _groupReports=new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<long,KsGroupReport> _singleReports=new();
        internal IReadOnlyList<KsWorkspaceProjection.Ks3Group> Groups=>_groups;

        private sealed record LocalActs(SqlServerActs.ActInfo[] Acts,
            (long Id, string Number, DateTime Date, decimal Total)[] Amounts,
            IReadOnlyDictionary<long, int> Indexes);

        public Prepared(SqlServerKsContractScope.Scope scope)
        {
            scope.InitialCosts?.Validate();
            if (scope.InitialCosts is not null && scope.Opening is not null)
                throw new InvalidOperationException("Нельзя одновременно учитывать ручные суммы без НДС и импортированный остаток с НДС.");
            // The context owns immutable report inputs. The canonical SQL
            // Scope already has frozen rows; a local draft gets a fresh copy.
            scope=scope with {Acts=KsWorkspaceProjection.FreezeActRows(scope.Acts),
                ExplicitGroups=scope.ExplicitGroups with {Groups=scope.ExplicitGroups.Groups.Select(g=>
                    g with {Members=g.Members.ToArray()}).ToArray()}};
            _scope = scope;
            _groups = KsWorkspaceProjection.Build(scope.Acts);
            _groupIndexes = _groups.Select((g, i) => (g.Key, Index: i))
                .ToDictionary(g => g.Key, g => g.Index, StringComparer.Ordinal);
            _previousGroups = new KsPreviousGroup?[_groups.Count];
            _local = new Lazy<LocalActs>(() =>
            {
                var acts = scope.Acts.Where(a => a.ContractId == scope.SelectedDocumentId)
                    .OrderBy(a => a.Date).ThenBy(a => a.Id).ToArray();
                return new LocalActs(acts,
                    acts.Select(a => (a.Id, a.Number, a.Date, a.Total)).ToArray(),
                    acts.Select((a, i) => (a.Id, Index: i)).ToDictionary(a => a.Id, a => a.Index));
            });
        }

        private KsPreviousGroup PreviousGroup(int index)
        {
            if (_previousGroups[index] is { } cached) return cached;
            var group = _groups[index];
            return _previousGroups[index] = new KsPreviousGroup(group.Key,
                group.Date, group.Acts.Sum(a => a.Ks3Net),
                group.Acts.Sum(a => a.Vat), group.Total);
        }

        public KsGroupReport Group(string groupKey, bool selectedDocumentOnly = false)
        {
            if(_groupReports.TryGetValue((groupKey,selectedDocumentOnly),out var prepared)) return prepared;
            if (!_groupIndexes.TryGetValue(groupKey, out var index) || _groups[index].Acts.Count == 0)
                throw new InvalidOperationException("КС-3 № " + groupKey + " не найдена.");

            var current = _groups[index];
            IReadOnlyList<SqlServerActs.ActInfo> acts = selectedDocumentOnly
                ? Array.AsReadOnly(current.Acts.Where(a => a.ContractId == _scope.SelectedDocumentId).ToArray())
                : current.Acts;
            if (acts.Count == 0)
                throw new InvalidOperationException("В выбранном документе нет актов этой группы.");
            // Use the same effective closing date as the overview; printed order is irrelevant.
            var end = selectedDocumentOnly ? acts.Max(a => a.ExplicitKs3Date ?? a.Date) : current.Date;
            var previous = Array.AsReadOnly(Enumerable.Range(0, index).Select(PreviousGroup).ToArray());
            // The same whole group contributes to both the current report
            // and later history. Reuse its exact native net/VAT/gross sums.
            var amounts=selectedDocumentOnly
                ? new KsPreviousGroup(current.Key,end,acts.Sum(a=>a.Ks3Net),acts.Sum(a=>a.Vat),acts.Sum(a=>a.Total))
                : PreviousGroup(index);
            var net = amounts.Net;
            var cumulative = _scope.Opening?.Cumulative(end,
                _groups.Take(index).SelectMany(g => g.Acts).Select(a => (a.ExplicitKs3Date ?? a.Date, a.Total)),
                acts.Select(a => (a.ExplicitKs3Date ?? a.Date, a.Total)));
            var initial = _scope.InitialCosts?.ForDate(end) ?? (StartNet: 0m, YearNet: 0m);
            var report = new KsGroupReport(groupKey, _scope.AgreementNumber, end,
                acts.Where(a => a.PeriodFrom is not null).Select(a => a.PeriodFrom)
                    .DefaultIfEmpty(null).Min(),
                acts.Where(a => a.PeriodTo is not null).Select(a => a.PeriodTo)
                    .DefaultIfEmpty(null).Max(),
                net, amounts.Vat, amounts.Gross,
                cumulative?.YearGross ?? (net + previous.Where(p => p.Date.Year == end.Year).Sum(p => p.Net) + initial.YearNet),
                cumulative?.SinceStartGross ?? (net + previous.Sum(p => p.Net) + initial.StartNet),
                acts, previous, cumulative is not null)
            {
                Deductions = selectedDocumentOnly ? null : ExactDeductions(current)
            };
            return _groupReports.GetOrAdd((groupKey,selectedDocumentOnly),report);
        }

        // A report can also be constructed from a draft projection. Do not
        // silently apply a persisted monetary deduction to another owner/date,
        // or silently drop a nonzero deduction on a mismatched projection.
        private Ks3Deductions? ExactDeductions(KsWorkspaceProjection.Ks3Group group)
        {
            var saved = _scope.ExplicitGroups.Groups.SingleOrDefault(g => g.Number == group.Key);
            if (saved?.Deductions is not { } deductions) return null;
            var exact = saved.Members.Length == group.Acts.Count &&
                saved.Members.Select(m => (m.ActId, m.ContractId)).ToHashSet()
                    .SetEquals(group.Acts.Select(a => (a.Id, a.ContractId))) &&
                group.Acts.All(a => a.ExplicitKs3Group == saved.Number &&
                    a.ExplicitKs3Date == saved.Date?.Date &&
                    (a.PreviewKs3Group is null || deductions.IsEmpty && a.PreviewKs3Group == saved.Number));
            if (exact) return deductions;
            if (deductions.IsEmpty) return null; // a draft preview may change empty membership
            throw new InvalidOperationException("Состав или дата КС-3 с удержаниями изменились. Обновите список актов.");
        }

        /// <summary>Single KS-2/KS-3, not the whole numbered group.
        /// Retain the current act VAT rate for every cumulative calculation;
        /// gross openings continue to follow legal-agreement group history.</summary>
        public KsGroupReport Single(long actId)
        {
            if(_singleReports.TryGetValue(actId,out var prepared)) return prepared;
            var local = _local.Value;
            if (!local.Indexes.TryGetValue(actId, out var index))
                throw new InvalidOperationException("Акт не принадлежит выбранному документу.");
            var act = local.Acts[index];
            var report = SqlServerActs.CalculateKs3Report(local.Amounts, actId, act.VatRate);
            var previous = local.Acts.Take(index).Zip(report.Previous,
                (a, amount) => new KsPreviousGroup(a.Number, a.Date, amount.Net,
                    a.Total - amount.Net, a.Total)).ToList();
            if (!_groupIndexes.TryGetValue(KsWorkspaceProjection.GroupKey(act), out var groupIndex))
                throw new InvalidOperationException("Группа КС-3 не найдена.");
            var cumulative = _scope.Opening?.Cumulative(act.Date,
                _groups.Take(groupIndex).SelectMany(g => g.Acts).Select(a => (a.ExplicitKs3Date ?? a.Date, a.Total)),
                new[] { (act.Date, act.Total) });
            var initial = _scope.InitialCosts?.ForDate(act.Date) ?? (StartNet: 0m, YearNet: 0m);
            var result = new KsGroupReport(act.Number, _scope.AgreementNumber, act.Date,
                act.PeriodFrom, act.PeriodTo, report.Period, report.Vat, report.Total,
                cumulative?.YearGross ?? (report.Year + initial.YearNet), cumulative?.SinceStartGross ?? (report.Start + initial.StartNet),
                Array.AsReadOnly(new[] { act }), previous.AsReadOnly(), cumulative is not null);
            return _singleReports.GetOrAdd(actId,result);
        }
    }
}
