using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryRowSequenceChecks
{
    internal static void CheckPendingOrder()
    {
        SummaryPinnedOwnerChecks.Run();
        var a = new Row { PositionId = 1, MemberIds = [1], CostUnitRaw = "7.125" };
        var b = new Row { PositionId = 2, MemberIds = [2] };
        var group = new Row { Kind = "system", SystemId = 4, MemberIds = [1, 2] };
        var total = new Row { Kind = "total", Name = "ИТОГО" };
        Row[] original = [group, a, b, total];
        Row[] sorted = [group with { MemberIds = [2, 1] }, b with { }, a with { CostUnitRaw = "999" }, total with { }];
        var preview = SummaryRowSequence.PreviewOrder(original, sorted, out var same);
        Require(same && preview is not null && ReferenceEquals(preview[0], group) && ReferenceEquals(preview[1], b) &&
            ReferenceEquals(preview[2], a) && ReferenceEquals(preview[3], total) && a.CostUnitRaw == "7.125" &&
            group.MemberIds.SequenceEqual(new long[] {1, 2}), "A pending sort must preserve owners, raw amount and group order.");
        var entered = new Row { PositionId = 3, MemberIds = [3] };
        var newGroup = group with { MemberIds = [2, 3] };
        preview = SummaryRowSequence.PreviewOrder(original, [newGroup, b, entered, total], out same);
        Require(!same && preview is not null && ReferenceEquals(preview[0], newGroup) && ReferenceEquals(preview[1], b) &&
            ReferenceEquals(preview[2], entered) && !preview.Contains(a), "Changed filter/group is a read-only shape.");
        Require(SummaryRowSequence.PreviewOrder(original, [group, b, b, total], out _) is null &&
            SummaryRowSequence.PreviewOrder([group, a, a, total], sorted, out _) is null,
            "Ambiguous owners must not enter a provisional layout.");
    }

    internal static void Run()
    {
        CheckPendingOrder();
        var original = Enumerable.Range(1, 25000).Select(i => new Row
        {
            PositionId = i, MemberIds = new long[] { i }, Name = "Позиция",
            QtyText = "1", CostUnitRaw = "15", TotalCostText = "15,00", IsOdd = i % 2 == 0
        }).ToArray();
        var rebuilt = original.Select(r => r with { MemberIds = r.MemberIds.ToArray() }).ToArray();
        Require(SummaryRowSequence.Same(original, rebuilt), "Identical presentation must be reusable.");
        var unchanged = rebuilt[100];
        foreach (var changed in new[]
        {
            unchanged with { MemberIds = new long[] { 777 } },
            unchanged with { TotalCostText = "20,00" },
            unchanged with { CostUnitRaw = "15,001" },
            unchanged with { CostMark = true },
            unchanged with { IsOdd = !unchanged.IsOdd },
            unchanged with { CostUnitTip = "Новая подсказка" },
            unchanged with { CollapseMark = "▸" }
        })
        {
            rebuilt[100] = changed;
            Require(!SummaryRowSequence.Same(original, rebuilt), "A changed field or write target must replace rows.");
        }
        rebuilt[100] = unchanged;
        (rebuilt[0], rebuilt[1]) = (rebuilt[1], rebuilt[0]);
        Require(!SummaryRowSequence.Same(original, rebuilt), "Changed order must replace rows.");
        Require(!SummaryRowSequence.Same(original, rebuilt.Take(100).ToArray()), "Changed count must replace rows.");
        var group = new Row { Kind = "system", SystemId = 1, MemberIds = new long[] { 1, 2 } };
        Require(!SummaryRowSequence.Same(new[] { group }, new[] { group with { MemberIds = new long[] { 2, 1 } } }),
            "Member order must not silently change.");

        var reorderedGroup = group with { MemberIds = new long[] { 2, 1 } };
        var groupedLive = new System.Collections.ObjectModel.ObservableCollection<Row>(new[] { group });
        if (SummaryRowSequence.Patch(groupedLive, new[] { reorderedGroup }, allowStructure: false) ||
            !ReferenceEquals(groupedLive[0], group) || !group.MemberIds.SequenceEqual(reorderedGroup.MemberIds))
            throw new Exception("Stable group identity must still publish the actual member order.");

        // CollectionChanged is synchronous: a callback can end this owner visit.
        // The first mutation is observable, but no stale Move/Insert/Remove may follow it.
        foreach (var target in new[]
        {
            new[] { original[1], original[2], original[0] },
            new[] { original[3], original[4], original[0] },
            new[] { original[0] }
        })
        {
            var callbackRows = new System.Collections.ObjectModel.ObservableCollection<Row>(original.Take(3));
            var patch = SummaryRowSequence.PreparePatch(callbackRows, target);
            var events = 0;
            object itemsSource = callbackRows;
            callbackRows.CollectionChanged += (_, _) =>
            {
                ++events;
                itemsSource = new System.Collections.ObjectModel.ObservableCollection<Row>();
            };
            Require(!patch.ApplyStructure(callbackRows, () => ReferenceEquals(itemsSource, callbackRows)) && events == 1,
                "A synchronous owner loss must stop before the next structural mutation.");
        }

        var wanted = new HashSet<string> { "pos:1", "pos:2" };
        var targets = SummaryRowSequence.RestoreCandidates(original, wanted, "pos:25000");
        Require(targets.Count == 3 && ReferenceEquals(targets["pos:25000"], original[^1]), "Selection/anchor targets lost.");
        var ambiguous = original.Append(original[0]).Append(original[0]);
        targets = SummaryRowSequence.RestoreCandidates(ambiguous, wanted, "pos:25000");
        Require(targets.Count == 2 && !targets.ContainsKey("pos:1"), "Ambiguous target must not restore.");
        Require(SummaryRowSequence.RestoreCandidates(ThrowOnEnumeration(), new HashSet<string>()).Count == 0,
            "No restore keys must skip enumeration.");
        // Regression: a structural patch keeps the original row objects, even
        // though the rebuilt projection has different instances with the same keys.
        var live = new System.Collections.ObjectModel.ObservableCollection<Row>(original.Take(3));
        var replacement = new[] { original[1] with { Name = "Обновлено" }, original[0] with { Name = "Позиция" } };
        var plan = SummaryRowSequence.PreparePatch(live, replacement);
        Require(plan.Structural && live[1].Name == "Позиция", "Preparing a patch must not mutate presentation.");
        plan.ApplyPresentation();
        Require(live.Count == 3 && ReferenceEquals(live[0], original[0]) && live[1].Name == "Обновлено",
            "Presentation must not change live row order or membership.");
        plan.ApplyStructure(live);
        Require(live.Count == 2 && ReferenceEquals(live[0], original[1]), "One plan must update row order.");
        var liveTargets = SummaryRowSequence.RestoreCandidates(live, wanted, "pos:3");
        Require(liveTargets.Count == 2 && ReferenceEquals(liveTargets["pos:2"], live[0]) &&
            ReferenceEquals(liveTargets["pos:1"], live[1]) &&
            !ReferenceEquals(liveTargets["pos:2"], replacement[0]),
            "Selection targets must be the live row instances, not the rebuilt projection.");
        var duplicate = original[2] with { MemberIds = original[2].MemberIds.ToArray() };
        var duplicateLive = new System.Collections.ObjectModel.ObservableCollection<Row>(
            new[] { original[2], duplicate, duplicate with { Name = "Third" } });
        var fresh = original[2] with { Name = "Fresh" };
        Require(SummaryRowSequence.Patch(duplicateLive, new[] { fresh }),
            "Ambiguous old identity must be replaced.");
        Require(ReferenceEquals(duplicateLive[0], fresh), "A third duplicate must not revive an old key.");
        var uniqueLive = new System.Collections.ObjectModel.ObservableCollection<Row>(new[] { original[2] });
        var duplicateNext = new[] { fresh, fresh with { Name = "Duplicate" } };
        Require(SummaryRowSequence.Patch(uniqueLive, duplicateNext) &&
            ReferenceEquals(uniqueLive[0], duplicateNext[0]) && ReferenceEquals(uniqueLive[1], duplicateNext[1]),
            "Ambiguous next identities must not share a live row.");
        CheckPresentationNotifications();
        CheckStableOrderPatch();
        SummaryWideProjectionChecks.Run();
        CheckKpGroupProjection();
        Console.WriteLine("Summary row equivalence, exact restore candidates and KP group reuse OK.");
    }

    private static void CheckPresentationNotifications()
    {
        var row = new Row { PositionId = 1, MemberIds = [1, 2], MatLegacyMargin = 5m };
        var ids = row.MemberIds;
        var notifications = new List<string?>();
        row.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        row.ApplyPresentation(row with { MemberIds = [1, 2] });
        Require(notifications.Count == 0 && ReferenceEquals(ids, row.MemberIds),
            "Equal presentation must not notify or replace member IDs.");
        row.ApplyPresentation(row with { MemberIds = [2, 1], MatLegacyMargin = -2m });
        Require(notifications.Contains(nameof(Row.MemberIds)) &&
            notifications.Contains(nameof(Row.MatLegacyMarginNeg)) &&
            row.MemberIds.SequenceEqual(new long[] { 2, 1 }),
            "Changed write-target order and derived margin must notify.");
        Require(notifications.Distinct().Count() == notifications.Count,
            "Each changed property must notify exactly once.");
    }

    private static void CheckStableOrderPatch()
    {
        var current = Enumerable.Range(1, 2500).Select(i => new Row
        {
            PositionId = i, MemberIds = new long[] { i }, Name = "Позиция", CostUnitRaw = "10"
        }).ToArray();
        var live = new System.Collections.ObjectModel.ObservableCollection<Row>(current);
        var next = current.Select(r => r with { MemberIds = r.MemberIds.ToArray() }).ToArray();
        next[2499] = next[2499] with { CostUnitRaw = "12", TotalCostText = "24" };
        var collectionChanges = 0;
        live.CollectionChanged += (_, _) => collectionChanges++;
        Require(!SummaryRowSequence.Patch(live, next, allowStructure: false),
            "Single edit must not change row structure.");
        Require(collectionChanges == 0 && SummaryRowSequence.Same(live, next) &&
            Enumerable.Range(0, current.Length).All(i => ReferenceEquals(current[i], live[i])),
            "Stable order must preserve every live row and exact presentation.");

        // Even a duplicate at the end must invalidate the stable-order proof;
        // ambiguous rows must not reuse live instances on the fallback.
        var duplicate = current[0] with { Name = "Duplicate" };
        live.Add(duplicate);
        var ambiguous = live.Select(r => r with { MemberIds = r.MemberIds.ToArray() }).ToArray();
        ambiguous[0] = ambiguous[0] with { Name = "First changed" };
        ambiguous[^1] = ambiguous[^1] with { Name = "Last changed" };
        Require(SummaryRowSequence.Patch(live, ambiguous, allowStructure: false) &&
            live[0].Name == "Позиция" && live[^1].Name == "Duplicate",
            "A late duplicate must not cause partial mutation of ambiguous rows.");
        Require(SummaryRowSequence.Patch(live, ambiguous) &&
            ReferenceEquals(live[0], ambiguous[0]) && ReferenceEquals(live[^1], ambiguous[^1]),
            "Duplicate fallback must replace both ambiguous identities.");
    }

    private static void CheckKpGroupProjection()
    {
        CostSummaryRow Make(long id, long system, string name, decimal cost, decimal sell) =>
            new(id, system, name, "шт", 1m, "Поставщик",
                cost, sell, 0m, 0m, false, false, true, true,
                cost, sell, null, null, false, cost, false, false);
        var data = new CostSummaryData(
            new (long Id, string Label, bool IsSub)[] { (1, "П1", false), (2, "П2", false) },
            new[] { Make(1, 1, "А", 1.01m, 2.03m), Make(2, 1, "Б", 3.04m, 5.06m),
                Make(4, 1, "Г", 0.19m, 0.31m), Make(3, 2, "В", 7.07m, 8.09m) },
            new[] { (Name: "Транспорт", Cost: 2m, Sell: 3m, Kind: "trans") },
            Array.Empty<string>(), 0m);
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        EstimateView.SummaryProjectionInput Input(CostSummaryData snapshot) => new(snapshot,
            new CostSummarySearchIndex(snapshot.Rows, labels), labels, null, "", "kp", "kp",
            false, CostMissingPrice.None, new(), new(), new());
        EstimateView.SummaryProjection Build(EstimateView.SummaryProjectionInput input) =>
            EstimateView.BuildSummaryProjection(input, System.Threading.CancellationToken.None);
        void Equal(EstimateView.SummaryProjection actual, EstimateView.SummaryProjection expected)
        {
            Require(SummaryRowSequence.Same(actual.Rows, expected.Rows) &&
                actual.MCost == expected.MCost && actual.MSell == expected.MSell &&
                actual.WCost == expected.WCost && actual.WSell == expected.WSell &&
                actual.Shown == expected.Shown && actual.Filtered == expected.Filtered &&
                Equals(actual.Amounts, expected.Amounts), "Cached projection differs from full summary.");
        }
        var original = Build(Input(data));
        var large = Input(data with { Rows = Enumerable.Range(1, 2500)
            .Select(i => Make(i, i <= 3 ? 1 : 2, $"Позиция {i}", i, i + 1)).ToArray() });
        var prefixes = new List<EstimateView.SummaryFirstPaintRow[]>();
        foreach (var (count, viewport) in new[] { (2500, 28), (30, 14), (512, 46), (14, 14), (13, 14) })
        {
            var boundary = Input(data with { Rows = large.Data.Rows.Take(count).ToArray() });
            prefixes.Clear();
            var projected = EstimateView.BuildSummaryProjection(boundary, default, prefixes.Add, viewport);
            Equal(projected, Build(boundary));
            Require(prefixes.Count == (count > viewport ? 1 : 0), $"Unexpected first-paint eligibility at {count} rows for a {viewport}-row viewport.");
            if (prefixes.Count == 1)
                Require(prefixes[0].Length == viewport && prefixes[0].SequenceEqual(projected.Rows.Take(viewport).Select(r =>
                    new EstimateView.SummaryFirstPaintRow(r.Name, r.QtyText, r.Unit, r.IsSystemHeader))),
                    "The first viewport must still match the exact first rows of the complete projection.");
        }
        prefixes.Clear();
        _ = EstimateView.BuildSummaryProjection(large with { Sort = "name" }, default, prefixes.Add, 28);
        _ = EstimateView.BuildSummaryProjection(large with { Search = "1" }, default, prefixes.Add, 28);
        Require(prefixes.Count == 0, "An alternate sort or active search must not publish the preliminary view.");
        using (var afterFirstRows = new System.Threading.CancellationTokenSource())
        {
            try
            {
                _ = EstimateView.BuildSummaryProjection(large, afterFirstRows.Token, _ => afterFirstRows.Cancel(), 28);
                throw new Exception("First paint must precede completion of the full projection.");
            }
            catch (OperationCanceledException) when (afterFirstRows.IsCancellationRequested) { }
        }
        // A passive opening of a >10,000-row section must not wait for search/missing
        // indices or full financial formatting. Compare names/quantities/headers across
        // an empty section, the end of one group and the first rows of a large group.
        var rawOpening = Enumerable.Range(1, 10043).Select(i => Make(i, i <= 3 ? 1 : 2,
            $"Позиция {i}", i, i + 1) with { Qty = i / 3m }).ToList();
        var cold = data with { Rows = rawOpening, Systems = [(8, "Пустой", false), .. data.Systems],
            SystemParents = new Dictionary<long, long> { [2] = 1 } };
        cold = SqlServerCostSummary.FinalizePrivateSummaryRows(rawOpening, default, openingBounds: true)!.Attach(cold);
        var coldLabels = SummarySystemSelection.Labels(cold.Systems.Select(s => (s.Id, s.Label)), cold.SystemParents);
        var fullCold = Build(Input(cold) with { Labels = coldLabels });
        var visible = 16;
        var budget = EstimateRowViewIndex.OpeningViewportRowBudget(visible * 27 + 38, chrome: 38);
        var coldPrefix = EstimateView.OwnedSummaryFirstRows(cold, coldLabels, budget, default);
        Require(coldPrefix is not null && coldPrefix.Length == visible + 4 &&
            coldPrefix.SequenceEqual(fullCold.Rows.Take(budget).Select(r =>
                new EstimateView.SummaryFirstPaintRow(r.Name, r.QtyText, r.Unit, r.IsSystemHeader))),
            "Owned Snapshot prefix must match full section/position presentation, including its margin.");
        Require(fullCold.Rows.Where(r => r.IsSystemHeader).SelectMany(r => r.MemberIds)
            .SequenceEqual(rawOpening.Select(r => r.Id)), "Opening changed group ownership or order.");
        Require(EstimateView.OwnedSummaryFirstRows(cold with { }, coldLabels, budget, default) is null,
            "An equal replacement must not inherit another snapshot's passive viewport.");
        using (var stopBeforeIndices = new System.Threading.CancellationTokenSource())
        {
            try
            {
                EstimateView.RefreshSummaryIndices(cold, null, stopBeforeIndices.Token, openingLabels =>
                {
                    Require(coldPrefix!.SequenceEqual(EstimateView.OwnedSummaryFirstRows(cold, openingLabels,
                        budget, stopBeforeIndices.Token)!), "Prefix is not available before the full search index.");
                    stopBeforeIndices.Cancel();
                });
                throw new Exception("Abandoned first paint must not complete the full projection.");
            }
            catch (OperationCanceledException) when (stopBeforeIndices.IsCancellationRequested) { }
        }
        var indices = EstimateView.RefreshSummaryIndices(data, null, default);
        Require(ReferenceEquals(indices, EstimateView.RefreshSummaryIndices(data, indices, default)),
            "Same immutable snapshot must reuse all indices.");
        var edited = SqlServerCostSummary.PreviewCell(data, new long[] { 1 }, "m_uprice", "6");
        var refreshed = EstimateView.RefreshSummaryIndices(edited, indices, default);
        var fullIndices = EstimateView.RefreshSummaryIndices(edited, null, default);
        foreach (var query in new[] { "", "А", "Б", "Поставщик" })
        {
            Require(refreshed.Search.Filter(query, null, false, CostMissingPrice.None)
                .SequenceEqual(fullIndices.Search.Filter(query, null, false, CostMissingPrice.None)),
                "Rebased index differs from full search.");
        }
        Require(refreshed.Missing.Count(CostMissingPrice.MaterialCost) == fullIndices.Missing.Count(CostMissingPrice.MaterialCost) &&
            ReferenceEquals(indices.Search.Filter("", null, false, CostMissingPrice.None).First(), data.Rows[0]),
            "Refreshing must preserve old worker snapshot and missing counts.");
        using (var cancellation = new System.Threading.CancellationTokenSource())
        {
            cancellation.Cancel();
            try
            {
                _ = EstimateView.RefreshSummaryIndices(edited, indices, cancellation.Token);
                throw new Exception("Cancelled index refresh completed.");
            }
            catch (OperationCanceledException) { }
        }
        // Explicit all-system selection uses the filter path; empty/whitespace
        // search without system/missing filters must publish the same rows.
        var all = Input(data) with { SystemIds = new() { 1, 2 } };
        Equal(original, Build(all));
        Equal(Build(Input(data) with { Search = " \t " }), Build(all));
        var none = Build(Input(data) with { SystemIds = new() });
        Require(none.Filtered && none.Shown == 0, "Empty system set must still filter.");
        var noFlags = Build(Input(data) with { MissingOnly = true });
        Require(noFlags.Filtered && noFlags.Shown == 0, "Empty missing mask must still filter.");
        // The ordinary name-sorted path is the old group builder; fixture order
        // is already alphabetical in each system.
        Equal(original, Build(Input(data) with { Sort = "name" }));
        var next = SqlServerCostSummary.PreviewCell(data, new long[] { 1 }, "m_uprice", "6");
        var cached = Build(Input(next) with { CachedKpGroups = original.KpGroups });
        var fresh = Build(Input(next));
        Equal(cached, fresh);
        Equal(cached, Build(Input(next) with { Sort = "name" }));
        Require(cached.KpGroups is not null && original.KpGroups is not null &&
            !ReferenceEquals(cached.KpGroups[1], original.KpGroups[1]) &&
            ReferenceEquals(cached.KpGroups[2], original.KpGroups[2]), "Only changed group should rebuild.");
        Require(cached.KpGroups![1].SharedPositionTemplateCount(original.KpGroups![1]) == 2,
            "Two unchanged positions in the changed system must retain detached formatting.");
        var changedMarks = Build(Input(next) with { MarkKinds = new() { "nowcost" }, CachedKpGroups = cached.KpGroups });
        Require(changedMarks.KpGroups![1].SharedPositionTemplateCount(cached.KpGroups[1]) == 0,
            "Changed mark choices must invalidate position templates.");
        Equal(changedMarks, Build(Input(next) with { MarkKinds = new() { "nowcost" } }));
        // Live rows are mutable; cache templates, including their member IDs,
        // must never be exposed to a DataGrid or a subsequent projection.
        var live = cached.Rows.Single(r => r.PositionId == 3);
        live.Name = "changed live";
        live.MemberIds[0] = 999;
        Equal(Build(Input(next) with { CachedKpGroups = cached.KpGroups }), fresh);

        var filtered = Input(next) with { Search = "Б", CachedKpGroups = cached.KpGroups };
        var narrow = Build(filtered);
        Equal(narrow, Build(filtered with { CachedKpGroups = null }));
        Require(narrow.KpGroups![1].SharedPositionTemplateCount(cached.KpGroups[1]) == 1,
            "The remaining position moved to the first display slot; retain its exact detached template.");
        var wide = Build(Input(next) with { CachedKpGroups = narrow.KpGroups });
        Equal(wide, fresh);
        Require(wide.KpGroups![1].SharedPositionTemplateCount(narrow.KpGroups[1]) == 1,
            "Clearing a filter reuses the known position even after earlier hidden positions return.");
        var peerEdit = SqlServerCostSummary.PreviewCell(next, new long[] { 2 }, "m_uprice", "8");
        var peerFiltered = Input(peerEdit) with { Search = "Б", CachedKpGroups = wide.KpGroups };
        var peerChanged = Build(peerFiltered);
        Equal(peerChanged, Build(peerFiltered with { CachedKpGroups = null }));
        Require(peerChanged.KpGroups![1].SharedPositionTemplateCount(wide.KpGroups[1]) == 0,
            "Same ID with another native value cannot inherit its old formatted price.");
        // Collapse of an earlier group changes stripe parity in later groups.
        var collapse = Input(next) with { CollapsedSystems = new() { 1 }, CachedKpGroups = cached.KpGroups };
        var collapsed = Build(collapse);
        Equal(collapsed, Build(collapse with { CachedKpGroups = null }));
        Require(ReferenceEquals(collapsed.KpGroups![2], cached.KpGroups![2]) &&
            collapsed.Rows.Single(r => r.PositionId == 3).IsOdd != fresh.Rows.Single(r => r.PositionId == 3).IsOdd,
            "An unchanged later group must be reused with its updated stripe parity.");
        Require(ReferenceEquals(collapsed.KpGroups[1], cached.KpGroups[1]),
            "Folding an already formatted system must not rebuild its native rows, totals or text.");
        var reopened = Build(Input(next) with { CachedKpGroups = collapsed.KpGroups });
        Equal(reopened, fresh);
        Require(ReferenceEquals(reopened.KpGroups![1], collapsed.KpGroups[1]),
            "Reopening an unchanged folded system must retain the exact cached templates.");
        var coldFold = Build(collapse with { CachedKpGroups = null });
        Require(coldFold.KpGroups![1].TemplateCount == 1,
            "An initially folded system must not eagerly format hidden children.");
        Equal(Build(Input(next) with { CachedKpGroups = coldFold.KpGroups }), fresh);
        var narrowedFold = Build(collapse with { Search = "Б", CachedKpGroups = collapsed.KpGroups });
        Equal(narrowedFold, Build(collapse with { Search = "Б", CachedKpGroups = null }));
        Require(!ReferenceEquals(narrowedFold.KpGroups![1], collapsed.KpGroups[1]),
            "A filtered subset must never reuse the broader group's header or money.");
        foreach (var refresh in new[] { data, next with { Rows = next.Rows.Select(r => r with { }).ToArray() } })
        {
            // Previous price, or same IDs/values fetched in a different owner/snapshot.
            var changed = Build(Input(refresh) with { CachedKpGroups = collapsed.KpGroups });
            Equal(changed, Build(Input(refresh)));
            Require(!ReferenceEquals(changed.KpGroups![1], collapsed.KpGroups[1]),
                "Reopening after a refresh must not resurrect stale money or foreign member templates.");
        }
        try
        {
            _ = EstimateView.BuildSummaryProjection(collapse, new System.Threading.CancellationToken(true));
            throw new Exception("Abandoned fold produced rows.");
        }
        catch (OperationCanceledException) { }
        var marked = Input(next) with { MarkKinds = new() { "nowcost" }, CachedKpGroups = cached.KpGroups };
        Equal(Build(marked), Build(marked with { CachedKpGroups = null }));
        var shortened = next with { Rows = next.Rows.Take(3).ToArray() };
        Equal(Build(Input(shortened) with { CachedKpGroups = cached.KpGroups }), Build(Input(shortened)));
        var appended = next with { Rows = next.Rows.Append(Make(5, 2, "Д", 2m, 4m)).ToArray() };
        Equal(Build(Input(appended) with { CachedKpGroups = cached.KpGroups }), Build(Input(appended)));
        var reordered = next with { Rows = new[] { next.Rows[1], next.Rows[0], next.Rows[2], next.Rows[3] } };
        Equal(Build(Input(reordered) with { CachedKpGroups = cached.KpGroups }), Build(Input(reordered)));
        // Display grouping must not become an alternative financial ledger.
        // Fractional common expenses and the canonical position breakdown
        // remain unchanged across sorting, grouping, collapse and filters.
        var fractional = data with
        {
            Rows = data.Rows.Append(Make(5, 2, "Д", 0.006m, 0.015m)).ToArray(),
            Extra = data.Extra.Concat(new[] { (Name: "Прочее", Cost: 0.004m, Sell: 0m, Kind: "other") }).ToArray()
        };
        var canonical = fractional.Amounts;
        foreach (var mode in new[] { "kp", "same", "sup" })
        {
            var view = Build(Input(fractional) with { Mode = mode, Sort = "cost", CollapsedSystems = new() { 1 } });
            var total = view.Rows.Single(r => r.Kind == "total");
            Require(view.MCost == canonical.MaterialCost && view.MSell == canonical.MaterialSell &&
                view.WCost == canonical.WorkCost && view.WSell == canonical.WorkSell &&
                total.TotalCostText == GmcSmeta.Core.Money.Format(canonical.TotalCost) &&
                total.TotalSellText == GmcSmeta.Core.Money.Format(canonical.PositionSell),
                "Unfiltered grouped summary differs from canonical financial totals.");
        }
        var filteredMoney = Build(Input(fractional) with { SystemIds = new() { 1 } });
        Require(filteredMoney.Filtered && filteredMoney.MCost == fractional.Rows.Where(r => r.SystemId == 1).Sum(r => r.MCost),
            "Canonical document total must not replace the filtered subtotal.");
    }

    private static IEnumerable<Row> ThrowOnEnumeration()
    {
        foreach (var _ in new[] { 0 })
            throw new Exception("Unneeded restore scan.");
        yield break;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
