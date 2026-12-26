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
        var applyStart=source.IndexOf("private static void ApplyPastedPositionsAt(",StringComparison.Ordinal);
        var finish=source.IndexOf("internal static IReadOnlyList<long> ReadPastedRowsAtBoundary",StringComparison.Ordinal);
        Assert.True(start>=0 && finish>start,"Large paste needs a terminal native ID proof, not early OUTPUT alone.");
        Assert.True(applyStart>start && applyStart<finish);
        var route=source[start..applyStart];
        var dml=source[applyStart..finish];
        var apply=route.IndexOf("ApplyPastedPositionsAt(conn, tx",StringComparison.Ordinal);
        var audit=dml.IndexOf("LogSectionChange(conn, tx",StringComparison.Ordinal);
        var revision=route.IndexOf("BumpPositionRevision(conn, tx)",StringComparison.Ordinal);
        var baseline=route.IndexOf("DocumentWriteReceipt(conn, tx",StringComparison.Ordinal);
        var proof=route.IndexOf("ReadPastedRowsAtBoundary(conn, tx",StringComparison.Ordinal);
        var commit=route.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(audit>=0 && apply>=0 && revision>apply && baseline>revision && proof>baseline && commit>proof);
        Assert.True(dml.IndexOf("SqlDmlCount.Execute(insert)",StringComparison.Ordinal)<audit);
        Assert.Contains("new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)",dml);
        Assert.Contains("SqlDmlCount.Execute(insert) != rows.Count",dml);
        Assert.Contains("CREATE TABLE #paste_made (idx INT PRIMARY KEY, id BIGINT NOT NULL, catalog_id BIGINT NOT NULL)",dml);
        Assert.Contains("OUTPUT INSERTED.[order], INSERTED.id, INSERTED.catalog_item_id INTO #paste_made",dml);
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

    [Fact]
    public void ExistingPasteDmlCanBeRunInsideOneCallerOwnedTransaction()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerPaste.cs"));
        var begin=source.IndexOf("private static void ApplyPastedPositionsAt(",StringComparison.Ordinal);
        var end=source.IndexOf("internal static IReadOnlyList<long> ReadPastedRowsAtBoundary",StringComparison.Ordinal);
        Assert.True(begin>=0 && end>begin,"The scoped writer needs the existing DML as a caller-owned core.");
        var legacy=source[source.IndexOf("public static SaveResult PastePositions",StringComparison.Ordinal)..begin];
        var apply=legacy.IndexOf("ApplyPastedPositionsAt(conn, tx",StringComparison.Ordinal);
        var bump=legacy.IndexOf("BumpPositionRevision(conn, tx)",StringComparison.Ordinal);
        var confirm=legacy.IndexOf("ReadPastedRowsAtBoundary(conn, tx",StringComparison.Ordinal);
        var commit=legacy.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(apply>=0 && bump>apply && confirm>bump && commit>confirm);
        var core=source[begin..end];
        Assert.Contains("SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)",core);
        Assert.Contains("LogSectionChange(conn, tx",core);
        Assert.DoesNotContain("BeginTransaction",core);
        Assert.DoesNotContain("BumpPositionRevision",core);
        Assert.DoesNotContain("tx.Commit()",core);
    }

    [Fact]
    public void TsvBoundaryRejectsUnexpectedNativeMetadataAndWorkDefaults()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerPaste.cs"));
        var apply=source.IndexOf("private static void ApplyPastedPositionsAt(",StringComparison.Ordinal);
        var terminal=source.IndexOf("internal static IReadOnlyList<long> ReadPastedRowsAtBoundary",StringComparison.Ordinal);
        Assert.True(apply>=0 && terminal>apply);
        // TSV explicitly writes these values; they are not derived from
        // schema-specific defaults, a price history or copied formulas.
        Assert.Contains("p.note,N'',NULL,@at+p.idx,0,N'',NULL,NULL,NULL,N'',N'',NULL,NULL",source[apply..terminal]);
        var read=source[terminal..];
        Assert.Contains("AND {{PlainInsertedPositionDefaultsSql}}",read);
        Assert.Contains("p.formulas IS NOT NULL AND DATALENGTH(p.formulas)=0",read);
        Assert.Contains("p.work_price IS NULL",read);
        var start=source.IndexOf("internal const string PlainInsertedPositionDefaultsSql",StringComparison.Ordinal);
        Assert.True(start>=0);
        var common=source[start..source.IndexOf("\"\"\";",start,StringComparison.Ordinal)];
        foreach(var field in new[]{ "num", "basis", "extra_json", "cost_note", "cost_color" })
            Assert.Contains($"p.{field} IS NOT NULL AND DATALENGTH(p.{field})=0",common);
        foreach(var field in new[]{ "area_manual", "work_sell", "work_cost" })
            Assert.Contains($"p.{field} IS NULL",common);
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
