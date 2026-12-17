using System.Data;
using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlServerProcurement;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementOwnedExtraEditPreservationTests
{
    private static ExtraEditSideEvidence Native(params object[] values)
    {
        using var table = new DataTable();
        for (int i = 0; i < values.Length; i++) table.Columns.Add($"column{i}",values[i] is DBNull ? typeof(double) : values[i].GetType());
        table.Rows.Add(values);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        return ReadExtraEditSideEvidence(reader,0);
    }

    [Theory]
    [InlineData("exact",true)]
    [InlineData("sale",false)]
    [InlineData("purchase-null-zero",false)]
    [InlineData("work-price",false)]
    [InlineData("work-sell-disguised-decimal",false)]
    [InlineData("work-cost",false)]
    [InlineData("catalog",false)]
    [InlineData("order",false)]
    public void SameRootUneditedScalarsUseNativeEquality(string scenario,bool equal)
    {
        object[] original = [215d,DBNull.Value,43d,72d,37d,8L,3];
        object[] updated = [..original];
        switch (scenario)
        {
            case "sale": updated[0] = Math.BitIncrement(215d); break;
            case "purchase-null-zero": updated[1] = 0d; break;
            case "work-price": updated[2] = 44d; break;
            case "work-sell-disguised-decimal": updated[3] = 72m; break;
            case "work-cost": updated[4] = Math.BitDecrement(37d); break;
            case "catalog": updated[5] = 9L; break;
            case "order": updated[6] = 4; break;
        }
        Assert.Equal(equal,Native(original)==Native(updated));
    }

    [Fact]
    public void TheExistingTerminalHookRequiresItsOwnTransactionSideWitness()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerProcurement.OwnedExtraEdit.cs"))) root = root.Parent;
        var db = Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db");
        var extra = File.ReadAllText(Path.Combine(db,"SqlServerProcurement.OwnedExtraEdit.cs"));
        Assert.Contains("ConditionalWeakTable<SqlTransaction, ExtraEditSideEvidence>",extra);
        Assert.Contains("p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,p.catalog_item_id,p.[order]",extra);
        var apply = extra[extra.IndexOf("public SqlWriteReceipt Apply(",StringComparison.Ordinal)..
            extra.IndexOf("internal void VerifyTerminalEdit(",StringComparison.Ordinal)];
        Assert.Contains("ReadExtraEditRow(conn, tx, contract, PositionId, original.SystemId, default, captureSide: true)",apply);
        Assert.True(apply.IndexOf("_sideEvidence.Add(tx,",StringComparison.Ordinal)<apply.IndexOf("ApplyEditExtra(conn, tx",StringComparison.Ordinal));
        var proof = extra[extra.IndexOf("internal void VerifyTerminalEdit(",StringComparison.Ordinal)..
            extra.IndexOf("internal bool MatchesReadback(",StringComparison.Ordinal)];
        Assert.Contains("_sideEvidence.Remove(tx, out var before)",proof);
        Assert.Contains("after.Values != desired || after.Side != before",proof);
        Assert.DoesNotContain("ExecuteNonQuery",proof);
        Assert.DoesNotContain("tx.Commit(",extra);
        var executor = File.ReadAllText(Path.Combine(db,"SqlWriteExecutor.cs"));
        var route = executor[executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal)..];
        Assert.True(route.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal)<
            route.IndexOf("edit.VerifyTerminalEdit(conn, tx)",StringComparison.Ordinal));
    }
}
