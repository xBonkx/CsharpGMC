using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

internal static class MaterialsWarmRegroupChecks
{
    internal static void Run()
    {
        var top = Enumerable.Range(1, 2601).Select(i => new CostMaterialsPosition(i, 5, null,
            i == 2601 ? "single" : "same", "шт", i / 3m, 12.675m, i % 3 == 0 ? null : 8.115m,
            i % 5 == 0 ? 2.45m : null, i % 2 == 0 ? "A" : "B", "", i.ToString(), false)).ToList();
        Dictionary<long, string> labels = new() { [5] = "Раздел" };
        foreach (var mode in new[] { "same", "sup_same" })
        {
            var old = EstimateView.MaterialsBuildOrderedRows(top, labels, "kp", default);
            var expected = EstimateView.MaterialsBuildOrderedRows(top, labels, mode, default);
            var layout = EstimateView.MaterialsBuildOrderedRows(top, labels, mode, default, regroupPublished: true);
            // The aggregate and singleton are already canonical; all duplicate constituents skipped
            // the full currency formatter. The published grid still has its unchanged old rows.
            if (layout.Count(r => r.RegroupMember && r.AmountText == "" && r.QtyText == "") != 2600 ||
                layout.Any(r => r.RegroupMember && (r.IsGroup || r.Parent?.IsExpanded != false)) ||
                old.Any(r => r.Parent is not null || r.Num == ""))
                throw new Exception("Warm regroup formatted or detached a live member before acceptance.");
            var oldFirst = old[0];
            var notifications = new List<string?>();
            oldFirst.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
            var actual = EstimateView.ReuseMaterialRows(old, layout);
            static object Shape(Row r) => new { r.Num, r.Name, r.PositionId, r.Unit, r.QtyText, r.PriceText,
                r.AmountText, r.CostText, r.CostSumText, r.MarkupText, r.MarginText, r.MarginNegative,
                r.Supplier, r.NoteText, r.SystemLabel, r.NameIndent, Parent = r.Parent?.Name, r.NoCostFlag,
                r.NoPriceFlag, Members = string.Join(",",r.MemberIds) };
            if (actual.Any(r => r.RegroupMember) || !actual.Select(Shape).SequenceEqual(expected.Select(Shape)) ||
                !actual.Where(r => r.PositionId > 0).All(r => ReferenceEquals(r, old[(int)r.PositionId - 1])) ||
                !notifications.Contains(nameof(Row.Num)) || !notifications.Contains(nameof(Row.NameIndent)))
                throw new Exception("Real grouped rows changed identity, hierarchy or canonical amounts.");
            var visible = new MaterialsVisibleRows(actual).FilterCurrent("", false, false, null);
            var normal = new MaterialsVisibleRows(expected).FilterCurrent("", false, false, null);
            if (!visible.Select(Shape).SequenceEqual(normal.Select(Shape)))
                throw new Exception("Collapsed grouped viewport differs from a full rebuild.");
        }
        // A replaced source, duplicate identity, or missing live row must fully format, not reuse blanks.
        var changed = top.Take(4).ToList();
        var previous = EstimateView.MaterialsBuildOrderedRows(changed, labels, "kp", default);
        previous.RemoveAt(2);
        previous.Add(previous[1]);
        changed[0] = changed[0] with { Price = 90m };
        var want = EstimateView.MaterialsBuildOrderedRows(changed, labels, "same", default);
        var got = EstimateView.ReuseMaterialRows(previous,
            EstimateView.MaterialsBuildOrderedRows(changed, labels, "same", default, regroupPublished: true));
        if (got.Any(r => r.RegroupMember) || !got.Select(r => (r.PositionId, r.PriceText, r.AmountText, r.Num))
            .SequenceEqual(want.Select(r => (r.PositionId, r.PriceText, r.AmountText, r.Num))) ||
            ReferenceEquals(previous[1], got.Single(r => r.PositionId == 2)))
            throw new Exception("Missing or ambiguous source did not fall back to the full formatter.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { EstimateView.MaterialsBuildOrderedRows(top, labels, "same", cancelled.Token, regroupPublished: true); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Cancelled regroup still formatted a new hierarchy.");
    }
}
