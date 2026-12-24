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

    [Theory]
    [InlineData("sum", true, false)]
    [InlineData("percent", true, false)]
    [InlineData("pos", true, false)]
    [InlineData("systems", true, false)]
    [InlineData("sum", false, true)]
    [InlineData("percent", false, true)]
    [InlineData("pos", false, true)]
    [InlineData("systems", false, true)]
    public void DependentOrdinaryMoneyIsIdenticalAcrossBothTabsAndNativeReadback(string mode, bool roundRows, bool vatTop)
    {
        using var settings = new DataTable();
        settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test", $"{{\"round_rows\":{roundRows.ToString().ToLowerInvariant()},\"vat_top\":{vatTop.ToString().ToLowerInvariant()}}}");
        using var reader = settings.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(5, "kp", "test", 22m, mode, 11m, 4.5m, 5m, 9m, 2.5m);
        TotalsSystem[] systems = [new(7, 23.125m)];
        var row = new EstimateRow(RowKind.Position, 1, 1, 9, false, "1", "Клапан", "шт",
            3m, 1.005m, Money.Amount(3m,1.005m), 2m, false, "") { SystemId=7, WorkPrice=.125m };
        var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "П1", "", 0, 0, row.Amount, null, false, "")
            { SystemId=7, SystemSmrBasis=(23.125m,null) };
        ContractTotals Total(decimal qty, decimal price) => Totals.CalculateOne(rules, terms, systems,
            [new(7, qty, price, .125m, false, false)], 1);
        var before = Total(row.Qty,row.Price);
        var estimate = new EstimateDocument(5,"","","","","test",22m,vatTop,false,"",1,1,
            [section,row],[row],before)
        {
            RoundRows=roundRows, RowRounding=rules.RowRounding("test"),
            SmrMode=mode, SmrPercent=terms.SmrPercent, Statistics=EstimateReader.Statistics(before)
        };
        var costRow = new CostSummaryRow(9,7,row.Name,row.Unit,row.Qty,"",6m,row.Amount,0m,0m,
            false,false,true,true,2m,row.Price,null,null,false,2m,false,false);
        var summary = new CostSummaryData([(7L,"П1",false)],[costRow],[],[],before.Smr)
            { DocumentTotals=before, RoundClientRows=roundRows, RowRounding=estimate.RowRounding };
        var material = new CostMaterialsPosition(9,7,null,row.Name,row.Unit,row.Qty,row.Price,2m,null,"","","",false);
        var materials = new CostMaterialsData([(7L,"П1",false,null)],[material],before.Transport,null,false);
        var native = new Totals.ClientRow(9,7,row.Qty,row.Price,.125m)
            { Native=Totals.NativeClientValues.Read((double)row.Qty,(double)row.Price,.125d) };
        var confirmed = Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,roundRows,vatTop,
            23.125m,1,[native],before));
        SqlWriteChange Edit(string field, double expected, double desired) =>
            new(new(SqlWriteEntity.Position,9,field),SqlWriteValue.From(expected),SqlWriteValue.From(desired));
        var qty = Edit("qty",3d,5.555d); var price = Edit("price",1.005d,42.025d);
        foreach (var firstMaterials in new[] { true, false })
        foreach (var order in new[] { new[] { qty,price }, new[] { price,qty } })
        {
            var document=estimate; var ms=materials; var ss=summary; var basis=confirmed;
            var useMaterials=firstMaterials;
            // Same row, both edit orders and both cross-tab directions, followed by own inverse.
            foreach(var change in order.Concat(order.Reverse().Select(c=>c with { Expected=c.Desired, Desired=c.Expected })))
            {
                EstimateDocument? next=null;
                var actual=useMaterials ? SqlServerCostSummary.PreviewMaterialsContract(document,ms,[[change]],default,share:d=>next=d)
                    : SqlServerCostSummary.PreviewContract(document,ss,[[change]],default,share:d=>next=d);
                var shared=Assert.IsType<EstimateDocument>(next);
                Assert.Same(shared.Totals,actual);
                var projected=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(document,shared,[[change]],default));
                // Materials and Summary consume the same prepared document image; never calculate
                // a second contract total from their displayed purchase or grouped amounts.
                ms=Assert.IsType<CostMaterialsData>(projected.Materials(ms,default));
                ss=Assert.IsType<CostSummaryData>(projected.Summary(ss,default));
                Assert.Same(shared.Totals,ss.DocumentTotals);
                var r=shared.PositionsInOrder.Single();
                Assert.Equal((r.Qty,r.Price),(ms.Positions[0].Qty,ms.Positions[0].Price));
                Assert.Equal((r.Qty,r.Price),(ss.Rows[0].Qty,ss.Rows[0].UPrice));
                Assert.Equal(Total(r.Qty,r.Price),actual);
                // Match the exact raw expected/desired FLOAT and use the same canonical native
                // terminal delta as SqlFinancialArticleSnapshot, not the presentation values alone.
                var shown=new Totals.ClientRow(r.Id,r.SystemId,r.Qty,r.Price,.125m);
                Assert.True(basis.TryProjectLiteral(change,shown,out var observed));
                var mask=change.Target.Field=="qty" ? SqlPositionFeedFields.Quantity : SqlPositionFeedFields.SalePrice;
                basis=Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(new Dictionary<long,SqlPositionFeedFields>{{r.Id,mask}},
                    new Dictionary<long,Totals.ClientRow>{{r.Id,observed}},default));
                Assert.Equal(actual,basis.Document);
                document=shared; useMaterials=!useMaterials;
            }
            Assert.Equal(before,document.Totals);
            Assert.Equal(before,ss.DocumentTotals);
            Assert.Equal(row.Qty,ms.Positions[0].Qty); Assert.Equal(row.Price,ms.Positions[0].Price);
            IReadOnlyList<SqlWriteChange>[] pair=order.Select(c=>(IReadOnlyList<SqlWriteChange>)[c]).ToArray();
            Assert.Equal(Total(5.555m,42.025m),SqlServerCostSummary.PreviewMaterialsContract(estimate,materials,pair,default));
            Assert.Equal(Total(5.555m,42.025m),SqlServerCostSummary.PreviewContract(estimate,summary,pair,default));
        }
        // An identical document total/checkpoint is insufficient when the source's actual
        // affected row has changed, disappeared, moved, or is no longer unique.
        foreach(var changed in new CostSummaryData[] {
            summary with { Rows=[costRow with { Qty=4m }] }, summary with { Rows=[costRow with { UPrice=2m }] },
            summary with { Rows=[costRow with { SystemId=8 }] }, summary with { Rows=[] }, summary with { Rows=[costRow,costRow] } })
            Assert.Null(SqlServerCostSummary.PreviewContract(estimate,changed,[[qty],[price]],default));
        foreach(var changed in new CostMaterialsData[] {
            materials with { Positions=[material with { Qty=4m }] }, materials with { Positions=[material with { Price=2m }] },
            materials with { Positions=[material with { SystemId=8 }] }, materials with { Positions=[] }, materials with { Positions=[material,material] } })
            Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate,changed,[[qty],[price]],default));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate,summary with { RowRounding=default(TagRules.RoundRowsDecision) },[[price]],default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate,materials with { Locked=true },[[price]],default));
        Assert.Equal(before,confirmed.Document);
    }

}
