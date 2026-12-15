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
    public void DirectAmountReaderRejectsSystemAndPositionLinksWithoutRequiringAnActOrStageHeader()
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
        Assert.Contains("FROM dbo.positions p WHERE p.system_id=sy.id", directSql);
        Assert.Contains("p.stage_src IS NOT NULL", directSql);
        Assert.Contains("FROM dbo.positions linked_position WHERE linked_position.stage_src=p.id", directSql);
        Assert.Contains("FROM dbo.act_lines al WHERE al.position_id=p.id", directSql);
        // Do not filter the edges by the referring owner's contract. An
        // invalid cross-owner reference must not disappear from admission.
        Assert.DoesNotContain("JOIN dbo.acts", directSql);
        Assert.DoesNotContain("linked_position.system_id", directSql);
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
