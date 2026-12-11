using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsKpPatchPlanTests
{
    private static CostMaterialsData Data()
    {
        var rows = Enumerable.Range(1, 2501).Select(i =>
            new CostMaterialsPosition(i, i % 3 + 1, null, "row", "шт", 2m, 100m, 10m, null, "", "", "", false)).ToArray();
        return new([(1L, "A", false, (long?)null), (2L, "B", false, (long?)null),
            (3L, "C", false, (long?)null)], rows, 0m, null, false);
    }

    [Fact]
    public void OnePurchaseChangeTargetsOnlyOneRowAndSystem()
    {
        var data = Data();
        var rows = data.Positions.ToArray();
        rows[1000] = rows[1000] with { Plan = 21m };
        var plan = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data, data with { Positions = rows }));
        Assert.Equal(rows[1000], Assert.Single(plan.Changed).Value);
        Assert.Equal(rows[1000].SystemId, Assert.Single(plan.FinancialSystems));
    }

    [Fact]
    public void NotesAndPlanBehindInvoiceDoNotRecalculateTotals()
    {
        var data = Data();
        var rows = data.Positions.ToArray();
        rows[0] = rows[0] with { Fact = 0m };
        data = data with { Positions = rows };
        var next = rows.ToArray();
        next[0] = next[0] with { Plan = 50m, CostNote = "новая пометка" };
        var plan = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data, data with { Positions = next }));
        Assert.Single(plan.Changed);
        Assert.Empty(plan.FinancialSystems);
        Assert.Equal(MaterialsTileTotals.Count(rows), MaterialsTileTotals.Count(next));
    }

    [Theory]
    [InlineData("sup", true, false)]
    [InlineData("same", false, true)]
    [InlineData("sup_same", true, true)]
    [InlineData("kp", false, false)]
    public void OrderedPatchRejectsChangedGroupingKeys(string mode, bool supplier, bool name)
    {
        var data = Data();
        CostMaterialsData Changed(Func<CostMaterialsPosition, CostMaterialsPosition> edit)
        {
            var rows = data.Positions.ToArray();
            rows[0] = edit(rows[0]);
            return data with { Positions = rows };
        }
        Assert.Equal(supplier, MaterialsKpPatchPlan.TryCreate(data,
            Changed(p => p with { Supplier = "Другой" }), orderedMode: mode) is null);
        Assert.Equal(name, MaterialsKpPatchPlan.TryCreate(data,
            Changed(p => p with { Name = "Новый" }), orderedMode: mode) is null);
        Assert.Equal(name, MaterialsKpPatchPlan.TryCreate(data,
            Changed(p => p with { Unit = "м" }), orderedMode: mode) is null);
        Assert.NotNull(MaterialsKpPatchPlan.TryCreate(data,
            Changed(p => p with { Plan = 21m }), orderedMode: mode));
    }

    [Fact]
    public void ReorderParentSystemAndLargeEditRequireFullBuild()
    {
        var data = Data();
        var rows = data.Positions.ToArray();
        (rows[0], rows[1]) = (rows[1], rows[0]);
        Assert.Null(MaterialsKpPatchPlan.TryCreate(data, data with { Positions = rows }));
        rows = data.Positions.ToArray();
        rows[0] = rows[0] with { ParentId = 2L };
        Assert.Null(MaterialsKpPatchPlan.TryCreate(data, data with { Positions = rows }));
        rows = data.Positions.ToArray();
        rows[0] = rows[0] with { SystemId = 3L };
        Assert.Null(MaterialsKpPatchPlan.TryCreate(data, data with { Positions = rows }));
        Assert.Null(MaterialsKpPatchPlan.TryCreate(data, data with { Systems = data.Systems.ToArray() }));
        Assert.Null(MaterialsKpPatchPlan.TryCreate(data, data with { Positions = data.Positions.Select(p => p with { Plan = 11m }).ToArray() }));
    }
}
