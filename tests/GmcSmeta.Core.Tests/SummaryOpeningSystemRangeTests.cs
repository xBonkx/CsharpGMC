using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryOpeningSystemRangeTests
{
    private static CostSummaryRow Raw(long id, long system) =>
        new(id, system, $"Позиция {id}", "м", 1.125m, "", 0, 0, 0, 0,
            false, false, false, false, 1.253m, 4.12m, null, null, false, null, false, false);

    [Fact]
    public void RangesBelongToOneFinalizedListAndItsExactOwner()
    {
        var raw = Enumerable.Range(1, 12005).Select(i => Raw(i, i <= 2 ? 19 : 7)).ToArray();
        var rows = raw.ToList();
        var owner = new CostSummaryData([(19, "Основной раздел", false), (8, "Пустой раздел", false),
            (7, "Подраздел", true)], rows, [], [], 0);
        var bounds = SqlServerCostSummary.FinalizePrivateSummaryRows(rows, default, openingBounds: true);
        Assert.NotNull(bounds);
        var changed = owner with { Rows = rows.ToArray() };
        Assert.Same(changed, bounds.Attach(changed)); // cannot transfer proof to an equal copy
        var opened = bounds.Attach(owner);
        Assert.Same(bounds, opened.Rows);
        Assert.True(bounds.IsOwner(opened));
        Assert.False(bounds.IsOwner(owner));
        Assert.False(bounds.IsOwner(opened with { }));
        Assert.Equal((0, 2), bounds.For(19));
        Assert.Equal((0, 0), bounds.For(8));
        Assert.Equal((2, 12003), bounds.For(7));
        Assert.Equal(SqlServerCostSummary.FinalizeRows(raw).ToArray(), opened.Rows.ToArray());
        Assert.Throws<NotSupportedException>(() => ((IList<CostSummaryRow>)opened.Rows).RemoveAt(0));
    }

    [Fact]
    public void NoncontiguousSystemsAndBorrowedInputsHaveNoOpeningCertificate()
    {
        CostSummaryRow[] raw = [Raw(8, 2), Raw(1, 1), Raw(6, 2)];
        var unordered = raw.ToList();
        Assert.Null(SqlServerCostSummary.FinalizePrivateSummaryRows(unordered, default, openingBounds: true));
        Assert.Equal(SqlServerCostSummary.FinalizeRows(raw).ToArray(), unordered.ToArray());
        Assert.Null(SqlServerCostSummary.FinalizePrivateSummaryRows([Raw(1, 3)], default));
    }
}
