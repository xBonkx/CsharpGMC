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
        Assert.Contains("AND DATALENGTH(c.form)=0", scoped);
        Assert.DoesNotContain("AND c.form=N''", scoped);
        Assert.DoesNotContain("SqlServerActs.ActLinesMatchContract(", scoped);
        Assert.Contains("c.id=@cid", scoped);
        Assert.Contains("cmd.Parameters.Add(\"@cid\",SqlDbType.BigInt).Value=contractId", scoped);
    }
    [Fact]
    public void DirectChargeAcknowledgementRechecksMainAndLinkedNativeAmountsAfterTriggers()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlActChargeCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var apply = source.IndexOf("internal static IReadOnlyList<SqlWriteAppliedChange> ApplySelected(", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var evidence = source[apply..];
        var original = evidence.IndexOf("var current=SqlActChargeOriginal.ReadGroup", StringComparison.Ordinal);
        var output = evidence.IndexOf("OUTPUT", StringComparison.Ordinal);
        var reread = evidence.IndexOf("var persisted=SqlActChargeOriginal.ReadGroup", StringComparison.Ordinal);
        var result = evidence.LastIndexOf("return actual;", StringComparison.Ordinal);
        Assert.True(original >= 0 && output > original && reread > output && result > reread);
        Assert.Contains("reader.Close();", evidence[output..reread]);
        Assert.Contains("row.Value.Equals(receipt.After)", evidence[reread..result]);
        Assert.Contains("row.Value.Equals(requested.Desired)", evidence[reread..result]);
        Assert.Contains("captureUnselected:true", evidence[reread..result]);
        Assert.DoesNotContain("if(linked)", evidence[output..result]);
        Assert.Contains("deleted.[{SqlActChargeOriginal.Column(field)}]", evidence[output..reread]);
        Assert.Contains("persisted[0].UnselectedAmounts.SequenceEqual(untouched)", evidence[reread..result]);
    }
}
