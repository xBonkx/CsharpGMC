using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSectionRenameJournalSourceTests
{
    [Fact]
    public void OwnedRenameRecordsOnceAfterDmlAndBeforeExactNativeProof()
    {
        var source = Source("SqlSectionRenameCommand.cs");
        var start = source.IndexOf("private SqlWriteReceipt ApplyCore", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var apply = source[start..];
        var write = apply.IndexOf("WriteSectionName(conn, tx, intent, change, current)", StringComparison.Ordinal);
        var record = apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var native = apply.IndexOf("var confirmed = SqlSectionRenameOriginal.Read", StringComparison.Ordinal);
        var proof = apply.IndexOf("!original.SameScope(confirmed)", StringComparison.Ordinal);
        Assert.True(write >= 0 && record > write && native > record && proof > native);
        Assert.Equal(1, apply.Split("SqlWriteReceiptStore.Record(", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, apply.Split("SqlSectionRenameOriginal.Read(", StringSplitOptions.None).Length - 1);
        Assert.Contains("if (!changed && !recordBeforeTerminalProof) return receipt;", apply);
        Assert.Contains("changed ? WriteSectionName", apply);
        Assert.Contains("!change.Desired.Equals(SqlWriteValue.From(confirmed.Name))", apply);
    }

    [Fact]
    public void OnlyOwnedSectionRenameUsesOwnJournalDispatch()
    {
        var source = Source("SqlWriteExecutor.cs");
        var owned = source.IndexOf("SqlSectionRenameCommand { RequiresOwnedJournalProof: true }", StringComparison.Ordinal);
        var direct = source.IndexOf("sectionRename.ApplyAndRecordOwned(conn, tx, intent)", StringComparison.Ordinal);
        var generic = source.IndexOf("var receipt = adapter.Apply(", StringComparison.Ordinal);
        Assert.True(owned >= 0 && direct > owned && generic > direct);
    }

    private static string Source(string name, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db", name)));
}
