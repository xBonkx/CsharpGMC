using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlDistinctCompanyWorkPeerReceiptTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);

    [Theory]
    [InlineData("work_cost",null,0d)]
    [InlineData("work_sell",0d,null)]
    [InlineData("work_cost",7d,8d)]
    [InlineData("work_sell",2.67499951d,2.67500049d)]
    public void ActualSingletonPeerReceiptMatchesExactRawNativeEdge(string field,double? old,double? next)
    {
        var epoch=Guid.NewGuid();var actor=Guid.NewGuid();var operation=Guid.NewGuid();
        var target=new SqlWriteTarget(SqlWriteEntity.Position,4,field);
        var intent=new SqlWriteIntent(operation,actor,SqlPurchasePriceKeyCommand.FixtureKind,
            [new(target,V(old),V(next))],protocolEpoch:epoch);
        var actual=new SqlWriteAppliedChange(target,V(old),V(next));
        var payload=SqlWriteReceiptCodec.Encode(new SqlWriteReceipt(intent,[actual]));
        SqlWriteNotification Peer(Guid? op=null,Guid? owner=null,string? hash=null,SqlWriteTarget[]? targets=null)=>
            new(op??operation,owner??actor,epoch,hash??intent.RequestFingerprint,17,targets??[target]);
        bool Match(byte[] bytes,SqlWriteNotification peer,SqlWriteAppliedChange change)=>
            SqlFinancialGraphCommand.MatchesDistinctPeerWorkReceiptPayload(bytes,peer,change);
        Assert.True(Match(payload,Peer(),actual));
        Assert.False(Match(payload,Peer(op:Guid.NewGuid()),actual));
        Assert.False(Match(payload,Peer(owner:Guid.NewGuid()),actual));
        Assert.False(Match(payload,Peer(hash:new string('A',64)),actual));
        Assert.False(Match(payload,Peer(targets:[new(SqlWriteEntity.Position,3,field)]),actual));
        Assert.False(Match(payload,Peer(targets:[target,new(SqlWriteEntity.Position,3,field)]),actual));
        Assert.False(Match(payload,Peer(),actual with{Before=V(old is null?0d:null)}));
        Assert.False(Match(payload,Peer(),actual with{After=V(next is null?0d:null)}));
        // Non-finite values cannot be constructed as trusted SQL evidence.
        Assert.Throws<ArgumentOutOfRangeException>(()=>{_=V(double.NaN);});
        // A corrupt durable payload can still contain invalid IEEE bits; the
        // actual receipt decoder must fail closed even with a valid expected value.
        var nonfinite=payload.ToArray();
        int offset=nonfinite.Length-sizeof(long)-(next is null?SqlWriteBinaryCodec.ScalarSize(actual.After):0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(nonfinite.AsSpan(offset,sizeof(long)),BitConverter.DoubleToInt64Bits(double.NaN));
        Assert.False(Match(nonfinite,Peer(),actual));
        Assert.False(Match(payload[..^1],Peer(),actual));
        Assert.False(Match([..payload,0],Peer(),actual));
        var badVersion=payload.ToArray();badVersion[0]=255;
        Assert.False(Match(badVersion,Peer(),actual));
    }

    [Fact]
    public void NotificationOmittingUnchangedWitnessCannotProveARealSingletonPeerReceipt()
    {
        var epoch=Guid.NewGuid();var actor=Guid.NewGuid();var operation=Guid.NewGuid();
        var work=new SqlWriteTarget(SqlWriteEntity.Position,4,"work_sell");
        var other=new SqlWriteTarget(SqlWriteEntity.Position,4,"work_cost");
        var intent=new SqlWriteIntent(operation,actor,SqlPurchasePriceKeyCommand.FixtureKind,
            [new(work,V(null),V(8d)),new(other,V(null),V(null))],protocolEpoch:epoch);
        var actual=new SqlWriteAppliedChange(work,V(null),V(8d));
        var receipt=new SqlWriteReceipt(intent,[actual,new(other,V(null),V(null))]);
        var peer=SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,epoch),
            operation,actor,epoch,intent.RequestFingerprint,17);
        Assert.Equal(work,Assert.Single(peer.Targets));
        Assert.False(SqlFinancialGraphCommand.MatchesDistinctPeerWorkReceiptPayload(SqlWriteReceiptCodec.Encode(receipt),peer,actual));
    }

    [Fact]
    public void NetZeroPeerWorkHistoryRequiresTwoActualOrderedRawReceiptsForSameForeignTargetAndSession()
    {
        var epoch=Guid.NewGuid();var actor=Guid.NewGuid();
        var target=new SqlWriteTarget(SqlWriteEntity.Position,4,"work_cost");
        (byte[] Payload,SqlWriteNotification Peer) Edge(SqlWriteTarget t,Guid owner,long version,double? before,double? after)
        {
            var intent=new SqlWriteIntent(Guid.NewGuid(),owner,SqlPurchasePriceKeyCommand.FixtureKind,
                [new(t,V(before),V(after))],protocolEpoch:epoch);
            var receipt=new SqlWriteReceipt(intent,[new(t,V(before),V(after))]);
            return (SqlWriteReceiptCodec.Encode(receipt),SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,epoch),
                intent.OperationId,owner,epoch,intent.RequestFingerprint,version));
        }
        var a=Edge(target,actor,2,null,7d);var b=Edge(target,actor,3,7d,null);
        bool Proof((byte[] Payload,SqlWriteNotification Peer) first,(byte[] Payload,SqlWriteNotification Peer) second,SqlWriteValue old)=>
            SqlFinancialGraphCommand.MatchesNetZeroPeerWorkReceiptPayloads([first.Payload,second.Payload],[first.Peer,second.Peer],old);
        Assert.True(Proof(a,b,V(null)));
        Assert.False(Proof(a,b,V(0d)));
        Assert.False(Proof(b,a,V(null)));
        Assert.False(Proof(a,Edge(target,actor,3,7d,0d),V(null))); // NULL and zero remain distinct
        Assert.False(Proof(a,Edge(target,actor,3,8d,null),V(null))); // raw intermediate doesn't match
        Assert.False(Proof(a,Edge(target,Guid.NewGuid(),3,7d,null),V(null)));
        Assert.False(Proof(a,Edge(new(SqlWriteEntity.Position,5,"work_cost"),actor,3,7d,null),V(null)));
        Assert.False(Proof(a,Edge(new(SqlWriteEntity.Position,4,"work_sell"),actor,3,7d,null),V(null)));
        Assert.False(Proof(a,(b.Payload[..^1],b.Peer),V(null)));
        Assert.False(Proof(a,a,V(null)));
    }

}
