using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSiblingContractPreviewTests
{
    private static SqlServerCostSummary.MaterialsComponentInput Quantity(int child, double before, double after, int parent = 1)
    {
        var none = SqlWriteValue.From(null);
        return new(child, parent,
            [new(new(SqlWriteEntity.Position, child, "qty"), SqlWriteValue.From(before), SqlWriteValue.From(after)),
             new(new(SqlWriteEntity.Position, child, "formula_qty"), none, none)]);
    }

    private sealed record Fixture(EstimateDocument Estimate, CostMaterialsData Materials,
        Func<IEnumerable<EstimateRow>, ContractTotals> Canonical);

    private static Fixture Sample(bool vatTop)
    {
        using var settings = new DataTable();
        settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test", vatTop ? """{"round_rows":true,"vat_top":true}""" : "{}");
        using var reader = settings.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new TotalsContract(8, "kp", "test", 22m, vatTop ? "percent" : "pos", 9m, 4.5m, 7m, 3m, 2.5m);
        var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "П1", "", 0, 0, 0, null, false, "") { SystemId = 3 };
        EstimateRow Row(int id, string name, int? parent, decimal qty, decimal price, decimal plan) =>
            new(RowKind.Position, parent is null ? 1 : 2, id, id, parent.HasValue, id.ToString(), name, "шт",
                qty, price, Money.Round2(qty * price), plan, false, "")
                { SystemId = 3, ParentPositionId = parent, WorkPrice = parent is null ? 2.015m : 51m };
        EstimateRow[] rows = [Row(1, "Насос", null, 3m, 27.015m, 7m), Row(2, "Хомут", 1, 2m, 90m, 1.75m),
            Row(3, "Винт", 1, 4m, 80m, 9.5m), Row(4, "Гайка", 1, 6m, 70m, 1.25m), Row(5, "Клапан", null, 5m, 11m, 3.5m)];
        ContractTotals Total(IEnumerable<EstimateRow> r) => Totals.CalculateOne(rules, terms, [new(3, 0m)],
            r.Select(p => new TotalsPosition(p.SystemId, p.Qty, p.Price, p.WorkPrice!.Value, p.OutOfKp, p.IsSub)).ToArray(), rows.Length);
        var before = Total(rows);
        var estimate = new EstimateDocument(8, "", "", "", "", "test", 22m, vatTop, false, "",
            1, rows.Length, [section, .. rows], rows, before)
            { RoundRows = vatTop, SmrMode = terms.SmrMode, SmrPercent = terms.SmrPercent, Statistics = new(before.Materials, before.Smr, 0m) };
        var materials = new CostMaterialsData([], rows.Select(r => new CostMaterialsPosition(
            r.Id, r.SystemId, r.ParentPositionId, r.Name, r.Unit, r.Qty, r.Price, r.PurchasePrice,
            r.Id == 3 ? 2.25m : null, "", "", "", false)).ToArray(), terms.Transport, null, false);
        return new(estimate, materials, Total);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneOrTwoSiblingQuantitiesUseTheCompleteFamilyAndKeepContractPayable(bool vatTop)
    {
        var (estimate, materials, canonical) = Sample(vatTop);
        var a = Quantity(2, 2, 5);
        var b = Quantity(3, 4, 2);
        var old = materials.Positions;
        // The invoice of child 3 is authoritative for purchase tiles; its plan is deliberately different.
        var next = materials with { Positions = old.Select(p => p.Id switch
            { 2 => p with { Qty = 5m }, 3 => p with { Qty = 2m }, _ => p }).ToArray() };
        var changed = MaterialsKpPatchPlan.TryCreate(materials, next, 2, "kp");
        var delta = MaterialsTileTotals.TryApplyExactTotalDelta(MaterialsTileTotals.CountSnapshot(old), changed!);
        Assert.Equal(MaterialsTileTotals.Count(next.Positions), delta!.Total);
        var baseline = MaterialsTileTotals.Count(old);
        Assert.Equal(baseline.Cost + 3m * 1.75m - 2m * 2.25m, delta.Total.Cost);
        Assert.Equal(baseline.Rev, delta.Total.Rev);
        Assert.Equal(baseline.Cov, delta.Total.Cov);
        var expected = canonical(estimate.PositionsInOrder.Select(p => p.Id switch
            { 2 => p with { Qty = 5m }, 3 => p with { Qty = 2m }, _ => p }));
        Assert.Equal(estimate.Totals, expected);
        Assert.Equal(expected, SqlServerCostSummary.PreviewMaterialsComponentFamily(estimate, materials, [a], default));
        var both = SqlServerCostSummary.PreviewMaterialsComponentFamily(estimate, materials, [b, a], default);
        Assert.Equal(expected, both);
        var totalsTab = SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,expected.Materials,expected.Smr),
            expected, 0, vatTop, false, false, 0, expected.Pnr, 0, expected.Transport, 0, 0, 0);
        Assert.Equal(totalsTab.Total, both!.Total);
        Assert.Equal(totalsTab.Vat, SqlServerCostTotals.DisplayVat(both, vatTop));
        Assert.Equal(totalsTab.DiscountPercent, both.DiscountPercent);
        Assert.Equal(expected, SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [a.Changes], default, (2,1)));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate, materials, [a.Changes], default)); // no typed owner
        Assert.Equal(2m, old[1].Qty);
        Assert.Equal(4m, estimate.PositionsInOrder[2].Qty);
    }

    [Fact]
    public void UnseenSiblingMustAgreeOnBothSidesAndCannotBeNestedMovedOrDuplicated()
    {
        var (e, m, _) = Sample(false);
        var a = Quantity(2, 2, 3);
        var b = Quantity(3, 4, 5);
        var untouched = m.Positions[3];
        ContractTotals? With(IEnumerable<CostMaterialsPosition> p) =>
            SqlServerCostSummary.PreviewMaterialsComponentFamily(e, m with { Positions = p.ToArray() }, [a, b], default);
        foreach (var bad in new[] { untouched with { ParentId = 3 }, untouched with { ParentId = null },
            untouched with { Qty = 7m }, untouched with { Price = 71m }, untouched with { Plan = 8m },
            untouched with { IsAreaSummary = true }, untouched with { SystemId = 4 }, untouched with { Name = "Смена" } })
            Assert.Null(With(m.Positions.Select(p => p.Id == untouched.Id ? bad : p)));
        Assert.Null(With(m.Positions.Where(p => p.Id != untouched.Id)));
        Assert.Null(With(m.Positions.Append(untouched)));
        Assert.Null(With(m.Positions.Append(untouched with { Id = 6 })));
        Assert.Null(With(m.Positions.Append(untouched with { Id = 6, ParentId = 4 })));
        var estimates = e.Rows.Select(r => !r.IsSystem && r.Id == 4 ? r with { ParentPositionId = 2 } : r).ToArray();
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e with { Rows = estimates }, m, [a, b], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e, m, [a, a], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e, m, [a, b with { Parent = 5 }], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e, m, [a, Quantity(3, 8, 5)], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e, m, [], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e with { MoneyFromStages = true }, m, [a, b], default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e, m with { Locked = true }, [a, b], default));
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.PreviewMaterialsComponentFamily(e, m, [a, b], new(true)));
    }
}
