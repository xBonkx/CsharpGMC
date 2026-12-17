using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class WorkPriceBatchPolicyTests
{
    [Fact]
    public void AllowsRealRootsInPositionSmrMode()
    {
        WorkPriceBatchPolicy.ValidateSelection(5, new long[] { 12, 13 }, 100.25m);
        WorkPriceBatchPolicy.EnsureWritable(5, 5, true, false, "pos");
    }

    [Fact]
    public void InvalidBatchIsRejectedWithoutConnectingToServer()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkPriceBatchPolicy.ValidateSelection(0, new long[] { 12 }, 1m));
        Assert.Throws<ArgumentException>(() =>
            WorkPriceBatchPolicy.ValidateSelection(5, Array.Empty<long>(), 1m));
        Assert.Throws<ArgumentException>(() =>
            WorkPriceBatchPolicy.ValidateSelection(5, new long[] { 12, 12 }, 1m));
        Assert.Throws<ArgumentException>(() =>
            WorkPriceBatchPolicy.ValidateSelection(5, new long[] { -1 }, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WorkPriceBatchPolicy.ValidateSelection(5, new long[] { 12 }, -1m));
    }

    [Fact]
    public void ActWorkSyncKeepsSharedRoundingAndNeverWritesSignedActs()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerDatabase.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf("internal static void SyncActWork(", StringComparison.Ordinal);
        var end = source.IndexOf("public sealed record WorkPriceBatchResult", start, StringComparison.Ordinal);
        var method = source[start..end];
        Assert.Contains("a.signed=0", method);
        Assert.Contains("WHERE id=@id AND signed=0", method);
        Assert.Contains("SELECT qty, work_price FROM dbo.act_lines WHERE act_id=@id", method);
        Assert.Contains("amount=CalculateActWork(ReadRows())", method);
        var calculatorStart=source.IndexOf("internal static double CalculateActWork(",StringComparison.Ordinal);
        Assert.True(calculatorStart>=0 && calculatorStart<start);
        var calculator=source[calculatorStart..start];
        Assert.Matches(@"FinanceReader\.PythonRound\(qty\s*\*\s*work\)",calculator);
        Assert.Contains("FinanceReader.PythonRound(sum)",calculator);
        Assert.Contains("r.NextResult() != positional", method);
        Assert.Contains("SqlDmlCount.Execute(update) != 1", method);
        Assert.DoesNotContain("ExecuteScalar()", method);
    }

    [Fact]
    public void ForeignOrProtectedPositionAbortsEntireBatch()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WorkPriceBatchPolicy.EnsureWritable(5, 6, true, false, "pos"));
        Assert.Throws<InvalidOperationException>(() =>
            WorkPriceBatchPolicy.EnsureWritable(5, 5, false, false, "pos"));
        Assert.Throws<InvalidOperationException>(() =>
            WorkPriceBatchPolicy.EnsureWritable(5, 5, true, true, "pos"));
        Assert.Throws<InvalidOperationException>(() =>
            WorkPriceBatchPolicy.EnsureWritable(5, 5, true, false, "sum"));
    }

    [Fact]
    public void ActWorkRoundsEachLineBeforeAdding()
    {
        Assert.Equal(0.24d,GmcSmeta.Core.Db.SqlServerDatabase.CalculateActWork([(1d,0.125d),(1d,0.125d)]));
    }
}
