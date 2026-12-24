using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsProjectionPolicyTests
{
    private static CostMaterialsPosition P(long id, long system = 1, long? parent = null,
        decimal qty = 2m, decimal price = 100m, decimal? plan = 30m, decimal? fact = null,
        string supplier = "", bool work = false) =>
        new(id, system, parent, "A", "шт", qty, price, plan, fact, supplier, "", "", work);

    private sealed class SinglePass(CostMaterialsPosition[] source) : IReadOnlyList<CostMaterialsPosition>
    {
        public int Count => source.Length;
        public CostMaterialsPosition this[int index] => throw new InvalidOperationException("Unexpected rescan");
        private bool _used;
        public IEnumerator<CostMaterialsPosition> GetEnumerator()
        {
            if (_used) throw new InvalidOperationException("Unexpected rescan");
            _used = true;
            return ((IEnumerable<CostMaterialsPosition>)source).GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void NativeMissingFlagsMatchPositionAndTileForFactZeroWorkAndComponents()
    {
        var rows = new[] { P(1, plan: null), P(2, price: 0m), P(3, plan: null, work: true),
            P(4, plan: null, fact: 0m), P(5, plan: 0m), P(6, parent: 1, price: 0m, plan: null), P(7, parent: 1, plan: null) };
        var flags = rows.Select(row => MaterialsProjection.MissingFlags(row, row.UnitCost)).ToArray();
        Assert.Equal(new[] { (true, false), (false, true), (false, false), (false, false),
            (false, false), (false, false), (false, false) }, flags);
        Assert.Equal(flags, rows.Select(row =>
        {
            var projected = MaterialsProjection.Position(row);
            return (projected.NoCost, projected.NoPrice);
        }));
        var counts = MaterialsTileTotals.Count(rows);
        Assert.Equal(flags.Count(f => f.NoCost), counts.Missing);
        Assert.Equal(flags.Count(f => f.NoPrice), counts.NoPrice);
    }

    [Fact]
    public void OpeningKpBandsKeepNativeOrderAndOwnerInOnePassIncludingInterleavedChildren()
    {
        // Child owner 2 collides with section 2. A child may precede its parent or name
        // a missing parent; grouping is display only and never repairs the native tree.
        var rows = Enumerable.Range(1, 10000).Select(i =>
            i % 4 == 1 ? P(i, system: 99, parent: i < 10 ? 2 : 32145) :
                P(i, system: i % 4 == 2 ? 2 : 99)).ToArray();
        var bands = new MaterialsProjection.KpBands();
        var (top, byId, indices) = MaterialsProjection.BuildLookup(new SinglePass(rows), default, bands);
        var fallback = MaterialsProjection.KpBands.From(new SinglePass(rows), default);
        Assert.Equal(rows.Where(p => p.ParentId is null), top);
        for (int i = 0; i < top.Count; i++) Assert.Equal(i, indices[top[i].Id]);
        Assert.Equal(rows.Length, byId.Count);
        foreach (var owner in new long[] { 2, 99, 32145, 37 })
            foreach (var child in new[] { false, true })
            {
                var old = rows.Where(p => child ? p.ParentId == owner : p.ParentId is null && p.SystemId == owner).ToArray();
                Assert.Equal(old, bands.Get(child, owner).ToArray());
                Assert.Equal(old, fallback.Get(child, owner).ToArray());
                for (int i = 0; i < old.Length; i++) Assert.Same(old[i], bands.Get(child, owner)[i]);
            }
        Assert.Throws<OperationCanceledException>(() =>
            MaterialsProjection.BuildLookup(new SinglePass(rows), new(true), new MaterialsProjection.KpBands()));
    }

    [Fact]
    public void EqualReadbackSharesOnlyExactImmutableDisplayCollections()
    {
        var preview = new CostMaterialsData(
            new (long, string, bool, long?)[] { (1, "П1", false, null), (2, "П2", true, 1) },
            Enumerable.Range(1, 2500).Select(i => P(i, system: i == 2 ? 2 : 1,
                parent: i == 3 ? 1 : null)).ToArray(), 50m, 20m, false)
            { TransportNoteJson = "note" };
        var observed = preview with
        {
            Systems = preview.Systems.ToArray(),
            Positions = preview.Positions.Select(p => p with { }).ToArray(),
        };
        var reused = MaterialsProjection.TryReuseEqualReadback(preview, observed);
        Assert.NotNull(reused);
        Assert.NotSame(preview, reused);
        Assert.NotSame(observed, reused);
        Assert.Equal(preview, reused);
        Assert.Same(preview.Positions, reused!.Positions);
        Assert.Same(preview.Systems, reused.Systems);
        Assert.NotSame(observed.Positions, reused.Positions);
        // All metadata and all original row values/order must match, even
        // when there is no effect on a displayed financial total.
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { Locked = true }));
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { TransportNoteJson = "other" }));
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { TransportAmount = 51m }));
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { TransportCost = null }));
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { Systems = observed.Systems.Reverse().ToArray() }));
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { Positions = observed.Positions.Reverse().ToArray() }));
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { Positions = observed.Positions.Skip(1).ToArray() }));
        foreach (var changed in new[]
        {
            observed.Positions[0] with { Price = 101m },
            observed.Positions[0] with { Supplier = "Коллега" },
            observed.Positions[0] with { CostNote = "Примечание" },
            observed.Positions[0] with { CostColor = "#FFF1A8" },
            observed.Positions[0] with { Fact = 30m },
            observed.Positions[0] with { IsAreaSummary = true },
            observed.Positions[0] with { ParentId = 2 },
        })
        {
            var rows = observed.Positions.ToArray();
            rows[0] = changed;
            Assert.Null(MaterialsProjection.TryReuseEqualReadback(preview, observed with { Positions = rows }));
        }
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            MaterialsProjection.TryReuseEqualReadback(preview, observed, cancellation.Token));
    }

    [Fact]
    public void PreviewRowsKeepsIdentityForNoOpAndUnchangedPositions()
    {
        var data = new CostMaterialsData(new (long, string, bool, long?)[] { (1, "П1", false, null) },
            Enumerable.Range(1, 2500).Select(i => P(i)).ToArray(), 0m, null, false);
        var selected = new HashSet<long> { 2, 4 };
        Assert.Same(data, MaterialsProjection.PreviewRows(data, selected, p => p with { Price = p.Price }));
        Assert.Same(data, MaterialsProjection.PreviewRows(data, new HashSet<long> { 9999 }, p => p with { Price = 1m }));
        var next = MaterialsProjection.PreviewRows(data, selected, p => p with { Price = 1m });
        Assert.NotSame(data, next);
        Assert.Same(data.Systems, next.Systems);
        for (var i = 0; i < data.Positions.Count; i++)
            if (selected.Contains(data.Positions[i].Id)) Assert.Equal(1m, next.Positions[i].Price);
            else Assert.Same(data.Positions[i], next.Positions[i]);
        Assert.Equal(100m, data.Positions[1].Price);
    }

    [Fact]
    public void RepeatedLargeDocumentPreviewsKeepEveryMatchingPosition()
    {
        var data = new CostMaterialsData([], Enumerable.Range(1, 5000).Select(i => P(i % 2500)).ToArray(), 0m, null, false);
        var first = MaterialsProjection.PreviewRows(data, new HashSet<long> { 1 }, p => p with { Plan = 55m });
        var second = MaterialsProjection.PreviewRows(first, new HashSet<long> { 2499 }, p => p with { Fact = 0m });
        Assert.Equal(2, second.Positions.Count(p => p.Id == 2499 && p.Fact == 0m));
        Assert.Equal(2, second.Positions.Count(p => p.Id == 1 && p.Plan == 55m));
        Assert.Same(first, MaterialsProjection.PreviewRows(first, new HashSet<long> { 9999 }, p => throw new Exception()));
        Assert.Same(first.Positions[100], second.Positions[100]);
    }

    [Fact]
    public void TransportPreviewKeepsIdentityOnlyForExactNoOp()
    {
        var data = new CostMaterialsData([], [P(1)], 20m, null, false)
            { TransportNoteJson = "note" };
        Assert.Same(data, MaterialsProjection.PreviewTransport(data, null, 20m, "note"));
        var changed = new[]
        {
            MaterialsProjection.PreviewTransport(data, 0m, 20m, "note"),
            MaterialsProjection.PreviewTransport(data, null, 21m, "note"),
            MaterialsProjection.PreviewTransport(data, null, 20m, "other"),
        };
        foreach (var next in changed)
        {
            Assert.NotSame(data, next);
            Assert.Same(data.Positions, next.Positions);
            Assert.Same(data.Systems, next.Systems);
        }
        Assert.Equal(0m, changed[0].TransportCost);
        Assert.Equal(21m, changed[1].TransportAmount);
        Assert.Equal("other", changed[2].TransportNoteJson);
        Assert.Null(data.TransportCost);
    }

    [Fact]
    public void LookupRefreshUpdatesExactRecordsAndRejectsStructuralChangesAtomically()
    {
        var previous = Enumerable.Range(1, 2500).Select(i => P(i, parent: i == 2 ? 1 : null)).ToArray();
        var top = previous.Where(p => p.ParentId is null).ToList();
        var byId = previous.ToDictionary(p => p.Id);
        var next = previous.ToArray();
        next[0] = next[0] with { Price = 4m };
        next[1] = next[1] with { Fact = 9m };
        next[2499] = next[2499] with { Name = "Новая" };
        Assert.True(MaterialsProjection.TryRefreshLookup(previous, next, top, byId));
        Assert.Same(next[0], top[0]);
        Assert.Same(next[2499], top[^1]);
        Assert.Same(next[1], byId[2]);
        Assert.Same(previous[10], byId[11]);
        Assert.Equal(2499, top.Count);
        var invalid = next.ToArray();
        invalid[0] = invalid[0] with { Price = 8m };
        invalid[2499] = invalid[2499] with { ParentId = 1 };
        Assert.False(MaterialsProjection.TryRefreshLookup(next, invalid, top, byId));
        Assert.Same(next[0], top[0]);
        Assert.Same(next[0], byId[1]);
        Assert.False(MaterialsProjection.TryRefreshLookup(next, next.Reverse().ToArray(), top, byId));
        Assert.False(MaterialsProjection.TryRefreshLookup(next, next.Skip(1).ToArray(), top, byId));
        var duplicate = new[] { P(1), P(1) };
        Assert.False(MaterialsProjection.TryRefreshLookup(duplicate, duplicate, duplicate.ToList(),
            new Dictionary<long, CostMaterialsPosition> { [1] = duplicate[1] }));
    }

    [Fact]
    public void SparseLookupRefreshPreservesComponentsTopOrderAndAtomicRejection()
    {
        var data = new CostMaterialsData([], Enumerable.Range(1, 2500)
            .Select(i => P(i, parent: i % 2 == 0 ? i - 1 : null)).ToArray(), 0m, null, false);
        var first = MaterialsProjection.PreviewRows(data, new HashSet<long> { 1 }, p => p with { Price = 11m });
        var (top, byId, topIndices) = MaterialsProjection.BuildLookup(first.Positions);
        var next = MaterialsProjection.PreviewRows(first, new HashSet<long> { 2, 2499 }, p => p with { Plan = 55m });
        Assert.Equal(new[] { 1, 2498 }, CostRowPreview.TryGetChangedIndices(first.Positions, next.Positions));
        Assert.True(MaterialsProjection.TryRefreshLookup(first.Positions, next.Positions, top, byId, topIndices: topIndices));
        Assert.Same(next.Positions[1], byId[2]);
        Assert.Same(next.Positions[2498], top[^1]);
        Assert.Equal(next.Positions.Where(p => p.ParentId is null), top);
        var invalid = MaterialsProjection.PreviewRows(next, new HashSet<long> { 1, 2500 },
            p => p.Id == 1 ? p with { Plan = 88m } : p with { ParentId = null });
        Assert.False(MaterialsProjection.TryRefreshLookup(next.Positions, invalid.Positions, top, byId, topIndices: topIndices));
        Assert.Same(next.Positions[0], top[0]);
        Assert.Same(next.Positions[2499], byId[2500]);
        var badOrdinals = new Dictionary<long, int>(topIndices) { [2499] = 0 };
        var changed = MaterialsProjection.PreviewRows(next, new HashSet<long> { 2499 }, p => p with { Price = 123m });
        Assert.False(MaterialsProjection.TryRefreshLookup(next.Positions, changed.Positions, top, byId, topIndices: badOrdinals));
        Assert.Same(next.Positions[2498], top[^1]);
    }

    [Fact]
    public void EffectiveFactAndRawMarkupUseOriginalRounding()
    {
        var values = MaterialsProjection.Position(P(1, fact: 40m));
        Assert.Equal(40m, values.UnitCost);
        Assert.Equal(200m, values.Amount);
        Assert.Equal(80m, values.CostSum);
        Assert.Equal(150m, values.Markup);
        Assert.Equal(120m, values.Margin);
        Assert.False(values.MarkupWarn);

        // A confirmed actual zero is not missing, even after a plan edit.
        var actual = P(2, fact: 0m, plan: 30m);
        var changedPlan = actual with { Plan = 55m };
        Assert.Equal(0m, MaterialsProjection.Position(changedPlan).UnitCost);
        Assert.Equal(0m, MaterialsProjection.Position(changedPlan).CostSum);
        Assert.False(MaterialsProjection.Position(changedPlan).NoCost);
        var clearedActual = changedPlan with { Fact = null };
        Assert.Equal(55m, MaterialsProjection.Position(clearedActual).UnitCost);
        Assert.Equal(110m, MaterialsProjection.Position(clearedActual).CostSum);
        Assert.Null(MaterialsProjection.Position(clearedActual with { Plan = null }).UnitCost);
        Assert.True(MaterialsProjection.Position(clearedActual with { Plan = null }).NoCost);
        Assert.Equal(actual.Supplier, clearedActual.Supplier);
        Assert.Equal(30m, actual.Plan);
    }

    [Fact]
    public void ZeroMissingWorkAndSubRowsKeepDistinctSemantics()
    {
        var zero = MaterialsProjection.Position(P(1, plan: 0m));
        Assert.Equal(0m, zero.CostSum);
        Assert.Null(zero.Margin);
        Assert.False(zero.NoCost);
        Assert.True(MaterialsProjection.Position(P(2, plan: null)).NoCost);
        Assert.False(MaterialsProjection.Position(P(3, plan: null, work: true)).NoCost);
        Assert.False(MaterialsProjection.Position(P(4, parent: 1, plan: null)).NoCost);
        Assert.Null(MaterialsProjection.Position(P(5, parent: 1)).Markup);
        Assert.True(MaterialsProjection.Position(P(6, price: 0m)).NoPrice);
    }

    [Fact]
    public void SupplierGroupsPreserveCaseSensitiveMembershipAndFirstSeenTieOrder()
    {
        var groups = MaterialsProjection.SupplierGroups(new[] { P(1, supplier: ""), P(2, supplier: "B"),
            P(3, supplier: "a"), P(4, supplier: "A"), P(5, supplier: "a", fact: 40m) }).ToArray();
        Assert.Equal(new[] { "a", "A", "B", "" }, groups.Select(g => g.Supplier));
        Assert.Equal(new long[] { 3, 5 }, groups[0].Members.Select(p => p.Id));
        Assert.Equal(140m, groups[0].Cost);

        // Independent legacy oracle: stable case-folded sort, exact native
        // group membership and sum, including repeated IDs and zero actuals.
        string[] names = ["", "B", "a", "A", "Б", "б", " A", "a "];
        var input = Enumerable.Range(0, 2500).Select(i => P(i % 1250,
            supplier: names[i % names.Length], qty: i % 3 - 1,
            plan: i % 7 == 0 ? null : 30m, fact: i % 5 == 0 ? 0m : null)).ToArray();
        var expected = input.GroupBy(p => p.Supplier)
            .OrderBy(g => g.Key == "" ? 1 : 0)
            .ThenBy(g => g.Key.ToLowerInvariant(), StringComparer.Ordinal).ToArray();
        var actual = MaterialsProjection.SupplierGroups(input).ToArray();
        Assert.Equal(expected.Select(g => g.Key), actual.Select(g => g.Supplier));
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].AsEnumerable(), actual[i].Members.AsEnumerable());
            Assert.Equal(expected[i].Sum(p => (p.UnitCost ?? 0m) * p.Qty), actual[i].Cost);
        }
        Assert.Equal(input.Length, actual.Sum(g => g.Members.Count));
        Assert.Empty(MaterialsProjection.SupplierGroups(Array.Empty<CostMaterialsPosition>()));
    }

    [Fact]
    public void SystemLabelsUseDirectParentAndMissingParentFallback()
    {
        var systems = new (long Id, string Name, bool IsSub, long? ParentId)[]
        { (2, "B", true, 1), (3, "C", true, 99), (1, "A", false, null), (4, "D", true, 2) };
        var labels = MaterialsProjection.SystemLabels(systems);
        Assert.Equal("A > B", labels[2]);
        Assert.Equal("C", labels[3]);
        Assert.Equal("B > D", labels[4]);
        // A non-list enumerable is materialized just once, like the old route.
        var enumerations = 0;
        IEnumerable<(long Id, string Name, bool IsSub, long? ParentId)> EnumerateOnce()
        {
            Assert.Equal(1, ++enumerations);
            foreach (var system in systems) yield return system;
        }
        Assert.Equal(labels.ToArray(), MaterialsProjection.SystemLabels(EnumerateOnce()).ToArray());
        Assert.Equal(1, enumerations);
        Assert.Throws<ArgumentException>(() => MaterialsProjection.SystemLabels(systems.Concat(systems)));
    }

    [Fact]
    public void SelectionExpandsTopSystemRowsAndGroupsWithoutDuplicates()
    {
        var selected = new MaterialsSelectionRow[]
        {
            new(false, false, false, false, 1, 2, []),
            new(true, false, false, false, 1, 0, []),
            new(true, true, false, false, 0, 0, [2, 4]),
            new(false, false, true, false, 1, 3, [])
        };
        Assert.Equal(new long[] { 2, 1, 4 }, MaterialsEditPolicy.SelectedIds(new[] { P(1), P(2) }, selected));
        Assert.Equal(new long[] { 2 }, MaterialsEditPolicy.ClearIds("price", selected));
        Assert.Equal(new long[] { 2, 3 }, MaterialsEditPolicy.ClearIds("cost_note", selected));
    }

    [Theory]
    [InlineData("Наименование", " ", false)]
    [InlineData("Цена клиенту", "", true)]
    [InlineData("Цена клиенту", "=4+5", true)]
    [InlineData("Закуп за ед.", "garbage", false)]
    [InlineData("Факт по счёту", "", true)]
    [InlineData("Наценка, %", "", false)]
    [InlineData("Наценка, %", "-100", true)]
    [InlineData("Наценка, %", "-100,01", false)]
    [InlineData("Поставщик", "", true)]
    public void EditValidationMatchesExistingColumnRules(string column, string text, bool allowed)
    {
        var result = MaterialsEditPolicy.Validate(column, text);
        Assert.True(result.Handled);
        Assert.Equal(allowed, result.Allowed);
    }

    [Fact]
    public void MarkupPlanUsesFactAndSkipsMissingZeroAndUnknownCosts()
    {
        var rows = new[] { P(1, fact: 40m), P(2, plan: null), P(3, plan: 0m) }.ToDictionary(p => p.Id);
        Assert.Equal(new[] { (1L, "60") }, MaterialsEditPolicy.MarkupEdits(new long[] { 2, 1, 3, 99 }, rows, 50m));
    }
}
