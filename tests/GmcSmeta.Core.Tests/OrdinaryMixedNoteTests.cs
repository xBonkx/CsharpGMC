using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryMixedNoteTests
{
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void ConfirmedNativeNoteNumberAndIdentityShareOnlyExactRootScopes(bool costTab,bool same)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        static SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2)]){EstimateCells=true};
        SqlNoteWriteBaseline Native(long id,string field,bool scalar)
        {
            var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
            Set(nameof(native.Schema32Fixture),true);Set(nameof(native.EstimateScalarOnly),scalar);Set(nameof(native.NoteOwner),scalar?owner:null);
            Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);
            Set(nameof(native.PositionId),id);Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
            Set(nameof(native.Field),field);Set(nameof(native.Form),V(""));Set(nameof(native.OriginalNote),V("old"));
            return native;
        }
        var note=Native(1,costTab?"cost_note":"note",!costTab);
        var n=SqlSchema32NoteCommand.Create(nonce,note,Guid.NewGuid(),session,"new");var write=SqlWriteExecutor.Prepare(n.Intent,n);
        SqlWriteExecutionResult Ack(SqlWritePreparedCommand cmd,byte[]? proof=null)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=proof});
        var noteAck=Ack(write);var id=same?1L:2L;
        var number=new SqlScopedNumericCell(Native(id,"note",false),SqlPositionNumericField.Quantity,V(8d),V(null));
        var q=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,number,Guid.NewGuid(),session,"=4+5",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var price=SqlWriteExecutor.Prepare(q.Intent,q);var numberAck=Ack(price);
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNoteNumber(source,write,noteAck,price,note,number,true));
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNoteNumber(source,price,numberAck,write,note,number,false));
        Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedNoteNumber(source,price,new(SqlWriteExecutionState.Unconfirmed),write,note,number,false));
        var other=new SqlScopedNumericCell(Native(id==1?2L:1L,"note",false),SqlPositionNumericField.Quantity,V(8d),V(null));
        var r=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,other,Guid.NewGuid(),session,"10",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedIndependentNumbers(source,price,numberAck,number,SqlWriteExecutor.Prepare(r.Intent,r),other));
        foreach(var field in new[]{"name","unit"})
        {
            var text=costTab?SqlEstimateIdentityCommand.CreateCostTabRootText(source,id,field,"B",Guid.NewGuid(),session):
                SqlEstimateIdentityCommand.Create(source,field,[id],"B",Guid.NewGuid(),session);
            var label=SqlWriteExecutor.Prepare(text.Intent,text);
            var textAck=Ack(label,text.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{id,new(null,72L)}}));
            Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedNoteWithText(source,write,noteAck,label,note));
            Assert.Equal(!same,SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,label,textAck,write,note));
            var rebased=Assert.IsType<SqlNoteWriteBaseline>(SqlEstimateIdentityCommand.RebaseConfirmedTextNote(source,label,textAck,note,session));
            var next=SqlSchema32NoteCommand.Create(nonce,rebased,Guid.NewGuid(),session,"new");
            Assert.True(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,label,textAck,SqlWriteExecutor.Prepare(next.Intent,next),note));
            Assert.Null(SqlEstimateIdentityCommand.RebaseConfirmedTextNote(source,label,textAck,note,Guid.NewGuid()));
            if(!same){Assert.Same(note,rebased);continue;}
            var terminal=Row(1) with {Name=field=="name"?V("B"):V("A"),Unit=field=="unit"?V("B"):V("m"),Catalog=V(72L)};
            var current=rebased.WithConfirmedValue(V("new"));
            bool Matches(SqlEstimateIdentityOriginal.Row row,SqlNoteWriteBaseline observed)=>SqlEstimateIdentityCommand.MatchesNoteThenText(source,write,noteAck,note,
                label,textAck,new(nonce,owner,[row,Row(2)]){EstimateCells=true},observed,session);
            Assert.True(Matches(terminal,current));Assert.False(Matches(terminal,rebased));Assert.False(Matches(terminal with{Catalog=V(73L)},current));
            Assert.False(Matches(terminal with{Formulas=V("{ }")},current));
            Assert.Equal(V(null),note.CatalogId);Assert.Equal(V(72L),rebased.CatalogId);
            var nextWrite=SqlWriteExecutor.Prepare(next.Intent,next);
            var inverse=next.CreateInverse(session,Ack(nextWrite),Guid.NewGuid());
            Assert.Contains(inverse.Intent.Expectations,e=>e.Target.Field=="catalog_item_id"&&e.Expected.Equals(V(72L)));
        }
    }
}
