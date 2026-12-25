using GmcSmeta.Core.Domain;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

internal static class MaterialsCollapsedOpeningChecks
{
    internal static void Run()
    {
        FilteredHierarchyOpening();
        CollapsedStageFamilyOrder();
        CostMaterialsPosition Row(long id, long? parent = null, bool area = false) =>
            new(id, 1, parent, $"P{id}", "шт", 2m, 5m, 3m, null, "", "", "", false) { IsAreaSummary = area };
        var data = new CostMaterialsData([(1L, "A", false, null)], [
            Row(1, area: true), Row(2, 1), Row(3, 1), Row(4), Row(5, 4), Row(6, area: true), Row(7, 6), Row(8)
        ], 0m, null, false);
        var countCalls = 0;
        List<EstimateView.MaterialsRow> Build(CostMaterialsData source, int limit,
            Action<EstimateView.MaterialsRow[]>? prefix, CancellationToken token = default)
        {
            countCalls = 0;
            return EstimateView.MaterialsBuildKp(source, MaterialsProjection.SystemLabels(source.Systems),
                () => { countCalls++; return MaterialsTileTotals.CountBySystem(source.Positions, token); },
                token, openingRows: limit, gridOpening: prefix);
        }
        var canonical = Build(data, 0, null);
        foreach (var limit in new[] { 4, 20 })
        {
            var calls = 0;
            var result = Build(data, limit, rows =>
            {
                calls++;
                if (countCalls != 1)
                    throw new InvalidOperationException("The first grid rows must already carry exact financial amounts.");
                var visible = canonical.Where(row => row.Parent?.IsExpanded != false)
                    .Take(limit).Select(row => row.Name);
                if (rows[0].AmountText != canonical[0].AmountText || !rows.Select(row => row.Name).SequenceEqual(visible))
                    throw new InvalidOperationException("The Materials prefix omitted, reordered or exposed a collapsed row.");
            });
            if (calls != 1 || countCalls != 1 || !result.Select(r => (r.PositionId, r.Parent?.PositionId, r.Num, r.CostText, r.AmountText, r.CostSumText, r.MarginText))
                .SequenceEqual(canonical.Select(r => (r.PositionId, r.Parent?.PositionId, r.Num, r.CostText, r.AmountText, r.CostSumText, r.MarginText))) ||
                result.Any(r => r.Parent is { } parent && !result.Contains(parent)))
                throw new InvalidOperationException("The completed Materials grid must preserve canonical rows and parent objects.");
        }

        var empty = data with { Positions = [] };
        if (Build(empty, 4, _ => throw new Exception("Unexpected empty prefix")).Count != 1 || countCalls != 1)
            throw new InvalidOperationException("Empty table must still prepare exact financial totals.");

        // A failed exact sum must never leave a provisional header in the real grid.
        var invalidHidden = data with { Positions = data.Positions.Select(p =>
            p.Id == 2 ? p with { Qty = decimal.MaxValue } : p).ToArray() };
        try
        {
            Build(invalidHidden, 4, _ => throw new Exception("Offered rows without exact sums"));
            throw new Exception("Invalid amounts should fail the projection");
        }
        catch (OverflowException) { }
        using var stop = new CancellationTokenSource();
        try { Build(data, 4, _ => stop.Cancel(), stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && countCalls == 1)
        { return; }
        throw new InvalidOperationException("Cancellation after the Materials prefix must stop deferred formatting.");
    }
    private static void CollapsedStageFamilyOrder()
    {
        CostMaterialsPosition P(long id,long? parent=null) => new(id,7,parent,$"P{id}","шт",2m,
            parent.HasValue?0m:5m,null,null,"","","",false);
        var data=new CostMaterialsData([(7L,"Раздел этапа",false,null)],
            [P(1),P(2),P(21,2),P(22,2),P(3),P(31,3)],0m,null,false);
        List<EstimateView.MaterialsRow> Build(CostMaterialsData d)=>EstimateView.MaterialsBuildKp(d,
            MaterialsProjection.SystemLabels(d.Systems),()=>MaterialsTileTotals.CountBySystem(d.Positions),default);
        var rows=Build(data); var index=new MaterialsVisibleRows(rows);
        var header=rows[0]; var full=rows.Skip(1).ToArray();
        full.Single(r=>r.PositionId==2).IsExpanded=false;
        var visible=index.FilterCurrent("",false,false,null).Skip(1).ToArray();
        if(!visible.Select(r=>r.PositionId).SequenceEqual(new long[]{1,2,3,31}) ||
            !EstimateView.MatchesStageMaterialsFamilies(data,full,header,7) ||
            EstimateView.MatchesStageMaterialsFamilies(data,visible,header,7))
            throw new InvalidOperationException("Only the full canonical stage family can authorize collapsed drag.");
        var native=MaterialsSectionOrder.PlanFamilies(full.Select((row,i)=>new EstimateDragPlan.Position(row.PositionId,
            row.SystemId,row.Source!.ParentId,i)).ToArray(),[2],null);
        if(native is null || !native.SequenceEqual(new long[]{2,21,22,1,3,31}) ||
            !native.Where(visible.Select(r=>r.PositionId).ToHashSet().Contains).SequenceEqual(new long[]{2,1,3,31}))
            throw new InvalidOperationException("Collapsed family reorder must use complete native IDs, but preview visible rows only.");
        var hidden=full.Single(r=>r.PositionId==21); var parent=hidden.Parent;
        hidden.Parent=full.Single(r=>r.PositionId==3);
        if(EstimateView.MatchesStageMaterialsFamilies(data,full,header,7))
            throw new InvalidOperationException("A hidden component cannot acquire a different parent.");
        hidden.Parent=parent;
        var protectedData=data with {Positions=data.Positions.Select(p=>p.Id==21?p with {NativeProcurementId=99}:p).ToArray()};
        var blocked=Build(protectedData); _=new MaterialsVisibleRows(blocked);
        blocked.Single(r=>r.PositionId==2).IsExpanded=false;
        if(EstimateView.MatchesStageMaterialsFamilies(protectedData,blocked.Skip(1).ToArray(),blocked[0],7))
            throw new InvalidOperationException("Collapsing a family cannot bypass its procurement guard.");
    }

    private static void FilteredHierarchyOpening()
    {
        CostMaterialsPosition P(long id, long system, string name, long? parent = null,
            bool area = false, decimal sale = 5m, decimal? plan = 3m) =>
            new(id, system, parent, name, "шт", 2m, sale, plan, null, "", "", "", false) { IsAreaSummary = area };
        var rows = new List<CostMaterialsPosition> {
            P(1, 0, "Без системы: обычная"),
            P(2, 1, "Чужой родитель", area: true), P(3, 2, "Искомая", 2),  // cross-system child
            P(4, 2, "Родитель единичной", area: true), P(5, 2, "Единичная", 4),
            P(6, 2, "Только сирота", 99999), // not part of the existing displayed hierarchy
        };
        for (var i = 0; i < 700; i++)
        {
            rows.Add(P(1000 + i, 1, "Другая", sale: i % 4 == 0 ? 0m : 3m));
            var parent = 3000 + 3L * i;
            rows.Add(P(parent + 1, 2, i % 3 == 0 ? "Искомая" : "Иная", parent)); // child preceding parent
            rows.Add(P(parent, 2, i % 5 == 0 ? "Искомая верхняя" : "Родитель",
                area: i % 2 == 0, plan: i % 7 == 0 ? null : 3m));
            rows.Add(P(parent + 2, 2, "Не совпадает", parent));
        }
        var data = new CostMaterialsData([(3L, "Пустая", false, null), (0L, "Без системы", false, null),
            (1L, "Чужая система", false, null), (2L, "Своя система", true, 1L)], rows, 0m, null, false);
        var labels = MaterialsProjection.SystemLabels(data.Systems);
        var counts = MaterialsTileTotals.CountBySystem(data.Positions);
        static object Signature(EstimateView.MaterialsRow r) => (r.PositionId, r.Parent?.PositionId,
            r.Parent?.SystemId, r.SystemId, r.Num, r.Name, r.HasChildren, r.IsExpanded, r.AmountText, r.CostText, r.CostSumText, r.MarginText);
        var canonical = EstimateView.MaterialsBuildKp(data, labels, () => counts, default);
        foreach (var (query, missing, noPrice, system) in new (string, bool, bool, long?)[] {
            ("Искомая", false, false, 2), ("Искомая", false, false, null),
            ("", true, false, 2), ("", false, true, 1), ("", false, false, 2),
            ("Единичная", false, false, null), ("Без системы", false, false, 0),
            ("Только сирота", false, false, null) })
        {
            var expected = MaterialsVisibleRows.PrepareDetached(canonical, query, missing, noPrice, system, default).PreparedVisibleRows;
            var filter = MaterialsVisibleRows.OpeningNativeFilter(labels, query, missing, noPrice, system);
            const int limit = 24;
            EstimateView.MaterialsRow[]? first = null;
            var built = EstimateView.MaterialsBuildKp(data, labels, () => counts, default, openingRows: limit,
                gridOpening: part =>
                {
                    if (first is not null || !part.Select(Signature).SequenceEqual(expected.Take(limit).Select(Signature)))
                        throw new Exception("Filtered section prefix lost exact parent membership or exposed hidden children.");
                    first = part;
                }, openingNativeFilter: filter, openingSystemId: system);
            var complete = MaterialsVisibleRows.PrepareDetached(built, query, missing, noPrice, system, default, linked: true).PreparedVisibleRows;
            if (built.Any(row => row is null) || !built.Select(Signature).SequenceEqual(canonical.Select(Signature)) ||
                !complete.Select(Signature).SequenceEqual(expected.Select(Signature)) ||
                (expected.Count == 0 ? first is not null :
                    first is null || !first.SequenceEqual(complete.Take(limit), ReferenceEqualityComparer.Instance)))
                throw new Exception("Filtered native section reservations, numbering or actual row identities changed.");
            // The matching cross-system child cannot authorize a different
            // selected section; a collapsed parent can represent a match.
            if (query == "Искомая" && system == 2 && complete.Any(r => r.IsSystemHeader && r.SystemId != 2))
                throw new Exception("Filtered child leaked a foreign section.");
            if (query == "Единичная" && (complete.Count != 2 || complete[1].PositionId != 4 || complete[1].IsExpanded))
                throw new Exception("A match in a collapsed area must reveal just its actual parent.");
            if (expected.Count < limit) continue;
            using var cancel = new CancellationTokenSource();
            try
            {
                EstimateView.MaterialsBuildKp(data, labels, () => counts, cancel.Token, openingRows: limit,
                    gridOpening: _ => cancel.Cancel(), openingNativeFilter: filter, openingSystemId: system);
                throw new Exception("Filtered КП frame must precede formatting of remaining and hidden rows.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
    }

}
