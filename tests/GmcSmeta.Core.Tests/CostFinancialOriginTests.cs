using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class CostFinancialOriginTests
{
    private static CostSummaryData Empty() => new([], [], [], [], 0m);

    [Fact]
    public void ReuseNeedsBothRevisionAndExactDocumentConnection()
    {
        using var a = new SqlConnection("Server=qa;Database=GmcSmetaPilot_A;Integrated Security=true");
        using var b = new SqlConnection("Server=qa;Database=GmcSmetaPilot_B;Integrated Security=true");
        using var foreign = new SqlConnection("Server=other;Database=GmcSmetaPilot_A;Integrated Security=true");
        var summary = Empty() with { Origin = CostSummaryOrigin.From(a, 10) };
        Assert.True(CostFinancialSnapshot.CanReuse(a, 10, summary, "r", "r"));
        Assert.False(CostFinancialSnapshot.CanReuse(a, 11, summary, "r", "r"));
        Assert.False(CostFinancialSnapshot.CanReuse(b, 10, summary, "r", "r"));
        Assert.False(CostFinancialSnapshot.CanReuse(foreign, 10, summary, "r", "r"));
        Assert.False(CostFinancialSnapshot.CanReuse(a, 10, summary, "r", "changed"));
        Assert.False(CostFinancialSnapshot.CanReuse(a, 10, Empty(), "r", "r"));
    }

    [Fact]
    public void DirectTotalsAndDeltaRefuseForeignSnapshotBeforeSql()
    {
        using var conn = new SqlConnection("Server=qa;Database=GmcSmetaPilot_A;Integrated Security=true");
        var summary = Empty() with { Origin = CostSummaryOrigin.From(conn, 10) };
        Assert.Throws<InvalidOperationException>(() => SqlServerCostTotals.Totals(conn, 11, summary));
        Assert.Null(SqlServerCostSummary.ReadChangedCostRow(conn, 11, summary, 1, "supplier", "r"));
        Assert.Throws<InvalidOperationException>(() => SqlServerCostTotals.Totals(conn, 10, Empty()));
    }

    [Fact]
    public void RecordCopyKeepsOriginForSparseReadback()
    {
        using var conn = new SqlConnection("Server=qa;Database=GmcSmetaPilot_A;Integrated Security=true");
        var summary = Empty() with { Origin = CostSummaryOrigin.From(conn, 10) };
        Assert.True(CostFinancialSnapshot.CanReuse(conn, 10, summary with { Rows = [] }, "r2", "r2"));
    }
}
