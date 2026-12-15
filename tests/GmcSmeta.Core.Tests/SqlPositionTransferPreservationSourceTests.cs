namespace GmcSmeta.Core.Tests;

public sealed class SqlPositionTransferPreservationSourceTests
{
    [Fact]
    public void TransferPreservesNativeFormulaAndOriginsForTheExactChangedRowsAfterAudit()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlPositionTransferCommand.cs"));
        var preimage=source.IndexOf("DECLARE @preserved TABLE",StringComparison.Ordinal);
        var update=source.IndexOf("UPDATE p SET system_id=v.next_system,[order]=v.next_order",StringComparison.Ordinal);
        var capture=source.IndexOf("OUTPUT DELETED.id,DELETED.source_row,DELETED.catalog_item_id",StringComparison.Ordinal);
        var audit=source.IndexOf("INSERT dbo.change_log",StringComparison.Ordinal);
        var proof=source.IndexOf("FROM @preserved original",StringComparison.Ordinal);
        var execute=source.IndexOf("update.ExecuteNonQuery()",StringComparison.Ordinal);
        Assert.True(preimage>=0 && update>preimage && capture>update && audit>capture && proof>audit && execute>proof,
            "The same UPDATE must capture the native preimage and the same SQL command must prove it after its audit.");
        Assert.DoesNotContain("INSERT @preserved",source[preimage..audit]);
        var write=source[capture..audit];
        Assert.Contains("CONVERT(varbinary(max),DELETED.formulas)",write);
        Assert.Contains("INTO @preserved(id,source_row,catalog_id,formula_bytes,qty,price,purchase_price,work_price,work_sell,work_cost)",write);
        Assert.Contains("v.old_system<>v.next_system OR v.old_order<>v.next_order",write);
        Assert.Contains("p.system_id=v.old_system AND p.[order]=v.old_order",write);
        Assert.Contains("IF @@ROWCOUNT<>@affected",write);
        Assert.DoesNotContain("formulas",source[update..capture]);
        var readback=source[proof..execute];
        Assert.Contains("LEFT JOIN dbo.positions p ON p.id=original.id",readback);
        Assert.Contains("WHERE p.id IS NULL OR EXISTS",readback);
        Assert.Contains("original.source_row,original.catalog_id,DATALENGTH(original.formula_bytes),original.formula_bytes",readback);
        Assert.Contains("EXCEPT",readback);
        Assert.Contains("p.source_row,p.catalog_item_id,DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas)",readback);
        // The inverse also uses this same update, so the transaction stores
        // live native operands, not stale values from the original move.
        const string operands = "qty,price,purchase_price,work_price,work_sell,work_cost";
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"DELETED.{x}")),write);
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"original.{x}")),readback);
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"p.{x}")),readback);

    }
}
