using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command = GmcSmeta.Core.Db.SqlRootPositionInsertCommand;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class MultipleFamilyPasteMoneyTests
{
    private static readonly Guid Session=Guid.NewGuid();
    private const string Nonce="11111111111111111111111111111111";
    private static readonly SqlSectionIdentity Owner=new(42,8,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
    private static readonly SqlWriteValue Zero=SqlWriteValue.From(0d);
    private static readonly CopiedRow[] Roots=[
        new("Насос","шт",3,17.115m,8,"A","",[new("Хомут","шт",3,"X"),new("Гайка","шт",7,"")]) {WorkPrice=2},
        new("Щит","шт",1,4.25m,null,"","",null),
        new("Насос","шт",4,6.0025m,0,"B","{}",[new("Хомут","шт",5,"Y")]) {WorkPrice=1.5m}];
    private static readonly long[] Ids=[901,49,324,725,650,95]; // SQL ordinal order, not ascending identity.
    private static readonly long[] Catalog=[17,200,45,33,17,200]; // One key shared by both roots and both clamps.
    private static readonly int?[] Parents=[null,0,0,null,null,4];

    private static Command.Original Basis(bool added)
    {
        List<Entry> all=[new(100,null,0,null,false),new(110,100,1,null,false),new(120,null,added?8:2,null,false)];
        if(added) all.AddRange(Ids.Select((id,i)=>new Entry(id,Parents[i] is int k?Ids[k]:null,2+i,null,false)));
        return new(Owner,7,"Секция","КП",Zero,Zero,Zero,ParentSystemId:12,
            Members:all.OrderBy(e=>e.Id).ToArray(),RequiresProtectedIdentity:true);
    }

    private static EstimateRow[] Block(IReadOnlyList<CopiedRow> roots,IReadOnlyList<long> ids)
    {
        var flattened=Command.FlattenClipboardGraph(roots);
        return flattened.Select((r,i)=>
            new EstimateRow(RowKind.Position,Parents[i].HasValue?3:2,i+4,(int)ids[i],Parents[i].HasValue,"",r.Name,r.Unit,
                r.Qty,r.Price,Money.Amount(r.Qty,r.Price),r.PurchasePrice,false,r.Note)
                {SystemId=7,ParentPositionId=Parents[i] is int k?(int)ids[k]:null,WorkPrice=r.WorkPrice,Formulas=r.Formulas}).ToArray();
    }
    private static EstimateDocument Document(bool added)
    {
        EstimateRow Header(int system,int level,int key,int? parent) =>
            new EstimateRow(RowKind.System,level,key,0,false,"",system==7?"Секция":"Раздел","",0,0,0,null,false,"")
                { SystemId=system,ParentSystemId=parent };
        EstimateRow Old(int id,int key,int? parent) => new EstimateRow(RowKind.Position,parent.HasValue?3:2,key,id,parent.HasValue,
            "","Старая","шт",1,parent.HasValue?0:100,parent.HasValue?0:100,null,false,"") {SystemId=7,ParentPositionId=parent};
        List<EstimateRow> rows=[Header(12,0,0,null),Header(7,1,1,12),Old(100,2,null),Old(110,3,100)];
        if (added) rows.AddRange(Block(Roots,Ids));
        rows.Add(Old(120,rows.Count,null));
        var pos=rows.Where(r=>!r.IsSystem).ToArray();
        var doc=new EstimateDocument(42,"КП","","","","",20,true,false,"",2,pos.Length,rows,pos,
            new(42,"kp","",20,0,0,0,0,0,pos.Length,7,0,5)) {SmrMode="pos",RoundRows=true,
            NativeSectionOrders=new Dictionary<int,int?>{[12]=0,[7]=0},NativeSectionSources=new Dictionary<int,long?>{[12]=null,[7]=null},
            NativePositionOrders=Basis(added).Members!.ToDictionary(e=>(int)e.Id,e=>(7,(int?)e.ParentId,(int?)e.Order,(long?)null,(bool?)false))};
        return EstimateDeletePreview.Calculate(doc,rows,true);
    }
    private static Command Create() => Command.CreateOwnedPastedClipboardFamilies(Nonce,Basis(false),Roots,Catalog,100,Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(Command c,long[] ids) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
        {GeneratedIdentity=c.EncodeClipboardBatchIdentity(c.Intent,ids,null)});

    [Fact]
    public void MixedPlainAndFamilyRootsProjectOnlyRootMoneyAndAllPositionOrdinalsThroughUndoRedo()
    {
        var cmd=Create(); var before=Document(false); var after=Document(true);
        var ack=Confirm(cmd,Ids);
        var undoPlan=Assert.IsType<Command.BatchHistoryDisplay>(cmd.DisplayPlainBatchHistory(after,Basis(true),Session,ack,901));
        Assert.Equal(Ids,undoPlan.Ids);
        var removed=Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryCreate(after,undoPlan.Ids));
        Assert.Equal(new[]{100,110,120},removed.PositionsInOrder.Select(r=>r.Id));
        Assert.Equal(before.Totals,removed.Totals);
        var undo=cmd.CreateUndo(Session,ack,Guid.NewGuid(),901);
        var redo=Assert.IsType<Command.BatchHistoryDisplay>(undo.DisplayPlainBatchHistory(before,Basis(false),Session,Confirm(undo,Ids),901));
        Assert.Equal(new[]{2,0,1},redo.Rows.Select(r=>r.Children?.Count??0));
        Assert.Equal("Y",redo.Rows[2].Children![0].Note);
        foreach (var roots in new IReadOnlyList<CopiedRow>[] {Roots,redo.Rows})
        {
            var drafts=Block(roots,[-1,-2,-3,-4,-5,-6]);
            var money=Assert.IsType<EstimateDocument>(Command.PreviewBatchMoney(before,7,roots,drafts));
            Assert.Equal(after.Totals,money.Totals);
            Assert.Equal(after.Statistics,money.Statistics);
            Assert.Equal(79.61m,money.Totals.Materials-before.Totals.Materials);
            Assert.Equal(after.Rows.Take(2).Select(r=>r.Amount),money.Rows.Take(2).Select(r=>r.Amount));
            Assert.Equal(new int?[]{null,-1,-1,null,null,-5},drafts.Select(r=>r.ParentPositionId));
        }
    }

    [Fact]
    public void WrongParentSecondFamilyCellOrForeignIncomingChildDoNotHideAnyRows()
    {
        var c=Create(); var d=Document(true); var ack=Confirm(c,Ids); var basis=Basis(true);
        Assert.Null(c.DisplayPlainBatchHistory(d,basis,Session,Confirm(c,[901,95,324,725,650,49]),901));
        Assert.Null(c.DisplayPlainBatchHistory(d,basis,Guid.NewGuid(),ack,901));
        Assert.Null(c.DisplayPlainBatchHistory(d,basis,Session,new(SqlWriteExecutionState.Unconfirmed),901));
        Assert.Null(c.DisplayPlainBatchHistory(d with {Locked=true},basis,Session,ack,901));
        var native=d.NativePositionOrders!.ToDictionary(x=>x.Key,x=>x.Value);
        native[95]=(7,901,7,null,false);
        Assert.Null(c.DisplayPlainBatchHistory(d with {NativePositionOrders=native},basis,Session,ack,901));
        var changed=d.Rows.Select(r=>r.Id==95?r with {Note="чужая правка"}:r).ToArray();
        Assert.Null(c.DisplayPlainBatchHistory(d with {Rows=changed,PositionsInOrder=changed.Where(r=>!r.IsSystem).ToArray()},basis,Session,ack,901));
        var extra=d.PositionsInOrder[^1] with {Id=200,SystemId=12,ParentPositionId=650,IsSub=true,SortKey=d.Rows.Count};
        native[95]=d.NativePositionOrders[95]; native.Add(200,(12,650,0,null,false));
        var linked=EstimateDeletePreview.Calculate(d with { NativePositionOrders=native },[..d.Rows,extra],true);
        Assert.Null(c.DisplayPlainBatchHistory(linked,basis,Session,ack,901));
        var undo=c.CreateUndo(Session,ack,Guid.NewGuid(),901);
        Assert.Null(undo.DisplayPlainBatchHistory(d,basis,Session,Confirm(undo,Ids),901));
    }

    [Fact]
    public void MissingDraftOrChildAssignedToOtherLocalRootNeverPublishesEvenWhenPriceIsZero()
    {
        var before=Document(false); var drafts=Block(Roots,[-1,-2,-3,-4,-5,-6]);
        Assert.Null(Command.PreviewBatchMoney(before,7,Roots,drafts[..^1]));
        Assert.Null(Command.PreviewBatchMoney(before,7,Roots,[..drafts[..^1],drafts[^1] with {ParentPositionId=-1}]));
        Assert.Null(Command.PreviewBatchMoney(before,7,Roots,[..drafts[..^1],drafts[^1] with {Id=95}]));
        Assert.Null(Command.PreviewBatchMoney(before with {MoneyFromStages=true},7,Roots,drafts));
        Assert.False(Command.DisplayFamilies([Roots[0],Roots[2] with {Formulas="qty=1"}]));
    }

    [Fact]
    public void CtrlVDoesNotRequireTheContradictoryFlatProofAfterVerifyingCompleteSourceFamilies()
    {
        var d=Document(true);
        Assert.False(EstimateClipboardProjection.IsOrdinaryRootBundle([901,725,650],3,d.Positions,d.NativePositionOrders));
        EstimateClipboardProjection.FamilySource[] source=[new(901,7,2,[49,324]),new(725,7,0,[]),new(650,7,1,[95])];
        Assert.Equal(EstimateClipboardProjection.FamilyShape.Complete,
            EstimateClipboardProjection.ClassifyFamilies(source,d.Positions,d.NativePositionOrders));
        Assert.Equal(EstimateClipboardProjection.FamilyShape.Unproven,
            EstimateClipboardProjection.ClassifyFamilies([source[0],source[1],source[2] with {DisplayedChildren=[]}],d.Positions,d.NativePositionOrders));
        var app=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        Assert.Contains("if (!IsCurrentClipboardFamily(ClipboardFamilyAtCopy)) return ScopedClipboardRefusal.Components;",app);
        Assert.Contains("else if (ClipboardRows.Count>1 && !ClipboardOrdinaryBundle) return ScopedClipboardRefusal.SourceShape;",app);
        Assert.Contains("ScopedPasteDisplay(BeforeAdmission, source.SystemId, projectBatchMoney: true)",app);
        Assert.Contains("cellOutcome: outcome => result = outcome",app);
        Assert.Contains("family.FormulaFamiliesReady",app);
        var freeze=app.IndexOf("verified[i]=originalsAtCopy.TryGetValue(roots[i],out var sourceProof)",StringComparison.Ordinal);
        var check=app.IndexOf("PastedFamilyMoneyBasis(snapshot,roots,liveDuplicate:proof is not null)",freeze,StringComparison.Ordinal);
        var show=app.IndexOf("display.Prepare(roots, anchor.Id)",check,StringComparison.Ordinal);
        var submit=app.IndexOf("CreateOwnedPastedClipboardFamilies(nonce,section,roots,catalog,anchorId",show,StringComparison.Ordinal);
        Assert.True(freeze>=0 && check>freeze && show>check && submit>show);
    }
}
