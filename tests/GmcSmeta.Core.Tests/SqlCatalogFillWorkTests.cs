using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogFillWorkTests
{
    [Fact]
    public void EarlierSideEffectCannotTurnAStaleEmptyTargetIntoAnUnconditionalOverwrite()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCatalog.cs"));
        var start = source.IndexOf("UPDATE dbo.positions SET work_price=@v", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("update.ExecuteNonQuery()", start, StringComparison.Ordinal);
        var guarded = source[start..end];
        Assert.Contains("work_price IS NULL AND @old IS NULL", guarded);
        Assert.Contains("CONVERT(binary(8),work_price)=CONVERT(binary(8),@old)", guarded);
        Assert.Contains("SqlDbType.Float).Value = (object?)row.Work ?? DBNull.Value", guarded);
    }

    private static FillWorkRatePlan.Row Row(long id, string key, long? catalog, double? work, bool root = true) =>
        new(id, key, catalog, work, root, "", key);

    [Fact]
    public void FirstDocumentDonorWinsInDisplayOrderEvenIfItIsNotATarget()
    {
        var rows = new[] { Row(12, "x", 5, null), Row(15, "x", 5, -12, false), Row(10, "x", 5, 28), Row(21, "y", 6, 0) };
        var latest = new Dictionary<long, FillWorkRatePlan.Source> { [5] = new(70, 99), [6] = new(89, 15) };
        var chosen = FillWorkRatePlan.Select(rows, latest, true).ToArray();
        Assert.Equal(new long[] { 12, 21 }, chosen.Select(c => c.Target.Id));
        Assert.Null(chosen[0].Target.Work);
        Assert.Equal(new FillWorkRatePlan.Source(15, -12), chosen[0].Donor);
        Assert.Equal((double?)0, chosen[1].Target.Work);
        Assert.Equal(new FillWorkRatePlan.Source(89, 15), chosen[1].Donor);
    }

    [Fact]
    public void OnlyEmptyNeverChangesPricedRowsOrChildrenAndNeverCascadesAFallback()
    {
        var rows = new[] { Row(1, "x", 5, null), Row(2, "x", null, 0), Row(3, "y", 5, 33),
            Row(4, "z", 5, null, false), Row(6, "u", 6, null) };
        var chosen = FillWorkRatePlan.Select(rows,
            new Dictionary<long, FillWorkRatePlan.Source> { [5] = new(35, 29) }, true).ToArray();
        Assert.Equal(1, Assert.Single(chosen).Target.Id);
    }

    [Fact]
    public void TinyRateIsProcessedButNotChangedAndUnrestrictedLegacyFillRetainsItsNoOpCount()
    {
        var rows = new[] { Row(1, "x", 5, null), Row(2, "z", 5, 33), Row(3, "z", null, 30) };
        var chosen = FillWorkRatePlan.Select(rows,
            new Dictionary<long, FillWorkRatePlan.Source> { [5] = new(9, 0.00000009) }, false).ToArray();
        Assert.Equal(new[] { false, false, true }, chosen.Select(c => c.ChangesValue));
        Assert.Equal(new long[] { 9, 2, 2 }, chosen.Select(c => c.Donor.PositionId));
    }

    [Fact]
    public void TerminalReceiptMustShowTheActualWrittenFormulaAndPriceAndAllUntouchedPrices()
    {
        var rows = new[] { Row(1, "x", 5, null), Row(2, "y", 7, null), Row(3, "z", 8, 24.5) };
        var writes = new Dictionary<long, (double, string)> { [1] = (32.5, "{}") };
        var actual = new[]
        {
            new Dictionary<string, object?> { ["id"]=3L, ["work_price"]=24.5 },
            new Dictionary<string, object?> { ["id"]=1, ["work_price"]=32.5, ["formulas"]="{}" },
            new Dictionary<string, object?> { ["id"]=2, ["work_price"]=null },
        };
        bool Valid() => FillWorkRatePlan.MatchesReceipt(rows, writes, actual);
        Assert.True(Valid());
        actual[2]["work_price"]=0d; Assert.False(Valid()); // untouched NULL is not zero
        actual[2]["work_price"]=null;
        actual[1]["work_price"]=Math.BitIncrement(32.5); Assert.False(Valid());
        actual[1]["work_price"]=32.5;
        actual[1]["formulas"]="{ }"; Assert.False(Valid());
        actual[1]["formulas"]="{}"; actual[0]["id"]=2; Assert.False(Valid());
    }
}
