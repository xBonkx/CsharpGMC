using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryPopulatedDeletionScopeBatchTests
{
    [Theory]
    [InlineData(true,false,false,false,true)]
    [InlineData(true,false,false,true,false)]
    [InlineData(false,false,false,false,false)]
    [InlineData(true,true,false,false,false)]
    [InlineData(true,false,true,false,false)]
    [InlineData(true,true,true,false,false)]
    [InlineData(false,true,false,false,false)]
    [InlineData(false,false,true,false,false)]
    [InlineData(false,true,true,false,false)]
    public void BatchIsOnlyTheActualOrdinaryPopulatedMove(bool populated,bool procurement,bool legacyArea,bool procurementReduction,bool batch)
    {
        Assert.Equal(batch,Command.UseOrdinaryPopulatedScopeBatch(populated,procurement,legacyArea,procurementReduction));
    }

    [Fact]
    public void SqlBatchContainsExactlyTheOldSixPredicatesInOrderWithEarlyStopAndOneScalar()
    {
        var (root,checks)=SqlServerWorkspace.DeletionScopeStatements(wholeObject:false);
        Assert.Equal("SELECT COUNT_BIG(*) FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id " +
            "WHERE c.id=@id AND o.archived=0 AND c.locked=0 AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0 " +
            "AND (@object IS NULL OR c.object_id=@object)",root);
        Assert.Equal(5,checks.Length);
        Assert.Contains("stage_of IN",checks[0]);
        Assert.Contains(SqlServerTrash.SafeKpSourceLinkPredicate,checks[1]);
        Assert.Contains("parent_id IN",checks[2]);Assert.Contains("stage_sys_src IN",checks[2]);
        Assert.Contains("parent_id IN",checks[3]);Assert.Contains("stage_src IN",checks[3]);
        Assert.Contains("JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id NOT IN",checks[4]);
        var batch=SqlServerWorkspace.OrdinaryPopulatedDeletionScopeBatchSql();
        var exact="DECLARE @scope_result int=0;\nIF ("+root+")<>1 BEGIN SET @scope_result=1; END\n"+
            string.Concat(checks.Select(check=>"ELSE IF EXISTS("+check+") BEGIN SET @scope_result=2; END\n"))+"SELECT @scope_result;";
        Assert.Equal(exact,batch);
        Assert.Equal(5,batch.Split("ELSE IF EXISTS(",StringSplitOptions.None).Length-1);
        Assert.Single(batch.Split("SELECT @scope_result;",StringSplitOptions.None).Skip(1));
        Assert.DoesNotContain("HOLDLOCK",batch);Assert.DoesNotContain("NOLOCK",batch);
        Assert.DoesNotContain("INSERT",batch);Assert.DoesNotContain("UPDATE",batch);Assert.DoesNotContain("DELETE",batch);
        Assert.DoesNotContain("CREATE TABLE",batch);Assert.DoesNotContain("#",batch);
        using var native=new SqlCommand(batch);
        native.Parameters.Add("@id",SqlDbType.BigInt).Value=12L;
        native.Parameters.Add("@object",SqlDbType.BigInt).Value=84L;
        SqlStrictMetaRevGuard.RequireAllowed(native); // offline lexical proof, no connection
    }

    [Fact]
    public void OriginalCallersStillRunOldChecksAndOrdinaryPacketRetainsAllOtherProofs()
    {
        var preview=Source("SqlServerWorkspace.DeletePreview.cs");
        var scope=Between(preview,"internal static void RequireDeletionScope(","private static void CaptureContractDeletionKeys(");
        Ordered(scope,"if (batchOrdinaryPopulated)","!ReferenceEquals(tx.Connection,conn)","tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)",
            "new SqlCommand(OrdinaryPopulatedDeletionScopeBatchSql(), conn, tx)","using var reader = batch.ExecuteReader();",
            "reader.FieldCount != 1 || !reader.Read()","SqlInteger.ReadInt64(reader, 0)","reader.Read() || reader.NextResult()","case 0: return;","case 1: throw Dependency(rootError);","case 2: throw Dependency(linkError);",
            "var (root, checks) = DeletionScopeStatements(wholeObject);","new SqlCommand(root, conn, tx)","SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 1",
            "throw Dependency(rootError);","foreach (var check in checks)","new SqlCommand(\"SELECT CASE WHEN EXISTS(\" + check + \") THEN 1 ELSE 0 END\", conn, tx)","throw Dependency(linkError);");
        Assert.DoesNotContain("LiveMeasure",scope);Assert.DoesNotContain("TraceOrdinaryKpTrashDetails",scope);
        var command=Source("SqlServerWorkspace.EmptyKpTrash.cs");
        var capture=Between(command,"private static (Original Original, Dictionary<string, object?> Dump) Capture(","// A permitted native cascade");
        Ordered(capture,"RequireShape(conn, tx, document, owner, forWrite, present: true, token, populated)","RequireDocumentCanBeRemoved(",
            "RequirePopulatedActivationPrerequisites(conn,tx,token)","batchOrdinaryDeletionScope:UseOrdinaryPopulatedScopeBatch(populated,procurement,legacyArea,procurementReduction)",
            "RequireTreeEdges(conn,tx,document,tree.Systems,tree.Positions,removed:false,token,","EmptyKpPayloadDigest(dump)");
        Assert.Contains("forWrite:true,default,populated:true,procurementReduction:true).Original;",command);
        var populated=Between(Source("SqlServerTrash.EmptyKp.cs"),"internal static Dictionary<string, object?> CapturePopulatedKpPayload(","internal static RetiredTrashRows RequirePopulatedKpPayload(");
        Ordered(populated,"batchOrdinaryDeletionScope:batchOrdinaryDeletionScope","RequirePopulatedKpPayload(","RequireOrdinaryForgetColumns(");
        var dump=Between(Source("SqlServerTrash.cs"),"private static Dictionary<string, object?> BuildContractDump(","public static DateTime ExpiresAt");
        Ordered(dump,"if (batchOrdinaryDeletionScope && (allowStage", "procurementCapture || legacyAreaCapture || allowStageAgreement || emptyRestSource is not null)",
            "RequireDeletionScope(","batchOrdinaryPopulated:batchOrdinaryDeletionScope","DumpContracts(","ValidatePopulatedKpCapture(","RequireRestorableKpPositionMetadata(","ValidateCurrentKpSourceLinks(","RequireNoExternalDependencies(");
    }

    private static string Between(string text,string from,string to)
    {
        int start=text.IndexOf(from,StringComparison.Ordinal),end=text.IndexOf(to,start,StringComparison.Ordinal);
        Assert.True(start>=0&&end>start);return text[start..end];
    }
    private static void Ordered(string text,params string[] fragments)
    {
        int previous=-1;
        foreach(var fragment in fragments)
        {
            int current=text.IndexOf(fragment,previous+1,StringComparison.Ordinal);
            Assert.True(current>previous,fragment);previous=current;
        }
    }
    private static string Source(string name)
    {
        var path=Path.Combine("src","GmcSmeta.Core","Db",name);
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,path));
    }
}
