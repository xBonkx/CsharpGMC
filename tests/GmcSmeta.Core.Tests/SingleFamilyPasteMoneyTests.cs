using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class SingleFamilyPasteMoneyTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private const string Nonce = "11111111111111111111111111111111";
    private static readonly SqlSectionIdentity Identity = new(42,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
    private static readonly long[] Ids = [501,94,83]; // Position ordinals, not ID order.
    private static readonly CopiedRow Family = new("Насос","шт",2,123.456m,73,"Корень","",
        [new("Болт","шт",7,"A"),new("Гайка","шт",9,"Б")]) { WorkPrice=11 };
    private static readonly SqlWriteValue Zero = SqlWriteValue.From(0d);
    private static Entry[] Entries(bool added)
    {
        Entry[] original = [new(10,null,0,null,false),new(11,10,1,null,false),new(50,null,added?5:2,null,false)];
        return added ? original.Concat(Ids.Select((id,i) => new Entry(id,i==0?null:Ids[0],2+i,null,false))).OrderBy(e=>e.Id).ToArray() : original;
    }
    private static SqlRootPositionInsertCommand.Original Basis(bool added) =>
        new(Identity,7,"Раздел","КП",Zero,Zero,Zero,Members:Entries(added),RequiresProtectedIdentity:true);
    private static SqlRootPositionInsertCommand Create() => SqlRootPositionInsertCommand.CreateOwnedPastedClipboardFamily(
        Nonce,Basis(false),Family,[41,42,43],10,Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand cmd,long[] ids) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(cmd.Intent,
            cmd.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            { GeneratedIdentity=cmd.EncodeClipboardBatchIdentity(cmd.Intent,ids,null) });

    private static EstimateDocument Document(bool added)
    {
        // The preexisting root, its own child and the tail must survive Undo.
        List<EstimateRow> rows=[new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,0,null,false,"") {SystemId=7}];
        var old = new CopiedRow("Старая","шт",1,100,null,"","",null);
        void Row(int id,int? parent,CopiedRow x) => rows.Add(new EstimateRow(RowKind.Position,parent.HasValue?2:1,rows.Count,id,parent.HasValue,
            "",x.Name,x.Unit,x.Qty,x.Price,Money.Amount(x.Qty,x.Price),x.PurchasePrice,false,x.Note)
            {SystemId=7,ParentPositionId=parent,Formulas=x.Formulas,WorkPrice=x.WorkPrice});
        Row(10,null,old); Row(11,10,old with {Price=0});
        if(added)
        {
            var flattened=SqlRootPositionInsertCommand.FlattenClipboardFamily(Family);
            for (var i=0;i<Ids.Length;i++) Row((int)Ids[i],i==0?null:(int)Ids[0],flattened[i]);
        }
        Row(50,null,old);
        var positions=rows.Skip(1).ToArray();
        var doc=new EstimateDocument(42,"КП","","","","",20,true,false,"",1,positions.Length,rows,positions,
            new(42,"kp","",20,0,0,0,0,0,positions.Length)) {RoundRows=true,SmrMode="pos",
            NativeSectionOrders=new Dictionary<int,int?>{[7]=0},NativeSectionSources=new Dictionary<int,long?>{[7]=null},
            NativePositionOrders=Entries(added).ToDictionary(e=>(int)e.Id,e=>(7,(int?)e.ParentId,(int?)e.Order,(long?)null,(bool?)false))};
        return EstimateDeletePreview.Calculate(doc,rows,true);
    }

    [Fact]
    public void UndoRemovesExactFamilyAndRedoRebuildsWithFreshLocalParentNotTheJournalId()
    {
        var before=Document(false); var after=Document(true); var command=Create();
        var saved=Confirm(command,Ids);
        var plan=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(
            command.DisplayPlainBatchHistory(after,Basis(true),Session,saved,Ids[0]));
        Assert.Equal(Ids,plan.Ids);
        var undone=Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryCreate(after,plan.Ids));
        Assert.Equal(new[]{10,11,50},undone.PositionsInOrder.Select(r=>r.Id));
        Assert.Equal(before.Totals,undone.Totals);
        Assert.Equal(before.Rows[0].Amount,undone.Rows[0].Amount);
        var undo=command.CreateUndo(Session,saved,Guid.NewGuid(),Ids[0]);
        var redo=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(
            undo.DisplayPlainBatchHistory(before,Basis(false),Session,Confirm(undo,Ids),Ids[0]));
        var root=Assert.Single(redo.Rows);
        Assert.Equal(Family.Children!.ToArray(),root.Children!.ToArray());
        var drafts=SqlRootPositionInsertCommand.FlattenClipboardFamily(root).Select((r,i)=>
            new EstimateRow(RowKind.Position,i==0?1:2,0,-8-i,i!=0,"",r.Name,r.Unit,r.Qty,r.Price,0,r.PurchasePrice,false,r.Note)
                {SystemId=7,ParentPositionId=i==0?null:-8,WorkPrice=r.WorkPrice}).ToArray();
        var projected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(before,drafts,[]));
        Assert.Equal(after.Totals,projected.Totals); Assert.Equal(after.Statistics,projected.Statistics);
        Assert.Equal(after.Rows[0].Amount,projected.Rows[0].Amount);
        Assert.Equal(3,projected.Positions-before.Positions);
        Assert.Equal(246.91m,projected.Totals.Materials-before.Totals.Materials);
    }

    [Fact]
    public void MissingChangedOrReorderedChildAndChangedOwnerCannotPaintPartialUndo()
    {
        var d=Document(true); var cmd=Create(); var ack=Confirm(cmd,Ids);
        Assert.Null(cmd.DisplayPlainBatchHistory(d,Basis(true),Session,Confirm(cmd,[501,83,94]),501));
        Assert.Null(cmd.DisplayPlainBatchHistory(d,Basis(true),Guid.NewGuid(),ack,501));
        Assert.Null(cmd.DisplayPlainBatchHistory(d,Basis(true),Session,new(SqlWriteExecutionState.Unconfirmed),501));
        Assert.Null(cmd.DisplayPlainBatchHistory(d with {Locked=true},Basis(true),Session,ack,501));
        Assert.Null(cmd.DisplayPlainBatchHistory(d with {NativeSectionSources=null},Basis(true),Session,ack,501));
        foreach(var changed in new[]{d.Rows.First(r=>r.Id==94) with {ParentPositionId=10},
            d.Rows.First(r=>r.Id==94) with {Qty=20m},d.Rows.First(r=>r.Id==94) with {CostColor="red"}})
        {
            var rows=d.Rows.Select(r=>r.Id==94?changed:r).ToArray();
            Assert.Null(cmd.DisplayPlainBatchHistory(d with {Rows=rows,PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray()},Basis(true),Session,ack,501));
        }
        var missing=d.Rows.Where(r=>r.Id!=94).ToArray();
        Assert.Null(cmd.DisplayPlainBatchHistory(d with {Rows=missing,PositionsInOrder=missing.Where(r=>!r.IsSystem).ToArray()},Basis(true),Session,ack,501));
        var undo=cmd.CreateUndo(Session,ack,Guid.NewGuid(),Ids[0]);
        Assert.Null(undo.DisplayPlainBatchHistory(d,Basis(true),Session,Confirm(undo,Ids),Ids[0]));
    }

    [Fact]
    public void IncomingChildOfOwnedPartInAnotherSectionMustNeverBeHiddenOrAdopted()
    {
        var cmd=Create(); var saved=Confirm(cmd,Ids);
        var undo=cmd.CreateUndo(Session,saved,Guid.NewGuid(),Ids[0]);
        foreach (var removed in new[]{false,true})
        {
            var d=Document(!removed);
            var header=d.Rows[0] with {SystemId=8,SortKey=d.Rows.Count};
            var foreign=d.PositionsInOrder[0] with {Id=200,IsSub=true,ParentPositionId=94,SystemId=8,SortKey=d.Rows.Count+1};
            EstimateRow[] rows=[..d.Rows,header,foreign];
            var native=d.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
            native.Add(200,(8,94,0,null,false));
            d=EstimateDeletePreview.Calculate(d with {Systems=2,NativePositionOrders=native,
                NativeSectionOrders=new Dictionary<int,int?>{[7]=0,[8]=1},
                NativeSectionSources=new Dictionary<int,long?>{[7]=null,[8]=null}},rows,true);
            var step=removed?undo:cmd;
            Assert.Null(step.DisplayPlainBatchHistory(d,Basis(!removed),Session,Confirm(step,Ids),Ids[0]));
        }
    }

    [Fact]
    public void MultiFamilyFormulasAndAmbiguousWorkStatisticsStayOnTheNativeRoute()
    {
        Assert.True(SqlRootPositionInsertCommand.SingleDisplayFamily([Family]));
        Assert.False(SqlRootPositionInsertCommand.SingleDisplayFamily([Family,Family]));
        Assert.False(SqlRootPositionInsertCommand.SingleDisplayFamily([Family with {Children=[]}]));
        Assert.False(SqlRootPositionInsertCommand.SingleDisplayFamily([Family with {Formulas="qty=1"}]));
        Assert.False(SqlRootPositionInsertCommand.SingleDisplayFamily([Family with {Name="Монтаж насоса"}]));
    }

    [Fact]
    public void ActualCtrlVPaintsRowsBeforeCatalogButMoneyOnlyAfterProtectedAdmission()
    {
        var menu=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("sequence:expectedClipboardSequence,pastedFamily:family",menu);
        var route=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs").Split("private async Task InsertScopedClipboardRootAsync")[1];
        var rows=route.IndexOf("if (familyMoney) display.BeginRows()",StringComparison.Ordinal);
        var read=route.IndexOf("CaptureClipboardBatchCatalogAsync",StringComparison.Ordinal);
        var prepare=route.IndexOf("CreateOwnedPastedClipboardFamilies",StringComparison.Ordinal);
        var money=route.IndexOf("displayAccepted: familyMoney ? display.Begin : null",StringComparison.Ordinal);
        Assert.True(rows>=0 && read>rows && prepare>read && money>prepare);
        Assert.Contains("finally { display.Settle(result); }",route);
    }
}
