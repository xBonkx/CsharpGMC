using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryContractPreviewTests
{
    [Theory]
    [InlineData(true, "percent")]
    [InlineData(false, "pos")]
    public void ScopedSummaryPricesAndQuantitiesMatchTheTotalsTab(bool roundAndVatTop, string mode)
    {
        using var settings = new DataTable();
        settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test", roundAndVatTop ? """{"round_rows":true,"vat_top":true}""" : "{}");
        using var reader = settings.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(5, "kp", "test", 22m, mode, 11m, 4.5m, 5m, 9m, 2.5m);
        TotalsSystem[] systems = [new(7, 0m)];
        var row = new EstimateRow(RowKind.Position, 1, 1, 9, false, "1", "Клапан", "шт",
            3m, 1.005m, 3.02m, null, false, "") { SystemId = 7, WorkPrice = .125m };
        var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "П1", "", 0, 0, 0, null, false, "") { SystemId = 7 };
        ContractTotals Total(decimal qty, decimal price) => Totals.CalculateOne(rules, terms, systems,
            [new(7, qty, price, .125m, false, false)], 1);
        var before = Total(row.Qty, row.Price);
        var estimate = new EstimateDocument(5, "", "", "", "", "test", 22m, roundAndVatTop, false, "",
            1, 1, [section, row], [row], before)
        {
            SmrMode = mode, SmrPercent = terms.SmrPercent, RoundRows = roundAndVatTop,
            Statistics = new(before.Materials, before.Smr, 0m)
        };
        var material = new CostSummaryRow(9, 7, "Клапан", "шт", 3, "", 6m, 3.02m, 0m, 0m,
            false, false, true, true, 2m, 1.005m, null, null, false, 2m, false, false);
        var summary = new CostSummaryData([], [material], [], [], before.Smr) { DocumentTotals = before };
        SqlWriteChange Change(string field, double expected, double desired) =>
            new(new(SqlWriteEntity.Position, 9, field), SqlWriteValue.From(expected), SqlWriteValue.From(desired));
        var quantity = Change("qty", 3, 5.555);
        var price = Change("price", 1.005, 42.025);
        IReadOnlyList<SqlWriteChange>[] edits = [[quantity], [price]];
        EstimateDocument? shared = null;
        var actual = SqlServerCostSummary.PreviewContract(estimate, summary, edits, default, share: doc => shared = doc);
        Assert.NotNull(shared);
        var delta = Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(estimate, shared, edits, default));
        var projected = Assert.IsType<CostSummaryData>(delta.Summary(summary,default));
        Assert.Equal(5.555m, projected.Rows[0].Qty);
        Assert.Equal(42.025m, projected.Rows[0].UPrice);
        Assert.Equal(actual, projected.DocumentTotals);
        var prior = CostSummaryAmounts.PrepareSnapshot(summary);
        var expected = CostSummaryAmounts.PrepareSnapshot(projected);
        foreach (var basis in new CostSummaryAmounts.Snapshot?[] { null, prior })
        {
            var prepared = Assert.IsType<CostSummaryAmounts.Snapshot>(delta.ProjectSummary(summary, basis, default));
            Assert.Equal(actual, prepared.Data.DocumentTotals);
            Assert.Equal(expected.Amounts, prepared.Amounts);
            Assert.Equal(expected.NoCost, prepared.NoCost);
        }
        Assert.Equal(3m, summary.Rows[0].Qty);
        var editor = new GmcSmeta.App.EditableEstimateRow(row);
        var owns = true;
        var release = editor.ShareCostPrice(null, () => owns, delta.Positions[9].After);
        Assert.Equal(EstimateVisualPolicy.Quantity(5.555m), editor.PreviewQtyText);
        Assert.Equal(EstimateVisualPolicy.Money(42.025m), editor.PreviewPriceText);
        Assert.Equal(5.555m * .125m, editor.DisplayWorkAmount);
        owns = false;
        Assert.Equal(editor.QtyText,editor.PreviewQtyText);
        release();
        Assert.Null(AcceptedMoneyImage.Create(estimate, shared, [[Change("qty",4,5.555)], [price]],default));
        Assert.Null(AcceptedMoneyImage.Create(estimate with {Locked=true}, shared, edits,default));
        Assert.Null(AcceptedMoneyImage.Create(estimate, shared, [..edits,[price]],default));
        Assert.NotNull(AcceptedMoneyImage.Create(estimate,shared,[[Change("qty",3,4)], [Change("qty",4,5.555)], [price]],default));
        Assert.Throws<OperationCanceledException>(() => AcceptedMoneyImage.Create(estimate,shared,edits,new(true)));
        var canonical = Total(5.555m, 42.025m);
        Assert.Equal(canonical, actual);
        var figures = SqlServerCostTotals.ProjectTotals(summary.Amounts, canonical, 0, roundAndVatTop,
            false, false, 0, terms.Pnr, 0, terms.Transport, 0, 0, 0);
        Assert.Equal(figures.Total, actual!.Total);
        Assert.Equal(actual.Materials, figures.Lines.Single(l => l.Key == "mat").Sell);
        Assert.Equal(actual.Smr, figures.Lines.Single(l => l.Key == "smr").Sell);
        Assert.Equal(actual.DiscountPercent, figures.DiscountPercent);
        Assert.Equal(SqlServerCostTotals.DisplayVat(actual, roundAndVatTop), figures.Vat);
        Assert.Equal(before, summary.DocumentTotals);
        Assert.Equal(before, estimate.Totals);
        Assert.Equal(Total(3m, 42.025m), SqlServerCostSummary.PreviewContract(estimate, summary, [[price]], default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate, summary, [[Change("price", 2, 4)]], default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate, summary, [[price], [price]], default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate, summary, [[price, Change("area_manual", 0, 1)]], default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate, summary with { DocumentTotals = canonical }, edits, default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate with { MoneyFromStages = true }, summary, edits, default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate with { Locked = true }, summary, edits, default));
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.PreviewContract(estimate, summary, edits, new(true)));
    }
}
