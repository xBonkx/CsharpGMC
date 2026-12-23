using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class PlainBatchHistoryDisplayTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private const string Nonce = "11111111111111111111111111111111";
    private static readonly SqlSectionIdentity Identity = new(42,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
    private static readonly SqlWriteValue Zero = SqlWriteValue.From(0d);
    private static readonly long[] Ids = [501,45]; // Generated order, not ID order.
    private static readonly long[] Catalog = [102,17]; // Catalog 102 also exists as a position; never hide it.
    private static readonly CopiedRow[] Inputs = [new("Новая","шт",2,3.4567892m,null,"a","",null),
        new("Известная","м",4,10,0,"b","",null){WorkPrice=2}];
    private static Entry[] Tree(bool added) => added
        ? [new(10,null,0,null,false),new(45,null,2,null,false),new(50,null,3,null,false),new(501,null,1,null,false)]
        : [new(10,null,0,null,false),new(50,null,1,null,false)];
    private static SqlRootPositionInsertCommand.Original Basis(bool added) =>
        new(Identity,7,"Раздел","КП",Zero,Zero,Zero,Members:Tree(added),RequiresProtectedIdentity:true);
    private static SqlRootPositionInsertCommand Create() =>
        SqlRootPositionInsertCommand.CreateOwnedExcelClipboardTable(Nonce,Basis(false),Inputs,[0,17],10,Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand cmd, byte[]? bytes) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(cmd.Intent,
            cmd.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) { GeneratedIdentity=bytes });

    private static EstimateDocument Document(bool added)
    {
        var rows = new List<EstimateRow>();
        void Header(int system) => rows.Add(new EstimateRow(RowKind.System,0,rows.Count,0,false,"","Раздел","",0,0,0,null,false,"")
            {SystemId=system});
        void Position(int id,int system,CopiedRow? item=null)
        {
            item ??= new("Старая","шт",1,100,null,"","",null);
            var price=Money.FromDouble((double)item.Price);
            rows.Add(new EstimateRow(RowKind.Position,1,rows.Count,id,false,"",item.Name,item.Unit,item.Qty,price,
                Money.Amount(item.Qty,price),item.PurchasePrice,false,item.Note) { SystemId=system, WorkPrice=item.WorkPrice });
        }
        Header(7); Position(10,7);
        if(added){Position(501,7,Inputs[0]); Position(45,7,Inputs[1]);}
        Position(50,7); Header(20); Position(102,20);
        var positions=rows.Where(r=>!r.IsSystem).ToArray();
        var orders=Tree(added).ToDictionary(e=>(int)e.Id,e=>(7,(int?)null,(int?)e.Order,(long?)null,(bool?)false));
        orders.Add(102,(20,null,0,null,false));
        var d=new EstimateDocument(42,"КП","","","","",20,true,false,"",2,positions.Length,rows,positions,
            new(42,"kp","",20,0,0,0,0,0,positions.Length)) {RoundRows=true,SmrMode="pos",
            NativeSectionOrders=new Dictionary<int,int?>{[7]=0,[20]=1},NativeSectionSources=new Dictionary<int,long?>{[7]=null,[20]=null},
            NativePositionOrders=orders};
        return EstimateDeletePreview.Calculate(d,rows,true);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OneOrSeveralFrozenOrdinaryRowsCanPriceTheirOwnDraftBeforeAnyCatalogOrReceipt(int count)
    {
        var doc=Document(false);
        var picks=Inputs.Take(count).ToArray();
        var drafts=Document(true).PositionsInOrder.Where(r=>Ids.Contains(r.Id)).Take(count)
            .Select((r,i)=>r with {Id=-i-1}).ToArray();
        var preview=Assert.IsType<EstimateDocument>(SqlRootPositionInsertCommand.PreviewBatchMoney(doc,7,picks,drafts));
        Assert.Equal(doc.Positions+count,preview.Positions);
        Assert.Equal(doc.Totals.Materials+drafts.Sum(r=>r.Amount),preview.Totals.Materials);
        Assert.Equal(doc.Totals.Smr+drafts.Sum(r=>r.Qty*(r.WorkPrice??0)),preview.Totals.Smr);
        Assert.Null(SqlRootPositionInsertCommand.PreviewBatchMoney(doc,7,picks,[..drafts[..^1],drafts[^1] with {Id=10}]));
        Assert.All(doc.PositionsInOrder,r=>Assert.True(r.Id>0));
    }

    [Fact]
    public void UndoUsesOnlyPositionOrdinalsAndRedoRebuildsInputsRatherThanOldIds()
    {
        var d=Document(true); var command=Create();
        var receipt=Confirm(command,command.EncodeClipboardBatchIdentity(command.Intent,Ids,Catalog));
        var plan=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(command.DisplayPlainBatchHistory(d,Basis(true),Session,receipt,501));
        Assert.Equal(Ids,plan.Ids);
        var removed=Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryCreate(d,plan.Ids));
        Assert.Equal(new[]{10,50,102},removed.PositionsInOrder.Select(r=>r.Id));
        Assert.Equal(Document(false).Totals,removed.Totals);
        var undo=command.CreateUndo(Session,receipt,Guid.NewGuid(),501);
        var deleted=Confirm(undo,undo.EncodeClipboardBatchIdentity(undo.Intent,Ids,Catalog));
        var redo=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(undo.DisplayPlainBatchHistory(Document(false),Basis(false),Session,deleted,501));
        Assert.Equal(Inputs.Select(x=>(x.Name,x.Price)),redo.Rows.Select(x=>(x.Name,x.Price)));
        Assert.Null(undo.DisplayPlainBatchHistory(d,Basis(true),Session,deleted,501));
    }

    [Fact]
    public void CrossSectionCtrlDHistoryRemovesOnlyOwnCopiesAndNeverConsumesTheDonors()
    {
        var before=Basis(false);
        var donor=before with {SystemId=20,Members=[new(102,null,0,null,false)]};
        var c=SqlRootPositionInsertCommand.CreateOwnedClipboardCrossSectionDuplicate(Nonce,before,
            new Dictionary<long,SqlRootPositionInsertCommand.Original>{[7]=before,[20]=donor},
            Inputs,[new(102,20),new(10,7)],Catalog,10,Guid.NewGuid(),Session);
        SqlWriteExecutionResult Receipt(SqlRootPositionInsertCommand step,long[] ids) =>
            Confirm(step,step.EncodeClipboardBatchIdentity(step.Intent,ids,null));
        var ack=Receipt(c,Ids);
        var doc=Document(true);
        var plan=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(
            c.DisplayPlainBatchHistory(doc,Basis(true),Session,ack,501));
        var removed=Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryCreate(doc,plan.Ids));
        Assert.Equal(Document(false).Totals,removed.Totals);
        Assert.Equal(new[]{10,50,102},removed.PositionsInOrder.Select(r=>r.Id));
        // A catalog ID may equal an external donor position ID; neither is an owned insert.
        Assert.Null(c.DisplayPlainBatchHistory(doc,Basis(true),Session,Receipt(c,[501,102]),501));
        Assert.Null(c.DisplayPlainBatchHistory(doc,Basis(true),Session,new(SqlWriteExecutionState.Unconfirmed),501));
        var changed=doc.Rows.Select(r=>r.Id==45 ? r with {Note="Чужая правка"} : r).ToArray();
        Assert.Null(c.DisplayPlainBatchHistory(doc with {Rows=changed,PositionsInOrder=changed.Where(r=>!r.IsSystem).ToArray()},
            Basis(true),Session,ack,501));
        var undo=c.CreateUndo(Session,ack,Guid.NewGuid(),501);
        var redo=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(
            undo.DisplayPlainBatchHistory(Document(false),before,Session,Receipt(undo,Ids),501));
        Assert.Equal(Inputs.Select(r=>r.Note),redo.Rows.Select(r=>r.Note));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(102L)]
    public void OneExcelPositionRetainsItsOwnReceiptAndNeverDeletesASeparateCatalogIdentity(long originalCatalog)
    {
        var before=Basis(false);
        var c=SqlRootPositionInsertCommand.CreateOwnedExcelClipboardTable(Nonce,before,[Inputs[0]],[originalCatalog],10,Guid.NewGuid(),Session);
        long[]? catalog=originalCatalog==0 ? [102] : null;
        SqlWriteExecutionResult Receipt(SqlRootPositionInsertCommand step) =>
            Confirm(step,step.EncodeClipboardBatchIdentity(step.Intent,[501],catalog));
        var after=Basis(true) with {Members=[new(10,null,0,null,false),new(50,null,2,null,false),new(501,null,1,null,false)]};
        var d=Document(true);
        var rows=d.Rows.Where(r=>r.Id!=45).Select((r,i)=>r with {SortKey=i}).ToArray();
        var native=d.NativePositionOrders!.Where(k=>k.Key!=45).ToDictionary();
        native[50]=(7,null,2,null,false);
        d=EstimateDeletePreview.Calculate(d with {NativePositionOrders=native},rows,true);
        var ack=Receipt(c);
        var plan=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(c.DisplayPlainBatchHistory(d,after,Session,ack,501));
        Assert.Equal(501,Assert.Single(plan.Ids));
        Assert.Equal(Document(false).Totals,EstimateDeletePreview.TryCreate(d,plan.Ids)!.Totals);
        Assert.Null(c.DisplayPlainBatchHistory(d,after,Session,ack,102));
        var undo=c.CreateUndo(Session,ack,Guid.NewGuid(),501);
        var redo=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(
            undo.DisplayPlainBatchHistory(Document(false),before,Session,Receipt(undo),501));
        Assert.Equal(Inputs[0],Assert.Single(redo.Rows));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DetachedHistoryNeverReleasesBeforeBothNativeAndDisplayComplete(bool sqlFirst)
    {
        var journal=new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var display=new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var join=SqlRootPositionInsertCommand.JoinBatchHistoryAsync(journal.Task,display.Task);
        if(sqlFirst) journal.SetResult(501); else display.SetResult(501);
        Assert.False(join.IsCompleted);
        if(sqlFirst) display.SetResult(501); else journal.SetResult(501);
        Assert.Equal(501L,await join);
        await Assert.ThrowsAsync<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.JoinBatchHistoryAsync(
            Task.FromResult(45L),display.Task));
        await Assert.ThrowsAsync<IOException>(()=>SqlRootPositionInsertCommand.JoinBatchHistoryAsync(
            Task.FromException<long>(new IOException("journal unavailable")),display.Task));
    }

    [Fact]
    public void EarlyBatchProofReadsOnlyExactOwnedReceiptAndStillRefusesMismatchingProjection()
    {
        var c=Create(); var doc=Document(true); var basis=Basis(true);
        var ack=Confirm(c,c.EncodeClipboardBatchIdentity(c.Intent,Ids,Catalog));
        var detached=Assert.IsType<SqlRootPositionInsertCommand.BatchHistoryDisplay>(
            c.DisplayPlainBatchHistory(doc,basis,Session,ack,null));
        Assert.Equal(Ids,detached.Ids);
        Assert.Null(c.DisplayPlainBatchHistory(doc,basis,Guid.NewGuid(),ack,null));
        Assert.Null(c.DisplayPlainBatchHistory(doc,basis,Session,new(SqlWriteExecutionState.Unconfirmed),null));
        var changed=doc.Rows.Select(r=>r.Id==45 ? r with {Note="Чужая правка"} : r).ToArray();
        Assert.Null(c.DisplayPlainBatchHistory(doc with {Rows=changed,PositionsInOrder=changed.Where(r=>!r.IsSystem).ToArray()},
            basis,Session,ack,null));
        var undo=c.CreateUndo(Session,ack,Guid.NewGuid(),501);
        var removed=Confirm(undo,undo.EncodeClipboardBatchIdentity(undo.Intent,Ids,Catalog));
        Assert.Null(undo.DisplayPlainBatchHistory(doc,basis,Session,removed,null));
        Assert.NotNull(undo.DisplayPlainBatchHistory(Document(false),Basis(false),Session,removed,null));
    }

    [Fact]
    public void MissingOrForeignReceiptDriftedCellOrSecondOrdinalCannotPaintPartialDeletion()
    {
        var d=Document(true); var c=Create(); var receipt=Confirm(c,c.EncodeClipboardBatchIdentity(c.Intent,Ids,Catalog));
        Assert.Null(c.DisplayPlainBatchHistory(d,Basis(true),Session,Confirm(c,null),501));
        Assert.Null(c.DisplayPlainBatchHistory(d,Basis(true),Guid.NewGuid(),receipt,501));
        Assert.Null(c.DisplayPlainBatchHistory(d,Basis(true),Session,new(SqlWriteExecutionState.Unconfirmed),501));
        Assert.Null(c.DisplayPlainBatchHistory(d,Basis(true),Session,receipt,45));
        Assert.Null(c.DisplayPlainBatchHistory(d,Basis(true) with {ParentSystemId=20},Session,receipt,501));
        var changed=d.Rows.Select(r=>r.Id==45?r with {Price=200m}:r).ToArray();
        Assert.Null(c.DisplayPlainBatchHistory(d with {Rows=changed,PositionsInOrder=changed.Where(r=>!r.IsSystem).ToArray()},Basis(true),Session,receipt,501));
        Assert.Null(c.DisplayPlainBatchHistory(d,Basis(true),Session,Confirm(c,c.EncodeClipboardBatchIdentity(c.Intent,[501,102],Catalog)),501));
        var native=d.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        native[45]=(7,null,63,null,false);
        Assert.Null(c.DisplayPlainBatchHistory(d with {NativePositionOrders=native},Basis(true),Session,receipt,501));
    }

    [Fact]
    public void RemovalReceiptPayloadIsCheckedByTheExistingJournalReadBeforeRedo()
    {
        var route = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.cs");
        Assert.Contains("ReadRemovedId(conn,tx,ct,receipt.GeneratedIdentity)",route);
        Assert.Contains("ReadBatchRemoved(conn,tx,new(Intent),token,emitted).Ids[0]",route);
        Assert.Contains("if(id!=removal.PositionId)",route);
        var batch = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Batch.cs");
        Assert.Contains("ReadClipboardBatchIdentity(conn,tx,source,emitted,ct)",batch);
        Assert.Contains("emitted is not null && !payload.AsSpan().SequenceEqual(emitted)",batch);
    }

    [Fact]
    public void FinancialPreviewRequiresPlainCompleteMoneyAndRejectsFamiliesOrFormulaInputs()
    {
        var d=Document(false);
        Assert.True(SqlRootPositionInsertCommand.BatchMoneyBasis(d));
        Assert.False(SqlRootPositionInsertCommand.BatchMoneyBasis(d with {MoneyFromStages=true}));
        Assert.False(SqlRootPositionInsertCommand.BatchMoneyBasis(d with {NativePositionOrders=null}));
        Assert.False(SqlRootPositionInsertCommand.PlainDisplayRows([Inputs[0],Inputs[1] with {Formulas="qty=1"}]));
        Assert.False(SqlRootPositionInsertCommand.PlainDisplayRows([Inputs[0],Inputs[1] with {Children=[new("Часть","шт",1,"")]}]));
        Assert.True(SqlRootPositionInsertCommand.PlainDisplayRows(Inputs));
    }
}
