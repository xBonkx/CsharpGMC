using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActExtraTerminalCloneTests
{
    [Fact]
    public void ExecutorUsesCloneSpecificJournalThenNativeProofBeforeCommit()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        string Read(string file)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
        var executor=Read("SqlWriteExecutor.cs");
        var dispatch=executor.IndexOf("SqlActExtraCommand { RequiresTerminalClone: true } extraClone",StringComparison.Ordinal);
        var terminal=executor.IndexOf("extraClone.ApplyAndRecordClone(conn, tx, intent)",StringComparison.Ordinal);
        var generic=executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && dispatch<terminal && terminal<generic);
        var command=Read("SqlActExtraCommand.cs");
        var apply=command[command.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        var edit=apply.IndexOf("SqlServerActs.UpdateExtraLineCore",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        var native=apply.IndexOf("var after=Read(",StringComparison.Ordinal);
        var createdId=apply.IndexOf("ReadExactCloneId(",StringComparison.Ordinal);
        Assert.True(edit>=0 && journal>edit && native>journal && createdId>journal);
        Assert.Contains("!SameNativeSequence(after.PeerLines,current.PeerLines,SameNative)",apply);
        Assert.Contains("original.Positions.Any",command);
        Assert.Contains("COUNT_BIG(*) OVER() AS witnesses FROM raw_marker",command);
        Assert.Contains("al.act_id=a.id AND al.id=@line",command);
        Assert.Contains("p.parent_id IS NULL AND p.id<>@source",command);
        Assert.Contains("GeneratedIdentity=cloneIdentity",apply);
        var recovery=command[command.IndexOf("internal Task<long> ReadConfirmedCreatedIdAsync",StringComparison.Ordinal)..
            command.IndexOf("private void RequireIntent",StringComparison.Ordinal)];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed",recovery);
        Assert.Contains("ReadExactCloneId(conn,tx,ct,receipt.GeneratedIdentity)",recovery);
        Assert.DoesNotContain("Apply",recovery);
    }

    [Fact]
    public void ProtectedCloneRejectsMissingSwappedOrForeignJournalIdentity()
    {
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),SqlActExtraCommand.FixtureKind,
            [new(new(SqlWriteEntity.ActLine,9,"extra_clone"),SqlWriteValue.From(null),SqlWriteValue.From("copy"))],
            protocolEpoch:Guid.NewGuid());
        var nonce=Guid.NewGuid().ToString("N");
        byte[] Expected(long id)=>SqlWriteGeneratedIds.Encode(intent,nonce,[id]);
        var exact=Expected(21);
        SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,true,exact,Expected(21));
        // Recovery uses the same durable identity even if no ACK was returned.
        SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,true,exact,null);
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,22,true,exact,null));
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,true,exact,Expected(22)));
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,true,null,null));
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(intent,Guid.NewGuid().ToString("N"),21,true,exact,null));
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,false,null,exact));
        SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,false,null,null);
    }
}
