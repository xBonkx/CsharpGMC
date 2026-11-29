namespace GmcSmeta.Core.Tests;

public sealed class ActAdditionalMutationScopeTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Core", "Db", file);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }

    [Theory]
    [InlineData("SqlServerActs.cs", "public static long AddExtraLine(", "INSERT dbo.positions", "contractId")]
    [InlineData("SqlServerActs.Extras.cs", "public static long UpdateExtraLine(", "UPDATE dbo.positions", "row.ContractId")]
    [InlineData("SqlServerActs.Extras.cs", "public static SqlServerDatabase.SaveResult MoveExtraLine(", "UPDATE dbo.positions", "row.ContractId")]
    [InlineData("SqlServerActs.Extras.cs", "public static SqlServerDatabase.SaveResult DeleteExtraLine(", "DELETE FROM dbo.act_lines", "row.ContractId")]
    [InlineData("SqlServerActs.Parity.cs", "public static SqlServerDatabase.SaveResult SaveDraft(", "UPDATE dbo.acts SET", "contractId")]
    [InlineData("SqlServerActs.Schema31.cs", "private static SqlServerDatabase.SaveResult SaveDiscountCore(", "UPDATE dbo.acts SET", "contractId")]
    [InlineData("SqlServerActs.Schema31Sections.cs", "private static SqlServerDatabase.SaveResult SaveSectionsCore(", "UPDATE dbo.acts SET", "snapshot.ContractId")]
    public void GuardRunsWithinRevisionTransactionBeforeFirstWrite(
        string file, string methodMarker, string writeMarker, string scope)
    {
        var source = Source(file);
        var start = source.IndexOf(methodMarker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var revision = source.IndexOf("LockRevision", start, StringComparison.Ordinal);
        var guard = source.IndexOf($"if (!ActLinesMatchContract(conn, tx, actId, {scope}))", start, StringComparison.Ordinal);
        var write = source.IndexOf(writeMarker, start, StringComparison.Ordinal);
        Assert.True(revision > start && guard > revision && write > guard);
        Assert.Contains("IsolationLevel.Serializable", source[start..guard]);
        Assert.Contains("expectedRevision", source[revision..guard]);
        Assert.Contains("Изменение запрещено.", source[guard..write]);
    }
}
