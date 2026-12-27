using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryPreviewTests
{
    private static CostSummaryData Data(bool fact = false, decimal qty = 2m, decimal cost = 10m, decimal child = 3m)
    {
        var raw = new CostSummaryRow(1, 1, "Клапан", "шт", qty, "Первый", child, 0, 0, 0,
            false, false, false, false, fact ? 30m : cost, 20, 2, 4, fact, cost, child != 0, false,
            FactPrice: fact ? 30m : null) { ComponentCost = child };
        return new CostSummaryData(new[] { (1L, "Система", false) }, SqlServerCostSummary.FinalizeRows(new[] { raw }),
            new[] { ("Транспорт", 5m, 10m, "trans") }, Array.Empty<string>(), 0);
    }
    [Fact] public void PurchasePreviewUpdatesAmountsAndPreservesComponents()
    {
        var original=Data(); var next=SqlServerCostSummary.PreviewCell(original, new long[]{1}, "m_ucost", "15");
        Assert.Equal(33m,next.Rows[0].MCost); Assert.Equal(23m,original.Rows[0].MCost);
        Assert.Equal(3m,next.Rows[0].ComponentCost);
    }
    [Fact] public void InvoiceCostKeepsPriorityWhenPlanChanges()
    { var next=SqlServerCostSummary.PreviewCell(Data(true),new long[]{1},"m_ucost","15"); Assert.Equal(15,next.Rows[0].Plan); Assert.Equal(63,next.Rows[0].MCost); }
    [Fact] public void QuantityRecomputesBothMaterialsAndWork()
    { var next=SqlServerCostSummary.PreviewCell(Data(),new long[]{1},"qty","3"); Assert.Equal(33,next.Rows[0].MCost); Assert.Equal(60,next.Rows[0].MSell); Assert.Equal(6,next.Rows[0].WCost); Assert.Equal(12,next.Rows[0].WSell); }
    [Fact] public void HalfCentComponentBaseIsNotGuessedFromRoundedTotal()
    { var data=Data(qty:1,cost:0.005m,child:0.01m); var next=SqlServerCostSummary.PreviewCell(data,new long[]{1},"m_uprice","25"); Assert.Equal(0.02m,next.Rows[0].MCost); }
    [Theory] [InlineData("name","Новое")] [InlineData("unit","м2")] [InlineData("supplier","Поставщик")]
    public void TextEditsKeepMoney(string field,string value)
    { var data=Data(); var next=SqlServerCostSummary.PreviewCell(data,new long[]{1},field,value); Assert.Equal(data.TotalSell,next.TotalSell); Assert.Equal(data.TotalCost,next.TotalCost); }
    [Fact] public void TransportChangesDoNotOverwriteOtherExtras()
    { var data=Data(); var next=SqlServerCostSummary.PreviewCell(data,Array.Empty<long>(),"t_sell","99"); Assert.Equal(99,next.Extra[0].Sell); Assert.Equal(5,next.Extra[0].Cost); }
    [Theory]
    [InlineData("m_mcost", "5")]
    [InlineData("t_cost", "5")]
    [InlineData("m_msell", "10")]
    [InlineData("t_sell", "10")]
    public void ExistingTransportNoOpPreservesSnapshot(string column, string value)
    {
        var data = Data();
        Assert.Same(data, SqlServerCostSummary.PreviewCell(data, [], column, value));
        var absent = data with { Extra = new[] { ("Прочее", 2m, 3m, "mat") } };
        var next = SqlServerCostSummary.PreviewCell(absent, [], column, "0");
        Assert.NotSame(absent, next);
        Assert.Equal(absent.Extra[0], next.Extra[0]);
        Assert.Equal(("Транспорт", 0m, 0m, "trans"), next.Extra[1]);
        Assert.Same(absent.Rows, next.Rows);
    }

    [Fact]
    public void OwnedTransportUsesCompletedFoldAndExactNativeOperandWithoutChangingRows()
    {
        var data=Data() with { Extra=[("Прочее",2m,3m,"works"),("Транспорт",5m,10m,"trans")] };
        var baseline=CostSummaryAmounts.PrepareSnapshot(data);
        var cost=SqlWriteValue.From(5d);var sell=SqlWriteValue.From(10d);
        var target=new SqlWriteTarget(SqlWriteEntity.Contract,24,SqlTotalsArticlePolicy.Column(SqlTotalsArticle.TransportCost));
        var after=Assert.IsType<CostSummaryAmounts.Snapshot>(SqlServerCostSummary.PreviewOwnedTransport(baseline,24,cost,sell,
            new(target,cost,SqlWriteValue.From(7.25d))));
        Assert.Same(data.Rows,after.Data.Rows);
        Assert.Equal(data.Extra[0],after.Data.Extra[0]);
        Assert.Equal(("Транспорт",7.25m,10m,"trans"),after.Data.Extra[1]);
        Assert.Equal(CostSummaryAmounts.Calculate(after.Data),after.Amounts);
        Assert.Equal(baseline.Amounts.TotalCost+2.25m,after.Amounts.TotalCost);
        Assert.Equal(baseline.Amounts.DocumentSell,after.Amounts.DocumentSell);
        Assert.Same(data,baseline.Data);Assert.Equal(("Транспорт",5m,10m,"trans"),data.Extra[1]);
    }

    [Fact]
    public void OwnedTransportRefusesUnprovedOwnerValueShapeAndFold()
    {
        var data=Data();var baseline=CostSummaryAmounts.PrepareSnapshot(data);
        var cost=SqlWriteValue.From(5d);var sell=SqlWriteValue.From(10d);
        var target=new SqlWriteTarget(SqlWriteEntity.Contract,24,SqlTotalsArticlePolicy.Column(SqlTotalsArticle.TransportAmount));
        var change=new SqlWriteChange(target,sell,SqlWriteValue.From(25d));
        Assert.Null(SqlServerCostSummary.PreviewOwnedTransport(baseline,25,cost,sell,change));
        Assert.Null(SqlServerCostSummary.PreviewOwnedTransport(baseline,24,cost,SqlWriteValue.From(11d),change));
        Assert.Null(SqlServerCostSummary.PreviewOwnedTransport(baseline,24,SqlWriteValue.From(6d),sell,change));
        Assert.Null(SqlServerCostSummary.PreviewOwnedTransport(baseline,24,cost,sell,change with {Desired=SqlWriteValue.From("wrong")}));
        var duplicate=CostSummaryAmounts.PrepareSnapshot(data with {Extra=[data.Extra[0],data.Extra[0]]});
        Assert.Null(SqlServerCostSummary.PreviewOwnedTransport(duplicate,24,cost,sell,change));
        var unproved=new CostSummaryAmounts.Snapshot(data,baseline.Amounts,false,baseline.NoCost);
        Assert.Null(SqlServerCostSummary.PreviewOwnedTransport(unproved,24,cost,sell,change));
    }

    [Fact]
    public void OwnedTransportNullAndZeroRemainDistinctAndRollbackUsesOriginalFold()
    {
        var data=Data() with {Extra=[("Транспорт",0m,10m,"trans")],Notes=[CostArticleProjection.MissingTransportNote]};
        var baseline=CostSummaryAmounts.PrepareSnapshot(data);
        var rawNull=SqlWriteValue.From(null);var zero=SqlWriteValue.From(0d);var sell=SqlWriteValue.From(10d);
        var target=new SqlWriteTarget(SqlWriteEntity.Contract,24,SqlTotalsArticlePolicy.Column(SqlTotalsArticle.TransportCost));
        var after=Assert.IsType<CostSummaryAmounts.Snapshot>(SqlServerCostSummary.PreviewOwnedTransport(baseline,24,rawNull,sell,new(target,rawNull,zero)));
        Assert.Equal(baseline.Amounts,after.Amounts);Assert.Empty(after.Data.Notes);Assert.Same(data.Rows,after.Data.Rows);
        var reversed=Assert.IsType<CostSummaryAmounts.Snapshot>(SqlServerCostSummary.PreviewOwnedTransport(after,24,zero,sell,new(target,zero,rawNull)));
        Assert.Equal(baseline.Amounts,reversed.Amounts);Assert.Equal(data.Notes,reversed.Data.Notes);Assert.Same(data.Rows,reversed.Data.Rows);
        Assert.Equal(new[]{CostArticleProjection.MissingTransportNote},baseline.Data.Notes);
    }

    [Fact] public void UnchangedPreviewKeepsSnapshotButChangedRowKeepsOtherIdentity()
    {
        var data = Data();
        data = data with { Rows = Enumerable.Range(1, 2501)
            .Select(i => data.Rows[0] with { Id = i }).ToArray() };
        Assert.Same(data, SqlServerCostSummary.PreviewCell(data, [1L], "m_ucost", "10"));
        Assert.Same(data, SqlServerCostSummary.PreviewCell(data, [9999L], "m_ucost", "15"));
        var next = SqlServerCostSummary.PreviewCell(data, [2501L], "m_ucost", "15");
        Assert.NotSame(data, next);
        Assert.Same(data.Rows[0], next.Rows[0]);
        Assert.Same(data.Rows[2499], next.Rows[2499]);
        Assert.Equal(33m, next.Rows[2500].MCost);
        Assert.Equal(23m, data.Rows[2500].MCost);
    }

    [Fact]
    public void SharedPreviewPreservesDuplicateOrderAndSmrMarkupRules()
    {
        var data = Data();
        var original = data.Rows[0];
        data = data with { Rows = new[] { original, original with { Id = 2 }, original with { Qty = 3m } } };
        var next = SqlServerCostSummary.PreviewCell(data, [1L], "m_uprice", "25");
        Assert.Equal(50m, next.Rows[0].MSell);
        Assert.Same(data.Rows[1], next.Rows[1]);
        Assert.Equal(75m, next.Rows[2].MSell);
        var markup = SqlServerCostSummary.PreviewSmrMarkup(data, new HashSet<long> { 1 }, 50m);
        Assert.Equal(3m, markup.Rows[0].UWsell);
        Assert.Same(data.Rows[1], markup.Rows[1]);
        Assert.Equal(9m, markup.Rows[2].WSell);
        Assert.Same(data, SqlServerCostSummary.PreviewSmrMarkup(data, new HashSet<long>(), 50m));
    }

    [Fact]
    public void MixedMarkupUsesPersistedPrecisionAndLeavesUnrelatedAmountsAlone()
    {
        var data = Data();
        var root = data.Rows[0];
        var precise = root with { UWcost = 2.675m, MarkupCostOverride = 2.6750001m };
        var free = root with { Id = 2, UWcost = null };
        var other = root with { Id = 3 };
        data = data with { Rows = [precise, free, other] };

        var next = SqlServerCostSummary.PreviewSmrMarkup(data, new HashSet<long> { 1, 2 }, 0m);

        Assert.Equal(2.68m, next.Rows[0].UWsell);
        Assert.Equal(precise.MCost, next.Rows[0].MCost);
        Assert.Equal(precise.MSell, next.Rows[0].MSell);
        Assert.Same(free, next.Rows[1]);
        Assert.Same(other, next.Rows[2]);
        Assert.Same(data.Extra, next.Extra);

        var edited = SqlServerCostSummary.PreviewCell(data, [1L], "w_ucost", "4");
        var markup = SqlServerCostSummary.PreviewSmrMarkup(edited, new HashSet<long> { 1 }, 50m);
        Assert.Equal(6m, markup.Rows[0].UWsell);
    }

    [Fact]
    public void RepeatedLargeSummaryEditsUseLatestValuesAndAllMatchingIds()
    {
        var data = Data();
        data = data with { Rows = Enumerable.Range(1, 5000)
            .Select(i => data.Rows[0] with { Id = i % 2500 }).ToArray() };
        var first = SqlServerCostSummary.PreviewCell(data, [2499L], "m_ucost", "15");
        var second = SqlServerCostSummary.PreviewCell(first, [2499L], "m_uprice", "25");
        var third = SqlServerCostSummary.PreviewSmrMarkup(second, new HashSet<long> { 2499 }, 50m);
        var edited = third.Rows.Where(r => r.Id == 2499).ToArray();
        Assert.Equal(2, edited.Length);
        Assert.All(edited, row =>
        {
            Assert.Equal(33m, row.MCost);
            Assert.Equal(50m, row.MSell);
            Assert.Equal(6m, row.WSell);
        });
        Assert.Same(second.Rows[0], third.Rows[0]);
    }

    [Fact] public void SeveralPendingEditsOverlayInOrder()
    { var a=SqlServerCostSummary.PreviewCell(Data(),new long[]{1},"m_ucost","15"); var b=SqlServerCostSummary.PreviewCell(a,new long[]{1},"m_uprice","50"); var c=SqlServerCostSummary.PreviewCell(b,new long[]{1},"w_usell","9"); Assert.Equal(33,c.Rows[0].MCost); Assert.Equal(100,c.Rows[0].MSell); Assert.Equal(18,c.Rows[0].WSell); }
}
