using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsComponentContractPreviewTests
{
    [Theory]
    [MemberData(nameof(PartialGroupContractMoneyTests.Terms),MemberType=typeof(PartialGroupContractMoneyTests))]
    public void DirectComponentQtyChangesProcurementButNotItsParentOrContract(string mode,bool roundRows,bool vatTop)
    {
        using var settings = new DataTable();
        settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test",System.Text.Json.JsonSerializer.Serialize(new{round_rows=roundRows,vat_top=vatTop}));
        using var reader = settings.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(4, "kp", "test", 22m, mode, 11.125m, 4.5m, 5m, 9m, 2.5m);
        TotalsSystem[] systems = [new(3, 7.125m)];
        var root = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "Клапан", "шт",
            3m, 10.005m, 30.02m, 1.25m, false, "") { SystemId = 3, WorkPrice = .125m };
        var leaf = new EstimateRow(RowKind.Position, 2, 2, 2, true, "1.1", "Шайба", "шт",
            2m, 77m, 154m, 2.75m, false, "") { SystemId = 3, ParentPositionId = 1, WorkPrice = 40m };
        var other = root with { Id = 3, Name = "Муфта", Qty = 4m, Amount = 40.02m };
        // Old component subtotal is equal in either source order, but the
        // edited subtotal differs by a kopeck if the sibling's tie is first.
        var sibling=leaf with{Id=4,Name="Гайка",Qty=1m,PurchasePrice=.005m};
        EstimateRow[] rows = [root, leaf, sibling, other];
        ContractTotals Total(IEnumerable<EstimateRow> r) => Totals.CalculateOne(rules, terms, systems,
            r.Select(p => new TotalsPosition(3, p.Qty, p.Price, p.WorkPrice!.Value, false, p.IsSub)).ToArray(), rows.Length);
        var before = Total(rows);
        var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "П1", "", 0, 0, 0, null, false, "") { SystemId = 3 };
        var estimate = new EstimateDocument(4, "", "", "", "", "test", 22m, vatTop, false, "",
            1, rows.Length, [section, .. rows], rows, before)
        {
            SmrMode = mode, SmrPercent = terms.SmrPercent, RoundRows = roundRows, RowRounding=rules.RowRounding("test"),
            Statistics = new(before.Materials, before.Smr, 0m)
        };
        var positions = rows.Select(r => new CostMaterialsPosition(r.Id, 3, r.ParentPositionId, r.Name, "шт", r.Qty, r.Price,
            r.PurchasePrice, null, "", "", "", false)).ToArray();
        var materials = new CostMaterialsData([], positions, terms.Transport, null, false);
        var qty = new SqlWriteChange(new(SqlWriteEntity.Position, 2, "qty"), SqlWriteValue.From(2d), SqlWriteValue.From(5d));
        var none = SqlWriteValue.From(null);
        var formula = new SqlWriteChange(new(SqlWriteEntity.Position, 2, "formula_qty"), none, none);
        IReadOnlyList<SqlWriteChange> op = [qty, formula];

        var expected = Total([root, leaf with { Qty = 5m }, sibling, other]);
        EstimateDocument? shared = null;
        var preview = SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [op], default, (2, 1), share: d => shared=d);
        Assert.NotNull(shared);
        var delta = Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(estimate,shared,[op],default));
        var original = new CostSummaryRow(1,3,root.Name,root.Unit,3,"",9.25m,30.02m,0,0,false,false,true,true,
            1.25m,root.Price,null,null,false,1.25m,true,false) { ComponentCost=5.5m };
        var summary = new CostSummaryData([], [original], [], [],before.Smr)
            {DocumentTotals=before,PlanComponents=[new(2,1,3,null,false),new(4,1,3,null,false)],
                RoundClientRows=roundRows,RowRounding=estimate.RowRounding};
        Assert.Null(delta.Summary(summary,default));
        var projectedSummary=Assert.IsType<CostSummaryData>(delta.Summary(summary,default,materials));
        var parent=Assert.Single(projectedSummary.Rows);
        Assert.Equal(17.51m,parent.MCost);
        Assert.Equal(13.76m,parent.ComponentCost);
        Assert.Equal(original.MSell,parent.MSell);
        Assert.Equal(original.Qty,parent.Qty);
        Assert.Equal(original.UPrice,parent.UPrice);
        Assert.Same(delta.Document.Totals,projectedSummary.DocumentTotals);
        Assert.Null(delta.Summary(summary with {PlanComponents=[]},default,materials));
        Assert.Null(delta.Summary(summary with {PlanComponents=summary.PlanComponents.Reverse().ToArray()},default,materials));
        Assert.Null(delta.Summary(summary with {RoundClientRows=!roundRows},default,materials));
        foreach(var stale in new[]{original with{Name="Чужой"},original with{Qty=4m},original with{UPrice=9m},
            original with{Plan=0m},original with{MCost=9m},original with{MSell=30m}})
            Assert.Null(delta.Summary(summary with{Rows=[stale]},default,materials));
        Assert.Null(delta.Summary(summary,default,materials with{Positions=[positions[0],positions[1],positions[3]]}));
        Assert.Null(delta.Summary(summary,default,materials with{Positions=[positions[0],positions[1],positions[2] with{Qty=2m},positions[3]]}));
        Assert.Equal(before, expected);
        Assert.Equal(expected, preview);
        var totalsTab = SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,expected.Materials,expected.Smr),
            expected, 0, vatTop, false, false, 0, terms.Pnr, 0, terms.Transport, 0, 0, 0);
        Assert.Equal(totalsTab.Total, preview!.Total);
        Assert.Equal(totalsTab.DiscountPercent, preview.DiscountPercent);
        Assert.Equal(totalsTab.Vat, SqlServerCostTotals.DisplayVat(preview, vatTop));

        var projected = EstimateEditPreview.TryComponentQuantity(estimate, new(2, "qty", "5"), 1, default);
        Assert.Equal(root, projected!.PositionsInOrder.Single(p => p.Id == 1));
        Assert.Equal(5m, projected.PositionsInOrder.Single(p => p.Id == 2).Qty);
        var oldTiles = MaterialsTileTotals.Count(positions);
        var newTiles = MaterialsTileTotals.Count([positions[0], positions[1] with { Qty = 5m }, positions[2],positions[3]]);
        Assert.Equal(oldTiles.Cost + 8.25m, newTiles.Cost);
        Assert.Equal(oldTiles.Rev, newTiles.Rev);
        Assert.Equal(oldTiles.Cov - oldTiles.Cost - 8.25m, newTiles.Cov - newTiles.Cost);
        Assert.Equal(2m, estimate.PositionsInOrder[1].Qty);

        ContractTotals? WithPositions(params CostMaterialsPosition[] p) => SqlServerCostSummary.PreviewMaterialsContract(
            estimate, materials with { Positions = p }, [op], default, (2, 1));
        Assert.Null(WithPositions(positions[1], positions[2]));
        Assert.Null(WithPositions(positions[0] with { IsAreaSummary = true }, positions[1], positions[2]));
        Assert.Null(WithPositions(positions[0], positions[1] with { Qty = 7m }, positions[2]));
        Assert.Null(WithPositions(positions[0], positions[1] with { SystemId = 9 }, positions[2]));
        Assert.Null(WithPositions(positions[0], positions[1], positions[2], positions[1] with { Id = 4 }));
        Assert.Null(WithPositions(positions[0], positions[1], positions[2], positions[1] with { Id = 5, ParentId = 2 }));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [op], default));
        Assert.Null(EstimateEditPreview.TryCreate(estimate, [new(2, "qty", "5")]));
        Assert.Null(EstimateEditPreview.TryComponentQuantity(estimate, new(1, "qty", "5"), 2, default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [op, op], default, (2, 1)));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials,
            [[qty, formula with { Desired = SqlWriteValue.From("formula") }]], default, (2, 1)));
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.PreviewMaterialsContract(
            estimate, materials, [op], new(true), (2, 1)));
    }
}
