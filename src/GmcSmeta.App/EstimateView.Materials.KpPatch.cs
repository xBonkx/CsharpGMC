using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    internal sealed record MaterialsOrderedPublication(CostMaterialsData Data, int Contract, string Mode,
        string Sort, long OrderVersion, IReadOnlyList<MaterialsRow> Rows,
        MaterialsTileTotals.TotalCounts Counts)
    {
        // This formatter emits only root leaves in KP mode with a non-KP sort.
        // Never infer that a partially loaded or filtered list has no headings.
        internal IReadOnlyList<MaterialsRow>? FlatRowsFor(CostMaterialsData data, int contract,
            string mode, string sort, long order, MaterialsTileTotals.TotalCounts? totals) =>
            Mode == "kp" && Sort != "kp" && Mode == mode && Sort == sort && Contract == contract &&
            OrderVersion == order && ReferenceEquals(Data, data) && ReferenceEquals(Counts, totals) ? Rows : null;
    }
    private MaterialsOrderedPublication? _materialsOrderedPublished;
    private MaterialsKpRowIndex? _materialsOrderedIndex;

    // A literal price loan owns the immutable input rows and totals, not
    // their presentation order. The exact flat publication (including color
    // sort) is sufficient when there are no system/group headers to change.
    // Grouped supplier/same selections do not acquire this scalar witness.
    private object? MaterialsWarmNumericPublication(CostMaterialsData data)
    {
        if (_materialsMode!="kp" || _materialsKpContract!=_contractId ||
            !ReferenceEquals(data,_materialsData)) return null;
        if (_materialsSort=="kp")
            return ReferenceEquals(data,_materialsKpPublished) && _materialsKpCounts is {} grouped &&
                ReferenceEquals(grouped.Source,data.Positions) ? grouped : null;
        return _materialsOrderedPublished is {} ordered && ReferenceEquals(ordered.Counts.Source,data.Positions) &&
            ReferenceEquals(ordered.FlatRowsFor(data,_contractId,_materialsMode,_materialsSort,_materialsOrderVersion,ordered.Counts),
                _materialsBuilt) ? ordered : null;
    }

    private void RememberMaterialsOrdered(CostMaterialsData? data, MaterialsTileTotals.TotalCounts? counts)
    {
        _materialsOrderedPublished = data is null || counts is null ? null :
            new(data, _contractId, _materialsMode, _materialsSort, _materialsOrderVersion, _materialsBuilt, counts);
        if (data is not null && (_materialsKpContract != _contractId ||
            !ReferenceEquals(_materialsKpCounts?.Source, data.Positions))) _materialsKpCounts = null;
        if (data is null || _materialsOrderedIndex?.Matches(_materialsBuilt) != true)
            _materialsOrderedIndex = null;
    }

    private bool TryPatchMaterialsOrdered(CostMaterialsData data,
        out (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts,
        MaterialsTileTotals.TotalCounts? preparedCounts=null)
    {
        counts = default;
        if(preparedCounts is not null && !ReferenceEquals(preparedCounts.Source,data.Positions))return false;
        if (_materialsOrderedPublished is not { } previous || previous.Contract != _contractId ||
            previous.Mode != _materialsMode || previous.Sort != _materialsSort ||
            previous.OrderVersion != _materialsOrderVersion ||
            !ReferenceEquals(previous.Rows, _materialsBuilt) ||
            !ReferenceEquals(_materialsCachedPositions, data.Positions) ||
            _materialsById.Count != data.Positions.Count ||
            MaterialsKpPatchPlan.TryCreate(previous.Data, data, orderedMode: _materialsMode) is not { } plan)
            return false;
        if (_materialsOrderedIndex?.Matches(_materialsBuilt) != true)
            _materialsOrderedIndex = new MaterialsKpRowIndex(_materialsBuilt);
        var ordinary=OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data);
        var patches = PrepareMaterialsOrderedPatch(plan, _materialsOrderedIndex, _materialsById, _materialsLabels, ordinarySale:ordinary);
        if (patches is null) return false;
        // Exact original totals, including hidden component rows. The
        // bounded decimal proof permits subtraction/addition of changed
        // contributions only; otherwise use the original full ordered sum.
        var totals = preparedCounts ?? MaterialsTileTotals.TryApplyExactTotalDelta(previous.Counts, plan) ??
            MaterialsTileTotals.CountSnapshot(data.Positions);
        counts = totals.Total;
        foreach (var (row, next) in patches) row.ApplyPresentation(next);
        RebindSparseMaterialsOrdinarySales(previous.Data,data,ordinary);
        _materialsVisibleRows = _materialsVisibleRows.RefreshPatchedRows(_materialsBuilt, patches.Select(p => p.Row));
        RememberMaterialsOrdered(data, totals);
        if (_visibleEstimateMode == "materials" && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(previous.Rows, _materialsBuilt) && MaterialsGrid is { } grid)
            TableColumnMenu.QueueDocumentWidthRows(grid, patches.Select(p => p.Row));
        return true;
    }

    // Prepare everything before changing live rows. Groups retain the exact
    // ordered membership of the frozen view; only affected groups are summed.
    // Large group edits fall back to the existing full projection.
    internal static List<(MaterialsRow Row, MaterialsRow Next)>? PrepareMaterialsOrderedPatch(
        MaterialsKpPatchPlan plan, MaterialsKpRowIndex index,
        IReadOnlyDictionary<long, CostMaterialsPosition> byId, Dictionary<long, string> labels, int budget = 2048, CancellationToken token = default,
        Func<CostMaterialsPosition,OrdinarySaleEvidence?>? ordinarySale=null)
    {
        var patches = new List<(MaterialsRow Row, MaterialsRow Next)>();
        var groups = new HashSet<MaterialsRow>();
        foreach (var (id, position) in plan.Changed)
        {
            // Ordered views omit components. Their financial contribution
            // still participates in the overall totals above.
            if (position.ParentId is not null) continue;
            if (index.Position(id) is not { } row || row.Source is not { } old ||
                old.Id != id || old.SystemId != position.SystemId || old.ParentId != position.ParentId ||
                !byId.TryGetValue(id, out var current) || !ReferenceEquals(current, position))
                return null;
            patches.Add((row, MaterialsPositionRow(position, row.Num, row.SystemLabel, row.Parent,ordinarySale?.Invoke(position))));
            for (var parent = row.Parent; parent is not null; parent = parent.Parent)
            {
                if (!parent.IsGroup) return null;
                groups.Add(parent);
            }
        }
        foreach (var group in groups)
        {
            if (CaptureMaterialsOrderedGroup(group, index, byId, ref budget, token) is not { } input)
                return null;
            patches.Add((group, PrepareMaterialsOrderedGroup(input, labels)));
        }
        return patches;
    }

    // One grouping selector and one monetary renderer for authoritative and
    // provisional patches. Only the provisional fast path freezes these exact
    // original inputs on the Dispatcher; the worker never reads the live map.
    internal sealed record MaterialsOrderedGroupInput(MaterialsRow Row, bool SupplierHeader,
        MaterialsRow? Parent, IReadOnlySet<long> Ids, IReadOnlyList<CostMaterialsPosition> Members);

    private static MaterialsOrderedGroupInput? CaptureMaterialsOrderedGroup(MaterialsRow group,
        MaterialsKpRowIndex index, IReadOnlyDictionary<long, CostMaterialsPosition> byId,
        ref int budget, CancellationToken token, bool exactOriginal = false)
    {
        token.ThrowIfCancellationRequested();
        var ids = group.MemberIds;
        if (!group.IsGroup || ids.Length == 0 || ids.Length > budget) return null;
        budget -= ids.Length;
        var members = new List<CostMaterialsPosition>(ids.Length);
        var unique = new HashSet<long>();
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            if (!unique.Add(id) || !byId.TryGetValue(id, out var member) ||
                member.ParentId is not null || index.Position(id) is not { } live ||
                exactOriginal && !ReferenceEquals(live.Source, member) ||
                !(ReferenceEquals(live.Parent, group) || ReferenceEquals(live.Parent?.Parent, group)))
                return null;
            members.Add(member);
        }
        return new(group, group.IsSystemHeader, group.Parent, unique, members);
    }

    private static MaterialsRow PrepareMaterialsOrderedGroup(MaterialsOrderedGroupInput input,
        Dictionary<long, string> labels, IReadOnlyDictionary<long, CostMaterialsPosition>? changed = null)
    {
        var members = changed is null ? input.Members :
            input.Members.Select(p => changed.GetValueOrDefault(p.Id, p)).ToArray();
        return input.SupplierHeader
            ? MaterialsSupplierHeader(members[0].Supplier, members, members.Sum(p => (p.UnitCost ?? 0m) * p.Qty))
            : MaterialsMergedHeader(members, labels, input.Parent);
    }

    internal sealed record MaterialsOrderedAggregateScope(MaterialsOrderedPublication Publication,
        MaterialsKpRowIndex Index, IReadOnlyDictionary<long, CostMaterialsPosition> Targets,
        IReadOnlyList<MaterialsOrderedGroupInput> Groups);

    private MaterialsOrderedAggregateScope? CaptureMaterialsOrderedAggregate(CostMaterialsData data,
        IReadOnlyList<MaterialMoneyBatch> drafts, CancellationToken token)
    {
        if (_materialsFilterDeferred || _materialsSearchDirty || _materialsLoading ||
            _materialsOrderedPublished is not { } owner || owner.Contract != _contractId ||
            owner.Mode != _materialsMode || owner.Sort != _materialsSort || owner.OrderVersion != _materialsOrderVersion ||
            owner.Mode is not ("same" or "sup" or "sup_same") || !ReferenceEquals(owner.Data, data) ||
            !ReferenceEquals(owner.Rows, _materialsBuilt) || !ReferenceEquals(owner.Counts.Source, data.Positions) ||
            !ReferenceEquals(_materialsCachedPositions, data.Positions) || _materialsById.Count != data.Positions.Count ||
            _materialsOrderedIndex is not { } index || !index.Matches(_materialsBuilt))
            return null;

        var targets = new Dictionary<long, CostMaterialsPosition>();
        var groups = new Dictionary<MaterialsRow, MaterialsOrderedGroupInput>();
        int budget = 2048;
        foreach (var draft in drafts)
            foreach (var id in draft.After.Keys)
            {
                token.ThrowIfCancellationRequested();
                if (!_materialsById.TryGetValue(id, out var original) ||
                    !ReferenceEquals(draft.Before.GetValueOrDefault(id), original)) return null;
                if (!targets.TryAdd(id, original)) continue;
                if (targets.Count > 2048) return null;
                if (original.ParentId is not null) continue;
                if (index.Position(id) is not { } row || !ReferenceEquals(row.Source, original)) return null;
                for (var parent = row.Parent; parent is not null; parent = parent.Parent)
                {
                    if (!groups.TryGetValue(parent, out var input))
                    {
                        if (CaptureMaterialsOrderedGroup(parent, index, _materialsById, ref budget, token,
                                exactOriginal: true) is not { } captured) return null;
                        groups.Add(parent, input = captured);
                    }
                    if (!input.Ids.Contains(id)) return null;
                }
            }
        return new(owner, index, targets, groups.Values.ToArray());
    }

    // Worker-only sparse overlay of the existing exact group projection.
    // The same formatter as ordinary sparse ACKs computes the complete group.
    private static Dictionary<MaterialsRow, MaterialsRow>? PrepareMaterialsOrderedPatch(
        MaterialsKpPatchPlan plan, MaterialsOrderedAggregateScope scope,
        CostMaterialsData data, IReadOnlyList<MaterialsRow> built,
        IReadOnlyDictionary<long, CostMaterialsPosition> before, CancellationToken token)
    {
        if (!ReferenceEquals(scope.Publication.Data, data) || !ReferenceEquals(scope.Publication.Rows, built) ||
            !ReferenceEquals(plan.PreviousPositions, data.Positions) || scope.Targets.Count != before.Count ||
            scope.Targets.Any(p => !ReferenceEquals(before.GetValueOrDefault(p.Key), p.Value)) ||
            plan.Changed.Keys.Any(id => !scope.Targets.ContainsKey(id))) return null;

        var patches = new Dictionary<MaterialsRow, MaterialsRow>();
        foreach (var group in scope.Groups)
        {
            token.ThrowIfCancellationRequested();
            if (group.Ids.Any(plan.Changed.ContainsKey))
                patches.Add(group.Row, PrepareMaterialsOrderedGroup(group, [], plan.Changed));
        }
        return patches;
    }

    // The canonical financial delta skips record-equal peers. On the active native
    // display lane, both their actual source and proof must still belong to the new
    // publication. No group/tile total or SQL amount is recalculated by this pass.
    private void RebindSparseMaterialsOrdinarySales(CostMaterialsData previous,CostMaterialsData current,
        Func<CostMaterialsPosition,OrdinarySaleEvidence?>? ordinary)
    {
        if(ReferenceEquals(previous,current) || ordinary is null &&
            OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(previous) is null)return;
        foreach(var row in _materialsBuilt)
        {
            if(row.IsGroup || row.IsSystemHeader || row.Source is not {} old)continue;
            if(_materialsById.TryGetValue(row.PositionId,out var source) &&
                (ReferenceEquals(old,source) || old==source && old.SameNativeInputs(source)))
            {
                row.Source=source;
                row.RebindOrdinarySaleDisplay(ordinary?.Invoke(source));
            }
            else row.RebindOrdinarySaleDisplay(null);
        }
    }

    private CostMaterialsData? _materialsKpPublished;
    private MaterialsTileTotals.GroupedCounts? _materialsKpCounts;
    private int _materialsKpContract;
    private MaterialsKpRowIndex? _materialsKpRowIndex;

    private void RememberMaterialsKp(CostMaterialsData? data, MaterialsTileTotals.GroupedCounts? counts)
    {
        _materialsKpPublished = data;
        // A grouping-only switch retires the KP row owner, not its exact
        // immutable sums. A later financial/structural source retires both.
        if (counts is not null) _materialsKpCounts = counts;
        else if (_materialsKpContract != _contractId ||
            !ReferenceEquals(_materialsKpCounts?.Source, _materialsData?.Positions)) _materialsKpCounts = null;
        _materialsKpContract = _contractId;
        if (data is null || _materialsKpRowIndex?.Matches(_materialsBuilt) != true)
            _materialsKpRowIndex = null;
    }

    private static MaterialsRow MaterialsKpHeader(long id, string num, string name, bool isSub,
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice)? counts)
    {
        var row = new MaterialsRow
        {
            IsSystemHeader = true,
            SystemId = id,
            Num = num,
            Name = name,
            RowBackground = isSub ? "#E8F5FC" : "#F1F4F9",
        };
        if (counts is { } known) row.PrepareKpHeaderAmounts(known);
        return row;
    }

    // The full readback is still authoritative. Only the optimistic KP display
    // can reuse row identity and previously computed exact financial totals.
    private bool TryPatchMaterialsKp(CostMaterialsData data,
        out (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts,
        MaterialsTileTotals.GroupedCounts? preparedCounts=null)
    {
        counts = default;
        if(preparedCounts is not null && !ReferenceEquals(preparedCounts.Source,data.Positions))return false;
        if (_materialsKpContract != _contractId || _materialsKpPublished is not { } previous ||
            _materialsKpCounts is not { } previousCounts ||
            MaterialsKpPatchPlan.TryCreate(previous, data) is not { } plan) return false;

        // Validate and prepare every affected row before touching the live grid.
        // The index belongs to the exact live hierarchy list, not the incoming
        // financial snapshot. A full rebuild publishes a new list; ordinary
        // sparse patches retain its identities and never change their keys.
        if (_materialsKpRowIndex?.Matches(_materialsBuilt) != true)
            _materialsKpRowIndex = new MaterialsKpRowIndex(_materialsBuilt);
        var index = _materialsKpRowIndex;
        var patches = new List<(MaterialsRow Row, MaterialsRow Next)>();
        var headers = new Dictionary<long, MaterialsRow>();
        var ordinary=OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data);
        foreach (var (id, position) in plan.Changed)
        {
            if (index.Position(id) is not { } row || row.PositionId != id || row.Source is not { } old ||
                old.Id != position.Id || old.SystemId != position.SystemId || old.ParentId != position.ParentId)
                return false;
            patches.Add((row, MaterialsPositionRow(position, row.Num, row.SystemLabel, row.Parent,ordinary?.Invoke(position))));
        }
        foreach (var id in plan.FinancialSystems)
        {
            if (index.Header(id) is not { IsSystemHeader: true } header || header.SystemId != id)
                return false;
            headers.Add(id, header);
        }
        // Use exact unrounded contributions, never rounded UI values. A delta
        // is accepted only with the bounded decimal proof and exact source.
        var totals = preparedCounts ?? MaterialsTileTotals.TryApplyExactDelta(previousCounts, plan) ??
            (plan.FinancialSystems.Count == 0 ? previousCounts : MaterialsTileTotals.CountBySystem(data.Positions));
        foreach (var (id, name, isSub, _) in data.Systems)
            if (headers.TryGetValue(id, out var header))
                patches.Add((header, MaterialsKpHeader(id, header.Num, _materialsLabels.GetValueOrDefault(id, name),
                    isSub, totals.BySystem.GetValueOrDefault(id))));
        foreach (var (row, next) in patches)
            row.ApplyPresentation(next);
        RebindSparseMaterialsOrdinarySales(previous,data,ordinary);
        _materialsVisibleRows = _materialsVisibleRows.RefreshPatchedRows(_materialsBuilt, patches.Select(p => p.Row));
        RememberMaterialsKp(data, totals);
        if (_visibleEstimateMode == "materials" && ReferenceEquals(data, _materialsData) &&
            index.Matches(_materialsBuilt) && MaterialsGrid is { } grid)
            TableColumnMenu.QueueDocumentWidthRows(grid, patches.Select(p => p.Row));
        counts = totals.Total;
        return true;
    }
}
