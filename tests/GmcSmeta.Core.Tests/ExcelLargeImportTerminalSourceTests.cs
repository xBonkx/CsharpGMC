using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelLargeImportTerminalSourceTests
{
    [Theory]
    [InlineData("SqlServerExcelAppend.cs", "public static SqlServerDatabase.SaveResult Append(", "BumpPositionRevision(conn, tx)")]
    [InlineData("SqlServerExcelImport.cs", "public static ExcelImportSaved Import(", "BumpRevision(conn, tx)")]
    public void ExistingNativeBatchProofRunsAfterTheLastRevisionWriteAndBeforeCommit(
        string file, string signature, string revisionCall)
    {
        var source=Source(file);
        var at=source.IndexOf(signature,StringComparison.Ordinal);
        var until=source.IndexOf("internal static ",at,StringComparison.Ordinal);
        var route=source[at..until];
        var apply=route.IndexOf("ApplyInTransaction(conn, tx",StringComparison.Ordinal);
        var bump=route.IndexOf(revisionCall,StringComparison.Ordinal);
        var proof=route.IndexOf("SqlServerExcelPositionBatch.Verify(conn, tx",StringComparison.Ordinal);
        var commit=route.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(apply>=0 && bump>apply && proof>bump && commit>proof,
            "The existing exact Excel graph proof must run after the last write but before COMMIT.");
        Assert.Equal(2,route.Split("SqlServerExcelPositionBatch.Verify(",StringSplitOptions.None).Length);
    }

    [Theory]
    [InlineData("#excel_ids")]
    [InlineData("#excel_child_ids")]
    public void TerminalProofUsesTheCatalogIdentityChosenByEachInsert(string map)
    {
        var source=Source("SqlServerExcelPositionBatch.cs");
        Assert.Contains($"CREATE TABLE {map} (idx INT NOT NULL PRIMARY KEY,id BIGINT NOT NULL UNIQUE,catalog_id BIGINT NOT NULL)",source);
        Assert.Contains($"OUTPUT src.idx,INSERTED.id,src.catalog_id INTO {map}(idx,id,catalog_id)",source);

        var verify=source[source.IndexOf("internal static void Verify(",StringComparison.Ordinal)..];
        Assert.Contains("LEFT JOIN dbo.catalog_items c ON c.[key]=r.catalog_key",verify);
        Assert.Contains("c.id<>COALESCE(root.catalog_id,child.catalog_id)",verify);
        Assert.Contains("SELECT p.system_id,p.parent_id,p.catalog_item_id",verify);
        Assert.Contains("COALESCE(m.parent_id,parent.id),COALESCE(root.catalog_id,child.catalog_id)",verify);
        Assert.Contains("THROW 51007,'Excel inserted row differs from source after DML',1",verify);
    }

    [Fact]
    public void ScopedAppendStillRunsItsSingleTerminalProofAfterTheOwnMarker()
    {
        var core=Source("SqlServerExcelAppend.cs");
        Assert.DoesNotContain("SqlServerExcelPositionBatch.Verify(",
            core[core.IndexOf("internal static void ApplyInTransaction",StringComparison.Ordinal)..]);
        var owner=Source("SqlExcelAppendCommand.cs");
        var at=owner.IndexOf("public SqlWriteReceipt Apply(",StringComparison.Ordinal);
        var until=owner.IndexOf("private long[] ReadAddedIds",at,StringComparison.Ordinal);
        var scope=owner[at..until];
        var marker=scope.IndexOf("WriteMarker(conn, tx",StringComparison.Ordinal);
        var verify=scope.IndexOf("SqlServerExcelPositionBatch.Verify(conn, tx",StringComparison.Ordinal);
        var receipt=scope.IndexOf("return new(intent",StringComparison.Ordinal);
        Assert.True(marker>=0 && verify>marker && receipt>verify);
        Assert.Equal(2,scope.Split("SqlServerExcelPositionBatch.Verify(",StringSplitOptions.None).Length);
    }

    [Fact]
    public void LargeAppendStagesLastChildInTheSameNativeBatchAndRejectsLateInvalidInput()
    {
        var block=new ExcelImportBlock { Sheet="Смета", FirstRow=2,LastRow=6002 };
        var section=new ExcelImportSection { Name="Раздел" };
        block.Sections.Add(section);
        for(var i=0;i<6000;i++)
            section.Positions.Add(new ExcelImportPosition { Name="Позиция",Unit="шт",SourceRow=i+2,Quantity=1 });
        var child=new ExcelImportPosition { Name="Комплектующая",Unit="шт",SourceRow=6002,Quantity=1,PurchasePrice=0 };
        section.Positions[^1].Children.Add(child);
        Assert.Single(SqlServerExcelAppend.ValidateInput("estimate.xlsx",[block],default));
        using var rows=SqlServerExcelPositionBatch.NewTable();
        Assert.Equal(6000,SqlServerExcelPositionBatch.AddSectionRows(rows,42,section,default));
        Assert.Equal(6001,rows.Rows.Count);
        Assert.Equal(DBNull.Value,rows.Rows[5999]["purchase_price"]);
        Assert.Equal(5999,rows.Rows[6000]["parent_idx"]);
        Assert.Equal(6000,rows.Rows[6000]["row_order"]);
        Assert.Equal(6002,rows.Rows[6000]["source_row"]);
        Assert.Equal(0d,rows.Rows[6000]["purchase_price"]);
        child.Quantity=-1;
        Assert.Throws<ArgumentException>(()=>SqlServerExcelAppend.ValidateInput("estimate.xlsx",[block],default));
    }

    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db",file));
    }
}
