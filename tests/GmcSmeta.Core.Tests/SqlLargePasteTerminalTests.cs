using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLargePasteTerminalTests
{
    [Fact]
    public void LargePasteProvesOneNativeIdMapAfterAuditAndRevisionBeforeCommit()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerPaste.cs"));
        var start=source.IndexOf("public static SaveResult PastePositions",StringComparison.Ordinal);
        var finish=source.IndexOf("private static IReadOnlyList<long> ReadPastedRowsAtBoundary",StringComparison.Ordinal);
        Assert.True(start>=0 && finish>start,"Large paste needs a terminal native ID proof, not early OUTPUT alone.");
        var route=source[start..finish];
        var audit=route.IndexOf("LogSectionChange(conn, tx",StringComparison.Ordinal);
        var revision=route.IndexOf("BumpPositionRevision(conn, tx)",StringComparison.Ordinal);
        var baseline=route.IndexOf("DocumentWriteReceipt(conn, tx",StringComparison.Ordinal);
        var proof=route.IndexOf("ReadPastedRowsAtBoundary(conn, tx",StringComparison.Ordinal);
        var commit=route.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(audit>=0 && revision>audit && baseline>revision && proof>baseline && commit>proof);
        Assert.Contains("new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)",route);
        Assert.Contains("SqlDmlCount.Execute(insert) != rows.Count",route);
        Assert.Contains("CREATE TABLE #paste_made (idx INT PRIMARY KEY, id BIGINT NOT NULL, catalog_id BIGINT NOT NULL)",route);
        Assert.Contains("OUTPUT INSERTED.[order], INSERTED.id, INSERTED.catalog_item_id INTO #paste_made",route);
        Assert.DoesNotContain("ReadBatchInsertedIds",route);
        var terminal=source[finish..];
        // Identity-only verification lets AFTER triggers silently change pasted values.
        Assert.Contains("SELECT p.qty,p.price,p.purchase_price",terminal);
        Assert.Contains("EXCEPT SELECT expected.qty,expected.price,expected.purchase_price",terminal);
        foreach (var column in new[] { "name", "unit", "note" })
        {
            Assert.Contains($"DATALENGTH(p.{column})",terminal);
            Assert.Contains($"DATALENGTH(expected.{column})",terminal);
            Assert.Contains($"CONVERT(varbinary(max),p.{column})",terminal);
            Assert.Contains($"CONVERT(varbinary(max),expected.{column})",terminal);
        }
        Assert.Contains("ReadBatchInsertedIds(conn, tx",terminal);
        Assert.Contains("SELECT expected.idx,m.id",terminal);
        Assert.Contains("p.[order]=m.idx AND p.catalog_item_id=m.catalog_id",terminal);
        Assert.Contains("sy.id=p.system_id AND sy.contract_id=@contract",terminal);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL AND p.source_row IS NULL AND p.out_of_kp=0",terminal);
        Assert.Contains("stray.system_id=@section AND stray.id<>own.id",terminal);
        Assert.True(terminal.IndexOf("ORDER BY expected.idx;",StringComparison.Ordinal)>=0 &&
            terminal.IndexOf("DROP TABLE #paste_rows; DROP TABLE #paste_made;",StringComparison.Ordinal)>
            terminal.IndexOf("ORDER BY expected.idx;",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("late-missing")]
    [InlineData("late-duplicate")]
    public void FullSizeMapReturnsEveryOrdinalOrRejectsTheWholeResult(string fault)
    {
        var count=PastedPositions.MaxRows;
        Assert.Equal(5000,count);
        using var table=new DataTable();
        table.Columns.Add("idx",typeof(int));
        table.Columns.Add("id",typeof(long));
        for(var i=0;i<count;i++)
        {
            if(fault=="late-missing" && i==count-1) break;
            long id=9_000_000_000L+count-i; // IDs need not increase with ordinal.
            if(fault=="late-duplicate" && i==count-1) id++;
            table.Rows.Add(i,id);
        }
        using var reader=table.CreateDataReader();
        if(fault!="exact")
        {
            Assert.Throws<DBConcurrencyException>(()=>SqlServerDatabase.DecodeBatchInsertedIds(reader,count));
            return;
        }
        var result=SqlServerDatabase.DecodeBatchInsertedIds(reader,count);
        Assert.Equal(Enumerable.Range(0,count).Select(i=>9_000_000_000L+count-i),result);
    }

    [Fact]
    public void InvalidFinalRowOfFullSizePasteIsRejectedBeforeConnection()
    {
        var input=string.Concat(Enumerable.Repeat("Товар\tшт\t1\t2\n",PastedPositions.MaxRows));
        var rows=PastedPositions.Parse(input).ToArray();
        Assert.Equal(PastedPositions.MaxRows,rows.Length);
        rows[^1]=rows[^1] with { Name="" };
        var result=SqlServerDatabase.PastePositions("not-a-connection",1,1,null,rows,"revision");
        Assert.False(result.Saved);
        Assert.Empty(result.InsertedPositionIds);
        Assert.Equal("revision",result.Revision);
    }

}
