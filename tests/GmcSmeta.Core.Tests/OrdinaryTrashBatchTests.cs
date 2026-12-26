using System.Text.Json;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryTrashBatchTests
{
    private static SqlTrashForgetCommand.Original Item(long trash,long document,Guid epoch,long owner=7)
    {
        var sections=new Dictionary<string,object?>();
        foreach(var table in ("contracts systems positions acts act_lines procurement movements shipment_lines " +
            "smr_costs attachments spec_revisions contract_links price_links").Split(' '))
            sections[table]=Array.Empty<object>();
        sections["contracts"]=new[]{new{id=document,object_id=owner,kind="kp",locked=false}};
        return new(new(trash,"contract","name","owner",0,null,"user"),"snapshot-"+trash,epoch,
            Ordinary:JsonSerializer.SerializeToElement(sections));
    }

    [Fact]
    public void AtomicBatchUsesOneOperationWithAllTrashTargetsAndScopeLocks()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");var a=Item(1,10,epoch);var b=Item(2,11,epoch);
        var command=SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,[b,a],operation,session);
        Assert.Equal(operation,command.Intent.OperationId);
        Assert.Equal(operation,command.Intent.AtomicGroupId);
        Assert.Equal(session,command.Intent.ClientSessionId);
        Assert.Equal(epoch,command.Intent.ProtocolEpoch);
        Assert.Equal(new long[]{1,2},command.Intent.Changes.Select(c=>c.Target.Id));
        Assert.All(command.Intent.Changes,c=>{Assert.True(SqlTrashForgetCommand.IsTrashOnlyTarget(c.Target));Assert.Null(c.Desired.Value);});
        foreach(var item in new[]{a,b})
        {
            var single=SqlTrashForgetCommand.CreateOwnedSchema32(nonce,item,Guid.NewGuid(),session);
            Assert.True(command.PrepareScope(command.Intent).ConflictsWith(single.PrepareScope(single.Intent)));
        }
        var same=SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,[a,b],operation,session);
        Assert.Equal(command.Intent.RequestFingerprint,same.Intent.RequestFingerprint);
        var changed=SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,[a,b with{Digest="changed"}],operation,session);
        Assert.NotEqual(command.Intent.RequestFingerprint,changed.Intent.RequestFingerprint);
    }

    [Fact]
    public void BatchRefusesOverlapIncompleteSpecialAndCrossEpochSelection()
    {
        var epoch=Guid.NewGuid();var a=Item(1,10,epoch);var b=Item(2,11,epoch);
        var nonce=Guid.NewGuid().ToString("N");
        void Reject(params SqlTrashForgetCommand.Original[] items)=>
            Assert.Throws<SqlWriteDependencyException>(()=>SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,items,Guid.NewGuid(),Guid.NewGuid()));
        Reject(a);Reject(a,a);Reject(a,Item(2,10,epoch));Reject(a,Item(2,11,Guid.NewGuid()));
        Reject(a,b with{Entry=b.Entry with{StageOf=40}});
        Reject(a,b with{Entry=b.Entry with{IsPairedEmptyDop=true}});
        Reject(a,b with{Ordinary=null});
        Reject(Enumerable.Range(1,SqlTrashForgetCommand.OrdinaryBatchLimit+1).Select(i=>Item(i,100+i,epoch)).ToArray());
    }
}
