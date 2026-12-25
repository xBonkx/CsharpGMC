using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpCopySourceSnapshotTests
{
    [Fact]
    public void CaptureUsesTheSameBoundedSourceReaderBeforeDialogAndUnderTheWriter()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlKpCopySourceSnapshot.cs");
        Assert.True(File.Exists(path), "There is no captured source graph to carry through the copy dialog.");
        var file = File.ReadAllText(path);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", file);
        Assert.Contains("cursor.IsCompletedContinuationOf(displayed)", file);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Serializable", file);
        Assert.Contains("SqlServerWorkspace.KpArchiveExistsInSnapshotSql", file);
        Assert.Contains("c.stage_of IS NULL AND c.stage_rest=0", file);
        Assert.Contains("c.base_contract_id IS NULL AND c.agreement_id IS NULL", file);
        Assert.Contains("FROM dbo.agreement_migration_links ml WITH (FORCESEEK) WHERE ml.document_id=c.id", file);
        // Ordinary locked source and verified locked remainder retain their old read-only copy branches.
        Assert.Contains("(@parent IS NULL AND c.stage_of IS NULL AND c.stage_rest=0 AND (c.stage_no IS NULL OR c.stage_no=0))",file);
        Assert.Contains("(@regularStage=0 AND c.stage_rest=1 AND c.locked=1)",file);
        Assert.Contains("(@regularStage=1 AND c.stage_rest=0 AND c.locked=0)",file);

        Assert.Contains("c.stage_no IS NULL OR c.stage_no=0", file);
        Assert.Contains("c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0", file);
        Assert.Contains("FROM dbo.systems sy WITH (FORCESEEK)", file);
        Assert.Contains("FROM (SELECT TOP(@systems) id FROM dbo.systems WITH (FORCESEEK) WHERE contract_id=@source) sy", file);
        Assert.Contains("JOIN dbo.positions p WITH (FORCESEEK) ON p.system_id=sy.id", file);
        Assert.Contains("OPTION (FORCE ORDER, LOOP JOIN)", file);
        Assert.Contains("MaxSystems + 1", file);
        Assert.Contains("MaxPositions + 1", file);
        Assert.Contains("p.cost_note,p.cost_color,p.work_sell,p.work_cost", file);
        Assert.DoesNotContain("meta.rev", file);
        Assert.Contains("try { cmd.Cancel(); }", file);
    }
    [Fact]
    public void DigestBindsNativeFinancialValuesFormulasAndBothHierarchyLevels()
    {
        using var data = Projection();
        var original = Read(data);
        Assert.Equal(original, Read(data));
        foreach (var (table, ordinal, value) in new (int, int, object)[]
        {
            (0, 4, 9L), (0, 5, double.BitIncrement(22d)), (0, 19, "form "),
            (1, 2, 1L), (1, 3, 5L),
            (2, 2, 2L), (2, 3, 1L), (2, 4, true), (2, 11, double.BitIncrement(3d)),
            (2, 13, 0d), (2, 15, "{\"area\":{\"system_id\":2}}"), (2, 17, "=1+2 "),
            (2, 22, 0d), (2, 23, 0d)
        })
        {
            var row = data.Tables[table].Rows[0];
            var prior = row[ordinal];
            row[ordinal] = value;
            Assert.NotEqual(original, Read(data));
            row[ordinal] = prior;
        }
        data.Tables[2].Rows.Clear();
        Assert.NotEqual(original, Read(data));
    }

    [Fact]
    public void SnapshotRejectsMissingWrongOrOverBudgetSourceAndDuplicateEdges()
    {
        using var data = Projection();
        Assert.Throws<SqlWriteDependencyException>(() => Read(data, 98));
        data.Tables[0].Rows[0][1] = SqlKpCopySourceSnapshot.MaxNativeTextBytes;
        Assert.Throws<SqlWriteDependencyException>(() => Read(data)); // aggregate, not just per-row bytes
        data.Tables[0].Rows[0][1] = 12L;
        data.Tables[2].Rows.Add(data.Tables[2].Rows[0].ItemArray);
        Assert.Throws<SqlWriteDependencyException>(() => Read(data));
        data.Tables[0].Rows.Clear();
        Assert.Throws<SqlWriteDependencyException>(() => Read(data));
    }

    [Fact]
    public void RegularStageOwnerAndParentAreExactAndItsNativeStageNumberIsInTheSnapshot()
    {
        var epoch=Guid.NewGuid();
        var parent=new SqlSectionIdentity(11,77,epoch,"","kp",6,null,null,"",null,"",null,false,true);
        var stage=parent with {ContractId=42,StageOf=11,ParentKind="kp"};
        SqlKpCopySourceSnapshot.RequireRegularStageOwner(stage,parent,77,42,11);
        foreach(var changed in new[]{stage with {Locked=true},stage with {ObjectId=88},stage with {StageOf=90},
            stage with {CompanyId=null},stage with {AgreementId=9},stage with {ParentKind="main"},
            stage with {ProtocolEpoch=Guid.NewGuid()}})
            Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopySourceSnapshot.RequireRegularStageOwner(changed,parent,77,42,11));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopySourceSnapshot.RequireRegularStageOwner(stage,parent with {Locked=true},77,42,11));
        using var data=Projection();
        var old=Read(data);
        var header=data.Tables[0];
        header.Columns.Add("stage_no",typeof(int)); header.Columns.Add("stage_rest",typeof(bool)); header.Columns.Add("stage_sum",typeof(double));
        header.Rows[0][22]=2; header.Rows[0][23]=false; header.Rows[0][24]=DBNull.Value;
        string StageDigest() {using var reader=data.CreateDataReader();return SqlKpCopySourceSnapshot.ReadDigest(reader,42,regularStage:true);}
        var current=StageDigest();
        Assert.NotEqual(old,current);
        header.Rows[0][22]=3; Assert.NotEqual(current,StageDigest());
        header.Rows[0][22]=2; header.Rows[0][24]=0d; Assert.NotEqual(current,StageDigest());
        header.Rows[0][24]=DBNull.Value; Assert.Equal(current,StageDigest());
        using var wrongShape=data.CreateDataReader();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopySourceSnapshot.ReadDigest(wrongShape,42));
    }

    [Fact]
    public void RegularStageReusesNativeAllocationReadAndChecksTheActualStageId()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core"))) root=root.Parent;
        Assert.NotNull(root);
        var dir=Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db");
        var file=File.ReadAllText(Path.Combine(dir,"SqlKpCopySourceSnapshot.cs"));
        Assert.Contains("SqlSystemCopyCommand.AppendAllocationsRead(cmd,stage)",file);
        Assert.Contains("ReadRegularStageIdentity(conn,tx,sourceId,token)",file);
        Assert.Contains("ReadRegularStageIdentity(conn,tx,fullId,token)",file);
        Assert.Contains("expected.SourceId, token, expected.FullId, expected.RegularStage",file);
        Assert.Contains("SqlStageCreationCommand.ReadRestDigestResults(reader,token)",file);
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql",file);
        Assert.Contains("SqlSectionIdentity.ReadOwned(reader,id,token)",file);
        Assert.Contains("tx.IsolationLevel!=IsolationLevel.Serializable",file);
        var common=File.ReadAllText(Path.Combine(dir,"SqlSystemCopyCommand.Allocations.cs"));
        Assert.Contains("var full = owner.StageOf ?? owner.ContractId", common);
        Assert.Contains("id=@stage AND full_id=@full",common);
        Assert.Contains("cmd.Parameters.Add(\"@stage\", SqlDbType.BigInt).Value = owner.StageOf.HasValue ? (object)owner.ContractId : DBNull.Value;",common);
    }

    private static string Read(DataSet data, long id = 42)
    {
        using var reader = data.CreateDataReader();
        return SqlKpCopySourceSnapshot.ReadDigest(reader, id);
    }

    private static DataSet Projection()
    {
        var data = new DataSet();
        // Concrete DataTables model the three native result shapes, without a SQL Server.
        Add("header", 42L, 12L, "Папка", 77L, 6L, 22d, "kp", "08", "19.12.2026", "КП", "sum",
            7d, 8d, 9d, "", 10d, 11d, "", "", "form", 12d, false);
        Add("sections", 10L, 8L, DBNull.Value, 4L, "Section", "", 0d, "");
        Add("positions", 100L, 12L, 10L, DBNull.Value, false, 1L, 666L, "", "basis", "Name", "ea",
            3d, 100d, DBNull.Value, "", "{\"area\":{\"system_id\":1}}", 22L, "=1+2", 0d, 12d, "", "", DBNull.Value, DBNull.Value);
        return data;

        void Add(string name, params object[] values)
        {
            var table = data.Tables.Add(name);
            for (var i = 0; i < values.Length; i++)
                table.Columns.Add($"c{i}", values[i] == DBNull.Value
                    ? name == "positions" && i >= 13 ? typeof(double) : typeof(long)
                    : values[i].GetType());
            table.Rows.Add(values);
        }
    }
}
