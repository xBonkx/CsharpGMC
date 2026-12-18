namespace GmcSmeta.Core.Tests;

public sealed class ActMutationArchiveScopeSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Theory]
    [InlineData("SqlServerActs.cs", "private static long CreateCore", "WHERE c.id=@id")]
    [InlineData("SqlServerActs.cs", "public static SqlServerDatabase.SaveResult SetQty(", "WHERE a.id=@id")]
    [InlineData("SqlServerActs.cs", "public static SqlServerDatabase.SaveResult SetQtyWithFormula", "WHERE a.id=@id")]
    [InlineData("SqlServerActs.Parity.cs", "public static SqlServerDatabase.SaveResult SaveDraft", "WHERE a.id=@id")]
    [InlineData("SqlServerActs.Schema31.cs", "private static SqlServerDatabase.SaveResult SaveDiscountCore", "WHERE a.id=@id")]
    [InlineData("SqlServerActs.Schema31ContractDiscount.cs", "private static SqlServerDatabase.SaveResult SaveContractDiscountCore", "WHERE c.id=@id")]
    public void WritersRejectArchivedAndComputedRestBeforeMutation(string file, string method, string where)
    {
        var source = Source("GmcSmeta.Core/Db/" + file);
        var start = source.IndexOf(method, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var tail = source[start..];
        if (method == "private static long CreateCore")
        {
            // Both protocols now reuse ApplyCreate; the legacy transaction
            // must call it before COMMIT, and its own read must retain the guard.
            var shared = source.IndexOf("internal static long ApplyCreate(", start, StringComparison.Ordinal);
            var call = tail.IndexOf("var actId=ApplyCreate(conn,tx,contractId,schema31,period);", StringComparison.Ordinal);
            var transactionCommit = tail.IndexOf("tx.Commit()", StringComparison.Ordinal);
            Assert.True(shared > start && call >= 0 && transactionCommit > call);
            Assert.Contains("IsolationLevel.Serializable", tail[..call]);
            Assert.Contains("LockRevision", tail[..call]);
            var core = source[shared..];
            var coreGuard = core.IndexOf(where + " AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", StringComparison.Ordinal);
            var insert = core.IndexOf("INSERT dbo.acts", StringComparison.Ordinal);
            Assert.True(coreGuard >= 0 && insert > coreGuard);
            Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", core[..coreGuard]);
            return;
        }
        var guard = tail.IndexOf(where + " AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        var commit = tail.IndexOf("tx.Commit()", StringComparison.Ordinal);
        Assert.True(commit > guard);
        Assert.Contains("IsolationLevel.Serializable", tail[..guard]);
        Assert.Contains("LockRevision", tail[..guard]);
    }

    [Fact]
    public void SectionPreviewRetainsHistoryButMarksProtectedDocumentsLocked()
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerActs.Schema31Sections.cs");
        Assert.Contains("CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END", source);
        Assert.Contains("if(snapshot.Signed||snapshot.Locked)", source);
    }

    [Fact]
    public void OverrunConfirmationCannotRecaptureDifferentAct()
    {
        var source = Source("GmcSmeta.App/ActsEditorView.xaml.cs");
        var start = source.IndexOf("private async Task SaveQtyAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private decimal RemainingOf", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = source[start..end];
        Assert.Contains("confirmedTarget ?? CaptureActCommand()", method);
        Assert.Contains("target.ConnectionString, target.ActId, positionId, qty, formula, target.Revision", method);
        Assert.Contains("ReferenceEquals(sheet, _sheet)", method);
        Assert.Contains("if (!SameTarget() || !IsCurrentActCommand(target) || _signed || _contractLocked)", method);
        Assert.Contains("confirmedTarget: target", method);
        Assert.Contains("target.ContractId", method);
    }
}
