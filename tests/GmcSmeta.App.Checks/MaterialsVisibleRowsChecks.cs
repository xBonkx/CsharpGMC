using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

internal static class MaterialsVisibleRowsChecks
{
    internal static void Run()
    {
        var rows = new List<Row>();
        for (int system = 1; system <= 100; system++)
        {
            var header = new Row { IsSystemHeader = true, Name = "Система " + system, SystemId = system };
            rows.Add(header);
            for (int i = 0; i < 250; i++)
                rows.Add(new Row { Parent = header, Name = i % 2 == 0 ? "Труба сталь" : "Клапан", SystemId = system,
                    SystemLabel = "Система " + system, PositionId = system * 1000 + i,
                    NoCostFlag = i % 3 == 0, NoPriceFlag = i % 5 == 0 });
        }
        var supplier = new Row { IsGroup = true, IsSystemHeader = true, Name = "Поставщик: Север" };
        rows.Add(supplier);
        rows.Add(new Row { Parent = supplier, Name = "Труба медь", SystemLabel = "ПВ-1", SystemId = 999 });
        rows.Add(new Row { IsGroup = true, Name = "Пустая группа" });
        var index = new MaterialsVisibleRows(rows);
        foreach (var query in new[] { "", "труба сталь", "система 1", "труба система", "север", "пустая" })
        foreach (var missing in new[] { false, true })
        foreach (var noPrice in new[] { false, true })
        foreach (long? system in new long?[] { null, 1, 999 })
        {
            var expected = Legacy(rows, query, missing, noPrice, system);
            var actual = index.Filter(query, missing, noPrice, system);
            if (!MaterialsVisibleRows.SameReferences(expected, actual))
                throw new Exception("Materials filter changed visibility/order for " + query);
        }
        // Real 25k material hierarchy: after accepted background search, a
        // section fold keeps the identical eligibility array, and equivalent
        // words keep the identical visible list too. A changed filter must miss.
        const string warmQuery = "труба сталь";
        var warm = index.CaptureFilterWork(warmQuery, true, true, null)(default);
        var fold = new HashSet<Row> { rows[0] };
        if (!index.TryRememberFilter(warm))
            throw new Exception("Large warm search was not accepted.");
        var folded = index.CaptureFilterWork(warmQuery, true, true, null, fold)(default);
        if (!ReferenceEquals(warm.Eligible, folded.Eligible) || folded.Rows.Count >= warm.Rows.Count ||
            !folded.Rows.SequenceEqual(index.Filter(warmQuery, true, true, null, expanded: index.CaptureExpansion(warmQuery, fold))) ||
            !index.TryRememberFilter(folded, fold))
            throw new Exception("Large disclosure changes rematched the full hierarchy or altered the visible list.");
        var repeated = index.CaptureFilterWork("СТАЛЬ труба сталь", true, true, null, fold)(default);
        if (!ReferenceEquals(repeated.Rows, folded.Rows) || !ReferenceEquals(repeated.Eligible, folded.Eligible) ||
            ReferenceEquals(index.CaptureFilterWork(warmQuery, true, false, null, fold)(default).Eligible, folded.Eligible))
            throw new Exception("Large equivalent query was rebuilt or different filter reused its eligibility.");
        var original = index.Filter("", false, false, null);
        var same = index.Filter("  ", false, false, null);
        if (!MaterialsVisibleRows.SameReferences(original, same))
            throw new Exception("No-op filter changed references.");
        var replacement = original.ToList();
        replacement[1] = new Row { Name = original[1].Name };
        if (MaterialsVisibleRows.SameReferences(original, replacement))
            throw new Exception("Authoritative row replacement was skipped.");
        CheckSupplierIdentityView();
        CheckAmbiguousReuseAndPresentation();
        CheckSharedSearch();
        CheckSectionSearchDisclosure();
        CheckNested();
        CheckReuse();
        CheckSparseIndex();
        CheckPredicateRefresh();
        CheckOrderedPatch();
        MaterialsWarmRegroupChecks.Run();
        CheckSparsePredicateRefresh();
        CheckAcceptedSearchMemo();
        CheckDetachedInitialVisibility();
        GmcSmeta.App.Checks.MaterialsCollapsedOpeningChecks.Run();
        CheckTransferFamilies();
        CheckEqualSnapshotSource();
        Console.WriteLine("Materials 25,000 positions: filter parity, nested disclosure and reference checks OK.");
    }

    internal static void CheckTransferFamilies()
    {
        CostMaterialsPosition P(long id, long sys, long? parent = null, bool area = false, bool work = false) =>
            new(id,sys,parent,$"P{id}","шт",2,3,1,null,"","","",work) { IsAreaSummary = area };
        var data = new CostMaterialsData([(10,"A",false,null),(20,"B",false,null),(30,"C",false,null)],
            [P(101,10,area:true),P(102,10,101),P(201,20,work:true),P(202,20),P(301,30)],0,null,false);
        // 103 is outside the estimate: the native writer preserves it but the Materials read omits it.
        EstimateDragPlan.Position[] native = [new(101,10,null,0),new(102,10,101,1),new(103,10,null,2),
            new(201,20,null,0),new(202,20,null,1),new(301,30,null,0)];
        var plan = EstimateDragPlan.PlacePositions(native,data.Systems.Select((s,i) =>
            new EstimateDragPlan.Section(s.Id,s.ParentId,i,s.Name)).ToArray(),[101,201],30,301);
        var changes = plan.Assignments.SelectMany(p => new SqlWriteChange[] {
            new(new(SqlWriteEntity.Position,p.Id,"system_id"),SqlWriteValue.From(null),SqlWriteValue.From(p.SystemId)),
            new(new(SqlWriteEntity.Position,p.Id,"order"),SqlWriteValue.From(null),SqlWriteValue.From(p.Order)) }).ToArray();
        List<Row> Show(long? filter, params (bool,long)[] collapsed) =>
            EstimateView.BuildMaterialTransferRows(data,changes,collapsed.ToHashSet(),filter).ToList();
        void Expect(List<Row> rows, params long[] ids)
        {
            if (!rows.Select(r => r.IsSystemHeader ? -r.SystemId : r.PositionId).SequenceEqual(ids))
                throw new Exception("Transfer changed visible order, family membership or disclosure.");
        }
        var expanded = Show(null);
        Expect(expanded,-20,202,-30,301,101,102,201);
        var family = expanded.Single(r => r.PositionId == 101);
        var child = expanded.Single(r => r.PositionId == 102);
        if (!ReferenceEquals(child.Parent,family) || child.SystemId != 30 || !child.IsSub ||
            family.Source?.IsAreaSummary != true || !expanded.Single(r => r.PositionId == 201).IsWork ||
            data.Positions[0].SystemId != 10 || data.Positions[2].SystemId != 20)
            throw new Exception("Transfer lost parent, area/work type or mutated its confirmed snapshot.");
        Expect(Show(null,(false,101)),-20,202,-30,301,101,201);
        Expect(Show(null,(true,30)),-20,202,-30);
        Expect(Show(20),-20,202);
        Expect(Show(10));
    }

    internal static void CheckEqualSnapshotSource()
    {
        var source = new CostMaterialsPosition(7, 2, null, "А", "м", 1, 2, null, null, "", "", "", false);
        var fresh = source with { };
        var row = new Row { PositionId = 7, Source = source, Name = "А", Unit = "м" };
        var notifications = 0;
        row.PropertyChanged += (_, _) => notifications++;
        row.ApplyPresentation(new Row { PositionId = 7, Source = fresh, Name = "А", Unit = "м" });
        if (!ReferenceEquals(row.Source, fresh) || notifications != 0)
            throw new Exception("An equal reread must refresh source ownership without repainting the row.");
    }

    private static void CheckSupplierIdentityView()
    {
        var top = new List<CostMaterialsPosition> {
            new(7, 2, null, "А", "м", 1, 2, null, null, "Север", "", "", false),
            new(8, 2, null, "Б", "м", 1, 2, null, null, "Юг", "", "", false)
        };
        var rows = EstimateView.MaterialsBuildOrderedRows(top, new(), "sup", default);
        var selected = rows.Single(r => r.PositionId == 7);
        var header = selected.Parent!;
        if (!EstimateView.MaterialsIdentityVisualTarget("sup", selected) ||
            EstimateView.MaterialsIdentityVisualTarget("sup", header) ||
            EstimateView.MaterialsIdentityVisualTarget("sup_same", selected))
            throw new Exception("Only an explicit position in the plain supplier view owns the identity editor.");
        selected.Parent = rows.Single(r => r.IsSystemHeader && !ReferenceEquals(r, header));
        if (EstimateView.MaterialsIdentityVisualTarget("sup", selected))
            throw new Exception("A stale position must not be admitted under another supplier.");
    }

    private static void CheckAmbiguousReuseAndPresentation()
    {
        var first = new Row { PositionId = 1, Name = "old" };
        var duplicate = new Row { PositionId = 1, Name = "duplicate" };
        var parent = new Row { SystemId = 2, IsSystemHeader = true, Name = "system" };
        var freshParent = new Row { SystemId = 2, IsSystemHeader = true, Name = "system" };
        var fresh = new Row { PositionId = 1, Parent = freshParent, Name = "fresh" };
        var next = new List<Row> { freshParent, fresh };
        var reused = EstimateView.ReuseMaterialRows(new[] { parent, first, duplicate }, next);
        if (!ReferenceEquals(reused[0], parent) || !ReferenceEquals(reused[1], fresh) ||
            !ReferenceEquals(fresh.Parent, parent) || first.Name != "old")
            throw new Exception("Ambiguous material identity must use fresh row with restored parent.");

        var incomingA = new Row { PositionId = 1, Name = "A" };
        var incomingB = new Row { PositionId = 1, Name = "B" };
        var ambiguous = EstimateView.ReuseMaterialRows(new[] { first }, [incomingA, incomingB]);
        if (!ReferenceEquals(ambiguous[0], incomingA) || !ReferenceEquals(ambiguous[1], incomingB))
            throw new Exception("Duplicate incoming rows must not reuse one instance.");

        var group = new Row { IsGroup = true, MemberIds = [1, 2], Name = "group" };
        group.IsExpanded = false;
        var ids = group.MemberIds;
        var changes = new List<string?>();
        group.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        group.ApplyPresentation(new Row { IsGroup = true, MemberIds = [1, 2], Name = "group" });
        if (changes.Count != 0 || !ReferenceEquals(group.MemberIds, ids) || group.IsExpanded)
            throw new Exception("No-op presentation must keep group disclosure and member IDs.");
        group.ApplyPresentation(new Row { IsGroup = true, MemberIds = [2, 1], Name = "renamed" });
        if (!changes.Contains(nameof(Row.MemberIds)) || !changes.Contains(nameof(Row.NameTooltip)) ||
            changes.Distinct().Count() != changes.Count || group.IsExpanded)
            throw new Exception("Changed presentation must notify derived properties without changing disclosure.");
    }

    private static void CheckSharedSearch()
    {
        var header = new Row { IsSystemHeader = true, Name = "П1", SystemId = 1 };
        var row = new Row { Parent = header, Name = "Клапан ДУ", SystemLabel = "П1",
            Supplier = "Север", SystemId = 1, PositionId = 1 };
        var rows = new[] { header, row };
        var index = new MaterialsVisibleRows(rows);
        var query = "сЕвЕр\tКЛАПАН\nп1";
        if (!index.FilterCurrent(query, false, false, null).SequenceEqual(rows) ||
            index.Filter(query, false, false, 2).Count != 0)
            throw new Exception("Shared material search must match all fields and preserve filters.");
        row.ApplyPresentation(new Row { Parent = header, Name = "Клапан ДУ", SystemLabel = "П1",
            Supplier = "Юг", SystemId = 1, PositionId = 1 });
        var next = index.RefreshPatchedRows(rows, [row]);
        if (next.FilterCurrent(query, false, false, null).Count != 0 ||
            !next.FilterCurrent("юг клапан", false, false, null).SequenceEqual(rows) ||
            !index.Filter(query, false, false, null).SequenceEqual(rows))
            throw new Exception("Supplier update must invalidate only the new search index.");
    }

    private static void CheckDetachedInitialVisibility()
    {
        var header = new Row { IsSystemHeader = true, SystemId = 1, Name = "П1" };
        var group = new Row { Parent = header, IsGroup = true, SystemId = 1, Name = "Труба", IsExpanded = false };
        var rows = new List<Row> { header, group };
        rows.AddRange(Enumerable.Range(1, 2501).Select(i => new Row
        {
            Parent = group, PositionId = i, SystemId = 1, Name = "Клапан", NoCostFlag = i % 2 == 0
        }));
        var prepared = System.Threading.Tasks.Task.Run(() => MaterialsVisibleRows.PrepareDetached(
            rows, "клапан", true, false, 1, default)).GetAwaiter().GetResult();
        var initial = prepared.FilterCurrent("клапан", true, false, 1);
        if (!initial.SequenceEqual(new[] { header, group }) || !header.HasChildren || !group.HasChildren ||
            !ReferenceEquals(initial, prepared.FilterCurrent("клапан", true, false, 1)))
            throw new Exception("Detached initial index must preserve hierarchy and memo.");
        if (!ReferenceEquals(initial, prepared.FilterCurrent("КЛАПАН\tклапан", true, false, 1)))
            throw new Exception("Equivalent terms must reuse the material memo.");
        // UI options can change before publication: never reuse a mismatched memo.
        if (prepared.FilterCurrent("нет совпадений", true, false, 1).Count != 0)
            throw new Exception("Detached initial filter was reused for changed options.");
        group.IsExpanded = true;
        var expanded = prepared.FilterCurrent("клапан клапан", true, false, 1);
        if (expanded.Count != 1252 || !MaterialsVisibleRows.SameReferences(expanded,
            prepared.Filter("клапан", true, false, 1)))
            throw new Exception("Detached index failed current disclosure parity.");
        using var cancellation = new System.Threading.CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            _ = MaterialsVisibleRows.PrepareDetached(rows, "", false, false, null, cancellation.Token);
            throw new Exception("Cancelled initial index was not stopped.");
        }
        catch (OperationCanceledException) { }
    }

    private static void CheckAcceptedSearchMemo()
    {
        var header = new Row { IsSystemHeader = true, SystemId = 1, Name = "П1" };
        var empty = new Row { IsSystemHeader = true, SystemId = 2, Name = "П2" };
        var group = new Row { Parent = header, IsGroup = true, Name = "Труба", IsExpanded = false, SystemId = 1 };
        var child = new Row { Parent = group, PositionId = 1, Name = "Клапан", SystemId = 1, NoCostFlag = true };
        var emptyGroup = new Row { IsGroup = true, Name = "Пустая группа" };
        var rows = new List<Row> { header, group, child, empty, emptyGroup };
        var index = new MaterialsVisibleRows(rows);
        var work = index.CaptureFilterWork("клапан", true, false, 1);
        var result = Task.Run(() => work(default)).GetAwaiter().GetResult();
        if (!index.TryRememberFilter(result) ||
            !ReferenceEquals(result.Rows, index.FilterCurrent("клапан", true, false, 1)))
            throw new Exception("Accepted background search must seed the Dispatcher cache.");
        child.ApplyPresentation(new Row { Parent = group, PositionId = 1, Name = "Клапан",
            SystemId = 1, NoCostFlag = true, Price = 100m });
        var refreshed = index.RefreshPatchedRows(rows, [child]);
        if (!ReferenceEquals(result.Rows, refreshed.FilterCurrent("клапан", true, false, 1)))
            throw new Exception("Unrelated price change must reuse accepted search.");
        var equivalent = refreshed.CaptureFilterWork("КЛАПАН клапан", true, false, 1)(default);
        if (!ReferenceEquals(equivalent.Rows, result.Rows) || !ReferenceEquals(equivalent.Eligible, result.Eligible))
            throw new Exception("Equivalent warm search unnecessarily matched and rendered the entire hierarchy again.");
        group.IsExpanded = true;
        var expanded = refreshed.CaptureFilterWork("клапан", true, false, 1)(default);
        if (refreshed.TryRememberFilter(result) || !refreshed.TryRememberFilter(expanded) ||
            !ReferenceEquals(expanded.Eligible, result.Eligible) ||
            !ReferenceEquals(expanded.Rows, refreshed.FilterCurrent("клапан", true, false, 1)) ||
            expanded.Rows.Count != 3)
            throw new Exception("Changed disclosure must rerender only, never rematch the query or publish the old fold.");
        // Same live references and disclosure do not establish another index's
        // predicates. A real search-field mutation must invalidate eligibility.
        child.ApplyPresentation(new Row { Parent = group, PositionId = 1, Name = "Вентиль",
            SystemId = 1, NoCostFlag = true, Price = 100m });
        var changed = refreshed.RefreshPatchedRows(rows, [child]);
        var changedMatch = changed.CaptureFilterWork("клапан", true, false, 1)(default);
        if (changed.TryRememberFilter(expanded) || ReferenceEquals(changedMatch.Eligible, expanded.Eligible) ||
            changedMatch.Rows.Count != 0 || !changed.TryRememberFilter(changedMatch))
            throw new Exception("A stale background filter must not seed an updated predicate image.");
        if (!refreshed.Filter("", false, false, null).SequenceEqual(new[] { header, group, child, emptyGroup }))
            throw new Exception("Unfiltered eligibility must hide empty system headers, not merged groups.");
        group.IsExpanded = false;
        if (!refreshed.Filter("   ", false, false, null).SequenceEqual(new[] { header, group, emptyGroup }) ||
            !refreshed.Filter("", false, false, null, export: true).SequenceEqual(new[] { header, group, emptyGroup }))
            throw new Exception("Cached unfiltered eligibility must preserve disclosure and export semantics.");
    }

    private static void CheckSparsePredicateRefresh()
    {
        var header = new Row { IsSystemHeader = true, SystemId = 1, Name = "П1" };
        var rows = new List<Row> { header };
        rows.AddRange(Enumerable.Range(1, 25_000).Select(i =>
            new Row { Parent = header, SystemId = 1, PositionId = i, Name = "Труба" }));
        var index = new MaterialsVisibleRows(rows);
        var original = index.FilterCurrent("", false, false, null);
        var row = rows[24_999];
        row.ApplyPresentation(new Row { Parent = header, SystemId = 1, PositionId = row.PositionId,
            Name = "Труба", Price = 100m });
        if (!ReferenceEquals(index, index.RefreshPatchedRows(rows, [row])))
            throw new Exception("Price-only patch must keep the immutable predicate index.");
        var oldExpansion = index.CaptureExpansion();
        row.ApplyPresentation(new Row { Parent = header, SystemId = 1, PositionId = row.PositionId,
            Name = "Клапан", NoCostFlag = true });
        var fresh = index.RefreshPatchedRows(rows, [row]);
        if (ReferenceEquals(index, fresh) ||
            !ReferenceEquals(original, fresh.FilterCurrent("", false, false, null)) ||
            fresh.Filter("клапан", true, false, null).Count != 2 ||
            index.Filter("клапан", true, false, null, expanded: oldExpansion).Count != 0)
            throw new Exception("Sparse predicate refresh must keep old worker and unfiltered list independent.");
        var full = new MaterialsVisibleRows(rows);
        foreach (var query in new[] { "", "труба", "клапан" })
        foreach (var missing in new[] { true, false })
            if (!MaterialsVisibleRows.SameReferences(fresh.Filter(query, missing, false, null),
                full.Filter(query, missing, false, null)))
                throw new Exception("Sparse predicate refresh differs from full filter.");
        var replacement = rows.ToList();
        replacement[1] = new Row { Parent = header, SystemId = 1, PositionId = 1, Name = "Новая" };
        var replaced = fresh.RefreshPatchedRows(replacement, []);
        if (replaced.Filter("новая", false, false, null).Count != 2)
            throw new Exception("A different hierarchy must fall back to complete validation.");
        var rebound = fresh.ReuseOrBuild(rows.ToList());
        if (!MaterialsVisibleRows.SameReferences(rebound.Filter("", false, false, null), original))
            throw new Exception("Full rebind of the same rows must retain order.");
    }

    private static void CheckOrderedPatch()
    {
        var positions = Enumerable.Range(1, 2500).Select(i =>
            new CostMaterialsPosition(i, 1, null, "Позиция " + (i % 125), "шт",
                2m, 100m, 10m, null, "Поставщик " + (i % 25), "", "", false)).ToList();
        var data = new CostMaterialsData([(1L, "П1", false, (long?)null)], positions, 0m, null, false);
        var labels = new Dictionary<long, string> { [1] = "П1" };
        var changed = positions.ToList();
        changed[0] = changed[0] with { Plan = 21m, CostNote = "Новая" };
        var next = data with { Positions = changed };
        foreach (var mode in new[] { "kp", "same", "sup", "sup_same" })
        {
            var live = EstimateView.MaterialsBuildOrderedRows(positions, labels, mode, default);
            var visible = new MaterialsVisibleRows(live);
            var plan = MaterialsKpPatchPlan.TryCreate(data, next, orderedMode: mode)!;
            var patches = EstimateView.PrepareMaterialsOrderedPatch(plan, new MaterialsKpRowIndex(live),
                changed.ToDictionary(p => p.Id), labels);
            var expectedCount = mode == "sup_same" ? 3 : mode == "kp" ? 1 : 2;
            if (patches is null || patches.Count != expectedCount)
                throw new Exception("Only affected rows/groups should be prepared: " + mode);
            foreach (var (row, update) in patches) row.ApplyPresentation(update);
            var expected = EstimateView.MaterialsBuildOrderedRows(changed, labels, mode, default);
            _ = new MaterialsVisibleRows(expected);
            if (live.Count != expected.Count) throw new Exception("Patch changed structure.");
            for (var i = 0; i < live.Count; i++)
            {
                foreach (var property in typeof(Row).GetProperties())
                {
                    var a = property.GetValue(live[i]);
                    var b = property.GetValue(expected[i]);
                    if (a is long[] ids && b is long[] other ? !ids.SequenceEqual(other) : !Equals(a, b))
                        throw new Exception("Ordered patch differs from full build: " + mode + "/" + property.Name);
                }
            }
            if (!ReferenceEquals(visible.FilterCurrent("", false, false, null),
                visible.RefreshPatchedRows(live, patches.Select(p => p.Row)).FilterCurrent("", false, false, null)))
                throw new Exception("Stable ordered patch changed visible membership.");
        }
    }

    private static void CheckSectionSearchDisclosure()
    {
        var section = new Row { IsSystemHeader = true, Name = "П1", SystemId = 1, IsExpanded = false };
        var area = new Row { Parent = section, Name = "Воздуховоды", SystemId = 1, IsExpanded = false };
        var child = new Row { Parent = area, Name = "Воздуховоды", SystemId = 1, IsSub = true };
        var index = new MaterialsVisibleRows(new[] { section, area, child });
        var disclosure = new GridSearchSectionDisclosure<Row>();
        const string query = "воздуховоды";
        disclosure.UpdateQuery(query);
        var old = index.CaptureFilterWork(query, false, false, null, disclosure.SearchCollapsed)(default);
        if (!index.TryRememberFilter(old, disclosure.SearchCollapsed))
            throw new Exception("Opening filter did not seed the same hierarchy.");
        var found = index.FilterCurrent(query, false, false, null, disclosure.SearchCollapsed);
        index.UpdateDisplayedExpansion(query, disclosure.SearchCollapsed);
        if (!found.SequenceEqual(new[] { section, area }) || !section.IsDisplayedExpanded ||
            section.IsExpanded || area.IsDisplayedExpanded)
            throw new Exception("Search must reveal sections, not nested components or stored folds.");
        disclosure.TryToggleSearch(section);
        if (index.TryRememberFilter(old, disclosure.SearchCollapsed) ||
            !index.FilterCurrent(query, false, false, null, disclosure.SearchCollapsed).SequenceEqual(new[] { section }) ||
            !ReferenceEquals(old.Eligible, index.CaptureFilterWork(query, false, false, null, disclosure.SearchCollapsed)(default).Eligible))
            throw new Exception("Manual search fold must reject the old worker result.");
        index.UpdateDisplayedExpansion(query, disclosure.SearchCollapsed);
        if (section.IsDisplayedExpanded) throw new Exception("Search fold chevron must reflect visible rows.");
        disclosure.UpdateQuery("");
        index.UpdateDisplayedExpansion("", disclosure.SearchCollapsed);
        if (section.IsDisplayedExpanded || !index.FilterCurrent("", false, false, null).SequenceEqual(new[] { section }))
            throw new Exception("Clearing search must restore the normal fold.");
    }

    private static void CheckNested()
    {
        var supplier = new Row { IsSystemHeader = true, IsGroup = true, Name = "Север" };
        var group = new Row { Parent = supplier, IsGroup = true, Name = "Труба", IsExpanded = false, SystemId = 1, MemberIds = [11, 12] };
        var first = new Row { Parent = group, Name = "Труба", SystemId = 1, PositionId = 11 };
        var second = new Row { Parent = group, Name = "Труба", SystemId = 2, PositionId = 12, NoCostFlag = true };
        var section = new Row { IsSystemHeader = true, SystemId = 3 };
        var area = new Row { Parent = section, Name = "м²", SystemId = 3, IsExpanded = false };
        var child = new Row { Parent = area, Name = "Комплект", IsSub = true, SystemId = 3 };
        var rows = new[] { supplier, group, first, second, section, area, child };
        var index = new MaterialsVisibleRows(rows);
        void Equal(IReadOnlyList<Row> actual, params Row[] expected)
        {
            if (!actual.SequenceEqual(expected)) throw new Exception("Nested material projection changed order or membership.");
        }
        Equal(index.Filter("", false, false, null), supplier, group, section, area);
        var collapsed = index.CaptureExpansion();
        var cachedCollapsed = index.FilterCurrent("", false, false, null);
        group.IsExpanded = true;
        if (ReferenceEquals(cachedCollapsed, index.FilterCurrent("", false, false, null)))
            throw new Exception("Nested parent disclosure must invalidate cached membership.");
        group.IsExpanded = false;
        Equal(index.Filter("", true, false, 2), supplier, group);
        index.SetNestedExpanded(true);
        Equal(index.Filter("", true, false, 2), supplier, group, second);
        // Filtering a group's children never changes the aggregate's write scope.
        // Explicit child selection still edits only that child.
        var groupSelection = new MaterialsSelectionRow(false, true, false, false, group.SystemId, 0, group.MemberIds);
        var childSelection = new MaterialsSelectionRow(false, false, false, false, second.SystemId, second.PositionId, []);
        if (!MaterialsEditPolicy.ClearIds("purchase_price", [groupSelection]).SequenceEqual(new long[] { 11, 12 }) ||
            !MaterialsEditPolicy.ClearIds("purchase_price", [childSelection]).SequenceEqual(new long[] { 12 }) ||
            !group.MemberIds.SequenceEqual(new long[] { 11, 12 }))
            throw new Exception("Filtered material group changed full membership or explicit child scope.");
        // Exercise the real supported "same" projection (not a synthetic supplier group).
        // The group contains both systems even when only the second child matches.
        var positions = new List<CostMaterialsPosition>
        {
            new(11, 1, null, "Труба", "шт", 2m, 100m, 10m, null, "Север", "", "", false),
            new(12, 2, null, " труба ", "ШТ", 3m, 100m, null, null, "Юг", "", "", false),
            new(13, 2, null, "Клапан", "шт", 1m, 0m, null, null, "Юг", "", "", false)
        };
        var labels = new Dictionary<long, string> { [1] = "П1", [2] = "П2" };
        var sameRows = EstimateView.MaterialsBuildOrderedRows(positions, labels, "same", default);
        var sameGroup = sameRows.Single(r => r.IsGroup);
        var memberIds = sameGroup.MemberIds;
        var sameIndex = new MaterialsVisibleRows(sameRows);
        sameGroup.IsExpanded = true;
        var filtered = sameIndex.Filter("труба", true, false, 2);
        if (!filtered.SequenceEqual(new[] { sameGroup, sameRows.Single(r => r.PositionId == 12) }) ||
            !ReferenceEquals(memberIds, sameGroup.MemberIds) ||
            !memberIds.Order().SequenceEqual(new long[] { 11, 12 }))
            throw new Exception("Real same group must retain hidden member IDs across search/system/missing-cost filters.");
        var selectedGroup = new MaterialsSelectionRow(false, true, false, false, sameGroup.SystemId, 0, memberIds);
        var selectedChild = new MaterialsSelectionRow(false, false, false, false, 2, 12, []);
        var independent = new MaterialsSelectionRow(false, false, false, false, 2, 13, []);
        if (!MaterialsEditPolicy.ClearIds("purchase_price", [selectedGroup, selectedChild, independent])
                .SequenceEqual(new long[] { 11, 12, 13 }) ||
            !MaterialsEditPolicy.SelectedIds(positions, [selectedGroup, selectedChild, independent])
                .Order().SequenceEqual(new long[] { 11, 12, 13 }))
            throw new Exception("Mixed selection must retain complete groups and deduplicate only exact IDs.");
        sameGroup.IsExpanded = false;
        if (!sameIndex.Filter("труба", true, false, 2).SequenceEqual(new[] { sameGroup }) ||
            !memberIds.Order().SequenceEqual(new long[] { 11, 12 }))
            throw new Exception("Collapsed filtered group changed its write membership.");
        // The authoritative post-write projection must reapply the same filter,
        // not keep a cached missing-cost group or reset the user's options.
        var beforeReadback = sameIndex.FilterCurrent("труба", true, false, 2);
        var unrelated = sameRows.Single(r => r.PositionId == 13);
        var edited = sameRows.Single(r => r.PositionId == 12);
        var accepted = positions.Select(p => p.Id == 12 ? p with { Plan = 20m } : p).ToList();
        var freshRows = EstimateView.MaterialsBuildOrderedRows(accepted, labels, "same", default);
        var expectedGroupCost = freshRows.Single(r => r.IsGroup).CostSumText;
        var reusedRows = EstimateView.ReuseMaterialRows(sameRows, freshRows);
        var refreshed = sameIndex.ReuseOrBuild(reusedRows);
        var afterReadback = refreshed.FilterCurrent("труба", true, false, 2);
        if (beforeReadback.Count != 1 || afterReadback.Count != 0 ||
            !ReferenceEquals(reusedRows.Single(r => r.IsGroup), sameGroup) ||
            !ReferenceEquals(reusedRows.Single(r => r.PositionId == 13), unrelated) ||
            !ReferenceEquals(reusedRows.Single(r => r.PositionId == 12), edited) ||
            edited.Plan != 20m || sameGroup.CostSumText != expectedGroupCost ||
            sameGroup.IsExpanded || !ReferenceEquals(memberIds, sameGroup.MemberIds))
            throw new Exception("Authoritative group refresh must preserve filter, disclosure, exact IDs and unaffected rows.");
        var cleared = EstimateView.MaterialsBuildOrderedRows(positions, labels, "same", default);
        var restored = refreshed.ReuseOrBuild(EstimateView.ReuseMaterialRows(reusedRows, cleared));
        if (!restored.FilterCurrent("труба", true, false, 2).SequenceEqual(new[] { sameGroup }) ||
            edited.Plan is not null || sameGroup.IsExpanded)
            throw new Exception("A subsequent authoritative inverse must reapply the unchanged filter.");
        Equal(index.Filter("", false, false, null), rows);
        Equal(index.Filter("", false, false, null, expanded: collapsed), supplier, group, section, area);
        using var cancellation = new System.Threading.CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            index.Filter("", false, false, null, expanded: collapsed, token: cancellation.Token);
            throw new Exception("Cancelled material filter was not stopped.");
        }
        catch (OperationCanceledException) { }
        Equal(index.Filter("", false, false, null, export: true), supplier, group, section, area, child);
        index.SetNestedExpanded(false);
        Equal(index.Filter("", false, false, null), supplier, group, section, area);
        Equal(index.Filter("", false, false, null, export: true), supplier, group, section, area, child);
    }

    private static void CheckReuse()
    {
        var header = new Row { IsSystemHeader = true, SystemId = 1, Name = "Система" };
        var row = new Row { Parent = header, SystemId = 1, Name = "Труба", NoCostFlag = true };
        var rows = new[] { header, row };
        var index = new MaterialsVisibleRows(rows);
        var result = index.FilterCurrent("", true, false, null);
        if (!ReferenceEquals(index, index.ReuseOrBuild(rows)) ||
            !ReferenceEquals(result, index.FilterCurrent("", true, false, null)))
            throw new Exception("Unchanged materials membership should reuse its index and filter.");
        header.IsExpanded = false;
        if (index.FilterCurrent("", true, false, null).Count != 1)
            throw new Exception("Disclosure must invalidate the filter cache.");
        header.IsExpanded = true;
        // Real row reuse updates init-only fields through ApplyPresentation.
        row.ApplyPresentation(new Row { Parent = header, SystemId = 1, Name = "Клапан", NoCostFlag = false });
        var fresh = index.ReuseOrBuild(rows);
        if (ReferenceEquals(index, fresh) || fresh.FilterCurrent("", true, false, null).Count != 0 ||
            index.Filter("труба", true, false, null, expanded: [true, true]).Count != 2)
            throw new Exception("Filter predicates must be immutable and changed membership must rebuild.");
    }

    private static void CheckPredicateRefresh()
    {
        var header = new Row { IsSystemHeader = true, SystemId = 1, Name = "Система" };
        var first = new Row { Parent = header, PositionId = 1, SystemId = 1, Name = "Труба" };
        var second = new Row { Parent = header, PositionId = 2, SystemId = 1, Name = "Клапан" };
        var rows = new[] { header, first, second };
        var original = new MaterialsVisibleRows(rows);
        var visible = original.FilterCurrent("", false, false, null);
        var oldExpansion = original.CaptureExpansion();
        first.ApplyPresentation(new Row { Parent = header, PositionId = 1, SystemId = 1,
            Name = "Труба", NoCostFlag = true, NoPriceFlag = true });
        var refreshed = original.ReuseOrBuild(rows);
        if (ReferenceEquals(refreshed, original) ||
            !ReferenceEquals(visible, refreshed.FilterCurrent("", false, false, null)) ||
            refreshed.Filter("труба", true, true, null).Count != 2 ||
            original.Filter("труба", true, true, null, expanded: oldExpansion).Count != 0)
            throw new Exception("Changed missing flags must refresh predicates without invalidating the unfiltered list or old worker.");
        var missing = refreshed.FilterCurrent("труба", true, false, null);
        first.ApplyPresentation(new Row { Parent = header, PositionId = 1, SystemId = 1,
            Name = "Труба", NoCostFlag = true, NoPriceFlag = false });
        var priceOnly = refreshed.ReuseOrBuild(rows);
        if (!ReferenceEquals(missing, priceOnly.FilterCurrent("труба", true, false, null)))
            throw new Exception("Unselected missing-price flag should not invalidate the current filter.");
        first.ApplyPresentation(new Row { Parent = header, PositionId = 1, SystemId = 1,
            Name = "Канал", NoCostFlag = true });
        var renamed = priceOnly.ReuseOrBuild(rows);
        if (renamed.FilterCurrent("труба", true, false, null).Count != 0 ||
            renamed.Filter("канал", true, false, null).Count != 2 ||
            priceOnly.Filter("труба", true, false, null, expanded: oldExpansion).Count != 2)
            throw new Exception("Changed search text must not contaminate the old immutable index.");
        var rebuilt = new MaterialsVisibleRows(rows);
        foreach (var query in new[] { "", "канал", "клапан" })
        foreach (var noCost in new[] { false, true })
        foreach (var noPrice in new[] { false, true })
            if (!MaterialsVisibleRows.SameReferences(renamed.Filter(query, noCost, noPrice, 1),
                rebuilt.Filter(query, noCost, noPrice, 1)))
                throw new Exception("Refreshed predicates must match a full rebuild.");
        var beforeCollapse = renamed.FilterCurrent("", false, false, null);
        // Leaf expansion cannot change membership, unlike a parent.
        first.IsExpanded = !first.IsExpanded;
        if (!ReferenceEquals(beforeCollapse, renamed.FilterCurrent("", false, false, null)))
            throw new Exception("Leaf disclosure must not invalidate membership.");
        header.IsExpanded = false;
        if (ReferenceEquals(beforeCollapse, renamed.FilterCurrent("", false, false, null)) ||
            renamed.FilterCurrent("", false, false, null).Count != 1)
            throw new Exception("Cached membership must still respect disclosure.");
        // Repeated disclosure changes keep the same eligibility and match a full filter.
        first.ApplyPresentation(new Row { Parent = header, PositionId = 1, SystemId = 1,
            Name = "Клапан", NoCostFlag = true });
        var searched = priceOnly.ReuseOrBuild(rows);
        foreach (var open in new[] { true, false, true, false })
        {
            header.IsExpanded = open;
            var current = searched.FilterCurrent("клапан", true, false, null);
            if (!MaterialsVisibleRows.SameReferences(current,
                searched.Filter("клапан", true, false, null, expanded: searched.CaptureExpansion("клапан"))))
                throw new Exception("Disclosure-only filter refresh must match a full filter.");
        }
    }

    private static void CheckSparseIndex()
    {
        var header = new Row { IsSystemHeader = true, SystemId = 0 };
        var first = new Row { Parent = header, PositionId = 1, Name = "first" };
        var second = new Row { Parent = header, PositionId = 2 };
        var rows = new List<Row> { header, first, second };
        var index = new MaterialsKpRowIndex(rows);
        if (!index.Matches(rows) || index.Matches(rows.ToList()) ||
            !ReferenceEquals(index.Position(1), first) || !ReferenceEquals(index.Header(0), header) ||
            index.Position(0) is not null || index.Position(999) is not null)
            throw new Exception("Sparse material lookup must belong to the exact hierarchy.");
        first.ApplyPresentation(new Row { Parent = header, PositionId = 1, Name = "changed" });
        if (!ReferenceEquals(index.Position(1), first) || index.Position(1)?.Name != "changed")
            throw new Exception("Sparse material lookup must retain live presentation identity.");
        var ambiguous = new MaterialsKpRowIndex(new List<Row>
        {
            header, new() { IsSystemHeader = true, SystemId = 0 }, new() { IsSystemHeader = true, SystemId = 0 },
            first, new() { PositionId = 1 }, new() { PositionId = 1 }, second
        });
        if (ambiguous.Header(0) is not null || ambiguous.Position(1) is not null ||
            !ReferenceEquals(ambiguous.Position(2), second))
            throw new Exception("Ambiguous sparse lookup must fail closed even after a third occurrence.");
    }

    // Previous two-pass implementation as an independent oracle for non-nested rows.
    private static List<Row> Legacy(List<Row> rows, string query, bool missing, bool noPrice, long? system)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Match(string text) => words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        bool PositionOk(Row r) => words.All(w => new[] { r.Name, r.SystemLabel, r.Supplier }
            .Any(field => field.Contains(w, StringComparison.OrdinalIgnoreCase))) &&
            (!missing || r.NoCostFlag) && (!noPrice || r.NoPriceFlag) &&
            (system is null || r.SystemId == system);
        var counts = new Dictionary<Row, int>();
        Row? header = null;
        foreach (var row in rows)
        {
            if (row.IsSystemHeader || row.IsGroup) { header = row; counts[row] = 0; }
            else if (PositionOk(row) && header is not null) counts[header]++;
        }
        return rows.Where(r => r.IsGroup
            ? counts.GetValueOrDefault(r) > 0 || (!r.IsSystemHeader && !missing && !noPrice && system is null && Match(r.Name))
            : r.IsSystemHeader
                ? counts.GetValueOrDefault(r) > 0 && (system is null || r.SystemId == system)
                : PositionOk(r)).ToList();
    }
}
