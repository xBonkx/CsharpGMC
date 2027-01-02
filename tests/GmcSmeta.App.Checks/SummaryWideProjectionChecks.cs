using GmcSmeta.App.Checks;
using GmcSmeta.App;
using GmcSmeta.Core;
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
    internal sealed record StagedSummaryCase(string Id, string Name, EstimateView.SummaryProjectionInput Input,
        EstimateView.SummaryProjection Expected, IReadOnlyList<CostSummaryRow> NativeMatches,
        long[]? RequestedSystems = null, long[]? ReconciledSystems = null);

    // Both acceptance modes use the same staged native-shaped source; the
    // filtered fixture additionally has genuine different missing operands
    // and a label-only match. The detached comparator cannot lend ownership.
    private static CostSummaryData StagedSummaryData(bool filtered, bool picker = false, bool populatedWithoutSystem = false)
    {
        var members = Enumerable.Range(1, populatedWithoutSystem ? 3360 : 3300).Select(i =>
        {
            int system = i > 3300 ? 9 : (i - 1) / 1100 + 1, position = (i - 1) % 1100 + 1;
            var name = (filtered ? position % 3 == 0 ? "Прочая " : "Искомая " : "Позиция ") + position;
            var unit = system == 3 && i % 5 == 0 ? "м" : "шт";
            var supplier = ((i + 2 * system) % 3) switch { 0 => "Снаб", 1 => "Альфа", _ => "" };
            decimal? cost = filtered && i % 5 == 0 ? null : 2m + i % 17;
            decimal sell = filtered && i % 3 == 0 ? 0m : 7m + i % 13;
            decimal? wcost = filtered && i % 11 == 0 ? null : 1m + i % 4;
            decimal? wsell = filtered && i % 7 == 0 ? null : 3m + i % 7;
            return new CostSummaryRow(i, system, name, unit, 1 + i % 7, supplier,
                0m, 0m, 0m, 0m, false, false, false, false,
                cost, sell, wcost, wsell, false, cost, false, false);
        }).ToList();
        (long Id, string Label, bool IsSub)[] systems = [(2, "Дочерний", true), (3, filtered ? "Искомая ветвь" : "Другой", false), (1, "Родитель", false)];
        IReadOnlyList<(long Id, string Label, bool IsSub)> systemRows = picker
            ? new SummaryRetailMenuChecks.Observed<(long, string, bool)>([(8, "Пусто", false), (9, "Без системы", false), .. systems])
            : systems;
        var raw = new CostSummaryData(systemRows, members, [("Доставка", 123m, 257m, "trans")], [], 777m)
            { SystemParents = new Dictionary<long, long> { [2] = 1 } };
        var data = SqlServerCostSummary.FinalizePrivateSummaryRows(members, default, openingBounds: true)!.Attach(raw);
        var detached = data with { Rows = data.Rows };
        if (data.Rows is not SqlServerCostSummary.OpeningRows native || !native.IsOwner(data) || native.IsOwner(detached) ||
            data.Systems.Any(s => native.For(s.Id).Count != data.Rows.Count(r => r.SystemId == s.Id)))
            throw new Exception("Staged Summary native range owner not exercised.");
        return data;
    }

    internal static IEnumerable<StagedSummaryCase> A1258Cases()
    {
        var data = StagedSummaryData(filtered: false);
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        var detached = data with { Rows = data.Rows };
        var index = new CostSummarySearchIndex(detached.Rows, labels);
        var plain = new EstimateView.SummaryProjectionInput(data, null, labels, null, "", "kp", "kp", false,
            CostMissingPrice.None, new(), new(), new());
        var cached = EstimateView.BuildSummaryProjection(plain, default);
        var collapsed = plain with { CollapsedSystems = new() { 1 } };
        foreach (var (name, route) in new (string, EstimateView.SummaryProjectionInput)[]
        {
            ("kp-name-folded", collapsed with { Sort = "name" }),
            ("kp-cost", plain with { Sort = "cost" }),
            ("kp-margin", plain with { Sort = "margin" }),
            ("kp-percent", plain with { Sort = "pct" }),
            ("sup-name-folded", plain with { Mode = "sup", Sort = "name", CollapsedSuppliers = new() { "Снаб" } }),
            ("sup-retail", plain with { Mode = "sup", Sort = "sell" }),
            ("same-name", plain with { Mode = "same", Sort = "name" }),
            ("same-margin", plain with { Mode = "same", Sort = "margin" }),
            ("kp-cached", plain with { CachedKpGroups = cached.KpGroups, CachedKpMembership = cached.KpMembership }),
            ("kp-cached-folded", collapsed with { CachedKpGroups = cached.KpGroups, CachedKpMembership = cached.KpMembership }),
            ("sup-retail-stale-source", plain with { Mode = "sup", Sort = "sell" })
        })
        {
            var expected = EstimateView.BuildSummaryProjection(route with
            { Data = detached, SearchIndex = index, CachedKpGroups = null, CachedKpMembership = null }, default);
            yield return new("A1258", name, route, expected, data.Rows);
        }
    }

    internal static IEnumerable<StagedSummaryCase> A1262Cases()
    {
        var data = StagedSummaryData(filtered: true);
        var detached = data with { Rows = data.Rows };
        // The real cold preparer builds its search index + missing histogram
        // together from the exact native owner and the captured labels.
        var indices = EstimateView.RefreshSummaryIndices(data, null, default);
        var labels = indices.Labels;
        if (!ReferenceEquals(indices.Data, data) || !indices.Search.OwnsOpening(data, labels, default) ||
            indices.Search.OwnsOpening(detached, labels, default) ||
            !labels[3].Contains("Искомая", StringComparison.OrdinalIgnoreCase) ||
            labels[1].Contains("Искомая", StringComparison.OrdinalIgnoreCase) ||
            labels[2].Contains("Искомая", StringComparison.OrdinalIgnoreCase))
            throw new Exception("A1262 cold native/label index not exercised.");
        // Independent expected flags from the finalized row's literal native
        // operands, not the production index or its FlagsOf implementation.
        static CostMissingPrice Flags(CostSummaryRow r) =>
            (r.UPrice == 0m ? CostMissingPrice.MaterialPrice : CostMissingPrice.None) |
            (r.UCost is null && r.Qty * r.UPrice != 0m ? CostMissingPrice.MaterialCost : CostMissingPrice.None) |
            (r.UWsell is null ? CostMissingPrice.WorkSell : CostMissingPrice.None) |
            (r.UWcost is null ? CostMissingPrice.WorkCost : CostMissingPrice.None);
        if (!data.Rows.All(r => CostMissingPriceIndex.FlagsOf(r) == Flags(r)))
            throw new Exception("A1262 finalized missing flags differ from the literal native operands.");
        static bool TextMatch(CostSummaryRow row) => row.Name.StartsWith("Искомая ", StringComparison.Ordinal) || row.SystemId == 3;
        var plain = new EstimateView.SummaryProjectionInput(data, indices.Search, labels, null, "", "kp", "name", false,
            CostMissingPrice.None, new(), new(), new(), CheckedOpeningPicker: true, OpeningSource: indices);
        foreach (var (name, query, mask) in new (string, string, CostMissingPrice)[]
        {
            ("text", "  ИСКОМАЯ  ", CostMissingPrice.None),
            ("missing", "", CostMissingPrice.MaterialPrice | CostMissingPrice.WorkCost),
            ("combined", "Искомая", CostMissingPrice.MaterialCost | CostMissingPrice.WorkSell)
        })
        {
            bool missing = mask != CostMissingPrice.None;
            var matches = data.Rows.Where(r => (query.Length == 0 || TextMatch(r)) && (!missing || (Flags(r) & mask) != 0)).ToArray();
            if (matches.Length <= 200 || matches.Length >= data.Rows.Count ||
                !indices.Search.Filter(query, null, missing, mask, default, data).SequenceEqual(matches, ReferenceEqualityComparer.Instance) ||
                missing && indices.Missing.CountAny(mask) != data.Rows.Count(r => (Flags(r) & mask) != 0) ||
                query.Length > 0 && !matches.Any(r => r.SystemId == 3 && r.Name.StartsWith("Прочая ", StringComparison.Ordinal)))
                throw new Exception($"A1262 {name}: independent raw filter/index/label witness missing.");
            foreach (var mode in new[] { "kp", "sup", "same" })
            {
                var route = plain with { Mode = mode, Search = query, MissingOnly = missing, MissingMask = mask,
                    Sort = mode == "sup" ? "cost" : mode == "same" ? "margin" : "name",
                    CollapsedSystems = mode == "kp" ? new() { 1 } : new(),
                    CollapsedSuppliers = mode == "sup" ? new() { "Снаб" } : new() };
                var expected = EstimateView.BuildSummaryProjection(route with { Data = detached, OpeningSource = null }, default);
                // A stale label, separately copied index or detached owner
                // must never borrow a certified native opening prefix.
                foreach (var stale in new[]
                {
                    route with { Labels = new Dictionary<long, string>(labels) { [3] = "Чужая метка" } },
                    route with { SearchIndex = new CostSummarySearchIndex(data.Rows.ToArray(), labels) },
                    route with { Data = detached },
                })
                    EstimateView.BuildSummaryProjection(stale, default,
                        _ => throw new Exception($"A1262 {name}/{mode}: stale labels/index/native owner offered a prefix."), 24);
                var scenario = new StagedSummaryCase("A1262", name + "-" + mode, route, expected, matches);
                yield return scenario;
                if (name == "combined" && mode == "sup")
                    yield return scenario with { Name = scenario.Name + "-stale-source" };
            }
        }
    }

    internal static CostSummaryData A1268Data(bool populatedWithoutSystem = false) =>
        StagedSummaryData(filtered: true, picker: true, populatedWithoutSystem: populatedWithoutSystem);

    // Expected system IDs below are independent literals, not derived from
    // ReconcilePicker/Expand. The mounted runner supplies the RAW selection
    // to the real PrepareSummaryProjection using the captured UI options.
    internal static IEnumerable<StagedSummaryCase> A1268Cases(CostSummaryData data)
    {
        var indices = EstimateView.RefreshSummaryIndices(data, null, default);
        var plain = new EstimateView.SummaryProjectionInput(data, indices.Search, indices.Labels, null, "", "kp", "sell", false,
            CostMissingPrice.None, new(), new(), new(), CheckedOpeningPicker: true, OpeningSource: indices);
        var detached = data with { Rows = data.Rows };
        foreach (var (name, requested, reconciled, expanded, mode, sort, search) in
            new (string, long[], long[], long[]?, string, string, string)[]
        {
            ("parent-retail", [1], [1], [1,2], "kp", "sell", ""),
            ("child-name", [2], [2], [2], "kp", "name", ""),
            ("mixed-stale-retail", [1,9,99], [1], [1,2], "kp", "sell", ""),
            ("all-stale-retail", [9,99], [], null, "kp", "sell", ""),
            ("multiple-supplier", [2,3,9,99], [2,3], [2,3], "sup", "cost", ""),
            ("parent-same", [1,9], [1], [1,2], "same", "margin", ""),
            ("parent-search", [1,99], [1], [1,2], "kp", "name", "Искомая"),
            ("multiple-search-supplier", [2,3,99], [2,3], [2,3], "sup", "name", "Искомая"),
            ("parent-search-same", [1,9], [1], [1,2], "same", "margin", "Искомая"),
        })
        {
            var route = plain with { Mode = mode, Sort = sort, Search = search, SystemIds = expanded?.ToHashSet() };
            var members = data.Rows.Where(r => (expanded is null || expanded.Contains(r.SystemId)) &&
                (search.Length == 0 || r.SystemId == 3 || r.Name.StartsWith("Искомая ", StringComparison.Ordinal))).ToArray();
            if (members.Length <= 200 || (expanded is null ? members.Length != data.Rows.Count : members.Length >= data.Rows.Count) ||
                !indices.Search.OwnsOpening(data, indices.Labels, default) ||
                !indices.Search.Filter(search, route.SystemIds, false, CostMissingPrice.None, default, data)
                    .SequenceEqual(members, ReferenceEqualityComparer.Instance))
                throw new Exception($"A1268 {name}: independent native membership/index not exercised.");
            var expected = EstimateView.BuildSummaryProjection(route with { Data = detached, OpeningSource = null }, default);
            var scenario = new StagedSummaryCase("A1268", name, route, expected, members, requested, reconciled);
            yield return scenario;
            if (name == "multiple-search-supplier")
                yield return scenario with { Name = name + "-stale-source" };
        }
    }


    internal static IEnumerable<StagedSummaryCase> A1432Cases()
    {
        // Use the same literal financial rows but a deliberately interleaved,
        // non-native snapshot. Neither equal IDs nor the old native object can
        // supply contiguous ranges for this publication.
        var native = StagedSummaryData(filtered: true);
        var rows = native.Rows.OrderBy(r => (r.Id - 1) % 1100).ThenBy(r => r.SystemId).ToArray();
        var data = native with { Rows = rows };
        var indices = EstimateView.RefreshSummaryIndices(data, null, default);
        if (rows.Length != 3300 || rows.Take(9).Select(r => r.SystemId).Distinct().Count() != 3 ||
            rows[0].SystemId != rows[3].SystemId || rows[0].SystemId == rows[1].SystemId ||
            data.Rows is SqlServerCostSummary.OpeningRows ||
            !ReferenceEquals(indices.Data, data) || indices.Search.OwnsOpening(data, indices.Labels, default))
            throw new Exception("A1432 fixture must have exact non-native indices and no contiguous opening ranges.");
        var plain = new EstimateView.SummaryProjectionInput(data, indices.Search, indices.Labels, null, "", "kp", "name", false,
            CostMissingPrice.None, new(), new(), new(), CheckedOpeningPicker: true, OpeningSource: indices);
        foreach (var (name, requested, expanded, mode, sort, search) in
            new (string, long[], long[]?, string, string, string)[]
        {
            ("kp-name-selected", [1], [1,2], "kp", "name", ""),
            ("kp-retail-all", [], null, "kp", "sell", ""),
            ("supplier-cost-label", [2,3], [2,3], "sup", "cost", "Искомая"),
            ("same-margin-label", [1,3], [1,2,3], "same", "margin", "Искомая"),
        })
        {
            var route = plain with { Mode = mode, Sort = sort, Search = search, SystemIds = expanded?.ToHashSet() };
            // These are literal expected memberships, independent of the
            // search/label index and picker expansion implementation.
            var matches = rows.Where(r => (expanded is null || expanded.Contains(r.SystemId)) &&
                (search.Length == 0 || r.SystemId == 3 || r.Name.StartsWith("Искомая ", StringComparison.Ordinal))).ToArray();
            if (matches.Length <= 200 || search.Length > 0 &&
                !matches.Any(r => r.SystemId == 3 && r.Name.StartsWith("Прочая ", StringComparison.Ordinal)) ||
                !indices.Search.Filter(search, route.SystemIds, false, CostMissingPrice.None, default, data)
                    .SequenceEqual(matches, ReferenceEqualityComparer.Instance))
                throw new Exception($"A1432 {name}: exact non-native text/label/system membership missing.");
            var expected = EstimateView.BuildSummaryProjection(route with { OpeningSource = null }, default);
            var scenario = new StagedSummaryCase("A1432", name, route, expected, matches, requested, requested);
            yield return scenario;
            if (name == "supplier-cost-label")
            {
                yield return scenario with { Name = name + "-stale-source" };
                yield return scenario with { Name = name + "-stale-cursor" };
            }
        }
    }

    internal static void CheckStagedRowMoney(StagedSummaryCase scenario, IEnumerable<EstimateView.SummaryRow> rows)
    {
        var data = scenario.Input.Data;
        var native = scenario.NativeMatches.ToDictionary(r => r.Id);
        bool filtered = scenario.NativeMatches.Count != data.Rows.Count;
        static string SumText(decimal value) => Math.Abs(value) >= 0.005m ? Money.Format(value) : "";
        foreach (var row in rows)
        {
            void Need(bool condition, string problem) { if (!condition) throw new Exception($"{scenario.Id} {scenario.Name}/{row.Kind}/{row.Name}: {problem}"); }
            if (row.IsExtraRow)
            {
                Need(!filtered, "filtered frame included a document extra");
                var extra = data.Extra.Single(e => e.Name == row.Name);
                Need(row.TotalCostText == SumText(extra.Cost) && row.TotalSellText == SumText(extra.Sell), "extra amount changed");
                continue;
            }
            Need(row.IsTotalRow || (row.IsPositionRow || row.IsSystemHeader) && row.MemberIds.Length > 0, "missing native money membership");
            var members = row.IsTotalRow ? scenario.NativeMatches : row.MemberIds.Select(id => native[id]).ToArray();
            var mc = members.Sum(r => r.MCost); var ms = members.Sum(r => r.MSell);
            var wc = members.Sum(r => r.WCost); var ws = members.Sum(r => r.WSell);
            var oc = row.IsTotalRow && !filtered ? data.Extra.Sum(e => e.Cost) : 0m;
            var os = row.IsTotalRow && !filtered ? data.Extra.Sum(e => e.Sell) : 0m;
            Need(row.MCostText == SumText(mc) && row.MSellText == SumText(ms) &&
                row.WCostText == SumText(wc) && row.WSellText == SumText(ws) &&
                row.TotalCostText == SumText(mc + wc + oc) && row.TotalSellText == SumText(ms + ws + os) &&
                row.MatLegacyMargin == ms - mc && row.WorkLegacyMargin == ws - wc, "native member money/margin changed");
        }
    }

    internal static void CheckStagedResult(StagedSummaryCase scenario, EstimateView.SummaryProjection actual)
    {
        var input = scenario.Input;
        var data = input.Data;
        var expected = scenario.Expected;
        var matched = scenario.NativeMatches;
        bool filtered = matched.Count != data.Rows.Count;
        void Need(bool condition, string problem) { if (!condition) throw new Exception($"{scenario.Id} {scenario.Name}: {problem}"); }
        var full = (MC: data.Rows.Sum(r => r.MCost), MS: data.Rows.Sum(r => r.MSell),
            WC: data.Rows.Sum(r => r.WCost), WS: data.Rows.Sum(r => r.WSell));
        var sums = (MC: matched.Sum(r => r.MCost), MS: matched.Sum(r => r.MSell),
            WC: matched.Sum(r => r.WCost), WS: matched.Sum(r => r.WSell));
        var money = new CostSummaryAmounts(full.MC, full.MS, full.WC, full.WS,
            data.Extra.Sum(e => e.Cost), data.Extra.Sum(e => e.Sell), full.MS, data.SmrContract);
        Need(sums.MC > 0 && sums.MS > 0 && sums.WC > 0 && sums.WS > 0, "nonzero matched native money not exercised");
        Need(ReferenceEquals(actual.AmountSnapshot.Data, data) && actual.Amounts == money &&
            (actual.MCost, actual.MSell, actual.WCost, actual.WSell) == (sums.MC, sums.MS, sums.WC, sums.WS) &&
            actual.Filtered == filtered && actual.Shown == matched.Count && actual.FoldedVisible == expected.FoldedVisible &&
            SummaryRowSequence.Same(actual.Rows, expected.Rows) && actual.Rows.Count(r => r.IsExtraRow) == (filtered ? 0 : data.Extra.Count) &&
            actual.Rows[^1].IsTotalRow, "authoritative money/order/stripes/complete group membership changed");
        CheckStagedRowMoney(scenario, actual.Rows);
        var native = matched.ToDictionary(r => r.Id);
        var headers = actual.Rows.Where(r => r.IsSystemHeader).ToArray();
        var positions = actual.Rows.Where(r => r.IsPositionRow).ToArray();
        if (input.Mode == "same")
        {
            var groups = matched.GroupBy(r => (r.Name, r.Unit)).ToDictionary(g => g.Key, g => g.Select(r => r.Id).Order().ToArray());
            Need(headers.Length == 0 && positions.Length == groups.Count &&
                positions.Any(r => r.IsMerged && r.MemberIds.Select(id => native[id].SystemId).Distinct().Count() > 1 &&
                    r.MemberIds.Select(id => native[id].Supplier).Distinct().Count() > 1), "cross-system/supplier merge not exercised");
            foreach (var row in positions)
            {
                var first = native[row.MemberIds[0]];
                Need(row.MemberIds.Order().SequenceEqual(groups[(first.Name, first.Unit)]), "merged exact member set changed");
            }
            Need(positions.SelectMany(r => r.MemberIds).Order().SequenceEqual(native.Keys.Order()), "merge lost or duplicated native IDs");
        }
        else
        {
            string Key(CostSummaryRow r) => input.Mode == "sup" ? r.Supplier : r.SystemId.ToString();
            var groups = matched.GroupBy(Key).ToDictionary(g => g.Key, g => g.Select(r => r.Id).Order().ToArray());
            Need(headers.Length == groups.Count && headers.SelectMany(r => r.MemberIds).Order().SequenceEqual(native.Keys.Order()),
                "group headers lost or duplicated native IDs");
            var visible = new List<long>();
            foreach (var row in headers)
            {
                var first = native[row.MemberIds[0]];
                string key = Key(first);
                Need(row.MemberIds.Order().SequenceEqual(groups[key]), "header did not contain complete native membership");
                bool folded = input.Mode == "sup" ? input.CollapsedSuppliers.Contains(key) : input.CollapsedSystems.Contains(first.SystemId);
                if (!folded) visible.AddRange(groups[key]);
            }
            Need(positions.All(r => r.MemberIds.Length == 1) && positions.SelectMany(r => r.MemberIds).Order().SequenceEqual(visible.Order()),
                "folded/expanded visible membership changed");
        }
        if (input.CachedKpGroups is { } cached)
            Need(actual.KpGroups is { } current && current.Any(p => cached.TryGetValue(p.Key, out var previous) && ReferenceEquals(previous, p.Value)),
                "exact cached group was not reused");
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
