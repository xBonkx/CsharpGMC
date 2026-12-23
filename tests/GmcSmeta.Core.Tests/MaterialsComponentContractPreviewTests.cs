using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsComponentContractPreviewTests
{
    [Theory]
    [InlineData(true, "percent")]
    [InlineData(false, "pos")]
    public void DirectComponentQtyChangesProcurementButNotItsParentOrContract(bool vatTop, string mode)
    {
        using var settings = new DataTable();
        settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test", vatTop ? """{"round_rows":true,"vat_top":true}""" : "{}");
        using var reader = settings.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(4, "kp", "test", 22m, mode, 11m, 4.5m, 5m, 9m, 2.5m);
        TotalsSystem[] systems = [new(3, 0m)];
        var root = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "Клапан", "шт",
            3m, 10.005m, 30.02m, 1.25m, false, "") { SystemId = 3, WorkPrice = .125m };
        var leaf = new EstimateRow(RowKind.Position, 2, 2, 2, true, "1.1", "Шайба", "шт",
            2m, 77m, 154m, 2.75m, false, "") { SystemId = 3, ParentPositionId = 1, WorkPrice = 40m };
        var other = root with { Id = 3, Name = "Муфта", Qty = 4m, Amount = 40.02m };
        EstimateRow[] rows = [root, leaf, other];
        ContractTotals Total(IEnumerable<EstimateRow> r) => Totals.CalculateOne(rules, terms, systems,
            r.Select(p => new TotalsPosition(3, p.Qty, p.Price, p.WorkPrice!.Value, false, p.IsSub)).ToArray(), 3);
        var before = Total(rows);
        var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "П1", "", 0, 0, 0, null, false, "") { SystemId = 3 };
        var estimate = new EstimateDocument(4, "", "", "", "", "test", 22m, vatTop, false, "",
            1, rows.Length, [section, .. rows], rows, before)
        {
            SmrMode = mode, SmrPercent = terms.SmrPercent, RoundRows = vatTop,
            Statistics = new(before.Materials, before.Smr, 0m)
        };
        var positions = rows.Select(r => new CostMaterialsPosition(r.Id, 3, r.ParentPositionId, r.Name, "шт", r.Qty, r.Price,
            r.PurchasePrice, null, "", "", "", false)).ToArray();
        var materials = new CostMaterialsData([], positions, terms.Transport, null, false);
        var qty = new SqlWriteChange(new(SqlWriteEntity.Position, 2, "qty"), SqlWriteValue.From(2d), SqlWriteValue.From(5d));
        var none = SqlWriteValue.From(null);
        var formula = new SqlWriteChange(new(SqlWriteEntity.Position, 2, "formula_qty"), none, none);
        IReadOnlyList<SqlWriteChange> op = [qty, formula];

        var expected = Total([root, leaf with { Qty = 5m }, other]);
        EstimateDocument? shared = null;
        var preview = SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [op], default, (2, 1), share: d => shared=d);
        Assert.NotNull(shared);
        var delta = Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(estimate,shared,[op],default));
        var original = new CostSummaryRow(1,3,root.Name,root.Unit,3,"",9.25m,30.02m,0,0,false,false,true,true,
            1.25m,root.Price,null,null,false,1.25m,true,false) { ComponentCost=5.5m };
        var summary = new CostSummaryData([], [original], [], [],before.Smr)
            {DocumentTotals=before,PlanComponents=[new(2,1,3,null,false)]};
        Assert.Null(delta.Summary(summary,default));
        Assert.Equal(17.50m,delta.Summary(summary,default,materials)!.Rows.Single().MCost);
        Assert.Null(delta.Summary(summary with {PlanComponents=[]},default,materials));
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
        var newTiles = MaterialsTileTotals.Count([positions[0], positions[1] with { Qty = 5m }, positions[2]]);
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
        Assert.Null(WithPositions(positions[0], positions[1], positions[2], positions[1] with { Id = 4, ParentId = 2 }));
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
