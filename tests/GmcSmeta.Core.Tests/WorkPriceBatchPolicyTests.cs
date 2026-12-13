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
        Assert.Contains("FinanceReader.PythonRound(qty * work)", method);
        Assert.Contains("FinanceReader.PythonRound(sum)", method);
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
}
