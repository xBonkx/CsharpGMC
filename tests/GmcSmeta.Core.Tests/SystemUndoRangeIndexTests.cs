using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SystemUndoRangeIndexTests
{
    [Fact]
    public void GeneratedUndoUsesExistingExactLeadingRangeInstallerAndExplicitAdminRepairOnly()
    {
        Assert.Equal(new[]{("systems","parent_id"),("systems","stage_sys_src")},SqlGeneratedSystemRanges.Ranges);
        Assert.Equal(new[]{1,2},SqlGeneratedSystemRanges.Missing([]));
        Assert.Equal(new[]{2},SqlGeneratedSystemRanges.Missing([1]));
        Assert.Empty(SqlGeneratedSystemRanges.Missing([1,2]));
        Assert.Throws<InvalidDataException>(()=>SqlGeneratedSystemRanges.Missing([3]));
        var probe=SqlGeneratedSystemRanges.RangeProofSql;
        Assert.Equal(SqlCatalogFillWorkRanges.BuildLeadingRangeProof(SqlGeneratedSystemRanges.Ranges),probe);
        foreach(var guard in new[]{"k.key_ordinal=1","k.is_included_column=0","i.type IN(1,2)",
            "i.is_disabled=0","i.is_hypothetical=0","i.has_filter=0","i.allow_row_locks=1",
            "c.user_type_id=c.system_type_id","TYPE_ID(N'bigint')","c.max_length=8","c.is_computed=0","st.is_memory_optimized=0"})
            Assert.Contains(guard,probe);
        foreach(var slot in new[]{1,2})
        {
            var sql=SqlGeneratedSystemRanges.CreateSql(slot);
            Assert.Equal(SqlCatalogPurchaseIndexes.CreateSystemUndoRangeSql(slot==2),sql);
            Assert.Contains("THROW 51006",sql);Assert.Contains("TYPE_ID(N'bigint')",sql);
            Assert.Contains($"ON dbo.systems({SqlGeneratedSystemRanges.Ranges[slot-1].Key});",sql);
            Assert.DoesNotContain("DROP ",sql);Assert.DoesNotContain("ALTER ",sql);
        }
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        var ensure=Read("src/GmcSmeta.Core/Db/SqlGeneratedSystemRanges.cs");
        Assert.Contains("var missing=ReadMissing(conn,tx)",ensure);
        Assert.Contains("if(missing.Length==0)return false",ensure);
        Assert.Contains("foreach(var slot in missing)",ensure);
        Assert.Contains("if(ReadMissing(conn,tx).Length!=0)",ensure);
        Assert.Contains("SqlGeneratedSystemRanges.Ensure(conn,tx);",Read("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs"));
        var repairSource=Read("src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs");
        var wrapper=repairSource.Split("internal static bool PrepareSystemUndoRanges(")[1]
            .Split("internal static bool PrepareDocumentLifecycleRanges(")[0];
        Assert.Contains("PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlGeneratedSystemRanges.Ensure)",wrapper);
        var repair=repairSource.Split("private static bool PrepareAdministrativeRanges(")[1]
            .Split("internal static bool PrepareEmptyKpFolder(")[0];
        Assert.True(repair.IndexOf("RequireUpgrade(conn,tx,target,deployment,epoch)",StringComparison.Ordinal)<repair.IndexOf("readOriginalValues()",StringComparison.Ordinal));
        Assert.True(repair.IndexOf("readOriginalValues()",StringComparison.Ordinal)<repair.IndexOf("ensure(conn,tx)",StringComparison.Ordinal));
        Assert.Contains("RequireExactInstallation(conn,tx,deployment,epoch)",repair);
        var cli=Read("tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs");
        int status=cli.IndexOf("if(systemRangesStatus || documentRangesStatus || missing.Length==0)",StringComparison.Ordinal),backup=cli.IndexOf("var backupPath = Backup(",StringComparison.Ordinal),
            prepare=cli.IndexOf("=> SqlRuntimeObjectCreateUpgrade.PrepareSystemUndoRanges",StringComparison.Ordinal),
            fingerprint=cli.IndexOf("MigrationFingerprint.RequireSame(rangeBefore",StringComparison.Ordinal),commit=cli.IndexOf("try { tx.Commit(); }",StringComparison.Ordinal);
        Assert.True(status>=0&&status<backup&&backup<prepare&&prepare<fingerprint&&fingerprint<commit);
        var unknown=cli[cli.IndexOf("catch when (prepareAccess || operation is",commit,StringComparison.Ordinal)..];
        Assert.Contains("or \"--prepare-system-undo-ranges\" or \"--prepare-document-lifecycle-ranges\"",unknown);
        Assert.Contains("UNKNOWN_COMMIT_REQUIRES_INSPECTION",unknown);
        var writer=Read("src/GmcSmeta.Core/Db/SqlServerSystemCopy.UndoProof.cs");
        Assert.Contains("IsSystemSchemaEligible",writer);Assert.DoesNotContain("SqlGeneratedSystemRanges.Ensure",writer);
    }

    public sealed class LocalSystemRangeSqlFactAttribute:FactAttribute
    {
        public LocalSystemRangeSqlFactAttribute()
        {
            if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GMC_SYSTEM_UNDO_RANGE_SQL") is not ("localdb" or "localhost"))
                Skip="Set GMC_SYSTEM_UNDO_RANGE_SQL=localdb or localhost for the unique rollback-only tempdb index fixture.";
        }
    }

    private static SqlConnection Open()
    {
        bool local=Environment.GetEnvironmentVariable("GMC_SYSTEM_UNDO_RANGE_SQL")=="localdb";
        var conn=new SqlConnection(local?@"Server=(localdb)\MSSQLLocalDB;Database=tempdb;Integrated Security=true;Encrypt=optional;Pooling=false":
            "Server=localhost;Database=tempdb;Integrated Security=true;Encrypt=true;Pooling=false");
        conn.Open();Assert.Equal("tempdb",conn.Database);return conn;
    }

    [LocalSystemRangeSqlFact]
    public void ActualNativeIndexesRejectWrongRangesAndKeepSuitableLeadingKeyWithoutDuplication()
    {
        using var conn=Open();
        foreach(bool existing in new[]{false,true})
        {
            string table="dbo.gmc_system_range_test_"+Guid.NewGuid().ToString("N");
            string Local(string sql)=>sql.Replace("dbo.systems",table,StringComparison.Ordinal);
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            using(var cmd=new SqlCommand{Connection=conn,Transaction=tx})
            {
                void Execute(string sql){cmd.CommandText=sql;cmd.ExecuteNonQuery();}
                object? Scalar(string sql){cmd.CommandText=sql;return cmd.ExecuteScalar();}
                Dictionary<int,string> Found()=>SqlCatalogFillWorkRanges.IndexNames(conn,tx,Local(SqlGeneratedSystemRanges.RangeProofSql),default);
                Execute($"CREATE TABLE {table}(id bigint PRIMARY KEY,parent_id bigint NULL,stage_sys_src bigint NULL);"+
                    $"CREATE INDEX wrong_tail ON {table}(id,parent_id) INCLUDE(stage_sys_src);"+
                    $"CREATE INDEX filtered_stage ON {table}(stage_sys_src) WHERE stage_sys_src IS NOT NULL;"+
                    $"CREATE INDEX disabled_parent ON {table}(parent_id); ALTER INDEX disabled_parent ON {table} DISABLE;"+
                    $"INSERT {table} VALUES(1,NULL,NULL),(2,1,NULL),(3,1,7),(4,NULL,7);");
                Assert.Equal(new[]{1,2},SqlGeneratedSystemRanges.Missing(Found().Keys));
                if(existing)Execute($"CREATE INDEX already_parent_first ON {table}(parent_id,id);");
                var original=(byte[])Scalar($"SELECT HASHBYTES('SHA2_256',(SELECT * FROM {table} ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES));")!;
                var missing=SqlGeneratedSystemRanges.Missing(Found().Keys);
                Assert.Equal(existing?new[]{2}:new[]{1,2},missing);
                foreach(var slot in missing)Execute(Local(SqlGeneratedSystemRanges.CreateSql(slot)));
                var found=Found();Assert.Empty(SqlGeneratedSystemRanges.Missing(found.Keys));
                Assert.Equal(existing?"already_parent_first":"IX_gmc_catalog_systems_parent_id",found[1]);
                Assert.Equal("IX_gmc_catalog_systems_stage_sys_src",found[2]);
                Assert.Equal(existing?0:1,Scalar($"SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID(N'{table}') AND name=N'IX_gmc_catalog_systems_parent_id';"));
                foreach(var slot in SqlGeneratedSystemRanges.Missing(Found().Keys))Execute(Local(SqlGeneratedSystemRanges.CreateSql(slot)));
                Assert.Equal(original,(byte[])Scalar($"SELECT HASHBYTES('SHA2_256',(SELECT * FROM {table} ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES));")!);
                foreach(var (slot,value,expected) in new[]{(1,1L,new long[]{2,3}),(2,7L,new long[]{3,4})})
                {
                    var key=SqlGeneratedSystemRanges.Ranges[slot-1].Key;
                    cmd.CommandText=$"SELECT id FROM {table} {SqlCatalogFillWorkRanges.Seek(found[slot],key,hold:true)} WHERE {key}={value} ORDER BY id;";
                    using var r=cmd.ExecuteReader();var ids=new List<long>();while(r.Read())ids.Add(r.GetInt64(0));Assert.Equal(expected,ids);
                }
                tx.Rollback();
            }
            using var absent=new SqlCommand($"SELECT OBJECT_ID(N'{table}',N'U');",conn);Assert.Equal(DBNull.Value,absent.ExecuteScalar());
        }
    }

    [LocalSystemRangeSqlFact]
    public void ExactRangePreparationRejectsWrongNativeTypeAndNameCollisionAndRollsBackPartialDdl()
    {
        using var conn=Open();
        foreach(bool collision in new[]{false,true})
        {
            string table="dbo.gmc_system_range_refuse_"+Guid.NewGuid().ToString("N");
            string Local(string sql)=>sql.Replace("dbo.systems",table,StringComparison.Ordinal);
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            using(var cmd=new SqlCommand{Connection=conn,Transaction=tx})
            {
                cmd.CommandText=$"CREATE TABLE {table}(id bigint PRIMARY KEY,parent_id "+(collision?"bigint":"int")+" NULL,stage_sys_src bigint NULL);"+
                    (collision?$"CREATE INDEX IX_gmc_catalog_systems_stage_sys_src ON {table}(id,stage_sys_src);":"");
                cmd.ExecuteNonQuery();
                var missing=SqlGeneratedSystemRanges.Missing(SqlCatalogFillWorkRanges.IndexNames(conn,tx,Local(SqlGeneratedSystemRanges.RangeProofSql),default).Keys);
                Assert.Equal(new[]{1,2},missing);
                if(collision){cmd.CommandText=Local(SqlGeneratedSystemRanges.CreateSql(1));cmd.ExecuteNonQuery();}
                cmd.CommandText=Local(SqlGeneratedSystemRanges.CreateSql(collision?2:1));
                Assert.Equal(51006,Assert.Throws<SqlException>(()=>cmd.ExecuteNonQuery()).Number);
                if(tx.Connection is not null)tx.Rollback();
            }
            using var absent=new SqlCommand($"SELECT OBJECT_ID(N'{table}',N'U');",conn);Assert.Equal(DBNull.Value,absent.ExecuteScalar());
        }
    }
}
