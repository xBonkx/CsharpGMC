using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// SQL Server cost summary calculation: no database writes or SQLite fixtures.
/// </summary>
public sealed class SqlServerCostSummaryProjectionTests
{
    [Fact]
    public void SameRowBurstCombinesNativeIndependentPricesWithoutLosingAnEarlierEdit()
    {
        var row = new CostSummaryRow(1, 6, "Профиль", "шт", 3m, "", 6m, 12m, 9m, 15m,
            false, false, false, false, 2m, 4m, 3m, 5m, false, 2m, false, false)
            { ProcurementIdentityKnown = true };
        var data = new CostSummaryData([], [row], [], [], 0);
        static SqlWriteChange Change(string field, object? before, object? after) => new(
            new(SqlWriteEntity.Position, 1, field), SqlWriteValue.From(before), SqlWriteValue.From(after));
        IReadOnlyList<SqlWriteChange>[] edits = [
            [Change("purchase_price", 2d, 1.335d), Change("formula_purchase_price", null, null)],
            [Change("formula_price", null, null), Change("price", 4d, 2.675d)],
            [Change("work_cost", 3d, 0d)], [Change("work_sell", 5d, null)]];
        for (var a = 0; a < edits.Length; a++)
            for (var b = a + 1; b < edits.Length; b++)
            {
                var joint = SqlServerCostSummary.ComposeSummaryPriceInputs(data, 1, [edits[a], edits[b]])![1];
                var backwards = SqlServerCostSummary.ComposeSummaryPriceInputs(data, 1, [edits[b], edits[a]])![1];
                Assert.Equal(joint, backwards);
                Assert.Equal(a == 0 ? 4.00m : 6m, joint.MCost);
                Assert.Equal(a == 1 || b == 1 ? 8.02m : 12m, joint.MSell);
                Assert.Equal(a == 2 || b == 2 ? 0m : 9m, joint.WCost);
                Assert.Equal(b == 3 ? 0m : 15m, joint.WSell);
                Assert.Equal(b == 3, joint.NowSell);
                Assert.False(joint.NowCost); // An explicit zero isn't missing.
            }
        var all = SqlServerCostSummary.ComposeSummaryPriceInputs(data, 1, edits)![1];
        Assert.Equal(4m, all.MCost); Assert.Equal(8.02m, all.MSell);
        Assert.Equal(4.02m, all.TotalMargin);
        Assert.Equal(6m, row.MCost); Assert.Equal(12m, row.MSell);
        Assert.Null(SqlServerCostSummary.ComposeSummaryPriceInputs(data, 1, [edits[0], edits[0]]));
        Assert.Null(SqlServerCostSummary.ComposeSummaryPriceInputs(data, 1, [edits[0], [Change("work_cost", 9d, 0d)]]));
        Assert.Null(SqlServerCostSummary.ComposeSummaryPriceInputs(data, 1,
            [edits[2], [Change("price", 4d, 2d), Change("formula_price", "null", null)]]));
        Assert.Null(SqlServerCostSummary.ComposeSummaryPriceInputs(data with { Rows = [row, row] }, 1, edits));
        foreach (var opaque in new[] { row with { NativeProcurementId = 7 }, row with { FactPrice = 0m },
                     row with { ProcurementIdentityKnown = false }, row with { Kids = true } })
            Assert.Null(SqlServerCostSummary.ComposeSummaryPriceInputs(data with { Rows = [opaque] }, 1, edits));
    }

    [Fact]
    public void SummaryTextAndSupplierFilterUseExactPreparedImagesWithoutChangingOriginalRows()
    {
        var row = new CostSummaryRow(1, 6, "Профиль", "шт", 1.5m, "Старый", 3.17m, 1.5m, 3m, 6m,
            false, false, false, false, 2m, 1m, 2m, 4m, false, 2m, false, false);
        var data = new CostSummaryData([], [row, row with { Id = 2 }], [], [], 0);
        static SqlWriteChange Change(SqlWriteEntity entity, long id, string field, object? before, object? after) =>
            new(new(entity, id, field), SqlWriteValue.From(before), SqlWriteValue.From(after));
        var name = Change(SqlWriteEntity.Position, 2, "name", "Профиль", "Балка");
        var named = SqlServerCostSummary.PreparedSummaryTextRows(data, [name]);
        Assert.Equal("Балка", Assert.Single(named!).Value.Name);
        var unit = Change(SqlWriteEntity.Position, 2, "unit", "шт", null);
        Assert.Equal("", Assert.Single(SqlServerCostSummary.PreparedSummaryTextRows(data, [unit])!).Value.Unit);
        Assert.Null(SqlServerCostSummary.PreparedSummaryTextRows(data, [name, unit]));
        Assert.Null(SqlServerCostSummary.PreparedSummaryTextRows(data with { Rows = [row] }, [name]));
        Assert.Null(SqlServerCostSummary.PreparedSummaryTextRows(data, [Change(SqlWriteEntity.Position, 1, "name", "Чужая", "Балка")]));
        Assert.Null(SqlServerCostSummary.PreparedSummaryTextRows(data, [Change(SqlWriteEntity.Position, 1, "name", "Профиль", "Монтаж")]));
        var supplier = Change(SqlWriteEntity.Procurement, 7, "supplier_id", 9L, 10L);
        var source = Change(SqlWriteEntity.Procurement, 7, "source", "legacy", "ручной");
        (long, long, long?, string?)[] expected = [(1, 7, 9L, "Старый")];
        var supplied = SqlServerCostSummary.PreparedSummarySupplierRows(data, [supplier, source], expected, 10L, "Иванов ООО");
        Assert.Equal("Иванов ООО", Assert.Single(supplied!).Value.Supplier);
        var indexed = data with { Rows = SqlServerCostSummary.OwnFinancialRows(data.Rows, default) };
        Assert.Equal(supplied![1], SqlServerCostSummary.PreparedSummarySupplierRows(indexed, [supplier], expected, 10L, "Иванов ООО")![1]);
        var repeat = data with { Rows = [row, row, row with { Id = 2 }] };
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(repeat, [supplier], expected, 10L, "Новый"));
        var supplier2 = Change(SqlWriteEntity.Procurement, 8, "supplier_id", 9L, 10L);
        (long, long, long?, string?)[] batch = [expected[0], (2, 8, 9L, "Старый")];
        Assert.Equal(2, SqlServerCostSummary.PreparedSummarySupplierRows(data, [supplier, supplier2], batch, 10L, "Новый")!.Count);
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(repeat, [supplier, supplier2], batch, 10L, "Новый"));
        var reordered = SqlServerCostSummary.PreparedSummarySupplierRows(indexed, [supplier2, supplier],
            Enumerable.Reverse(batch), 10L, "Новый")!;
        Assert.All(batch, t => Assert.Equal("Новый", reordered[t.Item1].Supplier));
        var ambiguous = repeat with { Rows = SqlServerCostSummary.OwnFinancialRows(repeat.Rows, default) };
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(ambiguous, [supplier2, supplier], batch, 10L, "Новый"));
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(indexed, [supplier, supplier2],
            [batch[0], (3, 8, 9L, "Старый")], 10L, "Новый"));
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.PreparedSummarySupplierRows(indexed,
            [supplier], expected, 10L, "Иванов ООО", new CancellationToken(canceled: true)));
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(data, [supplier], expected, 11L, "Чужой"));
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(data, [supplier], [(1, 7, 9L, "Чужой")], 10L, "Новый"));
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(data, [supplier], [(1, 7, 9L, "Старый"), (2, 8, 9L, "Старый")], 10L, "Новый"));
        var clear = Change(SqlWriteEntity.Procurement, 7, "supplier_id", 9L, null);
        Assert.Equal("", Assert.Single(SqlServerCostSummary.PreparedSummarySupplierRows(data, [clear], expected, null, "")!).Value.Supplier);
        Assert.Null(SqlServerCostSummary.PreparedSummarySupplierRows(data, [clear], expected, null, "Новый"));
        var merged = SqlServerCostSummary.OverlaySummaryMoney(data, [supplied!, named!], CostMissingPrice.None, out _, default)!;
        long[] Search(CostSummaryData value, string term) =>
            new CostSummarySearchIndex(value.Rows, new Dictionary<long, string>()).Filter(term, null, false, CostMissingPrice.None)
                .Select(r => r.Id).ToArray();
        Assert.Equal(new long[] { 1 }, Search(merged, "профиль иванов"));
        Assert.Equal(new long[] { 2 }, Search(merged, "балка старый"));
        Assert.Empty(Search(merged, "балка иванов"));
        Assert.Equal(new long[] { 1, 2 }, Search(data, "профиль старый"));
        Assert.Equal(0m, CostSummaryAmounts.Calculate(merged).TotalCost - CostSummaryAmounts.Calculate(data).TotalCost);
    }

    [Fact]
    public void PreparedMoneyIsScopedToMatchingNativeBeforeImagesAndUsesReaderRounding()
    {
        var row = new CostSummaryRow(1, 6, "X", "м", 1.5m, "", 3.17m, 1.5m, 3m, 6m,
            false, false, false, false, 2m, 1m, 2m, 4m, false, 2m, true, false)
            { ComponentCost = .17m, ProcurementIdentityKnown = true };
        var data = new CostSummaryData([], [row], [], [], 0);
        SqlWriteChange Change(string field, double? before, double? after, long id = 1) =>
            new(new(SqlWriteEntity.Position, id, field), SqlWriteValue.From(before), SqlWriteValue.From(after));
        var input = new[] { Change("qty", 1.5, 2.5), Change("price", 1, 1.005), Change("work_sell", 4, null) };
        var image = Assert.Single(SqlServerCostSummary.PreparedMoneyRows(data, [1], input)).Value;
        Assert.Equal(5.17m, image.MCost); Assert.Equal(2.51m, image.MSell);
        Assert.Equal(5m, image.WCost); Assert.Equal(0m, image.WSell); Assert.True(image.NowSell);
        Assert.Equal(3.17m, row.MCost); Assert.Equal(4m, row.UWsell);
        Assert.Empty(SqlServerCostSummary.PreparedMoneyRows(data, [1], [Change("price", 3, 5)]));
        Assert.Empty(SqlServerCostSummary.PreparedMoneyRows(data, [1], [Change("price", 1, 5), Change("purchase_price", 2, 1, 2)]));
        Assert.Empty(SqlServerCostSummary.PreparedMoneyRows(data with { Rows = [row, row] }, [1], input));
        var fact = row with { Kids = false, Fact = true, FactPrice = 0m, UCost = 0m, ComponentCost = 0m };
        var zero = Assert.Single(SqlServerCostSummary.PreparedMoneyRows(data with { Rows = [fact] }, [1],
            [Change("purchase_price", 2, null)])).Value;
        Assert.Null(zero.Plan); Assert.Equal(0m, zero.UCost); Assert.Equal(0m, zero.MCost); Assert.False(zero.NoCost);
    }

    [Fact]
    public void AggregatePreviewCombinesIndependentRowsAndKeepsTheConfirmedProjectionUntouched()
    {
        var row = new CostSummaryRow(1, 6, "X", "м", 1.5m, "", 3.17m, 1.5m, 3m, 6m,
            false, false, false, false, 2m, 1m, 2m, 4m, false, 2m, false, false)
            { ComponentCost = .17m, ProcurementIdentityKnown = true };
        var data = new CostSummaryData([], [row, row with { Id = 2 }], [("Доставка", 2m, 3m, "trans")], [], 0);
        SqlWriteChange Change(string field, long id, double? before, double? after) => new(
            new(SqlWriteEntity.Position, id, field), SqlWriteValue.From(before), SqlWriteValue.From(after));
        var plan = Change("purchase_price", 1, 2, null);
        var work = Change("work_cost", 2, 2, 0);
        var first = SqlServerCostSummary.PreparedMoneyRows(data, [1], [plan]);
        var second = SqlServerCostSummary.PreparedMoneyRows(data, [2], [work]);
        Assert.True(SqlServerCostSummary.CompleteSummaryMoneyScope([plan], first, out var fixedSale));
        Assert.True(fixedSale);
        var edited = SqlServerCostSummary.OverlaySummaryMoney(data, [first, second], CostMissingPrice.MaterialCost,
            out var same, default);
        Assert.NotNull(edited);
        Assert.False(same);
        Assert.Same(data.Extra, edited.Extra);
        var amounts = CostSummaryAmounts.Calculate(edited);
        Assert.Equal(3.34m, amounts.MaterialCost);
        Assert.Equal(3m, amounts.WorkCost);
        Assert.Equal(2m, amounts.OtherCost);
        Assert.Equal(8.34m, amounts.TotalCost);
        Assert.Equal(14.34m, CostSummaryAmounts.Calculate(data).TotalCost);
        var afterReject = SqlServerCostSummary.OverlaySummaryMoney(data, [second], CostMissingPrice.MaterialCost,
            out same, default);
        Assert.True(same);
        Assert.Equal(11.34m, CostSummaryAmounts.Calculate(afterReject!).TotalCost);
        Assert.Null(SqlServerCostSummary.OverlaySummaryMoney(data, [first, first], CostMissingPrice.None, out _, default));
        Assert.Null(SqlServerCostSummary.OverlaySummaryMoney(data with { Rows = [row, row] }, [first],
            CostMissingPrice.None, out _, default));
        Assert.Null(SqlServerCostSummary.OverlaySummaryMoney(data with { Rows = [row] }, [second],
            CostMissingPrice.None, out _, default));
        Assert.False(SqlServerCostSummary.CompleteSummaryMoneyScope([plan, work], first, out _));
        var price = Change("price", 1, 1, 1.005);
        var priced = SqlServerCostSummary.PreparedMoneyRows(data, [1], [price]);
        Assert.True(SqlServerCostSummary.CompleteSummaryMoneyScope([price], priced, out fixedSale));
        Assert.False(fixedSale);
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.OverlaySummaryMoney(data, [second],
            CostMissingPrice.None, out _, new CancellationToken(true)));
    }

    [Fact]
    public void BackgroundSummaryViewPublishesOnlyToItsOriginalUneditedGrid()
    {
        const string file = "src/GmcSmeta.App/EstimateView.CostSummary.Projection.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, file))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, file));
        var worker = source.Split("private async void RequestSummarySearchProjection(bool explicitView)")[1]
            .Split("internal static SummaryProjection BuildSummaryProjection")[0];
        var parts = worker.Split("await Task.Run");
        Assert.Equal(2, parts.Length);
        Assert.Contains("var grid = SummaryGrid;", parts[0]);
        Assert.Contains("var itemsSource = grid.ItemsSource;", parts[0]);
        Assert.Contains("var viewGeneration = _summaryViewRestoreGeneration;", parts[0]);
        Assert.Contains("GridEditInteraction.EditingCellContent(grid) is not null", parts[0]);
        var admission = parts[1].Split("PublishSummaryIndices")[0];
        Assert.Contains("!ReferenceEquals(grid, SummaryGrid)", admission);
        Assert.Contains("!ReferenceEquals(itemsSource, grid.ItemsSource)", admission);
        Assert.Contains("viewGeneration != _summaryViewRestoreGeneration", admission);
        Assert.Contains("HasGridEdit(grid) || GridEditInteraction.EditingCellContent(grid) is not null", admission);
    }

    [Fact]
    public void SummaryReadbackDefersRowsWithoutPatchingAnUntrackedRealizedEditor()
    {
        const string file = "src/GmcSmeta.App/EstimateView.CostSummary.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, file))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, file));
        var replacement = source.Split("private void SummaryReplaceRows(")[1];
        var beforePatch = replacement.Split("SummaryRowSequence.PreparePatch")[0];
        Assert.Contains("if (GridEditInteraction.EditingCellContent(grid) is null) return true;", beforePatch);
        Assert.Contains("_summaryDeferredRows = built;", beforePatch);
        Assert.Contains("if (!ContinuePresentation()) return;", beforePatch);
    }

    [Fact]
    public void EqualSummaryReadbackChecksAllCollectionsTotalsAndOrigin()
    {
        var rows = Enumerable.Range(1, 2500).Select(i => new CostSummaryRow(
            i, i % 2 + 1, "Позиция " + i, "шт", 2m, "Поставщик",
            20m, 40m, 6m, 12m, false, false, false, false,
            10m, 20m, 3m, 6m, false, 10m, false, false) { ComponentCost = 2m }).ToArray();
        var origin = new CostSummaryOrigin(1, "qa", "GmcSmetaPilot_Equal", "", true);
        var preview = new CostSummaryData(
            new (long, string, bool)[] { (1, "П1", false), (2, "П2", true) },
            rows, new[] { (Name: "Транспорт", Cost: 1m, Sell: 2m, Kind: "trans") },
            new[] { "Заметка" }, 12m)
        {
            SystemParents = new Dictionary<long, long> { [2] = 1 },
            DocumentTotals = new ContractTotals(1, "kp", "", 20m, 100000m, 12m, 100012m, 120014.4m, 20002.4m, 2500),
            Origin = origin,
        };
        var observed = preview with
        {
            Rows = rows.Select(r => r with { }).ToArray(),
            Systems = preview.Systems.ToArray(), Extra = preview.Extra.ToArray(),
            Notes = preview.Notes.ToArray(),
            SystemParents = new Dictionary<long, long>(preview.SystemParents),
            Origin = origin with { }, DocumentTotals = preview.DocumentTotals! with { },
        };
        var reused = SqlServerCostSummary.TryReuseEqualReadback(preview, observed);
        Assert.NotNull(reused);
        Assert.NotSame(preview, reused);
        Assert.Equal(preview, reused);
        Assert.Same(preview.Rows, reused!.Rows);
        Assert.Same(preview.Systems, reused.Systems);
        Assert.Same(preview.Extra, reused.Extra);
        Assert.Same(preview.Notes, reused.Notes);
        Assert.Same(preview.SystemParents, reused.SystemParents);
        Assert.Same(observed.Origin, reused.Origin);
        Assert.Same(observed.DocumentTotals, reused.DocumentTotals);

        foreach (var different in new[]
        {
            observed with { Origin = origin with { ContractId = 2 } },
            observed with { Origin = origin with { Database = "GmcSmetaPilot_Other" } },
            observed with { SmrContract = 13m },
            observed with { DocumentTotals = observed.DocumentTotals! with { DiscountPercent = 1m } },
            observed with { DocumentTotals = observed.DocumentTotals! with { VatRate = 22m } },
            observed with { Notes = new[] { "Другая заметка" } },
            observed with { Extra = new[] { ("Транспорт", 2m, 2m, "trans") } },
            observed with { SystemParents = new Dictionary<long, long> { [2] = 99 } },
            observed with { Systems = observed.Systems.Reverse().ToArray() },
            observed with { Rows = observed.Rows.Reverse().ToArray() },
            observed with { Rows = observed.Rows.Skip(1).ToArray() },
        })
            Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(preview, different));

        foreach (var changed in new[]
        {
            rows[0] with { Supplier = "Другой" },
            rows[0] with { ComponentCost = 3m },
            rows[0] with { Plan = 11m },
            rows[0] with { FactPrice = 10m },
            rows[0] with { CostNote = "Примечание" },
            rows[0] with { UWsell = 7m },
            rows[0] with { NoCost = true },
        })
        {
            var next = observed.Rows.ToArray();
            next[0] = changed;
            Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(preview, observed with { Rows = next }));
        }
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerCostSummary.TryReuseEqualReadback(preview, observed, cancellation.Token));
    }

    [Fact]
    public void FinalizeRows_PreservesFoldedComponentCost_AndDoesNotMutateInput()
    {
        var parent = new CostSummaryRow(
            Id: 11, SystemId: 3, Name: "Оборудование", Unit: "шт", Qty: 2m,
            Supplier: "", MCost: 70m, MSell: 0m, WCost: 0m, WSell: 0m,
            NoCost: false, NoPrice: false, NowCost: false, NowSell: false,
            UCost: 10m, UPrice: 50m, UWcost: null, UWsell: null,
            Fact: false, Plan: null, Kids: true, Work: false);
        var work = new CostSummaryRow(
            Id: 12, SystemId: 3, Name: "Монтаж", Unit: "шт", Qty: 3m,
            Supplier: "", MCost: 0m, MSell: 0m, WCost: 0m, WSell: 0m,
            NoCost: false, NoPrice: false, NowCost: false, NowSell: false,
            UCost: null, UPrice: 20m, UWcost: 5m, UWsell: 10m,
            Fact: false, Plan: null, Kids: false, Work: true);

        var source = new List<CostSummaryRow> { parent, work };
        var result = SqlServerCostSummary.FinalizeRows(source);

        Assert.Equal(2, result.Count);
        Assert.Equal(70m, source[0].MCost); // Projection must not rewrite the List<T>.
        Assert.Equal(90m, result[0].MCost); // 70 of component costs + 2 × 10 unit cost.
        Assert.Equal(100m, result[0].MSell);
        Assert.Equal(10m, result[0].MatMargin);
        Assert.True(result[0].Kids);
        Assert.Equal(60m, result[1].MSell); // Names do not suppress material sales.
        Assert.Equal(15m, result[1].WCost);
        Assert.Equal(30m, result[1].WSell);
        Assert.Equal(100m, result[1].MarkupPct);

        var privateRows = new List<CostSummaryRow>(source);
        SqlServerCostSummary.FinalizePrivateSummaryRows(privateRows, CancellationToken.None);
        Assert.Equal(result.ToArray(), privateRows.ToArray());
        Assert.Equal(70m, source[0].MCost);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelledRows = new List<CostSummaryRow>(source);
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerCostSummary.FinalizePrivateSummaryRows(cancelledRows, cancellation.Token));
        Assert.Equal(source.ToArray(), cancelledRows.ToArray());
    }

    // Both columns remain independent for every position name.
    [Theory]
    [InlineData(true, null, null, 60, 0)]
    [InlineData(true, 5, 10, 60, 30)]
    [InlineData(true, 0, 0, 60, 0)]
    [InlineData(false, 5, 10, 60, 30)]
    public void ManualWorkAndMaterialRowsKeepIndependentRetailFields(bool work,
        int? workCost, int? workSell, int expectedMaterialSell, int expectedWorkSell)
    {
        var row = new CostSummaryRow(
            Id: 1, SystemId: 1, Name: work ? "Монтаж П1" : "Воздуховод",
            Unit: "шт", Qty: 3m, Supplier: "", MCost: 7m, MSell: 0m, WCost: 0m, WSell: 0m,
            NoCost: false, NoPrice: false, NowCost: false, NowSell: false,
            UCost: 2m, UPrice: 20m, UWcost: workCost, UWsell: workSell,
            Fact: false, Plan: 2m, Kids: true, Work: work);
        var result = Assert.Single(SqlServerCostSummary.FinalizeRows(new[] { row }));
        Assert.Equal(20m, result.UPrice);
        Assert.Equal(13m, result.MCost);
        Assert.Equal((decimal)expectedMaterialSell, result.MSell);
        Assert.Equal((decimal)expectedWorkSell, result.WSell);
        Assert.Equal(3m * (workCost ?? 0), result.WCost);
        Assert.Equal((decimal)(expectedMaterialSell + expectedWorkSell), result.TotalSell);
        Assert.Equal(workCost is null, result.NowCost);
        Assert.Equal(workSell is null, result.NowSell);
        Assert.False(result.NoPrice);
    }

    [Fact]
    public void MissingPurchaseFlagIncludesEveryNameAndRetainsExplicitZero()
    {
        var source = new CostSummaryRow(
            Id: 1, SystemId: 1, Name: "Позиция", Unit: "шт", Qty: 2m, Supplier: "",
            MCost: 0m, MSell: 0m, WCost: 0m, WSell: 0m,
            NoCost: false, NoPrice: false, NowCost: false, NowSell: false,
            UCost: null, UPrice: 30m, UWcost: null, UWsell: null,
            Fact: false, Plan: null, Kids: false, Work: false);
        var rows = SqlServerCostSummary.FinalizeRows(new[] {
            source, source with { Id = 2, Work = true },
            source with { Id = 3, UCost = 0m },
            source with { Id = 4, Qty = 0m } });
        Assert.True(rows[0].NoCost);
        Assert.True(rows[1].NoCost);
        Assert.False(rows[2].NoCost);
        Assert.False(rows[3].NoCost);
    }

    [Fact]
    public void UnitCost_UsesActualThenPlanWithoutConfusingZeroAndMissing()
    {
        Assert.Equal(15m, SqlServerCostSummary.EffectiveUnitCost(15m, 10m));
        Assert.Equal(10m, SqlServerCostSummary.EffectiveUnitCost(null, 10m));
        Assert.Equal(0m, SqlServerCostSummary.EffectiveUnitCost(0m, 10m));
        Assert.Null(SqlServerCostSummary.EffectiveUnitCost(null, null));
        var source = new CostSummaryRow(
            Id: 5, SystemId: 1, Name: "Воздуховод", Unit: "м", Qty: 3m,
            Supplier: "", MCost: 0m, MSell: 0m, WCost: 0m, WSell: 0m,
            NoCost: false, NoPrice: false, NowCost: false, NowSell: false,
            UCost: SqlServerCostSummary.EffectiveUnitCost(null, 40m), UPrice: 70m,
            UWcost: null, UWsell: null, Fact: false, Plan: 40m,
            Kids: false, Work: false);
        var result = Assert.Single(SqlServerCostSummary.FinalizeRows(new[] { source }));
        Assert.Equal(120m, result.MCost);
        Assert.Equal(210m, result.MSell);
        Assert.False(result.NoCost);
        Assert.False(result.Fact);
    }

    [Fact]
    public void FinalizeRows_DoesNotChangeInputAndSupportsEmptySummary()
    {
        var empty = SqlServerCostSummary.FinalizeRows(Array.Empty<CostSummaryRow>());
        Assert.Empty(empty);
    }
    [Theory]
    [InlineData("10.005", "0", "10.01")]
    [InlineData("10.015", "0", "10.02")]
    [InlineData("33.33", "50", "49.99")]
    [InlineData("150", "-100", "0.00")]
    public void PythonMoneyMarkup_RoundsAtCentBoundary(
        string cost, string percent, string expected)
    {
        var result = SqlServerCostOperations.PriceFromMarkup(
            decimal.Parse(cost, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result);
    }

    [Fact]
    public void MaterialMarkup_RetailAndReversePurchaseUseIndependentPrices()
    {
        Assert.Equal(154.31m, SqlServerCostOperations.PriceFromFactor(123.45m, 1.25m));
        Assert.Equal(154m, SqlServerCostOperations.PriceFromFactor(123.45m, 1.25m, wholeRubles: true));
        Assert.Equal(40m, SqlServerCostOperations.CostFromRetail(50m, 1.25m));

        // The material batch and its preview share this policy. Actual zero
        // is not an absent fact; reverse markup writes plan, not actual.
        decimal? Target(decimal retail, decimal? plan, decimal? fact,
            bool fromCost = true, bool onlyEmpty = false, bool whole = false) =>
            SqlServerCostOperations.MaterialMarkupTarget(retail, plan, fact,
                1.25m, fromCost, onlyEmpty, whole);
        Assert.Equal(0m, Target(50m, 40m, 0m));
        Assert.Equal(25m, Target(50m, 40m, 20m));
        Assert.Equal(50m, Target(50m, 40m, null));
        Assert.Null(Target(50m, null, null));
        Assert.Null(Target(50m, 40m, 20m, onlyEmpty: true));
        Assert.Equal(25m, Target(0m, 40m, 20m, onlyEmpty: true));
        Assert.Equal(154m, Target(0m, null, 123.45m, whole: true));
        Assert.Equal(40m, Target(50m, null, 20m, fromCost: false, onlyEmpty: true, whole: true));
        Assert.Null(Target(50m, 0m, 20m, fromCost: false, onlyEmpty: true));
        Assert.Equal(40m, Target(50m, 0m, 20m, fromCost: false));
        Assert.Null(Target(0m, null, 20m, fromCost: false));
        Assert.Equal(4.20m, SqlServerCostOperations.TransportFromSuppliers(
            new[] { 120.10m, 89.90m }, 2m));
    }

    [Fact]
    public void MarkupRejectsImpossibleAndLossyFactors()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SqlServerCostOperations.PriceFromMarkup(200m, -100.01m));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SqlServerCostOperations.PriceFromFactor(200m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SqlServerCostOperations.CostFromRetail(200m, 0m));
    }

    [Fact]
    public void EmbeddedGroupingOmitsEmptySummaryHeadersAndKeepsStablePositionMembership()
    {
        CostSummaryRow Row(long id, long sys, string name, string supplier, string color = "") =>
            new(id, sys, name, "шт", 2m, supplier,
                20m, 40m, 6m, 12m, false, false, false, false,
                10m, 20m, 3m, 6m, false, null, false, false, color);
        var data = new CostSummaryData(
            new (long Id, string Label, bool IsSub)[] {
                (1, "П1", false), (2, "П2", false), (3, "В1", false) },
            new[] {
                Row(7, 1, "Воздуховод", "ГМЦ", "#FFF3B0"),
                Row(8, 2, "Воздуховод", "ГМЦ"),
                Row(9, 2, "Решетка", "Другой")
            },
            Array.Empty<(string Name, decimal Cost, decimal Sell, string Kind)>(),
            Array.Empty<string>(), 0m);
        var bySystem=SummaryProjectionGroups.InViewOrder(data.Rows,data.Systems,
            new Dictionary<long,string>(),false,r=>r,default).ToArray();
        // Embedded Summary only emits matched systems; empty metadata is
        // still present in the input, but is not a displayed financial group.
        Assert.Equal(new long[] {1,2},bySystem.Select(g=>g.SystemId));
        Assert.Equal(new long[] {8,9},bySystem[1].Items.Select(r=>r.Id));
        var same=CostViewGroups.InFirstSeenOrder(data.Rows,r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        Assert.Equal(2,same.Count);
        Assert.Equal(new long[] {7,8},same[0].Members.Select(r=>r.Id));
        Assert.Equal(40m,same[0].Members.Sum(r=>r.MCost));
        Assert.Equal(80m,same[0].Members.Sum(r=>r.MSell));
        var supplier=SummaryProjectionGroups.InViewOrder(data.Rows,data.Systems,
            new Dictionary<long,string>(),true,r=>r,default).ToArray();
        Assert.Equal(new long[] {7,8},supplier[0].Items.Select(r=>r.Id));
        Assert.Equal(7L,bySystem[0].Items.First().Id);
        Assert.Same(data.Rows[0],bySystem[0].Items.First());
    }

    [Fact]
    public void LargeCostViewProjection_KeepsAll2800OriginalPositionsInGroupViews()
    {
        var rows = Enumerable.Range(1, 2800)
            .Select(i => new CostSummaryRow(
                Id: i, SystemId: (i % 40) + 1, Name: "Материал " + i % 7,
                Unit: "шт", Qty: 1.25m, Supplier: "Поставщик " + i % 8,
                MCost: 120m, MSell: 150m, WCost: 0m, WSell: 0m,
                NoCost: false, NoPrice: false, NowCost: true, NowSell: true,
                UCost: 96m, UPrice: 120m, UWcost: null, UWsell: null,
                Fact: false, Plan: 96m, Kids: false, Work: false))
            .ToArray();
        var systems = Enumerable.Range(1, 42)
            .Select(i => ((long)i, "Система " + i, false)).ToArray();
        var data = new CostSummaryData(systems, rows,
            Array.Empty<(string Name, decimal Cost, decimal Sell, string Kind)>(),
            Array.Empty<string>(), 0m);
        var labels=new Dictionary<long,string>();
        // These are the three active embedded modes (kp, same, sup). The
        // retired separate cost window also defined unrelated sup_same mode.
        var groupsByMode=new[]
        {
            SummaryProjectionGroups.InViewOrder(data.Rows,data.Systems,labels,false,r=>r,default)
                .Select(g=>g.Items).ToArray(),
            CostViewGroups.InFirstSeenOrder(data.Rows,r=>MaterialsMerge.IdentityKey(r.Name,r.Unit))
                .Select(g=>(IEnumerable<CostSummaryRow>)g.Members).ToArray(),
            SummaryProjectionGroups.InViewOrder(data.Rows,data.Systems,labels,true,r=>r,default)
                .Select(g=>g.Items).ToArray()
        };
        foreach(var groups in groupsByMode)
        {
            var ids=groups.SelectMany(g=>g.Select(r=>r.Id)).ToArray();
            Assert.Equal(rows.Length,ids.Length);
            Assert.Equal(2800,ids.Distinct().Count());
            Assert.Equal(2800*120m,groups.Sum(g=>g.Sum(r=>r.MCost)));
        }
        Assert.Equal(40,groupsByMode[0].Length); // two empty systems are metadata only

    }


    [Fact]
    public void ManySystemsPreserveNativeOrderAndDoNotEmitEmptySummaryHeaders()
    {
        var rows = Enumerable.Range(1, 25000).Select(i => new CostSummaryRow(
            i, i % 200 + 1, "Позиция " + i % 29, "шт", 1, "",
            i, i + 1, 0, 0, false, false, false, false, i % 23, i,
            null, null, false, null, false, false)).ToArray();
        var data = new CostSummaryData(
            Enumerable.Range(1, 202).Select(i => ((long)i, "Система " + i, false)).ToArray(),
            rows, Array.Empty<(string, decimal, decimal, string)>(), Array.Empty<string>(), 0);
        var groups=SummaryProjectionGroups.InViewOrder(data.Rows,data.Systems,
            new Dictionary<long,string>(),false,r=>r,default).ToArray();
        Assert.Equal(200,groups.Length);
        Assert.Equal(25000,groups.Sum(g=>g.Items.Count()));
        Assert.Equal(Enumerable.Range(1,200).Select(i=>(long)i),groups.Select(g=>g.SystemId));
        for(var i=0;i<groups.Length;i++)
            Assert.Equal(rows.Where(r=>r.SystemId==i+1).Select(r=>r.Id),
                groups[i].Items.Select(r=>r.Id));
        // Active WPF BuildSummaryProjection sorting and group-template
        // invalidation are exercised by SummaryRowSequenceChecks, not a second
        // imitation of its old cost-window sorting policy.
    }

}
