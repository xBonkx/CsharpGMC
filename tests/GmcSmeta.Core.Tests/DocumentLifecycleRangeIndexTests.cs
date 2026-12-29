using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class DocumentLifecycleRangeIndexTests
{
    [Fact]
    public void DocumentLifecycleUsesExactFourLeadingRangesAndSharedExplicitAdminPreparation()
    {
        Assert.Equal(new[]{("smr_costs","contract_id"),("attachments","contract_id"),
            ("spec_revisions","contract_id"),("price_history","contract_id")},SqlDocumentLifecycleRanges.Ranges);
        Assert.Equal(new[]{1,2,3,4},SqlDocumentLifecycleRanges.Missing([]));
        Assert.Equal(new[]{2,4},SqlDocumentLifecycleRanges.Missing([1,3]));
        Assert.Empty(SqlDocumentLifecycleRanges.Missing([1,2,3,4]));
        Assert.Throws<InvalidDataException>(()=>SqlDocumentLifecycleRanges.Missing([5]));
        var proof=SqlDocumentLifecycleRanges.RangeProofSql;
        Assert.Equal(SqlCatalogFillWorkRanges.BuildLeadingRangeProof(SqlDocumentLifecycleRanges.Ranges),proof);
        foreach(var guard in new[]{"k.key_ordinal=1","k.is_included_column=0","i.type IN(1,2)","i.is_disabled=0",
            "i.is_hypothetical=0","i.has_filter=0","i.allow_row_locks=1","c.user_type_id=c.system_type_id",
            "TYPE_ID(N'bigint')","c.max_length=8","c.is_computed=0","st.is_memory_optimized=0"})Assert.Contains(guard,proof);
        for(int slot=1;slot<=4;slot++)
        {
            var table=SqlDocumentLifecycleRanges.Ranges[slot-1].Table;var sql=SqlDocumentLifecycleRanges.CreateSql(slot);
            Assert.Equal(SqlCatalogPurchaseIndexes.CreateDocumentLifecycleRangeSql(slot),sql);
            Assert.Contains($"CREATE INDEX [IX_gmc_catalog_{table}_contract_id] ON dbo.{table}(contract_id);",sql);
            Assert.Contains("THROW 51006",sql);Assert.Contains("TYPE_ID(N'bigint')",sql);
            Assert.DoesNotContain("DROP ",sql);Assert.DoesNotContain("ALTER ",sql);
        }
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlDocumentLifecycleRanges.CreateSql(0));
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        Assert.Contains("SqlDocumentLifecycleRanges.Ensure(conn,tx);",Read("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs"));
        var repair=Read("src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs");
        Assert.Contains("PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlDocumentLifecycleRanges.Ensure)",repair);
        var cli=Read("tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs");
        int status=cli.IndexOf("if(systemRangesStatus || documentRangesStatus || missing.Length==0)",StringComparison.Ordinal),backup=cli.IndexOf("var backupPath = Backup(",StringComparison.Ordinal),
            prepare=cli.IndexOf("=> SqlRuntimeObjectCreateUpgrade.PrepareDocumentLifecycleRanges",StringComparison.Ordinal),fingerprint=cli.IndexOf("MigrationFingerprint.RequireSame(rangeBefore",StringComparison.Ordinal),commit=cli.IndexOf("try { tx.Commit(); }",StringComparison.Ordinal);
        Assert.True(status>=0&&status<backup&&backup<prepare&&prepare<fingerprint&&fingerprint<commit);
        Assert.Contains("if(systemRangesPrepare || documentRangesPrepare || emptyObjectRangesPrepare)",cli);
        var unknown=cli[cli.IndexOf("catch when (prepareAccess || operation is",commit,StringComparison.Ordinal)..];
        Assert.Contains("or \"--prepare-system-undo-ranges\" or \"--prepare-document-lifecycle-ranges\"",unknown);
        Assert.Contains("UNKNOWN_COMMIT_REQUIRES_INSPECTION",unknown);
        Assert.Contains("UNKNOWN_COMMIT_REQUIRES_INSPECTION",cli);
        var empty=Read("src/GmcSmeta.Core/Db/SqlServerWorkspace.EmptyKpTrash.cs");
        foreach(var (table,key) in SqlDocumentLifecycleRanges.Ranges)Assert.Contains($"(\"{table}\", \"{key}\")",empty);
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)",empty);
        var stage=Read("src/GmcSmeta.Core/Db/SqlServerTrash.StageForget.cs");
        Assert.Contains("ShapeSql(forWrite,present:false)",stage);
        Assert.DoesNotContain("SqlDocumentLifecycleRanges.Ensure",empty);Assert.DoesNotContain("SqlDocumentLifecycleRanges.Ensure",stage);
    }

    [SystemUndoRangeIndexTests.LocalSystemRangeSqlFact]
    public void FourLifecycleRangesCompileExactProtectedAbsenceSeekAndPreserveRowsWithNoDuplicateIndex()
    {
        bool local=Environment.GetEnvironmentVariable("GMC_SYSTEM_UNDO_RANGE_SQL")=="localdb";
        using var conn=new SqlConnection(local?@"Server=(localdb)\MSSQLLocalDB;Database=tempdb;Integrated Security=true;Encrypt=optional;Pooling=false":
            "Server=localhost;Database=tempdb;Integrated Security=true;Encrypt=true;Pooling=false");
        conn.Open();Assert.Equal("tempdb",conn.Database);
        var testTables=SqlDocumentLifecycleRanges.Ranges.Select(_=>"dbo.gmc_lifecycle_range_test_"+Guid.NewGuid().ToString("N")).ToArray();
        string Local(string sql)
        {
            for(int i=0;i<testTables.Length;i++)sql=sql.Replace("dbo."+SqlDocumentLifecycleRanges.Ranges[i].Table,testTables[i],StringComparison.Ordinal);
            return sql;
        }
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        using(var cmd=new SqlCommand{Connection=conn,Transaction=tx})
        {
            void Execute(string sql){cmd.CommandText=sql;cmd.ExecuteNonQuery();}
            object? Scalar(string sql){cmd.CommandText=sql;return cmd.ExecuteScalar();}
            Dictionary<int,string> Found()=>SqlCatalogFillWorkRanges.IndexNames(conn,tx,Local(SqlDocumentLifecycleRanges.RangeProofSql),default);
            byte[][] Fingerprints()=>testTables.Select(table=>(byte[])Scalar($"SELECT HASHBYTES('SHA2_256',(SELECT * FROM {table} ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES));")!).ToArray();
            foreach(var table in testTables)
                Execute($"CREATE TABLE {table}(id bigint PRIMARY KEY,contract_id bigint NULL); CREATE INDEX wrong_tail ON {table}(id,contract_id); CREATE INDEX filtered ON {table}(contract_id) WHERE contract_id IS NOT NULL; CREATE INDEX disabled_range ON {table}(contract_id); ALTER INDEX disabled_range ON {table} DISABLE; INSERT {table} VALUES(1,NULL),(2,5),(3,5),(4,7);");
            Assert.Equal(new[]{1,2,3,4},SqlDocumentLifecycleRanges.Missing(Found().Keys));
            Execute($"CREATE INDEX existing_longer ON {testTables[2]}(contract_id,id);");
            var before=Fingerprints();Assert.Equal(new[]{1,2,4},SqlDocumentLifecycleRanges.Missing(Found().Keys));
            foreach(var slot in SqlDocumentLifecycleRanges.Missing(Found().Keys))Execute(Local(SqlDocumentLifecycleRanges.CreateSql(slot)));
            var found=Found();Assert.Empty(SqlDocumentLifecycleRanges.Missing(found.Keys));Assert.Equal("existing_longer",found[3]);
            foreach(var slot in new[]{1,2,4})Assert.Equal($"IX_gmc_catalog_{SqlDocumentLifecycleRanges.Ranges[slot-1].Table}_contract_id",found[slot]);
            Assert.Equal(0,Scalar($"SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID(N'{testTables[2]}') AND name=N'IX_gmc_catalog_spec_revisions_contract_id';"));
            foreach(var slot in SqlDocumentLifecycleRanges.Missing(Found().Keys))Execute(Local(SqlDocumentLifecycleRanges.CreateSql(slot)));
            var after=Fingerprints();for(int i=0;i<before.Length;i++)Assert.Equal(before[i],after[i]);
            foreach(var table in testTables)
            {
                Assert.True((bool)Scalar($"SELECT CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM {table} WITH(HOLDLOCK,FORCESEEK) WHERE contract_id=40076) THEN 1 ELSE 0 END);")!);
                Assert.False((bool)Scalar($"SELECT CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM {table} WITH(HOLDLOCK,FORCESEEK) WHERE contract_id=5) THEN 1 ELSE 0 END);")!);
            }
            tx.Rollback();
        }
        foreach(var table in testTables){using var absent=new SqlCommand($"SELECT OBJECT_ID(N'{table}',N'U');",conn);Assert.Equal(DBNull.Value,absent.ExecuteScalar());}
    }
}
