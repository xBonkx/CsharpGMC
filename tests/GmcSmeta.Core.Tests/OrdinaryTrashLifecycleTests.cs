using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryTrashLifecycleTests
{
    private static JsonObject Object()
    {
        var o=new JsonObject();
        foreach(var section in ("objects contracts systems positions acts act_lines procurement movements shipment_lines " +
            "smr_costs attachments spec_revisions contract_links price_links agreements agreement_files access_lists shipments metal_links").Split(' '))
            o[section]=new JsonArray();
        o["objects"]=JsonNode.Parse("""[{"id":19,"archived":false}]""");
        o["contracts"]=JsonNode.Parse("""[{"id":31,"object_id":19,"kind":"kp","locked":false},{"id":30,"object_id":19,"kind":"kp","locked":false}]""");
        o["systems"]=JsonNode.Parse("""[{"id":100,"contract_id":31},{"id":200,"contract_id":30}]""");
        o["positions"]=JsonNode.Parse("""[{"id":3,"system_id":200},{"id":5,"system_id":100}]""");
        return o;
    }

    private static SqlServerTrash.RetiredTrashRows Read(JsonObject o,long count=2)=>
        SqlServerTrash.ReadOrdinaryForgetRows(JsonSerializer.SerializeToElement(o),"object",count);

    [Fact]
    public void WholeObjectAllRootsUseExactRetiredIdsAndRealPositionCount()
    {
        var o=Object();var shape=Read(o);
        Assert.Equal(19L,shape.Object);Assert.Equal(new long[]{30,31},shape.Documents);
        Assert.Equal(new long[]{100,200},shape.Systems);Assert.Equal(new long[]{3,5},shape.Positions);
        Assert.Throws<SqlWriteDependencyException>(()=>Read(o,1));
    }

    [Theory]
    [InlineData("acts")]
    [InlineData("movements")]
    [InlineData("contract_links")]
    [InlineData("agreement_files")]
    [InlineData("shipments")]
    public void OmittedHistoricalSectionIsNotEvidenceOfNoProtection(string missing)
    {
        var o=Object();o.Remove(missing);
        Assert.Throws<SqlWriteDependencyException>(()=>Read(o));
    }

    [Fact]
    public void OneProtectedOrForeignRootPreventsWholeObjectForget()
    {
        var o=Object();
        o["contracts"]![1]!["locked"]=true;
        Assert.Throws<InvalidOperationException>(()=>Read(o));
        o["contracts"]![1]!["locked"]=false;
        o["contracts"]![1]!["object_id"]=20;
        Assert.Throws<InvalidOperationException>(()=>Read(o));
        o["contracts"]![1]!["object_id"]=19;
        o["acts"]=JsonNode.Parse("""[{"id":7,"contract_id":30}]""");
        Assert.Throws<InvalidOperationException>(()=>Read(o));
    }

    [Fact]
    public void StageRestoreRejectsStaleKs3DocumentReferenceButNotUnrelatedSameCardGroup()
    {
        var affected=new HashSet<long>{19,30,31};
        static string Groups(params (long Act,long Doc)[] members)=>JsonSerializer.Serialize(new{Version=1,
            Groups=new[]{new{Number="1",Members=members.Select(x=>new{ActId=x.Act,ContractId=x.Doc})}}});
        SqlStageRestoreCommand.RequireIndependentStageLedger(null,affected);
        SqlStageRestoreCommand.RequireIndependentStageLedger(Groups((3,99)),affected);
        foreach(var id in affected)
            Assert.Throws<SqlWriteDependencyException>(()=>SqlStageRestoreCommand.RequireIndependentStageLedger(Groups((3,99),(4,id)),affected));
        // A corrupt unrelated group is not a negative membership proof.
        Assert.Throws<InvalidOperationException>(()=>SqlStageRestoreCommand.RequireIndependentStageLedger(Groups((3,99),(3,98)),affected));
        Assert.Throws<InvalidOperationException>(()=>SqlStageRestoreCommand.RequireIndependentStageLedger("""{"Version":3,"Groups":[]}""",affected));
    }

    [SystemUndoRangeIndexTests.LocalSystemRangeSqlFact]
    public void NativeSqlBothRootsMustBeRetiredAndUnreferencedBeforeAndAfterJournal()
    {
        bool local=Environment.GetEnvironmentVariable("GMC_SYSTEM_UNDO_RANGE_SQL")=="localdb";
        using var c=new SqlConnection(local?@"Server=(localdb)\MSSQLLocalDB;Database=tempdb;Integrated Security=true;Encrypt=optional;Pooling=false":
            "Server=localhost;Database=tempdb;Integrated Security=true;Encrypt=true;Pooling=false");
        c.Open();Assert.Equal("tempdb",c.Database);
        var prefix="dbo.s01_retired_"+Guid.NewGuid().ToString("N")+"_";
        using(var tx=c.BeginTransaction())
        {
            void Run(string sql){using var q=new SqlCommand(sql.Replace("dbo.",prefix,StringComparison.Ordinal),c,tx);q.ExecuteNonQuery();}
            Run("CREATE TABLE dbo.objects(id bigint PRIMARY KEY); CREATE TABLE dbo.meta([key] nvarchar(200) PRIMARY KEY,[value] nvarchar(50));"+
                "CREATE TABLE dbo.contracts(id bigint PRIMARY KEY,base_contract_id bigint,stage_of bigint);"+
                "CREATE INDEX stage ON dbo.contracts(stage_of); CREATE INDEX parent ON dbo.contracts(base_contract_id);");
            foreach(var table in new[]{"agreement_migration_links","systems","acts","smr_costs","attachments","spec_revisions","price_history"})
            {
                var col=table=="agreement_migration_links"?"document_id":"contract_id";
                Run($"CREATE TABLE dbo.{table}(id bigint PRIMARY KEY,{col} bigint); CREATE INDEX src ON dbo.{table}({col});");
            }
            bool Retired(bool write,long? obj=19)
            {
                using var q=new SqlCommand(SqlServerTrash.RetiredRootsSql(write).Replace("dbo.",prefix,StringComparison.Ordinal),c,tx);
                q.Parameters.Add("@docs",SqlDbType.NVarChar,-1).Value="[30,31]";
                q.Parameters.Add("@object",SqlDbType.BigInt).Value=(object?)obj??DBNull.Value;
                return (bool)q.ExecuteScalar()!;
            }
            Run("INSERT dbo.objects VALUES(99); INSERT dbo.contracts VALUES(100,NULL,NULL); INSERT dbo.acts VALUES(1,100);");
            Assert.True(Retired(false));Assert.True(Retired(true));
            Run("INSERT dbo.acts VALUES(2,31);");Assert.False(Retired(true));Run("DELETE dbo.acts WHERE id=2;");
            Run("INSERT dbo.contracts VALUES(30,NULL,NULL);");Assert.False(Retired(false));Run("DELETE dbo.contracts WHERE id=30;");
            Run("INSERT dbo.objects VALUES(19);");Assert.False(Retired(true));Assert.True(Retired(true,null));Run("DELETE dbo.objects WHERE id=19;");
            Run("INSERT dbo.meta VALUES(N'gmc_kp_archived:31',N'1');");Assert.False(Retired(true));Run("DELETE dbo.meta;");
            // A new reference introduced between the two native checks (including
            // by a journal trigger) is seen; production rolls back this transaction.
            Assert.True(Retired(true));Run("INSERT dbo.contracts VALUES(101,31,NULL);");Assert.False(Retired(true));
            tx.Rollback();
        }
        using var clean=new SqlCommand($"SELECT OBJECT_ID(N'{prefix}contracts',N'U');",c);
        Assert.Equal(DBNull.Value,clean.ExecuteScalar());
    }
}
