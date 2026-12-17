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
        // UndoClone has its own pre-DML identity proof. Locate the forward
        // terminal created-ID check after the journal instead.
        var createdId=journal<0?-1:apply.IndexOf("ReadExactCloneId(",journal,StringComparison.Ordinal);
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
        Assert.Contains("ReadConfirmedCloneId(conn,tx,ct,receipt.GeneratedIdentity)",recovery);
        Assert.Contains("if(clone) return ReadConfirmedCloneId(conn,tx,token,acknowledged:null);",command);
        Assert.Contains("BindConfirmedCloneIdentity(proof?.Identity,acknowledged)",command);
        Assert.Contains("ReadExactCloneId(conn,tx,token,identity,proof?.Id)",command);
        Assert.Contains("if(clone) confirmedClone=new(id,cloneIdentity?.ToArray());",apply);
        Assert.DoesNotContain("Apply",recovery);
    }

    [Fact]
    public void SharedCloneInverseUsesOwnReceiptAndRestoresNativeIdentityBeforeCommit()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        string Read(string relative)=>File.ReadAllText(Path.Combine(root!.FullName,"src",relative));
        var command=Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        var apply=command[command.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        var undo=apply.IndexOf("SqlServerActs.UndoExtraCloneCore",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        var terminal=apply.IndexOf("var after=Read(",StringComparison.Ordinal);
        Assert.True(undo>=0 && journal>undo && terminal>journal);
        Assert.Contains("SameNativeSequence(after.Positions,cloneSource!.original.Positions,SameNative)",apply);
        Assert.Contains("SameNativeSequence(after.Lines,cloneSource!.original.Lines,SameNative)",apply);
        Assert.Contains("ReboundPositionId:positionId",apply);
        Assert.Contains("after.Digest!=cloneSource!.original.Digest",apply);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(owner,Intent,result)",apply);
        Assert.Contains("reverseClone:this",apply);
        Assert.Contains("BindConfirmedCloneIdentity(confirmedClone?.Identity,confirmed.GeneratedIdentity)",apply);
        Assert.Contains("cloneSource.ReadExactCloneId(conn,tx,emitted:cloneReceiptIdentity)!=cloneId",apply);
        Assert.Contains("if(!redo.clone)",apply);
        var sql=Read("GmcSmeta.Core/Db/SqlServerActs.Extras.cs");
        var reverse=sql[sql.IndexOf("internal static void UndoExtraCloneCore",StringComparison.Ordinal)..
            sql.IndexOf("public static SqlServerDatabase.SaveResult MoveExtraLine",StringComparison.Ordinal)];
        Assert.Contains("WHERE al.id=@line AND al.act_id=@act AND al.position_id=@copy",reverse);
        Assert.Contains("!CleanupOrphanExtra(conn,tx,copyId)",reverse);
        Assert.DoesNotContain("IDENTITY_INSERT",reverse);
        var readback=Read("GmcSmeta.Core/Db/SqlActReceiptReadback.cs");
        Assert.Contains("\"position_id\" when command.Adapter is SqlActExtraCommand { IsCloneUndo:true }=>4",readback);
        var ui=Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("SqlActExtraCommand { IsStructural:true, SupportsStructuralHistory:false }",ui);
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

    [Fact]
    public void OwnCloneRecoveryDoesNotWeakenProtectedEvidenceWhenReceiptCodecOmitsAuxiliaryBytes()
    {
        var change=new SqlWriteChange(new(SqlWriteEntity.ActLine,9,"extra_clone"),SqlWriteValue.From(null),SqlWriteValue.From("copy"));
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),SqlActExtraCommand.FixtureKind,[change],
            protocolEpoch:Guid.NewGuid());
        var nonce=Guid.NewGuid().ToString("N");
        var pinned=SqlWriteGeneratedIds.Encode(intent,nonce,[21]);
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)])
            {GeneratedIdentity=pinned.ToArray()};
        var recovered=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),intent);
        Assert.Null(recovered.GeneratedIdentity);
        Assert.Equal(receipt.Changes,recovered.Changes);
        Assert.Equal(receipt.RequestFingerprint,recovered.RequestFingerprint);
        var direct=SqlActExtraCommand.BindConfirmedCloneIdentity(pinned,receipt.GeneratedIdentity);
        var journal=SqlActExtraCommand.BindConfirmedCloneIdentity(pinned,recovered.GeneratedIdentity);
        Assert.Equal(direct,journal);
        SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,true,pinned,journal,expectedId:21);
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(
            intent,nonce,21,false,null,journal,expectedId:21));
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(
            intent,nonce,21,true,null,journal,expectedId:21));
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.BindConfirmedCloneIdentity(
            pinned,SqlWriteGeneratedIds.Encode(intent,nonce,[22])));
    }

    [Fact]
    public void ConfirmedSlotlessCloneCanOnlyResolveTheSamePhysicalId()
    {
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),SqlActExtraCommand.FixtureKind,
            [new(new(SqlWriteEntity.ActLine,9,"extra_clone"),SqlWriteValue.From(null),SqlWriteValue.From("copy"))],
            protocolEpoch:Guid.NewGuid());
        var nonce=Guid.NewGuid().ToString("N");
        var identity=SqlActExtraCommand.BindConfirmedCloneIdentity(null,null);
        Assert.Null(identity);
        SqlActExtraCommand.RequireCloneJournalIdentity(intent,nonce,21,false,null,identity,expectedId:21);
        Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireCloneJournalIdentity(
            intent,nonce,22,false,null,identity,expectedId:21));
    }
}
