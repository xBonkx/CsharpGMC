using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class MixedCostQuantityTextTests
{
    [Fact]
    public void OnlyOwnConfirmedLiteralQuantityCanHandOffToDistinctPlainIdentity()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        static SqlEstimateIdentityOriginal.Row Row(long id)=>
            new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2)]){EstimateCells=true};
        var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
            BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
        Set(nameof(native.Schema32Fixture),true);Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);
        Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);Set(nameof(native.PositionId),1L);
        Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.Field),"note");
        Set(nameof(native.CatalogId),V(null));Set(nameof(native.Form),V(""));
        var cell=new SqlScopedNumericCell(native,SqlPositionNumericField.Quantity,V(8d),V(null));
        var quantity=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,"9",requireInEstimate:true,protectCostTabQuantity:true);
        var q=SqlWriteExecutor.Prepare(quantity.Intent,quantity);
        var own=new SqlWriteReceipt(q.Intent,q.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
        Assert.True(SqlEstimateIdentityCommand.IsConfirmedPlainCostQuantity(source,q,ack,cell,session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainCostQuantity(source,q,ack,cell,Guid.NewGuid()));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainCostQuantity(source,q,new(SqlWriteExecutionState.Unconfirmed),cell,session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainCostQuantity(source,q,ack,new(native,cell.Field,V(7d),V(null)),session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainCostQuantity(new(nonce,owner with{Locked=true},source.Rows.Values){EstimateCells=true},q,ack,cell,session));
        SqlWritePreparedCommand Text(long id,string field,Guid actor)
        {
            var command=SqlEstimateIdentityCommand.CreateCostTabRootText(source,id,field,field=="name"?"B":"kg",Guid.NewGuid(),actor);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedCostQuantityWithText(q,Text(2,"name",session),source));
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedCostQuantityWithText(q,Text(2,"unit",session),source));
        foreach(var field in new[]{"name","unit"})
        {
            var next=Text(1,field,session);
            Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedCostQuantityWithText(q,next,source,ack,cell));
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedCostQuantityWithText(q,next,source,new(SqlWriteExecutionState.Unconfirmed),cell));
            var text=(SqlEstimateIdentityCommand)next.Adapter;
            var payload=text.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{1,new(null,72L)}});
            var changed=next.Intent.Changes.Single();
            var textReceipt=new SqlWriteReceipt(next.Intent,[new(changed.Target,changed.Expected,changed.Desired)]){GeneratedIdentity=payload};
            var textAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,textReceipt);
            var terminal=Row(1) with{Quantity=V(9d),Name=field=="name"?V("B"):V("A"),Unit=field=="unit"?V("kg"):V("m"),Catalog=V(72L)};
            Set(nameof(native.Name),terminal.Name);Set(nameof(native.Unit),terminal.Unit);Set(nameof(native.CatalogId),terminal.Catalog);
            var current=new SqlScopedNumericCell(native,cell.Field,V(9d),V(null));
            Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
            bool Matches(SqlEstimateIdentityOriginal.Row row,SqlWriteExecutionResult result)=>
                text.MatchesQuantityThenText(q,ack,cell,next,result,new(nonce,owner,[row,Row(2)]){EstimateCells=true},current,session);
            Assert.True(Matches(terminal,textAck));
            Assert.False(Matches(terminal,new(SqlWriteExecutionState.Unconfirmed)));
            Assert.False(Matches(terminal with{Quantity=V(8d)},textAck));
            Assert.False(Matches(terminal with{Formulas=V("{ }")},textAck));
            Assert.False(Matches(terminal with{Catalog=V(73L)},textAck));
        }
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedCostQuantityWithText(q,Text(1,"name",session),source));
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedCostQuantityWithText(q,Text(2,"name",Guid.NewGuid()),source));
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedCostQuantityWithText(q,Text(2,"name",session),
            new(nonce,owner,source.Rows.Values){EstimateCells=true}));
    }
}
