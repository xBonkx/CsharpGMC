using System.Data;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSectionOrderTerminalTests
{
    [Fact]
    public void LiveLabelPermissionIsSeparateFromFinancialAndDestructiveAdmission()
    {
        var labels = SqlSectionOrderOriginal.RenameOrderIdentitySql;
        var structural = SqlSectionOrderOriginal.OwnedIdentitySql;
        Assert.DoesNotContain("a.signed", labels);
        Assert.DoesNotContain("c.stage_sum IS NULL", labels);
        Assert.Contains("a.signed<>0", structural);
        Assert.Contains("c.stage_sum IS NULL", structural);
        Assert.Contains("r.agreement_id IS NULL AND r.base_contract_id IS NULL", labels);
        Assert.DoesNotContain("r.agreement_id IS NULL AND r.base_contract_id IS NULL", structural);
        foreach (var sql in new[] { labels, structural })
        {
            Assert.Contains("c.locked=0", sql);
            Assert.Contains("o.archived=0", sql);
            Assert.Contains("c.stage_rest=0", sql);
            Assert.Contains("pm.protocol_version=2", sql);
            Assert.Contains("ml.agreement_id<>c.agreement_id", sql);
            Assert.Contains("src.system_id<>sy.stage_sys_src", sql);
            Assert.Contains("child.contract_id<>c.id", sql);
            Assert.Contains("gmc_kp_archived:", sql);
        }
        // Only a valid direct parent/physical stage may own a foreign root KS line.
        Assert.Contains("owner.stage_of=d.id", labels);
        Assert.Contains("d.stage_of=owner.id", labels);
        Assert.Contains("p.parent_id IS NULL", labels);
        var reparent = Source("SqlSectionOrderCommand.Reparent.cs");
        Assert.Contains("SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, original.ContractId)", reparent);
        Assert.Contains("RequireNoReparentLinks(conn, tx, moving.Id)", reparent);
    }

    [Fact]
    public void SectionOrderProvesTheCompleteNativeTreeAfterItsSingleJournalWriteIncludingNoOp()
    {
        var source = Source("SqlSectionOrderCommand.cs");
        var core = source[source.IndexOf("private SqlWriteReceipt ApplyCore", StringComparison.Ordinal)..];
        var write = core.IndexOf("SqlScopedOrderWrite.Apply(", StringComparison.Ordinal);
        var journal = core.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", StringComparison.Ordinal);
        var terminal = core.IndexOf("var confirmed=SqlSectionOrderOriginal.Read", StringComparison.Ordinal);
        Assert.True(write >= 0 && journal > write && terminal > journal);
        Assert.Equal(1, core.Split("SqlWriteReceiptStore.Record(", StringSplitOptions.None).Length - 1);
        Assert.Contains("if(recordBeforeTerminalProof || receipt.Changes.Any", core);
        Assert.Contains("!original.Advance(receipt).SameScope(confirmed)", core);
        Assert.Contains("!current.Collateral!.SequenceEqual(confirmed.Collateral!)", core);
        Assert.Contains("Section reparent owner changed after the journal.", core[terminal..]);
        var executor = Source("SqlWriteExecutor.cs");
        var dispatch = executor.IndexOf("sectionOrder.ApplyAndRecordOwned(conn, tx, intent)", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < executor.IndexOf("var receipt = adapter.Apply(", StringComparison.Ordinal));
        // The extra signed-act permission belongs only to label/order readers.
        Assert.Contains("SqlSectionOrderOriginal.RenameOrderIdentitySql", Source("SqlSectionRenameCommand.cs"));
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql", Source("SqlPositionOrderCommand.cs"));
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql", Source("SqlRootPositionInsertCommand.cs"));
    }

    [Fact]
    public void NativeOrderCollateralDistinguishesNamesNullsTextAndFloatBits()
    {
        static SqlSectionOrderOriginal.CollateralEntry Read(long id, string? name, double? smr,
            string? heading, string? number)
        {
            using var table = new DataTable();
            table.Columns.Add("id", typeof(long));
            for (var i = 1; i < 4; i++) table.Columns.Add($"key{i}", typeof(int));
            table.Columns.Add("smr_amount", typeof(double));
            table.Columns.Add("heading", typeof(string));
            table.Columns.Add("source_num", typeof(string));
            table.Columns.Add("name", typeof(string));
            table.Rows.Add(id, 0, 0, 0, smr, heading, number, name);
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return SqlSectionOrderOriginal.ReadCollateral(reader);
        }
        var before = Read(7, "Вентиляция ", 0d, "", null);
        Assert.Equal(before, Read(7, "Вентиляция ", 0d, "", null));
        Assert.NotEqual(before, Read(8, "Вентиляция ", 0d, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция", 0d, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", null, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", double.Epsilon, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", 0d, null, null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", 0d, "", ""));
    }

    private static string Source(string name, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db", name)));
}
