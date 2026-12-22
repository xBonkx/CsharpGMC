using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command = GmcSmeta.Core.Db.SqlRootPositionInsertCommand;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class FirstClipboardFamilySectionTests
{
    private const string Nonce="11111111111111111111111111111111";
    private static readonly Guid Owner=Guid.NewGuid();
    private static readonly SqlSectionIdentity Identity=new(42,8,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
    private static readonly SqlWriteValue Zero=SqlWriteValue.From(0d);
    private static readonly Command.Original Empty=new(Identity,0,"","КП",Zero,Zero,Zero,RequiresProtectedIdentity:true);
    private static readonly CopiedRow[] Roots=[
        new("Насос","шт",2,123.45m,37,"первый","{}",[new("Хомут","шт",7,"A")]) {WorkPrice=4},
        new("Насос","шт",1,12.34m,null,"второй","",[new("Хомут","шт",3,"Б")])];
    private static readonly long[] Catalog=[14,27,14,27];
    private static readonly long[] Ids=[51,92,17,33]; // Independent section ID may equal an actual position ID.
    private const int SystemId=51;
    private static Command Create() => Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,Roots,Catalog,Guid.NewGuid(),Owner);
    private static Command.FirstSectionIds Wire => new(SystemId,Ids);
    private static SqlWriteExecutionResult Confirm(Command command,params long[] positions) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[SystemId,..positions],independentParent:true)});
    private static Entry[] Entries() => Ids.Select((id,i)=>new Entry(id,i%2==1?Ids[i-1]:null,i,null,false)).OrderBy(e=>e.Id).ToArray();
    private static Command.Original Populated => Empty with {SystemId=SystemId,Name=SqlServerDatabase.FirstSectionName,Members=Entries()};
    private static EstimateRow Header(int sys) => new EstimateRow(RowKind.System,0,0,sys<0?sys:0,false,"",
        SqlServerDatabase.FirstSectionName,"",0,0,0,null,false,""){SystemId=sys};
    private static EstimateRow[] Block(IReadOnlyList<CopiedRow> roots,int sys,long[] ids) =>
        Command.FlattenClipboardGraph(roots).Select((r,i)=>new EstimateRow(RowKind.Position,i%2+1,i+1,(int)ids[i],i%2==1,"",
            r.Name,r.Unit,r.Qty,r.Price,Money.Amount(r.Qty,r.Price),r.PurchasePrice,false,r.Note)
            {SystemId=sys,ParentPositionId=i%2==1?(int)ids[i-1]:null,Formulas=r.Formulas,WorkPrice=r.WorkPrice}).ToArray();

    private static EstimateDocument Document(bool hasSection)
    {
        EstimateRow[] block=hasSection?Block(Roots,SystemId,Ids):[];
        EstimateRow[] rows=hasSection?[Header(SystemId),..block]:[];
        var doc=new EstimateDocument(42,"КП","","","","",20,true,false,"",hasSection?1:0,block.Length,rows,block,
            new(42,"kp","",20,0,0,0,0,0,block.Length,0,0,0)){RoundRows=true,SmrMode="pos",
            NativeSectionOrders=hasSection?new Dictionary<int,int?>{[SystemId]=0}:new Dictionary<int,int?>(),
            NativeSectionSources=hasSection?new Dictionary<int,long?>{[SystemId]=null}:new Dictionary<int,long?>(),
            NativePositionOrders=block.Select((r,i)=>(r,i)).ToDictionary(x=>x.r.Id,x=>(SystemId,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))};
        return EstimateDeletePreview.Calculate(doc,rows,true);
    }

    [Fact]
    public void FamilyRequiresCompleteNativeSourceAndPinsParentOrdinalsEvenWithRepeatedCatalogKeys()
    {
        var cmd=Create();
        Assert.True(cmd.CreatesFirstSection && cmd.IsClipboardInsert);
        Assert.Null(cmd.DisplayBatchSection);
        var evidence=cmd.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.CatalogItem).ToDictionary(e=>(e.Target.Id,e.Target.Field),e=>e.Expected.Value);
        Assert.Equal(0L,Convert.ToInt64(evidence[(27,"clipboard_parent_ordinal_1")]));
        Assert.Equal(2L,Convert.ToInt64(evidence[(27,"clipboard_parent_ordinal_3")]));
        Assert.Equal("Б",evidence[(27,"clipboard_note_3")]);
        Assert.Equal(0d,evidence[(27,"clipboard_price_1")]);
        Assert.Equal(123.45d,evidence[(14,"clipboard_price_0")]);
        Assert.False(Command.SupportsFirstClipboard(Empty,Roots));
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty,Roots.Select(r=>r with {Children=null}).ToArray()));
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty with {RequiresProtectedIdentity=false},Roots));
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty with {Identity=Identity with {Locked=true}},Roots));
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty,[Roots[0] with {Formulas="qty=1"}]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,Roots,[14,27,14,0],Guid.NewGuid(),Owner));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,Roots,[14,27],Guid.NewGuid(),Owner));
        var native=Document(true).NativePositionOrders;
        Assert.Equal(EstimateClipboardProjection.FamilyShape.Complete,
            EstimateClipboardProjection.ClassifyFamilies([new(51,51,1,[92]),new(17,51,1,[33])],4,native));
        Assert.Equal(EstimateClipboardProjection.FamilyShape.Unproven,
            EstimateClipboardProjection.ClassifyFamilies([new(51,51,1,[33]),new(17,51,1,[92])],4,native));
    }

    [Fact]
    public void FirstFamilyMoneyUndoAndRedoFollowFrozenRootsAndActualOrdinalIds()
    {
        var cmd=Create();
        var before=Document(false);
        var after=Document(true);
        var ack=Confirm(cmd,Ids);
        var removed=Assert.IsType<EstimateDocument>(cmd.PreviewFirstSectionHistory(after,Populated,Owner,ack,Wire,false)?.Removed);
        Assert.Empty(removed.Rows);
        Assert.Equal(before.Totals,removed.Totals);
        var undo=cmd.CreateUndo(Owner,ack,Guid.NewGuid(),Wire);
        var deletion=Confirm(undo,Ids);
        Assert.Null(undo.PreviewFirstSectionHistory(before,Empty,Owner,deletion,Wire,false));
        var roots=Assert.IsType<CopiedRow[]>(undo.PreviewFirstSectionHistory(before,Empty,Owner,deletion,Wire,true)?.Redo);
        Assert.Equal(2,roots.Length);
        Assert.Equal("A",Assert.Single(roots[0].Children!).Note);
        Assert.Equal("Б",Assert.Single(roots[1].Children!).Note);
        var redo=undo.CreateRedo(Owner,deletion,Guid.NewGuid());
        Assert.True(redo.CreatesFirstSection && redo.IsClipboardInsert);
        foreach (var input in new IReadOnlyList<CopiedRow>[] {Roots,roots})
        {
            var drafts=Block(input,-1,[-2,-3,-4,-5]);
            var money=Assert.IsType<EstimateDocument>(Command.PreviewFirstCatalogMoney(before,Header(-1),input,drafts,true));
            Assert.Equal(new int?[]{null,-2,null,-4},money.PositionsInOrder.Select(r=>r.ParentPositionId));
            Assert.Equal(after.Totals,money.Totals);
            Assert.Equal(after.Statistics,money.Statistics);
            Assert.Equal(259.24m,money.Rows[0].Amount);
            Assert.Equal(after.Rows[0].Amount,money.Rows[0].Amount);
            Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),input,[..drafts[..3],drafts[3] with {ParentPositionId=-2}],true));
            Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),input,drafts[..3],true));
        }
    }

    [Fact]
    public void RefusesChangedChildWrongOwnerUnconfirmedOrWrongOrdinalRemoval()
    {
        var cmd=Create(); var ack=Confirm(cmd,Ids); var live=Document(true);
        Assert.Null(cmd.PreviewFirstSectionHistory(live,Populated,Guid.NewGuid(),ack,Wire,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(live,Populated,Owner,new(SqlWriteExecutionState.Unconfirmed),Wire,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(live,Populated,Owner,ack,new(SystemId,[51,33,17,92]),false));
        var changed=live.Rows.Select(r=>r.Id==33?r with {Note="чужая правка"}:r).ToArray();
        Assert.Null(cmd.PreviewFirstSectionHistory(live with {Rows=changed,PositionsInOrder=changed.Skip(1).ToArray()},Populated,Owner,ack,Wire,false));
        var native=live.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        native[33]=(SystemId,51,3,null,false);
        Assert.Null(cmd.PreviewFirstSectionHistory(live with {NativePositionOrders=native},Populated,Owner,ack,Wire,false));
        var undo=cmd.CreateUndo(Owner,ack,Guid.NewGuid(),Wire);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Owner,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(()=>undo.CreateRedo(Owner,Confirm(undo,51,33,17,92),Guid.NewGuid()));
    }

    [Fact]
    public void SetBasedDeletionAuditDoesNotAssignParentOrdinalsButMustProveAllAndOnlyTheDurableIds()
    {
        var cmd=Create();
        var undo=cmd.CreateUndo(Owner,Confirm(cmd,Ids),Guid.NewGuid(),Wire);
        var removal=Confirm(undo,Ids);
        var payload=removal.Receipt!.GeneratedIdentity!;
        var source=new SqlWriteGeneratedIds.RequestIdentity(undo.Intent);
        var shuffled=Ids.Reverse().ToHashSet();
        Assert.Equal(Ids,undo.OrderRemovedFirstFamily(source,payload,SystemId,shuffled));
        var redo=undo.CreateRedo(Owner,removal,Guid.NewGuid());
        Assert.Equal(Ids,redo.OrderRemovedFirstFamily(source,payload,SystemId,shuffled));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.OrderRemovedFirstFamily(source,payload,17,shuffled));
        Assert.Throws<SqlWriteDependencyException>(()=>redo.OrderRemovedFirstFamily(new(cmd.Intent),payload,SystemId,shuffled));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.OrderRemovedFirstFamily(source,payload,SystemId,Ids.Skip(1).Append(88L).ToHashSet()));
    }

    [Fact]
    public void ShortcutAndQueueBothRequireTheSameCompleteFamilyMarkerAndExcelCannotAcquireIt()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ExcelClipboard.cs");
        Assert.Contains("ClipboardFamilyAtCopy is { } family ? IsCurrentClipboardFamily(family)",app);
        Assert.Contains("var family=internalCopy ? ClipboardFamilyAtCopy : null;",app);
        Assert.Contains("family.Token==token && IsCurrentClipboardFamily(family)",app);
        Assert.Contains("return SqlRootPositionInsertCommand.FlattenClipboardGraph(rows);",app);
        Assert.Contains("display.Prepare(rows,null)",app);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission,displayAccepted:display.Begin,cellOutcome:display.Settle",app);
        Assert.Contains("clipboardToken is not null && !isInternal",AppResourceSource.ReadSource("EstimateView.Clipboard.cs"));
    }
}
