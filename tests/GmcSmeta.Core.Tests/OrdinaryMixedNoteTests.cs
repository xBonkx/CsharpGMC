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
        SqlNoteWriteBaseline Native(long id,string field,bool scalar,long system=14)
        {
            var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
            Set(nameof(native.Schema32Fixture),true);Set(nameof(native.EstimateScalarOnly),scalar);Set(nameof(native.NoteOwner),scalar?owner:null);
            Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),system);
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
            // A direct physical Materials note is deliberately independent of label/catalog.
            // The ordinary Estimate note still needs the exact rebased label on the same row.
            Assert.Equal(costTab||!same,SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,label,textAck,write,note));
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,label,
                new(SqlWriteExecutionState.Unconfirmed),write,note));
            var stale=note.WithConfirmedValue(V("foreign old note"));
            var staleCommand=SqlSchema32NoteCommand.Create(nonce,stale,Guid.NewGuid(),session,"new");
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,label,textAck,
                SqlWriteExecutor.Prepare(staleCommand.Intent,staleCommand),note));
            var wrongSystem=Native(note.PositionId,note.Field,!costTab,15);
            var foreignCommand=SqlSchema32NoteCommand.Create(nonce,wrongSystem,Guid.NewGuid(),session,"new");
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,label,textAck,
                SqlWriteExecutor.Prepare(foreignCommand.Intent,foreignCommand),wrongSystem));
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
            var forwardChange=Assert.Single(next.Intent.Changes);
            var inverseChange=Assert.Single(inverse.Intent.Changes);
            Assert.Equal(new SqlWriteChange(forwardChange.Target,forwardChange.Desired,forwardChange.Expected),inverseChange);
            Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,id,note.Field),forwardChange.Target);
            Assert.Equal(V("old"),forwardChange.Expected);Assert.Equal(V("new"),forwardChange.Desired);
            if(!costTab)
            {
                Assert.Contains(inverse.Intent.Expectations,e=>e.Target.Field=="catalog_item_id"&&e.Expected.Equals(V(72L)));
                continue;
            }

            // Only the direct ungrouped physical material note omits label witnesses.
            // Verify exact physical owner/CAS in BOTH directions and keep group labels.
            foreach(var intent in new[]{next.Intent,inverse.Intent})
            {
                Assert.DoesNotContain(intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Position&&
                    e.Target.Field is "name" or "unit" or "catalog_item_id");
                void Needs(SqlWriteEntity entity,long key,string f,object? value)=>
                    Assert.Contains(intent.Expectations,e=>e.Target==new SqlWriteTarget(entity,key,f)&&e.Expected.Equals(V(value)));
                Needs(SqlWriteEntity.Position,id,"system_id",14L);
                Needs(SqlWriteEntity.Position,id,"parent_id",null);
                Needs(SqlWriteEntity.Position,id,"stage_src",null);
                Needs(SqlWriteEntity.Position,id,"out_of_kp",false);
                Needs(SqlWriteEntity.System,14,"contract_id",12L);
                Needs(SqlWriteEntity.Contract,12,"object_id",13L);
                Needs(SqlWriteEntity.Contract,12,"kind","kp");
                Needs(SqlWriteEntity.Contract,12,"company_id",null);
                Needs(SqlWriteEntity.Contract,12,"agreement_id",null);
                Needs(SqlWriteEntity.Contract,12,"agreement_mapping_present",false);
                Needs(SqlWriteEntity.Contract,12,"base_contract_id",null);
                Needs(SqlWriteEntity.Contract,12,"stage_of",null);
                Needs(SqlWriteEntity.Contract,12,"stage_rest",false);
                Needs(SqlWriteEntity.Contract,12,"kp_archived",false);
                Needs(SqlWriteEntity.Object,13,"archived",false);
            }
            var grouped=SqlSchema32NoteCommand.CreateGroup(nonce,[note,Native(2,"cost_note",false)],
                Guid.NewGuid(),session,new Dictionary<long,string>{{1,"new"},{2,"other"}},Guid.NewGuid());
            foreach(var target in new[]{1L,2L})
                foreach(var (labelField,labelValue) in new (string,object?)[]{("name","A"),("unit","m"),("catalog_item_id",null)})
                    Assert.Contains(grouped.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,target,labelField)&&e.Expected.Equals(V(labelValue)));
            Assert.False(SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,label,textAck,
                SqlWriteExecutor.Prepare(grouped.Intent,grouped),note));
        }
    }
}
