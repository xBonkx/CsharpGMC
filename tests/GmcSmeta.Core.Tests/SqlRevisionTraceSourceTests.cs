namespace GmcSmeta.Core.Tests;

public sealed class SqlRevisionTraceSourceTests
{
    [Theory]
    [InlineData("SqlServerCostSummary.cs", "cost_summary_cells")]
    [InlineData("SqlServerProcurement.cs", "procurement_setproc")]
    public void RevisionTimingDoesNotWriteDiagnosticsWhileTransactionIsHeld(string file, string phase)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        var dir = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var code = File.ReadAllText(Path.Combine(dir, file));
        var trace = code.IndexOf("using var revisionTrace = SqlRevisionTrace.Begin(\"" + phase + "\");", StringComparison.Ordinal);
        Assert.True(trace >= 0);
        var tx = code.IndexOf("using var tx = conn.BeginTransaction(", trace, StringComparison.Ordinal);
        var requested = code.IndexOf("revisionTrace?.LockRequested();", trace, StringComparison.Ordinal);
        var locked = code.IndexOf("SqlServerDatabase.LockRevision(conn, tx);", requested, StringComparison.Ordinal);
        var returned = code.IndexOf("revisionTrace?.LockReturned();", locked, StringComparison.Ordinal);
        var commit = code.IndexOf("tx.Commit();", returned, StringComparison.Ordinal);
        var confirmed = code.IndexOf("revisionTrace?.CommitConfirmed();", commit, StringComparison.Ordinal);
        Assert.True(trace < tx && tx < requested && requested < locked && locked < returned && returned < commit && commit < confirmed);

        var helper = File.ReadAllText(Path.Combine(dir, "SqlRevisionTrace.cs"));
        Assert.Contains("StartupTrace.Enabled ? new SqlRevisionTrace(phase) : null", helper);
        Assert.DoesNotContain("StartupTrace.Sample", helper[..helper.IndexOf("public void Dispose()", StringComparison.Ordinal)]);
        Assert.DoesNotContain("SqlCommand", helper);
        Assert.Contains("_revision_us_unconfirmed", helper);
    }
}
