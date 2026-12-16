using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActWholeDeleteNativeProofTests
{
    [Fact]
    public void WholeDeleteRequiresExactOwnVolumeAndProtectsSignedPeer()
    {
        var p=new SqlActExtraCommand.Position(7,0,"extra","m",10d,15d,
            true,true,false,false,false,"",true,6d,"",false);
        var own=new SqlActExtraCommand.Line(8,7,4d,"",15d,0d);
        var peer=new SqlActExtraCommand.PeerLine(9,1,true,new(10,7,6d,"",15d,0d));
        SqlActExtraCommand.RequireExactDeletionCascade([p],[own],[peer]);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionCascade([p],[own with {Qty=3d}],[peer]));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionCascade([p],[],[peer]));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionCascade([p],[own with {PositionId=8}],[peer]));
    }

    [Fact]
    public void ScopedAuditIsAfterDmlAndBeforeNativeCollateralReadback()
    {
        var sql=Source("SqlServerActs.cs");
        var entry=sql.IndexOf("internal static void ApplyDelete(",StringComparison.Ordinal);
        Assert.True(entry>=0);
        var legacy=sql.IndexOf("if(expectedLines is null) LogDelete();",entry,StringComparison.Ordinal);
        var delete=sql.IndexOf("DELETE FROM dbo.acts",entry,StringComparison.Ordinal);
        var scoped=sql.IndexOf("if(expectedLines is not null) LogDelete();",entry,StringComparison.Ordinal);
        Assert.True(legacy>entry && delete>legacy && scoped>delete);
        var adapter=Source("SqlActLifecycleCommand.cs");
        var dml=adapter.IndexOf("SqlServerActs.ApplyDelete(",StringComparison.Ordinal);
        var journal=adapter.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt",dml,StringComparison.Ordinal);
        var gone=adapter.IndexOf("using(var gone=",dml,StringComparison.Ordinal);
        var reread=adapter.IndexOf("extraCascade.VerifyAfter(extrasAfter)",dml,StringComparison.Ordinal);
        var legal=adapter.IndexOf("var after=SqlServerKsContractScope.Read",dml,StringComparison.Ordinal);
        var exact=adapter.IndexOf("if(!actual.Equals(item.Desired))",dml,StringComparison.Ordinal);
        Assert.True(dml>=0 && journal>dml && gone>journal && reread>gone && legal>reread && exact>legal);
        Assert.Contains("if(IsCreation) throw new InvalidOperationException",adapter);
        var executor=Source("SqlWriteExecutor.cs");
        var dispatch=executor.IndexOf("SqlActLifecycleCommand { IsCreation: false } actDeletion",StringComparison.Ordinal);
        var terminal=executor.IndexOf("actDeletion.ApplyAndRecordDeletion(conn, tx, intent)",StringComparison.Ordinal);
        var fallback=executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && terminal>dispatch && fallback>terminal);
    }
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db",file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
    }
}
