using GmcSmeta.App.Checks;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class SummaryWideProjectionChecks
{
    internal static void Run()
    {
        CheckedRetailSort();
        var rows = Enumerable.Range(1, 3100).Select(i => new CostSummaryRow(i, i % 3 + 1,
            "Позиция " + (i % 4 == 0 ? "иная" : "типовая"), "м", i % 3, (i % 4) switch
            { 0 => "", 1 => "Снаб", 2 => "снаб", _ => "Абв" }, i % 5, i % 9, 0m, 2m,
            false, false, false, false, 1m, 3m, 0m, 2m, false, 1m, false, false)).ToArray();
        var data = new CostSummaryData([(2, "Б", true), (7, "Пусто", false), (3, "В", false), (1, "А", false)],
            rows, [("Транспорт", 10m, 20m, "trans")], [], 0m);
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        var index = new CostSummarySearchIndex(rows, labels);
        var input = new EstimateView.SummaryProjectionInput(data, index, labels, null, "типовая", "kp", "sell",
            false, CostMissingPrice.None, new(), new() { 2 }, new() { "Снаб" });
        var matches = rows.Where(r => r.Name.EndsWith("типовая")).ToArray();
        foreach (var mode in new[] { "kp", "sup" })
        {
            var projected = EstimateView.BuildSummaryProjection(input with { Mode = mode }, default,
                _ => throw new Exception("Active sort must not publish a provisional group."), 28);
            var expected = mode == "sup"
                ? matches.GroupBy(r => r.Supplier).OrderBy(g => g.Key.Length == 0 ? 1 : 0)
                    .ThenBy(g => g.Key.ToLowerInvariant(), StringComparer.Ordinal)
                    .Select(g => (Closed: g.Key == "Снаб", Rows: g.AsEnumerable()))
                : data.Systems.Where(s => matches.Any(r => r.SystemId == s.Id))
                    .Select(s => (Closed: s.Id == 2, Rows: matches.Where(r => r.SystemId == s.Id)));
            var grouped = expected.Select(g => (g.Closed, Ids: g.Rows.OrderByDescending(r => r.MSell + r.WSell)
                .Select(r => r.Id).ToArray())).ToArray();
            var headers = projected.Rows.Where(r => r.IsSystemHeader).ToArray();
            if (!projected.Filtered || projected.Shown != matches.Length || projected.MCost != matches.Sum(r => r.MCost) ||
                projected.MSell != matches.Sum(r => r.MSell) || projected.WCost != matches.Sum(r => r.WCost) ||
                projected.WSell != matches.Sum(r => r.WSell) || projected.Rows.Any(r => r.IsExtraRow) ||
                headers.Length != grouped.Length || headers.Where((h, i) => !h.MemberIds.SequenceEqual(grouped[i].Ids)).Any() ||
                !projected.Rows.Where(r => r.IsPositionRow).Select(r => r.PositionId)
                    .SequenceEqual(grouped.Where(g => !g.Closed).SelectMany(g => g.Ids)))
                throw new Exception("Wide-filter groups, member IDs, disclosure, stable sort or amounts changed.");
        }

        // A confirmed capture without native system ranges (interleaved
        // systems here) may open in every sort/group. A clone is not its owner.
        var captured = EstimateView.RefreshSummaryIndices(data, null, default);
        foreach (var mode in new[] { "kp", "sup", "same" })
        foreach (var sort in new[] { "kp", "name", "sell", "cost", "margin", "pct" })
        foreach (var query in new[] { "типовая", "нет совпадений" })
        {
            var route = input with { Mode = mode, Sort = sort, Search = query, SystemIds = [1, 2],
                SearchIndex = captured.Search, Labels = captured.Labels, CheckedOpeningPicker = true, OpeningSource = captured };
            EstimateView.SummaryRow[]? first = null;
            var result = EstimateView.BuildSummaryProjection(route, default, rows =>
            {
                if (first is not null) throw new Exception("Duplicate borrowed first frame.");
                first = rows;
            }, 24);
            var baseline = EstimateView.BuildSummaryProjection(route with { OpeningSource = null }, default);
            if (first is null || !first.SequenceEqual(result.Rows.Take(24), ReferenceEqualityComparer.Instance) ||
                !SummaryRowSequence.Same(result.Rows, baseline.Rows) || result.Shown != baseline.Shown ||
                result.MSell != baseline.MSell || result.WSell != baseline.WSell || result.Amounts != baseline.Amounts)
                throw new Exception("Borrowed frame lost an exact group, stable order, subtotal, or row reference.");
            foreach (var stale in new[] { route with { Data = data with { } }, route with { SearchIndex = index },
                route with { Labels = new(captured.Labels) }, route with { CheckedOpeningPicker = false } })
                EstimateView.BuildSummaryProjection(stale, default, _ => throw new Exception("Foreign borrowed frame."), 24);
        }

        // The accepted ordinary KP view already has exact native membership
        // and group amounts for this active search. Folding must not rebuild
        // that membership, and opening an initially folded group formats
        // only its missing templates from the retained native members.
        var ordinary = input with { Sort = "kp" };
        var accepted = EstimateView.BuildSummaryProjection(ordinary, default);
        var fold = ordinary with { Search = "ТИПОВАЯ типовая", CollapsedSystems = new() { 1, 2 },
            CachedKpGroups = accepted.KpGroups, CachedKpMembership = accepted.KpMembership, CachedAmounts = accepted.AmountSnapshot };
        var folded = EstimateView.BuildSummaryProjection(fold, default);
        var expectedFold = EstimateView.BuildSummaryProjection(fold with { CachedKpGroups = null, CachedKpMembership = null }, default);
        if (accepted.KpMembership is null || !ReferenceEquals(accepted.KpMembership, folded.KpMembership) ||
            !ReferenceEquals(accepted.KpGroups, folded.KpGroups) || !ReferenceEquals(accepted.AmountSnapshot, folded.AmountSnapshot) ||
            !SummaryRowSequence.Same(folded.Rows, expectedFold.Rows) || folded.Shown != expectedFold.Shown ||
            folded.FoldedVisible != expectedFold.FoldedVisible || folded.MSell != expectedFold.MSell || folded.MCost != expectedFold.MCost)
            throw new Exception("Equivalent warm search/fold changed membership, financial basis, or hidden row counts.");

        var unfold = fold with { CollapsedSystems = new(), CachedKpGroups = folded.KpGroups,
            CachedKpMembership = folded.KpMembership };
        var reopened = EstimateView.BuildSummaryProjection(unfold, default);
        var expectedOpen = EstimateView.BuildSummaryProjection(unfold with { CachedKpGroups = null, CachedKpMembership = null }, default);
        if (!SummaryRowSequence.Same(reopened.Rows, expectedOpen.Rows) || reopened.Filtered != expectedOpen.Filtered ||
            reopened.WCost != expectedOpen.WCost || reopened.WSell != expectedOpen.WSell ||
            !ReferenceEquals(reopened.KpGroups![1], folded.KpGroups![1]) ||
            ReferenceEquals(reopened.KpGroups[2], folded.KpGroups[2]) || folded.KpGroups[2].TemplateCount != 1 ||
            reopened.KpGroups[2].TemplateCount != expectedOpen.KpGroups![2].TemplateCount ||
            !reopened.KpGroups[2].Amounts.Equals(folded.KpGroups[2].Amounts))
            throw new Exception("Opening an initially folded exact group did not reuse native members and canonical group sums.");

        foreach (var changed in new[] {
            unfold with { Search = "иная" },
            unfold with { SystemIds = new() { 1 } },
            unfold with { MissingOnly = true, MissingMask = CostMissingPrice.MaterialCost },
            unfold with { MarkKinds = new() { "nowcost" } },
            unfold with { Data = data with { Rows = rows }, CachedAmounts = null },
            unfold with { SearchIndex = new CostSummarySearchIndex(rows, labels) },
            unfold with { Labels = new Dictionary<long, string>(labels) },
        })
        {
            var next = EstimateView.BuildSummaryProjection(changed, default);
            var expected = EstimateView.BuildSummaryProjection(changed with { CachedKpGroups = null, CachedKpMembership = null }, default);
            if (ReferenceEquals(next.KpMembership, reopened.KpMembership) || ReferenceEquals(next.KpMembership, folded.KpMembership) ||
                !SummaryRowSequence.Same(next.Rows, expected.Rows) || next.Shown != expected.Shown ||
                next.MCost != expected.MCost || next.MSell != expected.MSell || next.WCost != expected.WCost || next.WSell != expected.WSell)
                throw new Exception("Foreign owner/index/labels or changed predicate reused stale Summary membership.");
        }

        // An active filter matching EVERY row is unfiltered for extra articles and totals.
        var all = EstimateView.BuildSummaryProjection(input with { Mode = "same", Search = "позиция" }, default);
        if (all.Filtered || all.Shown != rows.Length || !all.Rows.Any(r => r.IsExtraRow) ||
            all.MCost != data.Amounts.MaterialCost || all.MSell != data.Amounts.MaterialSell)
            throw new Exception("All-matching text filter dropped the complete financial basis.");
    }
    internal static void CheckedRetailSort(Action<CostSummaryData, EstimateView.SummaryProjection>? warmMenu = null)
    {
        static CostSummaryRow Position(int i, int system) => new(i, system, "Позиция " + i, "шт", 2m, i % 2 == 0 ? "" : "Снаб",
            0m, 0m, 0m, 0m, false, false, false, false, 1m, i % 7, 0m, 2m, false, 1m, false, false);
        var members = Enumerable.Range(1, 3300).Select(i => Position(i, i <= 1050 ? 1 : i <= 2100 ? 2 : 3)).ToList();
        var systems = new SummaryRetailMenuChecks.Observed<(long Id, string Label, bool IsSub)>(
            [(8, "Пусто", false), (9, "Без системы", false), (2, "Дочерний", true), (3, "Другой", false), (1, "Родитель", false)]);
        var raw = new CostSummaryData(systems, members, [("Доставка", 4m, 7m, "trans")], [], 0m) { SystemParents = new Dictionary<long, long> { [2] = 1 } };
        var data = SqlServerCostSummary.FinalizePrivateSummaryRows(members, default, openingBounds: true)!.Attach(raw);
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        var detached = data with { Rows = data.Rows }; // same rows != owner of native ranges
        var index = new CostSummarySearchIndex(detached.Rows, labels);
        var subtree = SummarySystemSelection.Expand([1], data.SystemParents);
        var input = new EstimateView.SummaryProjectionInput(data, null, labels, null, "", "kp", "sell", false,
            CostMissingPrice.None, new(), new() { 1 }, new());
        foreach (var chosen in new HashSet<long>[] { [], [1], [1, 99, 9], [1, 2, 3, 8], [99, 9] })
        {
            // No search index: the selected members and shown count must come from the
            // exact native system ranges, without enumerating the normal Filter/ToLookup route.
            var selection = SummarySystemSelection.Expand(SummarySystemSelection.ReconcilePicker(data, chosen), data.SystemParents);
            var route = input with { SystemIds = selection, CheckedOpeningPicker = true };
            var budget = EstimateRowViewIndex.OpeningViewportRowBudget(20 * 27, chrome: 0);
            EstimateView.SummaryRow[]? first = null;
            var actual = EstimateView.BuildSummaryProjection(route, default,
                rows => { if (first is not null) throw new Exception("Duplicate retail prefix."); first = rows; }, budget);
            var expected = EstimateView.BuildSummaryProjection(route with { Data = detached, SearchIndex = index }, default,
                _ => throw new Exception("A copied financial snapshot must not publish the sorted prefix."), budget);
            var exactPrefix = first is { Length: 24 } &&
                first.SequenceEqual(actual.Rows.Take(budget), ReferenceEqualityComparer.Instance);
            if (!exactPrefix || !SummaryRowSequence.Same(actual.Rows, expected.Rows) || actual.Amounts != expected.Amounts ||
                actual.MCost != expected.MCost || actual.MSell != expected.MSell || actual.WCost != expected.WCost ||
                actual.WSell != expected.WSell || actual.Filtered != expected.Filtered || actual.Shown != expected.Shown ||
                actual.FoldedVisible != expected.FoldedVisible || actual.Shown != (selection?.SetEquals(subtree!) == true ? 2100 : 3300) ||
                actual.Rows.Any(r => r.IsExtraRow) == actual.Filtered)
                throw new Exception("Exact range retail sorting changed totals, group targets, stripes, selection or extras.");
            // Independent native row sum for a partial selection; collapsed
            // groups stay included, while extra articles belong only to a full view.
            var selected = data.Rows.Where(r=>selection is null || selection.Contains(r.SystemId)).ToArray();
            var canonical = data.Amounts;
            var expectedMoney = actual.Filtered
                ? (selected.Sum(r=>r.MCost),selected.Sum(r=>r.MSell),selected.Sum(r=>r.WCost),selected.Sum(r=>r.WSell))
                : (canonical.MaterialCost,canonical.MaterialSell,canonical.WorkCost,canonical.WorkSell);
            if ((actual.MCost,actual.MSell,actual.WCost,actual.WSell)!=expectedMoney)
                throw new Exception("Filtered/collapsed Summary no longer matches independent complete membership totals.");
            // Equal-price ties preserve source order, even when system header order differs from source storage.
            var firstSystem = data.Rows.Where(r => r.SystemId == 2).OrderByDescending(r => r.MSell + r.WSell).Select(r => r.Id);
            if (!actual.Rows[0].MemberIds.SequenceEqual(firstSystem) || !actual.Rows[0].IsSystemHeader)
                throw new Exception("The first retail header is provisional or its targets are reordered.");
            if (chosen.Count == 0) warmMenu?.Invoke(data, expected);
        }

        // These views used to wait for every row VM, even after their
        // complete native grouping/order was known. The offered frame must
        // now contain the same actual row objects in the authoritative order.
        var ordinary=input with {Sort="kp",CollapsedSystems=new()};
        var cached=EstimateView.BuildSummaryProjection(ordinary,default);
        foreach(var route in new[]{input with {Sort="name"},input with {Sort="cost"},
            input with {Sort="margin"},input with {Sort="pct"},input with {Mode="sup",Sort="name",CollapsedSuppliers=new(){"Снаб"}},
            input with {Mode="sup",Sort="sell"},input with {Mode="same",Sort="name"},input with {Mode="same",Sort="margin"},
            ordinary with {CachedKpGroups=cached.KpGroups}})
        {
            EstimateView.SummaryRow[]? first=null;
            const int budget=24;
            var actual=EstimateView.BuildSummaryProjection(route,default,rows=>
            {
                if(first is not null) throw new Exception("Duplicate alternate-view prefix.");
                first=rows;
            },budget);
            var expected=EstimateView.BuildSummaryProjection(route with {Data=detached,SearchIndex=index,CachedKpGroups=null},default);
            if(first is not {Length:budget} || !first.SequenceEqual(actual.Rows.Take(budget),ReferenceEqualityComparer.Instance) ||
                !SummaryRowSequence.Same(actual.Rows,expected.Rows) || actual.Amounts!=expected.Amounts ||
                actual.MCost!=expected.MCost || actual.MSell!=expected.MSell || actual.WCost!=expected.WCost || actual.WSell!=expected.WSell ||
                actual.Filtered!=expected.Filtered || actual.Shown!=expected.Shown)
                throw new Exception($"Alternate Summary opening changed final order, money, folded groups or row ownership: {route.Mode}/{route.Sort}.");
            var canonical=data.Amounts;
            if(actual.Filtered || actual.MCost!=canonical.MaterialCost || actual.MSell!=canonical.MaterialSell ||
                actual.WCost!=canonical.WorkCost || actual.WSell!=canonical.WorkSell || !actual.Rows.Any(r=>r.IsExtraRow))
                throw new Exception("Unfiltered alternate projection did not use authoritative amount snapshot and extras.");
        }
        using(var stopGrouped=new System.Threading.CancellationTokenSource())
        {
            try
            {
                EstimateView.BuildSummaryProjection(input with {Mode="same",Sort="name"},stopGrouped.Token,
                    _=>stopGrouped.Cancel(),24);
                throw new Exception("The merged first frame must precede formatting of the full view.");
            }
            catch(OperationCanceledException) when(stopGrouped.IsCancellationRequested) { }
        }

        // A wide active filter can now publish the actual sorted matches.
        // Every header must already describe ALL its matching members; no
        // unfiltered/provisional rows, and the same instances become final.
        foreach (var filter in new[] { input with { Search = "Позиция 21", SearchIndex = index },
            input with { MissingOnly = true, MissingMask = CostMissingPrice.MaterialPrice, SearchIndex = index },
            input with { Search = "Позиция 2", MissingOnly = true, MissingMask = CostMissingPrice.MaterialPrice, SearchIndex = index },
            input with { Search = "Позиция", SearchIndex = index } })
        foreach (var mode in new[] { "kp", "sup", "same" })
        foreach (var chosen in new HashSet<long>[] { [], [2, 3, 99, 9], [99, 9] })
        {
            var selected = SummarySystemSelection.Expand(SummarySystemSelection.ReconcilePicker(data, chosen), data.SystemParents);
            var route = filter with { Mode = mode, SystemIds = selected, CheckedOpeningPicker = true };
            EstimateView.SummaryRow[]? first = null;
            const int budget = 24;
            var result = EstimateView.BuildSummaryProjection(route, default,
                rows => { if (first is not null) throw new Exception("Duplicate filtered prefix."); first = rows; }, budget);
            var baseline = EstimateView.BuildSummaryProjection(route with { Data = detached }, default,
                _ => throw new Exception("A detached filter published a prefix."), budget);
            if (first is not { Length: budget } ||
                !first.SequenceEqual(result.Rows.Take(budget), ReferenceEqualityComparer.Instance) ||
                !SummaryRowSequence.Same(result.Rows, baseline.Rows) || result.Shown != baseline.Shown ||
                result.Filtered != baseline.Filtered || result.Amounts != baseline.Amounts ||
                result.MCost != baseline.MCost || result.MSell != baseline.MSell ||
                result.WCost != baseline.WCost || result.WSell != baseline.WSell)
                throw new Exception("Filtered opening changed exact matches, amounts or row ownership.");
        }
        // Different label inputs and a detached index cannot authorize early
        // publication, even if they happen to have identical current matches.
        var textRoute = input with { Search = "Позиция 21", SearchIndex = index };
        foreach (var stale in new[] {
            textRoute with { Labels = new Dictionary<long, string>(labels) { [3] = "Новая" } },
            textRoute with { SearchIndex = new CostSummarySearchIndex(data.Rows.ToArray(), labels) },
            textRoute with { SystemIds = subtree } })
            EstimateView.BuildSummaryProjection(stale, default,
                _ => throw new Exception("Unproved label/owner/picker filter published a prefix."), 24);
        using (var stopFiltered = new CancellationTokenSource())
        {
            try
            {
                EstimateView.BuildSummaryProjection(textRoute with { Mode = "same" }, stopFiltered.Token,
                    _ => stopFiltered.Cancel(), 24);
                throw new Exception("Filtered first frame must precede formatting of the full view.");
            }
            catch (OperationCanceledException) when (stopFiltered.IsCancellationRequested) { }
        }
        using var cts = new CancellationTokenSource();
        try { EstimateView.BuildSummaryProjection(input, cts.Token, _ => cts.Cancel(), 24); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
        throw new Exception("A cancelled retail opening completed.");
    }

}
