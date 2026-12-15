using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSystemSmrTransferTests
{
    [Theory]
    [InlineData(null, -1, true)]
    [InlineData(null, 0, false)]
    [InlineData(0d, 0, true)]
    [InlineData(1.25d, 1.25, true)]
    [InlineData(1.25d, 1.26, false)]
    [InlineData(-2d, -2, true)]
    public void TransferRepeatKeepsExistingLegacyComparison(double? stored, double computed, bool same)
    {
        var entry = new SqlSystemSmrTransfer.Entry(1, (decimal)computed, SqlWriteValue.From(stored));
        Assert.Equal(same, SqlSystemSmrTransfer.LegacyUnchanged(entry));
    }

    [Fact]
    public void DirectAmountReaderRejectsReverseStageSystemMembership()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlSystemSmrTransfer.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var directSql = source.Split("private const string DirectSql", StringSplitOptions.None)[1]
            .Split("\"\"\"", StringSplitOptions.None)[1];
        Assert.Contains("sy.stage_sys_src IS NULL", directSql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.systems linked WHERE linked.stage_sys_src=sy.id)", directSql);
    }

    [Fact]
    public async Task CancelledScopedTransferPreviewNeverConnects()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlSystemSmrTransferOriginal.CaptureAsync("must not connect", 7, cts.Token));
    }
}
