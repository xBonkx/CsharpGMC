namespace GmcSmeta.Core.Tests;

public sealed class ActMutationLineScopeTests
{
    private static string Source()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerActs.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }

    [Theory]
    [InlineData("public static SqlServerDatabase.SaveResult Delete(", "INSERT dbo.change_log")]
    [InlineData("public static SqlServerDatabase.SaveResult SetQty(", "if (!PositionBelongsToContract")]
    [InlineData("public static SqlServerDatabase.SaveResult SetQtyWithFormula(", "ApplyWithFormula(conn")]
    [InlineData("private static SqlServerDatabase.SaveResult SaveQuantityBatchCore(", "ApplyWithFormula(conn")]
    [InlineData("private static SqlServerDatabase.SaveResult ToggleSignedCore(", "UPDATE dbo.acts SET signed")]
    public void MutationsValidateEveryExistingActLineBeforeWriting(string startMarker, string writeMarker)
    {
        var source = Source();
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var guard = source.IndexOf("if (!ActLinesMatchContract(conn, tx, actId, contractId))", start, StringComparison.Ordinal);
        var write = source.IndexOf(writeMarker, start, StringComparison.Ordinal);
        var revision = source.IndexOf("LockRevision", start, StringComparison.Ordinal);
        Assert.True(revision >= start && guard > revision && write > guard);
        Assert.Contains("IsolationLevel.Serializable", source[start..guard]);
        Assert.Contains("SaveResult.Fail", source[guard..write]);
    }

    [Fact]
    public void GuardRejectsMissingForeignChildAndDuplicatePositions()
    {
        var source = Source();
        var start = source.IndexOf("internal static bool ActLinesMatchContract(", StringComparison.Ordinal);
        var end = source.IndexOf("private static bool PositionBelongsToContract(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = source[start..end];
        foreach (var check in new[] { "LEFT JOIN dbo.positions", "LEFT JOIN dbo.systems",
            "p.id IS NULL", "sy.id IS NULL", "sy.contract_id IS NULL", "sy.contract_id<>@cid",
            "p.parent_id IS NOT NULL", "GROUP BY position_id HAVING COUNT_BIG(*)>1",
            "WHERE al.act_id=@act", "WHERE act_id=@act", "conn, tx",
            "SqlDbType.BigInt).Value = actId", "SqlDbType.BigInt).Value = contractId" })
            Assert.Contains(check, method);
        Assert.Contains("InvalidActLinesPredicate", method);
        var scopedPath = "src/GmcSmeta.Core/Db/SqlActChargeCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, scopedPath))) root = root.Parent;
        Assert.NotNull(root);
        var scoped = File.ReadAllText(Path.Combine(root!.FullName, scopedPath));
        Assert.Contains("SqlServerActs.InvalidActLinesPredicate", scoped);
        Assert.DoesNotContain("SqlServerActs.ActLinesMatchContract(", scoped);
        Assert.Contains("c.id=@cid", scoped);
        Assert.Contains("cmd.Parameters.Add(\"@cid\",SqlDbType.BigInt).Value=contractId", scoped);
    }
}
