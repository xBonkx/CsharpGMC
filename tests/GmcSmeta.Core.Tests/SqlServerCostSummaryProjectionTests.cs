using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// SQL Server cost summary calculation: no database writes or SQLite fixtures.
/// </summary>
public sealed class SqlServerCostSummaryProjectionTests
{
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
        Assert.Equal(60m, result[1].MSell); // Financial columns are independent of the name.
        Assert.Equal(15m, result[1].WCost);
        Assert.Equal(30m, result[1].WSell);
        Assert.Equal(100m, result[1].MarkupPct);
    }

    // A name that describes work must not change any financial field.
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
    public void MissingPurchaseFlagIgnoresNameAndRetainsExplicitZero()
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

    [Theory]
    [InlineData("Воздуховод", false)]
    [InlineData("Монтаж воздуховода", true)]
    public void FinancialAcceptanceRowDoesNotDependOnName(string name, bool work)
    {
        var row = new CostSummaryRow(1, 1, name, "шт", 2m, "", 0m, 0m, 0m, 0m,
            false, false, false, false, 100m, 150m, 30m, 50m, false, 100m, false, work);
        var actual = Assert.Single(SqlServerCostSummary.FinalizeRows(new[] { row }));
        Assert.Equal(200m, actual.MCost);
        Assert.Equal(300m, actual.MSell);
        Assert.Equal(60m, actual.WCost);
        Assert.Equal(100m, actual.WSell);
        Assert.Equal(100m, actual.MatMargin);
        Assert.Equal(40m, actual.WorkMargin);
        Assert.Equal(140m, actual.TotalMargin);
    }

    [Theory]
    [InlineData("pos", 100)]
    [InlineData("sum", 120)]
    [InlineData("percent", 30)]
    [InlineData("systems", 140)]
    public void ContractReconciliationCountsEveryExpenseAndOnlyOneSmrSale(string mode, int contractWork)
    {
        var row = new CostSummaryRow(1, 1, "Монтаж воздуховода", "шт", 2m, "",
            200m, 300m, 60m, 100m, false, false, false, false, 100m, 150m, 30m, 50m,
            false, 100m, false, true);
        var data = new CostSummaryData(new[] { (1L, "П1", false) }, new[] { row },
            new[] { ("Вне КП",16m,0m,"mat"), ("Затраты на монтаж",23m,0m,"works"),
                ("ПНР",7m,9m,"pnr"), ("Транспорт",12m,25m,"trans"),
                ("Расходные",4m,0m,"consumables"), ("Прочие",5m,0m,"other"),
                ("Непредвиденные",6m,0m,"reserve") }, Array.Empty<string>(), contractWork)
            { MaterialContract = 300m, SmrMode = mode };
        var financial = data.Financial;
        Assert.Equal(216m, financial.MaterialCost);
        Assert.Equal(83m, financial.WorkCost);
        Assert.Equal(34m, financial.AdditionalCost);
        Assert.Equal(34m, financial.AdditionalSell);
        Assert.Equal(300m, financial.MaterialSell);
        Assert.Equal((decimal)contractWork, financial.WorkSell);
        Assert.Equal(100m, financial.PositionWorkSell);
        Assert.Equal((decimal)contractWork - 100m, financial.SmrDifference);
        Assert.Equal(333m, financial.TotalCost);
        Assert.Equal(334m + contractWork, financial.TotalSell);
        Assert.Equal(1m + contractWork, financial.Margin);
        Assert.Equal(financial.TotalCost, row.TotalCost + financial.Extras.Sum(e => e.Cost));
        Assert.Equal(financial.TotalSell, row.TotalSell + financial.Extras.Sum(e => e.Sell));
        var grid = CostSummaryPresentation.Build(data);
        var total = Assert.Single(grid.Where(r => r.IsTotal));
        Assert.Equal(financial.TotalCost, total.TotalCost);
        Assert.Equal(financial.TotalSell, total.TotalSell);
        Assert.Equal(financial.Margin, total.TotalMargin);
        Assert.DoesNotContain(CostSummaryPresentation.Filter(grid, 1, null, false),
            r => r.IsExtra || r.IsTotal);
    }

    [Fact]
    public void MaterialRoundingDifferenceIsExplicitAndNotDoubleCounted()
    {
        var row = new CostSummaryRow(1, 1, "Материал", "шт", 1m, "",
            0m, 10m, 0m, 0m, false, false, false, false, 0m, 10.005m, null, null,
            false, 0m, false, false);
        var data = new CostSummaryData(Array.Empty<(long, string, bool)>(), new[] { row },
            Array.Empty<(string, decimal, decimal, string)>(), Array.Empty<string>(), 0m)
            { MaterialContract = 10.01m };
        Assert.Equal(0.01m, data.Financial.MaterialDifference);
        Assert.Equal(10.01m, data.TotalSell);
        Assert.Equal(0.01m, Assert.Single(data.Financial.Extras).Sell);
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
    public void Grouping_KeepsEmptySystemsAndStablePositionMembership()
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
        var bySystem = CostSummaryGrouping.Build(data, "kp", "kp");
        Assert.Equal(3, bySystem.Count);
        Assert.True(bySystem[2].IsEmpty);
        Assert.Equal(new long[] { 8, 9 }, bySystem[1].PositionIds);
        var same = CostSummaryGrouping.Build(data, "same", "kp");
        Assert.Equal(2, same.Count);
        Assert.Equal(new long[] { 7, 8 }, same[0].PositionIds);
        Assert.Equal(40m, same[0].MaterialPurchase);
        Assert.Equal(80m, same[0].MaterialRetail);
        var supplier = CostSummaryGrouping.Build(data, "sup", "kp");
        Assert.Equal(new long[] { 7, 8 }, supplier[0].PositionIds);
        var sameSupplier = CostSummaryGrouping.Build(data, "sup_same", "kp");
        Assert.Equal(2, sameSupplier.Count);
        Assert.Equal(7L, CostSummaryGrouping.Build(data, "kp", "color")[0].Rows[0].Id);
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
        foreach (var mode in CostSummaryGrouping.Modes)
        {
            var groups = CostSummaryGrouping.Build(data, mode, "cost_down");
            var ids = groups.SelectMany(x => x.PositionIds).ToArray();
            Assert.Equal(rows.Length, ids.Length);
            Assert.Equal(2800, ids.Distinct().Count());
            Assert.Equal(2800 * 120m, groups.Sum(g => g.MaterialPurchase));
        }
        Assert.Equal(2, CostSummaryGrouping.Build(data, "kp", "kp").Count(x => x.IsEmpty));
    }


    [Fact]
    public void ManySystemsKeepSortedMembershipAndEmptyHeaders()
    {
        var rows = Enumerable.Range(1, 25000).Select(i => new CostSummaryRow(
            i, i % 200 + 1, "Позиция " + i % 29, "шт", 1, "",
            i, i + 1, 0, 0, false, false, false, false, i % 23, i,
            null, null, false, null, false, false)).ToArray();
        var data = new CostSummaryData(
            Enumerable.Range(1, 202).Select(i => ((long)i, "Система " + i, false)).ToArray(),
            rows, Array.Empty<(string, decimal, decimal, string)>(), Array.Empty<string>(), 0);
        var groups = CostSummaryGrouping.Build(data, "kp", "cost_down");
        Assert.Equal(202, groups.Count);
        Assert.Equal(25000, groups.Sum(g => g.Rows.Count));
        Assert.Equal(2, groups.Count(g => g.IsEmpty));
        var ordered = rows.OrderBy(r => r.UCost is null ? 1 : 0)
            .ThenByDescending(r => r.UCost ?? 0m)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        for (var i = 0; i < groups.Count; i++)
            Assert.Equal(ordered.Where(r => r.SystemId == i + 1).Select(r => r.Id),
                groups[i].Rows.Select(r => r.Id));
    }

}
