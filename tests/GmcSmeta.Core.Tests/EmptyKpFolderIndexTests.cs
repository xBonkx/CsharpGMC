using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpFolderIndexTests
{
    [Fact]
    public void SetupRepairsOnlyTheMissingNativeSeekAndNeverFromTheButton()
    {
        var probe = SqlEmptyKpFolderIndex.ProbeSql;
        foreach (var guard in new[]{"k.key_ordinal=1","k.is_included_column=0","i.type IN (1,2)",
            "i.is_disabled=0","i.is_hypothetical=0","i.has_filter=0","i.allow_row_locks=1",
            "N'object_id'","c.user_type_id=c.system_type_id","TYPE_ID(N'bigint')","c.is_computed=0"})
            Assert.Contains(guard,probe);
        Assert.DoesNotContain("CREATE ",probe);
        var create = SqlEmptyKpFolderIndex.CreateSql;
        Assert.Contains("THROW 51006",create);
        Assert.Contains("ON dbo.contracts(object_id);",create);
        Assert.DoesNotContain("DROP ",create);
        Assert.DoesNotContain("ALTER ",create);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root = root.Parent;
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName,path));
        var read = Read("src/GmcSmeta.Core/Db/SqlEmptyKpCreateCommand.cs");
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)",read);
        Assert.Contains("SELECT TOP(@limit) id,[order],company_id",read);
        Assert.DoesNotContain("SqlEmptyKpFolderIndex.Ensure",read);
        Assert.Contains("SqlEmptyKpFolderIndex.Ensure(conn, tx);",Read("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs"));
        var tool = Read("tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs");
        var backup = tool.IndexOf("var backupPath = Backup(",StringComparison.Ordinal);
        var repair = tool.IndexOf("=> SqlRuntimeObjectCreateUpgrade.PrepareEmptyKpFolder",StringComparison.Ordinal);
        Assert.True(tool.IndexOf("if (folderStatus || ready)",StringComparison.Ordinal) < backup && backup >= 0 && repair > backup);
    }

    // Explicit Windows integration check. Only unique rollback-only test tables in tempdb;
    // no deployment connection string, master/business table, DDL or data is borrowed.
    public sealed class LocalFolderSqlFactAttribute : FactAttribute
    {
        public LocalFolderSqlFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GMC_EMPTY_KP_FOLDER_SQL") is not ("localdb" or "localhost"))
                Skip = "Set GMC_EMPTY_KP_FOLDER_SQL=localdb or localhost on the Windows test computer.";
        }
    }

    [LocalFolderSqlFact]
    public void MissingSeekRaises8622ThenScopedRepairReadsOnlyThisFolderIncludingItsStages()
    {
        var local = Environment.GetEnvironmentVariable("GMC_EMPTY_KP_FOLDER_SQL") == "localdb";
        using var conn = new SqlConnection(local
            ? @"Server=(localdb)\MSSQLLocalDB;Database=tempdb;Integrated Security=true;Encrypt=optional;Pooling=false"
            : "Server=localhost;Database=tempdb;Integrated Security=true;Encrypt=true;Pooling=false");
        conn.Open();
        Assert.Equal("tempdb",conn.Database);
        var table = "dbo.gmc_folder_index_test_" + Guid.NewGuid().ToString("N");
        string LocalSql(string sql) => sql.Replace("dbo.contracts",table,StringComparison.Ordinal);
        string select = LocalSql("SELECT TOP(@limit) id,[order],company_id FROM dbo.contracts WITH (HOLDLOCK,FORCESEEK) WHERE object_id=@id;");
        void Seed(SqlCommand cmd)
        {
            cmd.CommandText = $"""
                CREATE TABLE {table}(id bigint PRIMARY KEY,object_id bigint NOT NULL,stage_of bigint NULL,[order] int,company_id bigint);
                CREATE INDEX IX_wrong_key ON {table}(stage_of,object_id);
                INSERT {table} VALUES(1,7,NULL,1,NULL),(2,7,1,2,NULL),(3,8,NULL,1,NULL);
                """;
            cmd.ExecuteNonQuery();
            cmd.Parameters.Add("@limit",SqlDbType.Int).Value=SqlEmptyKpCreateCommand.MaxMembers+1;
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=7L;
        }
        // A plan compilation error must not share transaction/catalog state with the repair.
        // Both independently created physical fixtures disappear on rollback, even on failure.
        using (var before = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        using (var rejected = new SqlCommand { Connection=conn, Transaction=before })
        {
            Seed(rejected);
            rejected.CommandText=select;
            Assert.Equal(8622,Assert.Throws<SqlException>(()=> rejected.ExecuteScalar()).Number);
            if (before.Connection is not null) before.Rollback();
        }
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        using var cmd = new SqlCommand { Connection=conn, Transaction=tx };
        Seed(cmd);
        bool Ready() { cmd.CommandText = LocalSql(SqlEmptyKpFolderIndex.ProbeSql); return Equals(cmd.ExecuteScalar(),1); }
        Assert.False(Ready());
        cmd.CommandText=LocalSql(SqlEmptyKpFolderIndex.CreateSql);
        cmd.ExecuteNonQuery();
        Assert.True(Ready());
        foreach (var sql in new[]{select,select.Replace("HOLDLOCK,","",StringComparison.Ordinal)})
        {
            cmd.CommandText=sql;
            using var r=cmd.ExecuteReader();
            var ids=new List<long>();
            while(r.Read()) ids.Add(r.GetInt64(0));
            Assert.Equal(new long[]{1,2},ids.Order());
        }
        tx.Rollback();
    }
}
