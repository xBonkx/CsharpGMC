using System.Text.Json;
using GmcSmeta.Core.Db;
using NativeIdentity=GmcSmeta.Core.Db.SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity;

namespace GmcSmeta.Core.Tests;

public sealed class StageRestoreBatchTests
{
    private static SqlStageRestoreCommand.BatchOriginal Basis()
    {
        var a=new SqlStageRestoreCommand.Snapshot(1,11,100,200,1,"first","sum",0,0,"snapshot-a",300){CompanyId=500};
        var b=a with{TrashId=2,OldId=12,Number=2,Name="second",Digest="snapshot-b"};
        var group=new SqlStageCreationCommand.Original(Guid.NewGuid(),100,200,300,"parent","header",[],false,null);
        var common=new SqlStageRestoreCommand.Original(a,group,
            new(SqlWriteValue.From("sum"),SqlWriteValue.From(0d),SqlWriteValue.From(0d),[],false),[],
            "distribution",0,0,[],[],"first");
        return new(common,[new(a,"first",[21],[31,32],"native-a"),new(b,"second",[22],[33,34],"native-b")]);
    }

    [Fact]
    public void OneAtomicRestoreIntentAndVersionedMapAreBoundToEveryOrderedOldTrashKey()
    {
        var basis=Basis();var nonce=Guid.NewGuid().ToString("N");var operation=Guid.NewGuid();var session=Guid.NewGuid();
        var command=SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,basis,operation,session);
        Assert.Equal(operation,command.Intent.AtomicGroupId);
        Assert.Equal(session,command.Intent.ClientSessionId);
        Assert.Equal(new long[]{11,12},command.Intent.Changes.Where(c=>c.Target.Field=="stage_restore_snapshot").Select(c=>c.Target.Id));
        Assert.Single(command.Intent.Changes,c=>c.Target.Field=="stage_restored"&&c.Target.Id==100);
        foreach(var member in basis.Members)
        {
            var singleton=SqlStageRestoreCommand.CreateOwnedSchema32(nonce,basis.Common with
                {Snapshot=member.Snapshot,ProtectedTrashTitle=member.Title},Guid.NewGuid(),session);
            Assert.True(command.PrepareScope(command.Intent).ConflictsWith(singleton.PrepareScope(singleton.Intent)));
        }
        var reverse=SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,
            basis with{Members=basis.Members.Reverse().ToArray()},operation,session);
        Assert.Equal(command.Intent.RequestFingerprint,reverse.Intent.RequestFingerprint);
        var identities=new NativeIdentity[]{new(10001,200,10002),new(10002,200,10003)};
        var encoded=command.EncodeBatchIdentity(identities);
        Assert.Equal(identities,command.DecodeBatchIdentity(encoded,encoded).ToArray());
        Assert.Equal(identities,reverse.DecodeBatchIdentity(encoded).ToArray());
        Assert.Throws<InvalidDataException>(()=>command.EncodeBatchIdentity([identities[0],identities[1] with{RootId=11}]));
        Assert.Throws<InvalidDataException>(()=>command.EncodeBatchIdentity([identities[0],identities[1] with{AuditId=identities[0].AuditId}]));
        Assert.Throws<InvalidDataException>(()=>command.EncodeBatchIdentity([identities[0],identities[1] with{ObjectId=300}]));
        Assert.Throws<InvalidDataException>(()=>command.DecodeBatchIdentity(encoded,encoded.Append((byte)0).ToArray()));
        var other=SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,basis,Guid.NewGuid(),session);
        Assert.Throws<InvalidDataException>(()=>other.DecodeBatchIdentity(encoded));
        var different=SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,basis with
        {Members=[basis.Members[0],basis.Members[1] with{NativeDigest="peer"}]},operation,session);
        Assert.Throws<InvalidDataException>(()=>different.DecodeBatchIdentity(encoded));
        // The returned identities belong to precisely this batch, not a
        // preexisting single-root receipt with the same physical numbers.
        var single=SqlStageRestoreCommand.CreateOwnedSchema32(nonce,basis.Common,operation,session);
        Assert.Throws<InvalidDataException>(()=>command.DecodeBatchIdentity(identities[0].Encode(single.Intent,nonce)));
    }

    [Fact]
    public void CrossOwnerDuplicateOriginalNumberAndPhysicalIdAreNotIndependentStages()
    {
        var basis=Basis();var first=basis.Members[0];var second=basis.Members[1];
        var nonce=Guid.NewGuid().ToString("N");
        void Reject(SqlStageRestoreCommand.BatchMember bad)=>
            Assert.Throws<SqlWriteDependencyException>(()=>SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,
                basis with{Members=[first,bad]},Guid.NewGuid(),Guid.NewGuid()));
        Reject(second with{Snapshot=second.Snapshot with{FullId=101}});
        Reject(second with{Snapshot=second.Snapshot with{ObjectId=201}});
        Reject(second with{Snapshot=second.Snapshot with{AgreementId=301}});
        Reject(second with{Snapshot=second.Snapshot with{CompanyId=501}});
        Reject(second with{Snapshot=second.Snapshot with{Number=1}});
        Reject(second with{Snapshot=second.Snapshot with{TrashId=1}});
        Reject(second with{Snapshot=second.Snapshot with{OldId=11}});
        Reject(second with{Systems=[21]});
        Reject(second with{Positions=[31]});
    }

    [Fact]
    public void CombinedLiveAndRestoredFamilyCannotExceedExistingNativeBound()
    {
        var basis=Basis();
        var group=basis.Common.Group with
        {Members=Enumerable.Range(1,SqlStageRestoreCommand.RestoreBatchLimit-1)
            .Select(i=>new SqlStageCreationCommand.Member(3000+i,3000+i,false,false,"keep",false)).ToArray()};
        var oversized=basis with{Common=basis.Common with{Group=group}};
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageRestoreCommand.CreateOwnedBatchSchema32(
            Guid.NewGuid().ToString("N"),oversized,Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void TwoStageQuantitiesAggregateBeforeOneRestForecastAndIgnoreExcludedRows()
    {
        var a=JsonSerializer.Deserialize<JsonElement>("""
            {"positions":[{"parent_id":null,"out_of_kp":false,"stage_src":10,"qty":2.5},
            {"parent_id":null,"out_of_kp":true,"stage_src":10,"qty":50},
            {"parent_id":7,"out_of_kp":false,"stage_src":10,"qty":99}]}
            """);
        var b=JsonSerializer.Deserialize<JsonElement>("""
            {"positions":[{"parent_id":null,"out_of_kp":0,"stage_src":10,"qty":3.25},
            {"parent_id":null,"out_of_kp":false,"stage_src":12,"qty":1}]}
            """);
        var merged=SqlStageRestoreCommand.MergeStageAllocations([a,b]);
        Assert.Equal(5.75m,merged[10]);Assert.Equal(1m,merged[12]);Assert.Equal(2,merged.Count);
        Assert.Equal(merged.OrderBy(p=>p.Key),SqlStageRestoreCommand.MergeStageAllocations([b,a]).OrderBy(p=>p.Key));
        var duplicate=JsonSerializer.Deserialize<JsonElement>("""
            {"positions":[{"parent_id":null,"out_of_kp":false,"stage_src":10,"qty":1},
            {"parent_id":null,"out_of_kp":false,"stage_src":10,"qty":2}]}
            """);
        Assert.Throws<ArgumentException>(()=>SqlStageRestoreCommand.MergeStageAllocations([duplicate,b]));
    }

    [Fact]
    public void BatchUsesSameRemapAndSingleTerminalJournalSeam()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        string Source(string name)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",name));
        var core=Source("SqlServerTrashRestore.cs");
        var phase=core[core.IndexOf("internal static IReadOnlyList<SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity> RestoreStageBatchCore",StringComparison.Ordinal)..
            core.IndexOf("// Verify the exact remapped rows",StringComparison.Ordinal)];
        var insert=phase.IndexOf("InsertRemappedSnapshot(",StringComparison.Ordinal);
        var distribute=phase.IndexOf("ReadStageDistributionCore(",StringComparison.Ordinal);
        var refresh=phase.IndexOf("RefreshStageGroup(",StringComparison.Ordinal);
        var complete=phase.IndexOf("CompleteRemappedSnapshot(",StringComparison.Ordinal);
        var record=phase.IndexOf("recordReceipt(",StringComparison.Ordinal);
        var check=phase.IndexOf("VerifyRestoredRows(",StringComparison.Ordinal);
        Assert.True(insert>=0&&distribute>insert&&refresh>distribute&&complete>refresh&&record>complete&&check>record);
        Assert.Single(phase.Split("RefreshStageGroup(").Skip(1));
        Assert.DoesNotContain(".Commit(",phase);
        var batch=Source("SqlStageRestoreCommand.Batch.cs");
        Assert.Single(batch.Split("SqlWriteReceiptStore.Record(").Skip(1));
        Assert.Contains("ReadBatchRestoredIds(conn,tx,basis,default,recorded.GeneratedIdentity,forWrite:true)",batch);
        Assert.Contains("VerifyFamilyAfterRestore(conn,tx,current.Common",batch);
        Assert.DoesNotContain(".Commit(",batch);
    }
}
