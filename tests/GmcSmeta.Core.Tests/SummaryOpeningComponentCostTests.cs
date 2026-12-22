using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryOpeningComponentCostTests
{
    private static CostSummaryRow Raw(long id) =>
        new(id, 13, $"Строка {id}", "шт", 2m, "Поставщик", 0m, 0m, 0m, 0m, false, false,
            false, false, 1.125m, 3.125m, 0.5m, 1m, true, null, false, false, FactPrice: 1.125m)
        {
            MarkupCostOverride = 0.50000001m, ProcurementIdentityKnown = true, NativeProcurementId = 100 + id
        };

    [Fact]
    public void HeavyComponentSheetFinalizesExactParentsOnlyOnceInSourceOrder()
    {
        var roots = new[] { Raw(41), Raw(12), Raw(7), Raw(28) };
        var folded = new SqlServerCostSummary.SummaryComponentCosts();
        var legacy = roots.ToDictionary(row => row.Id);
        void Read(long parent, decimal qty, decimal cost)
        {
            folded.Add(parent, qty, cost);
            // Reference: the old projection copied the parent after every child,
            // rounding the running total rather than each price or the final SUM.
            var row = legacy[parent];
            var amount = decimal.Round(row.MCost + qty * cost, 2, MidpointRounding.ToEven);
            legacy[parent] = row with { MCost = amount, ComponentCost = amount, Kids = true };
        }

        for (var i = 0; i < 2501; i++)
        {
            Read(41, 1m, 0.005m);
            Read(12, i % 2 == 0 ? 1m : -1m, i % 3 == 0 ? 0.015m : 3.111m);
        }
        Read(7, 9m, 0m);
        var actual = roots.ToList();
        SqlServerCostSummary.FinalizePrivateSummaryRows(actual, default, folded);
        var expected = SqlServerCostSummary.FinalizeRows(roots.Select(row => legacy[row.Id]));
        Assert.Equal(expected.ToArray(), actual.ToArray());
        Assert.Equal(0m, actual[0].ComponentCost); // 2501 half cents are rounded on every step
        Assert.True(actual[0].Kids);
        Assert.True(actual[2].Kids);  // acquired zero cost is not an absent child
        Assert.False(actual[3].Kids);
        Assert.All(roots, row => Assert.False(row.Kids));
    }

    [Fact]
    public void OverflowIsNotSubstitutedAndCancelledFinalizationDoesNotPublish()
    {
        var folded = new SqlServerCostSummary.SummaryComponentCosts();
        folded.Add(2, 1m, decimal.MaxValue);
        Assert.Throws<OverflowException>(() => folded.Add(2, 1m, 1m));
        Assert.Equal(decimal.MaxValue, folded.For(2));
        var original = Raw(2);
        var rows = new List<CostSummaryRow> { original };
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerCostSummary.FinalizePrivateSummaryRows(rows, new CancellationToken(true), folded));
        Assert.Same(original, rows[0]);
    }
}
