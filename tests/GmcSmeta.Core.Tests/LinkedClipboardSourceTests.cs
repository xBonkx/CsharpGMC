using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command=GmcSmeta.Core.Db.SqlRootPositionInsertCommand;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedClipboardSourceTests
{
    private static EstimateRow Row(int id,int sort,int? parent=null) =>
        new EstimateRow(RowKind.Position,parent.HasValue?2:1,sort,id,parent.HasValue,"","Материал "+id,"шт",3m,
            parent.HasValue?0m:2m,parent.HasValue?0m:6m,null,false,"")
        {SystemId=7,ParentPositionId=parent};

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkedSelectionRetainsTwoDistinctNativeSourceFamiliesAndDoesNotInventParentIds(bool firstSection)
    {
        var root=Row(18,1); var child=Row(19,2,18);
        var other=Row(20,3);
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,0,null,false,""){SystemId=7};
        var native=new Dictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>
            { [18]=(7,null,0,81,false),[19]=(7,18,1,82,false),[20]=(7,null,2,83,false) };
        var source=new EstimateDocument(42,"","","","","",20,true,false,"",1,3,[header,root,child,other],
            new EstimateReader.OpeningPositions([root,child,other],false),
            new(42,"kp","",20,0,0,0,0,0,3))
        {NativePositionOrders=native,NativeSectionSources=new Dictionary<int,long?>{[7]=30}};
        CopiedRow Bare(EstimateRow row,IReadOnlyList<CopiedChild>? parts=null)=>
            new(row.Name,row.Unit,row.Qty,row.Price,row.PurchasePrice,row.Note,row.Formulas,parts);
        var selected=new[]{(root,Bare(root,[new(child.Name,child.Unit,child.Qty,child.Note)])),(other,Bare(other))};
        var shape=Command.FirstFormulaOriginal.LinkedClipboardShape(source,selected);
        Assert.Equal(new[]{18,19},shape.Families[0].Ids);
        Assert.Equal(new long[]{81,82},shape.Families[0].Links);
        Assert.Equal(new long[]{83},shape.Families[1].Links);
        Assert.Equal(new SqlSystemCopyCommand.Position[]{new(18,null,0,7,81),new(19,18,1,7,82),new(20,null,2,7,83)},shape.Positions);
        Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source,selected.Reverse().ToArray()));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source,[(root,Bare(root)),selected[1]]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source,[(root with {},selected[0].Item2),selected[1]]));
        foreach(var bad in new (int,int?,int?,long?,bool?)[]{(7,18,1,null,false),(7,18,1,81,false),(8,18,1,82,false),(7,18,1,82,true)})
        {
            var changed=native.ToDictionary(); changed[19]=bad;
            Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source with {NativePositionOrders=changed},selected));
        }

        // The native capture is tested separately; supply its already verified
        // private image here to exercise the real protected paste/history codec.
        const string nonce="11111111111111111111111111111111";
        var session=Guid.NewGuid();
        var target=new SqlSectionIdentity(50,5,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var donor=target with {ContractId=42,StageOf=40,ParentKind="kp"};
        var image=new object();
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public;
        var familyType=typeof(Command).GetNestedType("SourceFamily",System.Reflection.BindingFlags.NonPublic)!;
        var familyConstructor=familyType.GetConstructors(flags).Single(c=>c.GetParameters().Length==14);
        var originalConstructor=typeof(Command.FirstFormulaOriginal).GetConstructors(flags).Single();
        var roots=shape.Families.Select(f=>
        {
            var family=familyConstructor.Invoke([42L,7,f.Ids,image,f.RootAt,null,null,null,false,true,0,0,40L,f.Links]);
            var original=(Command.FirstFormulaOriginal)originalConstructor.Invoke([f.Input,nonce,donor,null,family]);
            return original.Verify(nonce,target,bindPlainFamily:true);
        }).ToArray();
        var zero=SqlWriteValue.From(0d);
        var empty=new Command.Original(target,0,"","КП",zero,zero,zero,RequiresProtectedIdentity:true);
        var section=empty with {SystemId=8,Name="Раздел назначения",Members=[new(11,null,0,null,false),new(12,null,1,null,false)]};
        long[] catalog=[71,72,73]; long[] own=[91,92,93]; long[] repeated=[94,95,96];
        var command=firstSection ? Command.CreateOwnedFirstClipboardFamilies(nonce,empty,roots,catalog,Guid.NewGuid(),session) :
            Command.CreateOwnedPastedClipboardFamilies(nonce,section,roots,catalog,11,Guid.NewGuid(),session);
        SqlWriteExecutionResult Confirm(Command c,long[] ids,long system=8)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,nonce,firstSection?[system,..ids]:ids,independentParent:firstSection)});
        void LinksRemainEvidence(Command c)
        {
            var expected=c.Intent.Expectations.Where(e=>e.Target.Field.StartsWith("clipboard_",StringComparison.Ordinal)).ToDictionary(e=>e.Target.Field,e=>e.Expected);
            for(var i=0;i<3;i++)
            {
                Assert.True(expected[$"clipboard_linked_stage_{i}"].MatchesNative(42L));
                Assert.True(expected[$"clipboard_linked_full_{i}"].MatchesNative(40L));
                Assert.True(expected[$"clipboard_linked_position_{i}"].MatchesNative(18+i));
                Assert.True(expected[$"clipboard_linked_source_{i}"].MatchesNative(81L+i));
            }
            Assert.True(expected["clipboard_parent_ordinal_1"].MatchesNative(0));
            Assert.DoesNotContain(c.Intent.Changes,x=>x.Target.Entity==SqlWriteEntity.Contract && x.Target.Id is 40 or 42 ||
                x.Target.Entity==SqlWriteEntity.Position && x.Target.Id is 18 or 19 or 20 or 81 or 82 or 83);
        }
        LinksRemainEvidence(command);
        var saved=Confirm(command,own);
        Assert.Throws<InvalidOperationException>(()=>firstSection ?
            command.CreateUndo(Guid.NewGuid(),saved,Guid.NewGuid(),new Command.FirstSectionIds(8,own)) :
            command.CreateUndo(Guid.NewGuid(),saved,Guid.NewGuid(),own[0]));
        Assert.Throws<InvalidDataException>(()=>firstSection ?
            command.CreateUndo(session,saved,Guid.NewGuid(),new Command.FirstSectionIds(8,[18,19,20])) :
            command.CreateUndo(session,saved,Guid.NewGuid(),18));
        var undo=firstSection ? command.CreateUndo(session,saved,Guid.NewGuid(),new Command.FirstSectionIds(8,own)) :
            command.CreateUndo(session,saved,Guid.NewGuid(),own[0]);
        LinksRemainEvidence(undo);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var redo=undo.CreateRedo(session,Confirm(undo,own),Guid.NewGuid());
        LinksRemainEvidence(redo);
        var redone=Confirm(redo,repeated,9);
        var secondUndo=firstSection ? redo.CreateUndo(session,redone,Guid.NewGuid(),new Command.FirstSectionIds(9,repeated)) :
            redo.CreateUndo(session,redone,Guid.NewGuid(),repeated[0]);
        LinksRemainEvidence(secondUndo);
        Assert.Contains(secondUndo.Intent.Expectations,e=>e.Target.Field==(firstSection?"root_history_position_0":"root_history_position") &&
            e.Expected.MatchesNative(repeated[0]));

    }

    [Fact]
    public void NativeLinkedCopyIsFrozenAtCtrlCWithOwnerLinkClosureAndOrdinaryTypedPaste()
    {
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Linked.cs");
        Assert.Contains("checkpoint.Cursor.Version!=shown.Version",source);
        Assert.Contains("SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,owner.ContractId,ct)!=owner",source);
        Assert.Contains("src.id=p.stage_src AND src.id=e.stage_src",source);
        Assert.Contains("src.parent_id=parent.stage_src",source);
        Assert.Contains("child.parent_id=e.id",source);
        Assert.Contains("EstimateReader.ExactClipboardFloat",source);
        Assert.Contains("CopyFormulaValuesMatch",source);
        Assert.DoesNotContain("UPDATE dbo.positions",source);
        Assert.DoesNotContain("INSERT INTO dbo.positions",source);
        var ui=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("await SqlRootPositionInsertCommand.FirstFormulaOriginal.CaptureLinkedAsync",ui);
        Assert.Contains("if(!SameSource()) return;",ui);
        var paste=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.cs");
        Assert.Contains("clipboard_linked_position",paste);
        Assert.Contains("clipboard_linked_source",paste);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL",paste);
        var batch=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Batch.cs");
        Assert.Contains("(ids,catalog)=ReadBatchCreated(conn,tx,reverse!.ConfirmedIdentity,null,true,default)",batch);
        Assert.Contains("ChangeBatchRows(conn,tx,intent,ids,remove:true)",batch);
        Assert.Contains("ExpectedClipboardParent(ids,i)",batch);
        Assert.Contains("p.system_id=@system",batch);
        Assert.Contains("q.stage_src=e.id",batch);
        var first=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.CatalogFirstSection.cs");
        Assert.Contains("created.PositionIds.SequenceEqual(positionIds)",first);
        Assert.Contains("ChangeBatchRows(conn,tx,intent,positionIds.ToArray(),remove:true,targetSystem:sectionId)",first);
        Assert.Contains("p.stage_src IS NULL",first);
    }
}
