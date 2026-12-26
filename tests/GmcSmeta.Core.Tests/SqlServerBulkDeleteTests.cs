using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>Offline guards: invalid batches must be rejected before opening a SQL connection.</summary>
public sealed class SqlServerBulkDeleteTests
{
    [Fact]
    public void DeletePositions_RejectsMissingContract()
    {
        var result = SqlServerDatabase.DeletePositions(
            "not-a-connection", 0, new long[] { 10, 11 }, "rev1");
        Assert.False(result.Saved);
        Assert.Equal("rev1", result.Revision);
    }

    [Fact]
    public void DeletePositions_RejectsEmptySelection()
    {
        var result = SqlServerDatabase.DeletePositions(
            "not-a-connection", 5, Array.Empty<long>(), "rev1");
        Assert.False(result.Saved);
        Assert.Contains("Выбери", result.Error);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-3L)]
    public void DeletePositions_RejectsInvalidPositionId(long positionId)
    {
        var result = SqlServerDatabase.DeletePositions(
            "not-a-connection", 5, new[] { 12L, positionId }, "rev1");
        Assert.False(result.Saved);
    }

    [Fact]
    public void DeletePositions_RejectsExcessiveSelection()
    {
        var ids = Enumerable.Range(1, 10001).Select(x => (long)x).ToArray();
        var result = SqlServerDatabase.DeletePositions("not-a-connection", 5, ids, "rev1");
        Assert.False(result.Saved);
        Assert.Contains("10 000", result.Error);
    }

    [Fact]
    public void BulkDeleteProvesTheStagedCascadeAfterAuditAndRevisionBeforeCommit()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerPositions.BulkDelete.cs"));
        var dml=source.IndexOf("if (!DeleteStagedPositionRows(conn,tx,contractId))",StringComparison.Ordinal);
        var audit=source.IndexOf("LogPositionChanges(conn, tx",StringComparison.Ordinal);
        var revision=source.IndexOf("BumpPositionRevision(conn, tx)",StringComparison.Ordinal);
        var terminal=source.IndexOf("using (var terminal = new SqlCommand(BulkDeleteNativeAbsentSql",StringComparison.Ordinal);
        var commit=source.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(dml>=0 && audit>dml && revision>audit && terminal>revision && commit>terminal,
            "The exact staged deletion must be proved after the last write but before COMMIT.");
        Assert.Contains("requested.Select(row => row.Id).SequenceEqual(selectedIds)",source[..dml]);
        var cascadeStart=source.IndexOf("private static bool DeleteStagedPositionRows(",StringComparison.Ordinal);
        var cascadeEnd=source.IndexOf("private static SaveResult RollbackBulkDelete(",StringComparison.Ordinal);
        Assert.True(cascadeStart>commit && cascadeEnd>cascadeStart);
        var cascade=source[cascadeStart..cascadeEnd];
        Assert.Contains("p.system_id=d.system_id AND p.parent_id=d.parent_id",cascade);
        Assert.Contains("p.system_id=d.system_id AND p.parent_id IS NULL AND d.parent_id IS NULL",cascade);
        Assert.Contains("IF @@ROWCOUNT<>@expectedChildren",cascade);
        Assert.Contains("IF @@ROWCOUNT<>@expectedRoots",cascade);
        foreach(var count in new[]{"Procurement","Movements","ShipmentLines","Children","Roots"})
            Assert.Contains($"IF @@ROWCOUNT<>@expected{count} BEGIN SELECT CAST(0 AS int); RETURN; END;",cascade);
        Assert.Contains("using var result=delete.ExecuteReader();",cascade);
        Assert.Contains("ReadBulkDeleteProof(result)",cascade);
        Assert.Contains("return RollbackBulkDelete(tx, revision,",source[dml..audit]);
        Assert.Contains("using (var result = terminal.ExecuteReader())",source[terminal..commit]);
        Assert.Contains("ReadBulkDeleteProof(result)",source[terminal..commit]);
        Assert.Contains("return RollbackBulkDelete(tx, revision,", source[terminal..commit]);
        Assert.Contains("tx.Rollback();\n        return SaveResult.Fail(error, revision);", source.Replace("\r\n","\n"));
        var proof=source[source.IndexOf("private const string BulkDeleteNativeAbsentSql",StringComparison.Ordinal)..];
        foreach(var table in new[]{"positions","procurement","movements","shipment_lines","act_lines"})
            Assert.Contains($"FROM dbo.{table}",proof);
        Assert.Contains("d.id=p.parent_id",proof);
        Assert.Contains("d.id=p.stage_src",proof);
    }


    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void BulkDeleteProofRetainsTheOriginalIntStatus(int status, bool accepted)
    {
        using var table=new DataTable();
        table.Columns.Add("status",typeof(int));
        table.Rows.Add(status);
        using var reader=table.CreateDataReader();
        Assert.Equal(accepted,SqlServerDatabase.ReadBulkDeleteProof(reader));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("wide")]
    [InlineData("bad-status")]
    [InlineData("second-row")]
    [InlineData("second-result")]
    [InlineData("extra-column")]
    public void BulkDeleteRejectsAmbiguousProofBeforeItCanBeUsed(string fault)
    {
        using var table=new DataTable();
        table.Columns.Add("status",fault=="wide"?typeof(long):typeof(int));
        if(fault=="extra-column") table.Columns.Add("extra",typeof(int));
        if(fault!="empty") table.Rows.Add(fault=="null"?DBNull.Value:fault=="bad-status"?2:1);
        if(fault=="second-row") table.Rows.Add(1);
        using var trailing=table.Clone();
        using var reader=fault=="second-result"?new DataTableReader(new[]{table,trailing}):table.CreateDataReader();
        Assert.Throws<DBConcurrencyException>(()=>SqlServerDatabase.ReadBulkDeleteProof(reader));
    }

}
