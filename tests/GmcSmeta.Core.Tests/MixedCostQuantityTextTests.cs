using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class MixedCostQuantityTextTests
{
    [Theory]
    [InlineData(SqlPositionNumericField.Quantity,false)]
    [InlineData(SqlPositionNumericField.Quantity,true)]
    [InlineData(SqlPositionNumericField.SalePrice,false)]
    [InlineData(SqlPositionNumericField.SalePrice,true)]
    [InlineData(SqlPositionNumericField.PurchasePrice,true)]
    [InlineData(SqlPositionNumericField.WorkPrice,false)]
    public void OnlyOwnConfirmedLiteralNumberCanHandOffToPlainIdentity(SqlPositionNumericField field,bool costTab)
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
        var cell=new SqlScopedNumericCell(native,field,V(8d),V(null));
        var quantity=field is SqlPositionNumericField.PurchasePrice || costTab && field==SqlPositionNumericField.SalePrice
            ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),session,"9")
            : SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,"9",requireInEstimate:true,protectCostTabQuantity:costTab,formulaCreationFromEstimateEditor:!costTab);
        var q=SqlWriteExecutor.Prepare(quantity.Intent,quantity);
        var own=new SqlWriteReceipt(q.Intent,q.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
        Assert.True(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,ack,cell,session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,ack,cell,Guid.NewGuid()));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,new(SqlWriteExecutionState.Unconfirmed),cell,session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,q,ack,new(native,cell.Field,V(7d),V(null)),session));
        Assert.False(SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(new(nonce,owner with{Locked=true},source.Rows.Values){EstimateCells=true},q,ack,cell,session));
        SqlWritePreparedCommand Text(long id,string field,Guid actor)
        {
            var command=costTab?SqlEstimateIdentityCommand.CreateCostTabRootText(source,id,field,field=="name"?"B":"kg",Guid.NewGuid(),actor):
                SqlEstimateIdentityCommand.Create(source,field,[id],field=="name"?"B":"kg",Guid.NewGuid(),actor);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"name",session),source,ack,cell));
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"unit",session),source,ack,cell));
        foreach(var textField in new[]{"name","unit"})
        {
            var next=Text(1,textField,session);
            Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,next,source,ack,cell));
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,next,source,new(SqlWriteExecutionState.Unconfirmed),cell));
            var text=(SqlEstimateIdentityCommand)next.Adapter;
            var payload=text.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{1,new(null,72L)}});
            var changed=next.Intent.Changes.Single();
            var textReceipt=new SqlWriteReceipt(next.Intent,[new(changed.Target,changed.Expected,changed.Desired)]){GeneratedIdentity=payload};
            var textAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,textReceipt);
            var terminal=Row(1) with{Quantity=V(field==SqlPositionNumericField.Quantity?9d:8d),Name=textField=="name"?V("B"):V("A"),Unit=textField=="unit"?V("kg"):V("m"),Catalog=V(72L)};
            Set(nameof(native.Name),terminal.Name);Set(nameof(native.Unit),terminal.Unit);Set(nameof(native.CatalogId),terminal.Catalog);
            var current=new SqlScopedNumericCell(native,cell.Field,V(9d),V(null));
            Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
            bool Matches(SqlEstimateIdentityOriginal.Row row,SqlWriteExecutionResult result)=>
                text.MatchesNumberThenText(q,ack,cell,next,result,new(nonce,owner,[row,Row(2)]){EstimateCells=true},current,session);
            Assert.True(Matches(terminal,textAck));
            Assert.False(Matches(terminal,new(SqlWriteExecutionState.Unconfirmed)));
            Assert.False(Matches(terminal with{Quantity=V(7d)},textAck));
            Assert.False(Matches(terminal with{Formulas=V("{ }")},textAck));
            Assert.False(Matches(terminal with{Catalog=V(73L)},textAck));
        }
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(1,"name",session),source,null,cell));
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"name",Guid.NewGuid()),source,ack,cell));
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(q,Text(2,"name",session),
            new(nonce,owner,source.Rows.Values){EstimateCells=true},ack,cell));
        // Reverse can retain its exact confirmed catalog artifact only on a different physical root.
        foreach(long id in new[]{1L,2L})
        {
            var text=Text(id,"name",session);var adapter=(SqlEstimateIdentityCommand)text.Adapter;
            var proof=adapter.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{id,new(null,72L)}});
            var receipt=new SqlWriteReceipt(text.Intent,text.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=proof};
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
            Assert.True(SqlEstimateIdentityCommand.IsConfirmedPlainRootText(source,text,result,session));
            Assert.Equal(id==2L,SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text,q,source,result,cell));
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text,q,source,new(SqlWriteExecutionState.Unconfirmed),cell));
        }
    }
}
