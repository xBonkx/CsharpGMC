namespace GmcSmeta.Core.Tests;

public sealed class ProcurementOwnedExtraEditTerminalSourceTests
{
    [Fact]
    public void FreshEditAndInverseVerifyNativeTargetAfterProvisionalReceipt()
    {
        var executor = Source("SqlWriteExecutor.cs");
        var dispatch = executor[executor.IndexOf("internal static SqlWriteExecutionResult ExecutePrepared(", StringComparison.Ordinal)..
            executor.IndexOf("public static SqlWriteExecutionResult Reconcile(", StringComparison.Ordinal)];
        var prior = dispatch.IndexOf("prior.State != SqlWriteJournalState.NotRecorded", StringComparison.Ordinal);
        var apply = dispatch.IndexOf("adapter.Apply(conn, tx, intent)", StringComparison.Ordinal);
        var record = dispatch.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var proof = dispatch.IndexOf("if (adapter is SqlServerProcurement.OwnedExtraEdit edit)\n                edit.VerifyTerminalEdit(conn, tx);", StringComparison.Ordinal);
        var result = dispatch.IndexOf("return (SqlWriteJournalResult.Recorded(receipt), false);", StringComparison.Ordinal);
        Assert.True(prior >= 0 && apply > prior && record > apply && proof > record && result > proof);

        var edit = Source("SqlServerProcurement.OwnedExtraEdit.cs");
        var terminal = edit[edit.IndexOf("internal void VerifyTerminalEdit(", StringComparison.Ordinal)..
            edit.IndexOf("internal bool MatchesReadback(", StringComparison.Ordinal)];
        Assert.Contains("ReadExtraEditValues(conn, tx, contract, PositionId, original.SystemId, default) != desired", terminal);
        Assert.Contains("ReadExtraDeleteOwner(conn, tx, contract, default) != original.Identity", terminal);
        Assert.Contains("throw new InvalidDataException", terminal);
        Assert.Contains("original with { Values = desired }, original.Values, operation, owner", edit);
    }

    private static string Source(string file)
    {
        var relative = Path.Combine("src", "GmcSmeta.Core", "Db", file);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative)).ReplaceLineEndings("\n");
    }
}
