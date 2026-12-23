using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsContractGroupPreviewTests
{
    [Theory]
    [InlineData(true, "percent")]
    [InlineData(false, "pos")]
    public void CompleteGroupUsesTheWholeContractNotTheVisibleMaterialSubtotal(bool vatTop, string mode)
    {
        using var settings = new DataTable();
        settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test", vatTop ? """{"round_rows":true,"vat_top":true}""" : "{}");
        using var reader = settings.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(4, "kp", "test", 22m, mode, 11m, 4.5m, 5m, 9m, 2.5m);
        TotalsSystem[] systems = [new(3, 0m)];
        EstimateRow Row(int id, string name, decimal qty, decimal price) =>
            new(RowKind.Position, 1, id, id, false, id.ToString(), name, "шт", qty, price,
                Money.Round2(qty * price), null, false, "") { SystemId = 3, WorkPrice = .125m };
        var first = Row(1, "Клапан", 3m, 1.005m);
        var second = Row(2, "Клапан", 2m, 1.005m);
        var unselected = Row(3, "Муфта", 7m, 9.015m);
        EstimateRow[] rows = [first, second, unselected];
        ContractTotals Total(IEnumerable<EstimateRow> positions) => Totals.CalculateOne(rules, terms, systems,
            positions.Select(r => new TotalsPosition(3, r.Qty, r.Price, r.WorkPrice!.Value, false, false)).ToArray(), 3);
        var before = Total(rows);
        var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "П1", "", 0, 0, 0, null, false, "") { SystemId = 3 };
        var estimate = new EstimateDocument(4, "", "", "", "", "test", 22m, vatTop, false, "",
            1, rows.Length, [section, .. rows], rows, before)
        {
            SmrMode = mode, SmrPercent = terms.SmrPercent, RoundRows = vatTop,
            Statistics = new(before.Materials, before.Smr, 0m)
        };
        var positions = rows.Select(r => new CostMaterialsPosition(r.Id, 3, null, r.Name, "шт", r.Qty, r.Price,
            null, null, "", "", "", false)).ToArray();
        var materials = new CostMaterialsData([], positions, terms.Transport, null, false);
        SqlWriteChange Change(long id, string field, double expected, double desired) =>
            new(new(SqlWriteEntity.Position, id, field), SqlWriteValue.From(expected), SqlWriteValue.From(desired));
        IReadOnlyList<SqlWriteChange> group = [Change(1, "price", 1.005, 2.055), Change(2, "price", 1.005, 2.055)];
        EstimateDocument? shared = null;
        var total = SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [group], default,share: d => shared=d);
        Assert.NotNull(shared);
        var delta = Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(estimate,shared,[group],default));
        var projected = Assert.IsType<CostMaterialsData>(delta.Materials(materials,default));
        Assert.Equal(2.055m,projected.Positions[0].Price);
        Assert.Equal(2.055m,projected.Positions[1].Price);
        Assert.Same(positions[2],projected.Positions[2]);
        Assert.Null(delta.Materials(materials with {Positions=[positions[0]]},default));
        var canonical = Total([first with { Price = 2.055m }, second with { Price = 2.055m }, unselected]);
        Assert.Equal(canonical, total); // includes percent/position SMR, discounts, VAT and unselected rows
        var totalsTab = SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,canonical.Materials,canonical.Smr),
            canonical, 0, vatTop, false, false, 0, terms.Pnr, 0, terms.Transport, 0, 0, 0);
        Assert.Equal(totalsTab.Total, total!.Total);
        Assert.Equal(totalsTab.DiscountPercent, total.DiscountPercent);
        Assert.Equal(SqlServerCostTotals.DisplayVat(total, vatTop), totalsTab.Vat);
        Assert.Equal(before, estimate.Totals);
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials with { Positions = [positions[0]] }, [group], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials with
            { Positions = [positions[0] with { Qty = 19 }, positions[1], positions[2]] }, [group], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials with { TransportAmount = 100 }, [group], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials with { Locked = true }, [group], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [group, group], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials with
            { Positions = [positions[0] with { IsAreaSummary = true }, positions[1], positions[2]] }, [group], default));
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [group], new(true)));
    }
}
