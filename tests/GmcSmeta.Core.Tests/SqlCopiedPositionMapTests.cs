using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCopiedPositionMapTests
{
    [Fact]
    public void CopiedRootAndChildIdsRetainNativeCatalogAndProvenanceBeforeReceipt()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var text=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerPaste.cs"));
        var start=text.IndexOf("private static int WriteCopiedRowsAt",StringComparison.Ordinal);
        var end=text.IndexOf("public sealed record ReplaceUpdate",start,StringComparison.Ordinal);
        var copy=text[start..end];
        Assert.Contains("OUTPUT source.idx, INSERTED.id, INSERTED.catalog_item_id INTO #made",copy);
        Assert.Contains("OUTPUT INSERTED.[order], INSERTED.id, INSERTED.catalog_item_id INTO #made_kids",copy);
        Assert.Contains("p.catalog_item_id=m.catalog_id",copy);
        Assert.Contains("sy.id=p.system_id AND sy.contract_id=@contract",copy);
        Assert.Contains("p.stage_src IS NULL AND p.source_row IS NULL AND p.out_of_kp=0",copy);
        Assert.Contains("(expected.parent_idx IS NOT NULL AND p.parent_id=parent.id)",copy);
        var boundary=copy[copy.IndexOf("private static IReadOnlyList<long> ReadCopiedRowsAtBoundary",StringComparison.Ordinal)
            ..copy.IndexOf("private static IReadOnlyList<long> ReadBatchInsertedIds",StringComparison.Ordinal)];
        Assert.Contains("EXCEPT SELECT expected.qty,expected.price,expected.purchase_price,expected.work_price",boundary);
        Assert.Contains("SELECT p.qty,p.price,p.purchase_price,p.work_price",boundary);
        Assert.Contains("stray.[order]=@at+m.idx AND stray.id<>m.id",boundary);
        Assert.Contains("ownChild.id IS NULL",boundary);
        foreach (var column in new[]{"num","basis","extra_json","cost_note","cost_color"})
            Assert.Contains($"p.{column} IS NOT NULL AND DATALENGTH(p.{column})=0",boundary);
        foreach (var column in new[]{"area_manual","work_sell","work_cost"})
            Assert.Contains($"p.{column} IS NULL",boundary);
        foreach (var column in new[]{"name","unit","note","formulas"})
        {
            Assert.Contains($"DATALENGTH(expected.{column}),CONVERT(varbinary(max),expected.{column})",boundary);
            Assert.Contains($"DATALENGTH(p.{column}),CONVERT(varbinary(max),p.{column})",boundary);
        }
        Assert.Contains("return DecodeBatchInsertedIds(reader, expectedCount, catalogIds)",copy);
        Assert.Contains("reader.NextResult()",copy);
        Assert.Contains("CREATE TABLE #made (idx INT PRIMARY KEY, id BIGINT NOT NULL",copy);
        Assert.Contains("CREATE TABLE #made_kids (idx INT PRIMARY KEY, id BIGINT NOT NULL",copy);
        Assert.Contains("SELECT m.idx,m.id",copy);
    }

    [Fact]
    public void InvalidFinalChildCatalogKeyOfFullSizeCopyIsRejectedBeforeConnection()
    {
        var child = new CopiedChild("Деталь", "шт", 1, "");
        var children = Enumerable.Repeat(child, PastedPositions.MaxRows - 1).ToArray();
        var rows = new[] { new CopiedRow("Позиция", "шт", 1, 0, null, "", "", children) };
        Assert.Null(SqlServerDatabase.ValidateCopiedRows(rows));

        children[^1] = child with { Name = new string('я', 601) };
        Assert.NotNull(SqlServerDatabase.ValidateCopiedRows(rows));
        var result = SqlServerDatabase.InsertCopiedRows("not-a-connection", 1, 1, null, rows, "revision");
        Assert.False(result.Saved);
        Assert.Empty(result.InsertedPositionIds);
        Assert.Equal("revision", result.Revision);
    }

    [Fact]
    public void CopiedMapIsReadOnceAfterTerminalWritesAndBeforeCommitInBothCallers()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var text=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerPaste.cs"));
        var paste=text[text.IndexOf("public static SaveResult InsertCopiedRows",StringComparison.Ordinal)
            ..text.IndexOf("private static ",text.IndexOf("public static SaveResult InsertCopiedRows",StringComparison.Ordinal),StringComparison.Ordinal)];
        var replace=text[text.IndexOf("public static SaveResult ReplaceRows",StringComparison.Ordinal)
            ..text.IndexOf("private static Dictionary<long, long> ReadReplaceTargetSections",StringComparison.Ordinal)];
        foreach(var route in new[]{paste,replace})
        {
            var revision=route.IndexOf("BumpPositionRevision(conn, tx)",StringComparison.Ordinal);
            var baseline=route.IndexOf("DocumentWriteReceipt(conn, tx",StringComparison.Ordinal);
            var proof=route.IndexOf("ReadCopiedRowsAtBoundary(conn, tx",StringComparison.Ordinal);
            var commit=route.IndexOf("tx.Commit()",StringComparison.Ordinal);
            Assert.True(revision>=0 && baseline>revision && proof>baseline && commit>proof,
                "The single native ID proof must run after revision triggers but before COMMIT.");
        }
        var delete=replace.IndexOf("DeleteReplaced(conn, tx",StringComparison.Ordinal);
        var renumber=replace.IndexOf("RenumberSection(conn, tx",StringComparison.Ordinal);
        Assert.True(delete>=0 && renumber>delete &&
            renumber<replace.IndexOf("BumpPositionRevision(conn, tx)",StringComparison.Ordinal));
        var write=text.IndexOf("private static int WriteCopiedRowsAt",StringComparison.Ordinal);
        var read=text.IndexOf("private static IReadOnlyList<long> ReadCopiedRowsAtBoundary",StringComparison.Ordinal);
        Assert.True(write>=0 && read>write);
        Assert.DoesNotContain("ReadBatchInsertedIds",text[write..read]);
        var end=text.IndexOf("private static IReadOnlyList<long> ReadBatchInsertedIds",read,StringComparison.Ordinal);
        var readBatch=text[read..end];
        Assert.Contains("return ReadBatchInsertedIds(conn, tx",readBatch);
        var nativeResult=readBatch.IndexOf("ORDER BY m.idx;",StringComparison.Ordinal);
        var cleanup=readBatch.IndexOf("DROP TABLE #copy_rows; DROP TABLE #made; DROP TABLE #made_kids;",StringComparison.Ordinal);
        Assert.True(nativeResult>=0 && cleanup>nativeResult);
        Assert.Contains("InsertedPositionIds = mismatch",replace);
        Assert.Contains(": Array.Empty<long>()",replace);
    }

    [Fact]
    public void CopiedIdMapRetainsPackedOrdinalsWithoutSortingByGeneratedIdentity()
    {
        using var table=NewMap();
        table.Rows.Add(0,9_000_000_000L);
        table.Rows.Add(1,17L);
        table.Rows.Add(2,31L);
        using var reader=table.CreateDataReader();
        Assert.Equal(new[]{9_000_000_000L,17L,31L},SqlServerDatabase.DecodeBatchInsertedIds(reader,3));
    }

    [Theory]
    [InlineData("wrong-label")]
    [InlineData("ordinal-type")]
    [InlineData("id-type")]
    [InlineData("third-column")]
    [InlineData("null-ordinal")]
    [InlineData("null-id")]
    [InlineData("zero-id")]
    [InlineData("duplicate-id")]
    [InlineData("gap")]
    [InlineData("reordered")]
    [InlineData("short")]
    [InlineData("extra-row")]
    [InlineData("extra-result")]
    public void MalformedOrTrailingMapCannotBecomeAnInsertedPositionReceipt(string fault)
    {
        using var table=NewMap(fault);
        if(fault=="third-column") table.Columns.Add("extra",typeof(int));
        table.Rows.Add(fault=="null-ordinal"?DBNull.Value:fault=="reordered"?1:0,
            fault=="null-id"?DBNull.Value:fault=="zero-id"?0L:17L);
        if(fault!="short")
            table.Rows.Add(fault=="gap"?2:fault=="reordered"?0:1,fault=="duplicate-id"?17L:31L);
        if(fault=="extra-row") table.Rows.Add(2,42L);
        using var trailing=NewMap();
        using var reader=fault=="extra-result"?new DataTableReader(new[]{table,trailing}):table.CreateDataReader();
        Assert.Throws<DBConcurrencyException>(()=>SqlServerDatabase.DecodeBatchInsertedIds(reader,2));
    }

    private static DataTable NewMap(string? fault=null)
    {
        var table=new DataTable();
        table.Columns.Add(fault=="wrong-label"?"order":"idx",fault=="ordinal-type"?typeof(long):typeof(int));
        table.Columns.Add("id",fault=="id-type"?typeof(int):typeof(long));
        return table;
    }

}
