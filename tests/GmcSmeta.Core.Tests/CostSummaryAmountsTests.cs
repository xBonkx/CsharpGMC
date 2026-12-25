using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryAmountsTests
{
    private static CostSummaryRow Raw(string name, decimal qty = 2m) =>
        new(1, 1, name, "шт", qty, "", 0m, 0m, 0m, 0m,
            false, false, false, false, 100m, 150m, 30m, 50m,
            false, 100m, false, EstimateStatistics.IsWorkName(name));

    [Theory]
    [InlineData("Воздуховод")]
    [InlineData("Монтаж воздуховода")]
    [InlineData("Демонтаж воздуховода")]
    [InlineData("Наладка")]
    [InlineData("Пусконаладочные работы")]
    [InlineData("Работы по установке")]
    public void NamesNeverChangeMoney(string name)
    {
        var row = Assert.Single(SqlServerCostSummary.FinalizeRows([Raw(name)]));
        var data = new CostSummaryData([(1L, "П1", false)], [row], [], [], 100m);
        var amounts = data.Amounts;
        Assert.Equal(200m, amounts.MaterialCost);
        Assert.Equal(300m, amounts.MaterialSell);
        Assert.Equal(60m, amounts.WorkCost);
        Assert.Equal(100m, amounts.WorkSell);
        Assert.Equal(100m, amounts.MaterialMargin);
        Assert.Equal(40m, amounts.WorkMargin);
        Assert.Equal(140m, amounts.Margin);
        var renamed = SqlServerCostSummary.PreviewCell(data, [1L], "name", "Демонтаж");
        Assert.Equal(amounts, renamed.Amounts);
    }

    [Fact]
    public void ExtraArticlesDoNotPolluteMaterialOrWorkMargins()
    {
        var rows = SqlServerCostSummary.FinalizeRows([Raw("Монтаж")]);
        var data = new CostSummaryData([(1L, "П1", false)], rows,
            [("Транспорт", 20m, 30m, "trans"), ("ПНР", 10m, 15m, "pnr"),
             ("Прочие", 5m, 0m, "other")], [], 100m);
        Assert.Equal(295m, data.TotalCost);
        Assert.Equal(445m, data.TotalSell);
        Assert.Equal(150m, data.Amounts.Margin);
        Assert.Equal(100m, data.Amounts.MaterialMargin);
        Assert.Equal(40m, data.Amounts.WorkMargin);
        var grid = CostSummaryPresentation.Build(data);
        var total = Assert.Single(grid.Where(r => r.IsTotal));
        Assert.Equal(data.TotalCost, total.TotalCost);
        Assert.Equal(data.TotalSell, total.TotalSell);
        Assert.Equal(200m, total.MatCost);
        var preview = SqlServerCostSummary.PreviewCell(data, [], "t_cost", "25");
        Assert.Single(preview.Extra.Where(e => e.Kind == "trans"));
        Assert.Equal(300m, preview.TotalCost);
    }

    [Theory]
    [InlineData("sum", 250)]
    [InlineData("percent", 75)]
    [InlineData("systems", 180)]
    [InlineData("pos", 100)]
    public void DocumentSmrIsUsedOnceAndPositionSmrRemainsVisible(string mode, int smr)
    {
        var rows = SqlServerCostSummary.FinalizeRows([Raw("Монтаж")]);
        var totals = Totals.CalculateOne(new TagRules(),
            new TotalsContract(1, "kp", "", 0m, mode, 250m, 25m, 0m, 0m),
            [new TotalsSystem(1, 180m)],
            [new TotalsPosition(1, 2m, 150m, 50m, false, false)], 1);
        Assert.Equal(smr, totals.Smr);
        var data = new CostSummaryData([(1L, "П1", false)], rows, [], [], smr)
            { DocumentTotals = totals };
        Assert.Equal(100m, data.Amounts.WorkSell);
        Assert.Equal(smr, data.Amounts.DocumentWorkSell);
        Assert.Equal(300m + smr, data.TotalSell);
        Assert.Equal(40m + smr, data.Amounts.Margin);
        Assert.Equal(400m, data.Amounts.PositionSell);
    }

    [Theory]
    [InlineData("sum", 250)]
    [InlineData("percent", 75)]
    [InlineData("systems", 180)]
    [InlineData("pos", 100)]
    public void AcceptedWorkRetailEditsUseTheSameRowSystemAndTotalsAmounts(string mode,int smr)
    {
        var root=SqlServerCostSummary.FinalizeRow(Raw("Воздуховод"));
        var untouched=SqlServerCostSummary.FinalizeRow(Raw("Монтаж") with {Id=2,SystemId=2});
        var contract=Totals.CalculateOne(new TagRules(),new TotalsContract(1,"kp","",0m,mode,250m,25m,0m,0m),
            [new TotalsSystem(1,180m)],[new TotalsPosition(1,2m,150m,50m,false,false)],1);
        var data=new CostSummaryData([(1,"П1",false),(2,"П2",false)],
            SqlServerCostSummary.OwnFinancialRows([root,untouched],default),[],[],smr){DocumentTotals=contract};
        SqlWriteChange Change(string field,double before,double after)=>new(new(SqlWriteEntity.Position,1,field),SqlWriteValue.From(before),SqlWriteValue.From(after));
        var rows=SqlServerCostSummary.PreparedMoneyRows(data,[1],[Change("work_cost",30,34.125),Change("work_sell",50,73.125)]);
        Assert.True(SqlServerCostSummary.CompleteSummaryMoneyScope([Change("work_cost",30,34.125),Change("work_sell",50,73.125)],rows,out var fixedContract));
        Assert.True(fixedContract);
        var next=Assert.IsType<CostSummaryData>(SqlServerCostSummary.OverlaySummaryMoney(data,[rows],CostMissingPrice.None,out _,default));
        Assert.Equal(68.25m,next.Rows[0].WCost); Assert.Equal(146.25m,next.Rows[0].WSell);
        Assert.Same(untouched,next.Rows[1]);
        var snapshot=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(CostSummaryAmounts.PrepareSnapshot(data),next));
        Assert.Equal(CostSummaryAmounts.Calculate(next),snapshot.Amounts);
        // A plain borrowed array has no predecessor proof. The production
        // projection must fully prepare it instead of claiming a sparse delta.
        var borrowed=data with {Rows=data.Rows.ToArray()};
        var borrowedNext=Assert.IsType<CostSummaryData>(SqlServerCostSummary.OverlaySummaryMoney(borrowed,[rows],CostMissingPrice.None,out _,default));
        Assert.Null(CostSummaryAmounts.TryUpdateSnapshot(CostSummaryAmounts.PrepareSnapshot(borrowed),borrowedNext));
        Assert.Equal(snapshot.Amounts,CostSummaryAmounts.PrepareSnapshot(borrowedNext).Amounts);
        var systems=CostSummaryPresentation.Build(next).Where(r=>r.IsSystem).ToArray();
        Assert.Equal(68.25m,systems[0].WorkCost); Assert.Equal(146.25m,systems[0].WorkSell);
        Assert.Equal(untouched.WCost,systems[1].WorkCost); Assert.Equal(untouched.WSell,systems[1].WorkSell);
        var totals=SqlServerCostTotals.ProjectTotals(snapshot.Amounts,contract,0,false,false,false,0,0,0,0,0,0,0);
        var work=Assert.Single(totals.Lines.Where(r=>r.Key=="smr"));
        Assert.Equal(snapshot.Amounts.WorkCost,work.Cost);
        Assert.Equal((decimal)smr,work.Sell); // contractual SMR, never retail WSell
    }

    [Fact]
    public void OnePassAmountsMatchIndependentSumsAndFreshPreview()
    {
        var rows = SqlServerCostSummary.FinalizeRows(Enumerable.Range(1, 2501)
            .Select(i => Raw("Позиция", i / 100m) with { Id = i, UCost = i % 2 == 0 ? 0.015m : null }));
        var data = new CostSummaryData([(1L, "П1", false)], rows,
            [("Материалы", 2m, 3m, "mat"), ("Работы", 4m, 5m, "works"),
             ("Транспорт", 6m, 7m, "trans")], [], 123m);
        var expected = new CostSummaryAmounts(rows.Sum(r => r.MCost) + 2m,
            rows.Sum(r => r.MSell) + 3m, rows.Sum(r => r.WCost) + 4m,
            rows.Sum(r => r.WSell) + 5m, 6m, 7m, rows.Sum(r => r.MSell) + 3m, 123m);
        Assert.Equal(expected, data.Amounts);
        var next = SqlServerCostSummary.PreviewCell(data, [1L], "m_ucost", "100");
        Assert.Equal(expected.MaterialCost + 1m, next.Amounts.MaterialCost);
        Assert.Equal(expected, data.Amounts);
    }

    [Fact]
    public void UnchangedFinancialInputsReuseAmountsAfterTextEditsOnly()
    {
        var rows = SqlServerCostSummary.FinalizeRows(Enumerable.Range(1, 2501)
            .Select(i => Raw("Позиция") with { Id = i }));
        var data = new CostSummaryData([(1L, "П1", false)], rows,
            [("Транспорт", 5m, 10m, "trans")], [], 123m);
        var amounts = data.Amounts;
        foreach (var (column, text) in new[] { ("name", "Монтаж"), ("unit", "м2"), ("supplier", "Новый") })
        {
            var next = SqlServerCostSummary.PreviewCell(data, [2501L], column, text);
            Assert.NotSame(data, next);
            Assert.Same(amounts, CostSummaryAmounts.TryReuseUnchanged(data, amounts, next));
            Assert.Equal(next.Amounts, amounts);
        }
        var changed = SqlServerCostSummary.PreviewCell(data, [2501L], "m_uprice", "155");
        Assert.Null(CostSummaryAmounts.TryReuseUnchanged(data, amounts, changed));
        Assert.Null(CostSummaryAmounts.TryReuseUnchanged(data, amounts, data with { SmrContract = 124m }));
        Assert.Null(CostSummaryAmounts.TryReuseUnchanged(data, amounts,
            SqlServerCostSummary.PreviewCell(data, [], "t_sell", "11")));
        Assert.Null(CostSummaryAmounts.TryReuseUnchanged(data, amounts, data with { Rows = rows.Skip(1).ToArray() }));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            CostSummaryAmounts.TryReuseUnchanged(data, amounts, data, cancel.Token));
    }

    [Fact]
    public void SequentialOwnedPreviewsReuseOnlyUnchangedMoney()
    {
        var rows = SqlServerCostSummary.FinalizeRows(Enumerable.Range(1, 2501)
            .Select(i => Raw("Позиция") with { Id = i }));
        var data = new CostSummaryData([(1L, "П1", false)], rows, [], [], 123m);
        var first = SqlServerCostSummary.PreviewCell(data, [1L], "m_uprice", "155");
        var amounts = first.Amounts;
        var next = SqlServerCostSummary.PreviewCell(first, [2501L], "supplier", "Новый");
        Assert.Same(amounts, CostSummaryAmounts.TryReuseUnchanged(first, amounts, next));
        Assert.Equal(next.Amounts, amounts);
        Assert.Null(CostSummaryAmounts.TryReuseUnchanged(data, data.Amounts, next));
        var changed = SqlServerCostSummary.PreviewCell(next, [2501L], "m_uprice", "160");
        Assert.Null(CostSummaryAmounts.TryReuseUnchanged(next, amounts, changed));
        Assert.Null(CostSummaryAmounts.TryReuseUnchanged(next, amounts, changed with { Rows = changed.Rows.ToArray() }));
    }

    [Fact]
    public void ExactSparseSnapshotUpdatesAllFourAmountsAndRetainsExtras()
    {
        var rows = SqlServerCostSummary.FinalizeRows(Enumerable.Range(1, 5000)
            .Select(i => Raw("Позиция") with { Id = i }));
        var data = new CostSummaryData([(1L, "П1", false)], rows,
            [("Материалы", 2m, 3m, "mat"), ("Работы", 4m, 5m, "works"),
             ("Транспорт", 6m, 7m, "trans")], [], 123m);
        var first = SqlServerCostSummary.PreviewCell(data, [1L], "m_ucost", "101");
        var snapshot = CostSummaryAmounts.PrepareSnapshot(first);
        Assert.True(snapshot.Exact);
        foreach (var (column, input) in new[] { ("m_ucost", "103.25"), ("m_uprice", "155"),
                     ("w_ucost", "31.5"), ("w_usell", "51"), ("qty", "3.25"), ("supplier", "Север") })
        {
            var next = SqlServerCostSummary.PreviewCell(snapshot.Data, [4999L], column, input);
            var updated = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, next));
            Assert.Equal(next.Amounts, updated.Amounts);
            Assert.True(updated.Exact);
            Assert.Same(next, updated.Data);
            if (column == "supplier") Assert.Same(snapshot.Amounts, updated.Amounts);
            snapshot = updated;
        }
        Assert.Equal(123m, snapshot.Amounts.DocumentWorkSell);
        Assert.Equal(6m, snapshot.Amounts.OtherCost);
        Assert.Equal(7m, snapshot.Amounts.OtherSell);
        Assert.Equal(first.Amounts, CostSummaryAmounts.PrepareSnapshot(first).Amounts);
        Assert.Equal(snapshot.Data.Rows.Count(r => r.NoCost), snapshot.NoCost);

        // A missing-price flag can change without changing any contribution.
        var flags = snapshot.Data with { Rows = CostRowPreview.MapSelected(snapshot.Data.Rows,
            new HashSet<long> { 4999 }, r => r.Id, r => r with { NoCost = !r.NoCost }) };
        var flagDelta = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, flags));
        Assert.Same(snapshot.Amounts, flagDelta.Amounts);
        Assert.True(flagDelta.Exact);
        Assert.Equal(flags.Rows.Count(r => r.NoCost), flagDelta.NoCost);
        Assert.NotEqual(snapshot.NoCost, flagDelta.NoCost);
        var copiedFlags = flags with { Rows = flags.Rows.ToArray() };
        var unprovenFlags = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, copiedFlags));
        Assert.False(unprovenFlags.Exact);
        Assert.Same(snapshot.Amounts, unprovenFlags.Amounts);
        Assert.Equal(flagDelta.NoCost, unprovenFlags.NoCost);
        Assert.Equal(flagDelta.NoCost, CostSummaryAmounts.PrepareSnapshot(flags).NoCost);
        var verified = snapshot.Data with { };
        var rebased = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, verified));
        Assert.Same(snapshot.Amounts, rebased.Amounts);
        Assert.True(rebased.Exact);
        var transport = SqlServerCostSummary.PreviewCell(snapshot.Data, [], "t_sell", "8");
        var transportDelta = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, transport));
        Assert.Equal(transport.Amounts, transportDelta.Amounts);
        Assert.True(transportDelta.Exact);
    }

    [Theory]
    [InlineData("1000000000001")]
    [InlineData("0.000000001")]
    public void UnsafeDecimalAndUnprovenFinancialChangesRequireOrderedCalculation(string value)
    {
        var amount = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        var rows = SqlServerCostSummary.FinalizeRows(Enumerable.Range(1, 2500)
            .Select(i => Raw("Позиция") with { Id = i }));
        var data = new CostSummaryData([(1L, "П1", false)], rows, [], [], 123m);
        var first = data with { Rows = CostRowPreview.MapSelected(data.Rows, new HashSet<long> { 1 },
            r => r.Id, r => r with { Supplier = "Первый" }) };
        var baseline = CostSummaryAmounts.PrepareSnapshot(first);
        var unsafeNext = first with { Rows = CostRowPreview.MapSelected(first.Rows, new HashSet<long> { 2 },
            r => r.Id, r => r with { MCost = amount }) };
        Assert.Null(CostSummaryAmounts.TryUpdateSnapshot(baseline, unsafeNext));
        var unsafeSnapshot = CostSummaryAmounts.PrepareSnapshot(unsafeNext);
        Assert.False(unsafeSnapshot.Exact);
        var edited = SqlServerCostSummary.PreviewCell(unsafeNext, [3L], "m_uprice", "151");
        Assert.Null(CostSummaryAmounts.TryUpdateSnapshot(unsafeSnapshot, edited));
        var copied = first with { Rows = first.Rows.ToArray() };
        var unproven = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(baseline, copied));
        Assert.False(unproven.Exact);
        Assert.Equal(copied.Amounts, unproven.Amounts);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => CostSummaryAmounts.PrepareSnapshot(first, cancel.Token));
        Assert.Throws<OperationCanceledException>(() => CostSummaryAmounts.TryUpdateSnapshot(baseline, unsafeNext, cancel.Token));
    }

    [Fact]
    public void ReportedInstallationRowKeepsBothColumns()
    {
        var raw = Raw("Монтаж вентиляционной системы", 3.75m) with
            { UCost = 123123m, UPrice = 123m, UWcost = 312m, UWsell = 4155.84m };
        var row = Assert.Single(SqlServerCostSummary.FinalizeRows([raw]));
        Assert.Equal(461711.25m, row.MCost);
        Assert.Equal(461.25m, row.MSell);
        Assert.Equal(1170m, row.WCost);
        Assert.Equal(15584.40m, row.WSell);
        Assert.Equal(16045.65m, row.TotalSell);
        Assert.Equal(-446835.60m, row.TotalMargin);
    }
    private sealed class CountingRows(IReadOnlyList<CostSummaryRow> rows) : IReadOnlyList<CostSummaryRow>
    {
        internal int Visits { get; set; }
        public int Count => rows.Count;
        public CostSummaryRow this[int index] { get { Visits++; return rows[index]; } }
        public IEnumerator<CostSummaryRow> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void ExtraArticleAndDocumentTotalChangesDoNotVisitUnchanged5000Rows()
    {
        var rows = new CountingRows(SqlServerCostSummary.FinalizeRows(Enumerable.Range(1, 5000)
            .Select(i => Raw("Позиция") with { Id = i })));
        var original = new CostSummaryData([], rows,
            [("Материалы", 2m, 3m, "mat"), ("Работы", 4m, 5m, "works"),
             ("Транспорт", 6m, 7m, "trans"), ("Прочие", 10m, 0m, "other")], [], 123m);
        var snapshot = CostSummaryAmounts.PrepareSnapshot(original);
        Assert.Equal(5000, rows.Visits);
        Assert.Equal(0, snapshot.NoCost);
        rows.Visits = 0;
        Assert.Equal(snapshot.Amounts, CostSummaryAmounts.CalculateForTotals(original, default, out var missing));
        Assert.Equal(snapshot.NoCost, missing);
        Assert.Equal(5000, rows.Visits);
        rows.Visits = 0;
        var next = original with { Extra = [("Работы", 8m, 9m, "works"), ("Транспорт", 0m, 7m, "trans"),
            ("Непредвиденные", 15m, 0m, "reserve"), ("Материалы", 3m, 4m, "mat")], SmrContract = 456m };
        var updated = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, next));
        Assert.Equal(0, rows.Visits);
        Assert.True(updated.Exact);
        Assert.Equal(snapshot.NoCost, updated.NoCost);
        Assert.Equal(456m, updated.Amounts.DocumentWorkSell);
        Assert.Equal(next.Amounts, updated.Amounts);
        Assert.Equal(original.Amounts, snapshot.Amounts);
    }

    [Fact]
    public void SparseRowAndExtraChangesShareExistingExactCalculation()
    {
        var data = new CostSummaryData([], SqlServerCostSummary.FinalizeRows(Enumerable.Range(1, 2500)
            .Select(i => Raw("Позиция") with { Id = i })), [], [], 123m);
        var first = SqlServerCostSummary.PreviewCell(data, [1L], "w_ucost", "42");
        var snapshot = CostSummaryAmounts.PrepareSnapshot(first);
        var next = SqlServerCostSummary.PreviewCell(first, [2500L], "m_ucost", "23.5") with
            { Extra = [("Материалы", 1.25m, 1.5m, "mat"), ("Работы", 3.75m, 4.5m, "works"),
                ("Транспорт", 12m, 15m, "trans")] };
        var updated = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, next));
        Assert.Equal(next.Amounts, updated.Amounts);
        Assert.True(updated.Exact);
        var cleared = next with { Extra = [] };
        Assert.Equal(cleared.Amounts, CostSummaryAmounts.TryUpdateSnapshot(updated, cleared)!.Amounts);
    }

    [Fact]
    public void ChangedExtrasOutsideBoundOrExactProofRequireFullCalculation()
    {
        var data = new CostSummaryData([], [Assert.Single(SqlServerCostSummary.FinalizeRows([Raw("Позиция")]))],
            [], [], 123m);
        var snapshot = CostSummaryAmounts.PrepareSnapshot(data);
        Assert.Null(CostSummaryAmounts.TryUpdateSnapshot(snapshot,
            data with { Extra = [("Непроверенный", 0.000000001m, 0m, "other")] }));
        Assert.Null(CostSummaryAmounts.TryUpdateSnapshot(snapshot,
            data with { Extra = Enumerable.Repeat(("Статья", 1m, 0m, "other"), 65).ToArray() }));
        Assert.Null(CostSummaryAmounts.TryUpdateSnapshot(snapshot,
            data with { Rows = data.Rows.ToArray(), Extra = [("Транспорт", 1m, 0m, "trans")] }));
    }

}
