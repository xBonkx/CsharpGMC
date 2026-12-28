using System.Data;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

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
    public void OwnedRenameVerifiesItsAuditAndPreservesNativeCollateralAfterTheJournal()
    {
        var source = Source("SqlSectionRenameCommand.cs");
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.ts INTO @audit", source);
        Assert.Contains("WHERE id=@auditId AND ts=@auditTime", source);
        Assert.Contains("SqlServerWorkspace.RequireExactWorkspaceAudit(reader, audit)", source);
        Assert.Contains("sy.smr_amount,sy.heading,sy.source_num", source);
        Assert.Contains("BitConverter.DoubleToInt64Bits(reader.GetDouble(4))", source);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var native = source.IndexOf("var confirmed = SqlSectionRenameOriginal.Read", StringComparison.Ordinal);
        var collateral = source.IndexOf("current.Collateral != confirmed.Collateral", StringComparison.Ordinal);
        Assert.True(journal >= 0 && native > journal && collateral > native);
        Assert.Contains("audit: audit", source[native..collateral]);
    }

    [Fact]
    public void RenameCollateralKeepsFloatBitsAndOrdinalNullableText()
    {
        static SqlSectionRenameOriginal.NativeCollateral Read(double? smr, string? heading, string? sourceNumber)
        {
            using var table = new DataTable();
            for (var i = 0; i < 4; i++) table.Columns.Add($"key{i}", typeof(int));
            table.Columns.Add("smr_amount", typeof(double));
            table.Columns.Add("heading", typeof(string));
            table.Columns.Add("source_num", typeof(string));
            table.Rows.Add(0, 0, 0, 0, smr, heading, sourceNumber);
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return SqlSectionRenameOriginal.ReadCollateral(reader);
        }
        var original = Read(0d, "Кровля ", null);
        Assert.Equal(original, Read(0d, "Кровля ", null));
        Assert.NotEqual(original, Read(null, "Кровля ", null));
        Assert.NotEqual(original, Read(double.Epsilon, "Кровля ", null));
        // DataTable normalizes negative zero; the exact witness itself must not.
        Assert.NotEqual(original, original with { SmrBits = long.MinValue });
        Assert.NotEqual(original, Read(0d, "Кровля", null));
        Assert.NotEqual(original, Read(0d, "Кровля ", ""));
    }

    [Fact]
    public void OnlyOwnedSectionRenameUsesOwnJournalDispatch()
    {
        var source = Source("SqlWriteExecutor.cs");
        var owned = source.IndexOf("if (adapter is SqlSectionRenameCommand { RequiresOwnedJournalProof: true } sectionRename)", StringComparison.Ordinal);
        var direct = source.IndexOf("return (SqlWriteJournalResult.Recorded(sectionRename.ApplyAndRecordOwned(conn, tx, intent)), false);", StringComparison.Ordinal);
        var generic = source.IndexOf("receipt = adapter.Apply(conn, tx, intent)", StringComparison.Ordinal);
        var record = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", generic, StringComparison.Ordinal);
        Assert.True(owned >= 0 && direct > owned && generic > direct && record > generic);
        var adapter = Source("SqlSectionRenameCommand.cs");
        Assert.Contains("RequiresOwnedJournalProof ? throw new InvalidOperationException", adapter);
        Assert.Contains("RequiresOwnedJournalProof ? ApplyCore(conn, tx, intent, recordBeforeTerminalProof: true)", adapter);
    }

    private static string Source(string name, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db", name)));
}
