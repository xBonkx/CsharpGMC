using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command = GmcSmeta.Core.Db.SqlRootPositionInsertCommand;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class FirstCatalogSectionMoneyTests
{
    private static readonly Guid Session=Guid.NewGuid();
    private const string Nonce="11111111111111111111111111111111";
    private static readonly SqlSectionIdentity Owner=new(42,8,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
    private static readonly SqlWriteValue Zero=SqlWriteValue.From(0d);
    private static readonly Command.Original Original=new(Owner,0,"","КП",Zero,SqlWriteValue.From(7d),SqlWriteValue.From(13d),RequiresProtectedIdentity:true);
    private static readonly SqlCatalogCopiedRow[] Offers=[
        new(new(Owner,81,"a","Кабель","м",37,SqlWriteValue.From(Math.BitIncrement(8.76543219d)),SqlWriteValue.From(null)),2.25m),
        new(new(Owner,82,"b","Хомут","шт",38,SqlWriteValue.From(4.56789d),Zero),3m)];
    // The section ID may equal an independent table's position ID. Position IDs are not necessarily ascending.
    private static readonly int[] Real=[97,18];

    private static EstimateRow Header(int id) => new EstimateRow(RowKind.System,0,0,id<0?id:0,false,"",SqlServerDatabase.FirstSectionName,"",0,0,0,null,false,"")
        {SystemId=id};
    private static EstimateRow Position(SqlCatalogCopiedRow c,int id,int sid,int sort)
    {
        var qty=Money.FromDouble((double)c.Quantity);
        var price=Money.FromDouble(SqlCatalogCopiedRow.PriceOf(c));
        return new EstimateRow(RowKind.Position,1,sort,id,false,"",c.Name,c.Unit,qty,price,Money.Amount(qty,price),
            SqlCatalogCopiedRow.PurchaseOf(c) is double p ? Money.FromDouble(p) : null,false,""){ SystemId=sid };
    }
    private static EstimateDocument Document(int count)
    {
        EstimateRow[] rows=count==0?[]:[Header(97),..Offers.Take(count).Select((p,i)=>Position(p,Real[i],97,i+1))];
        var doc=new EstimateDocument(42,"КП","","","","",20,true,false,"",count==0?0:1,count,rows,rows.Skip(1).ToArray(),
            new(42,"kp","",20,0,0,0,0,0,count,7,13,5)){RoundRows=true,SmrMode="pos",
            NativeSectionOrders=count==0?new Dictionary<int,int?>():new Dictionary<int,int?>{[97]=0},
            NativeSectionSources=count==0?new Dictionary<int,long?>():new Dictionary<int,long?>{[97]=null},
            NativePositionOrders=Real.Take(count).Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>(97,(int?)null,(int?)x.i,(long?)null,(bool?)false))};
        return EstimateDeletePreview.Calculate(doc,rows,true);
    }
    private static Command.Original CreatedBasis(int count) => Original with {SystemId=97,Name=SqlServerDatabase.FirstSectionName,
        Members=Real.Take(count).Select((id,i)=>new Entry(id,null,i,null,false)).OrderBy(e=>e.Id).ToArray()};
    private static Command Create(int count) => Command.CreateOwnedCatalogFirstSection(Nonce,Original,
        Offers.Take(count).Select(p=>(p.Source,p.Quantity)).ToArray(),Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(Command c,byte[]? payload=null) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) {GeneratedIdentity=payload});

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ConfirmedFirstSectionAndExactOwnUndoRedoUseTheSameNonzeroEmptyBaseline(int count)
    {
        var before=Document(0); var after=Document(count); var bids=Offers.Take(count).ToArray();
        var rows=bids.Select((p,i)=>Position(p,-2-i,-1,i+1)).ToArray();
        var money=Assert.IsType<EstimateDocument>(Command.PreviewFirstCatalogMoney(before,Header(-1),bids,rows));
        Assert.Equal(after.Totals,money.Totals); Assert.Equal(after.Statistics,money.Statistics);
        Assert.Equal(after.Rows[0].Amount,money.Rows[0].Amount);
        Assert.Empty(before.Rows); Assert.True(before.Totals.Total>0);
        Assert.All(money.Rows,r=>Assert.True(r.Id<0 && r.SystemId<0));

        var cmd=Create(count); var ids=new Command.FirstSectionIds(97,Real.Take(count).Select(i=>(long)i).ToArray());
        var ack=Confirm(cmd,SqlWriteGeneratedIds.Encode(cmd.Intent,Nonce,[97,..ids.PositionIds],independentParent:true));
        var undone=Assert.IsType<EstimateDocument>(cmd.PreviewFirstSectionHistory(after,CreatedBasis(count),Session,ack,ids,false)?.Removed);
        Assert.Empty(undone.Rows); Assert.Equal(0,undone.Systems); Assert.Equal(before.Totals,undone.Totals);
        var undo=cmd.CreateUndo(Session,ack,Guid.NewGuid(),ids); var removed=Confirm(undo);
        Assert.Null(undo.PreviewFirstSectionHistory(before,Original,Session,removed,ids,false)); // no current donor proof
        var redo=Assert.IsType<CopiedRow[]>(undo.PreviewFirstSectionHistory(before,Original,Session,removed,ids,true)?.Redo);
        Assert.Equal(bids.Select(SqlCatalogCopiedRow.PriceOf),redo.Select(SqlCatalogCopiedRow.PriceOf));
        Assert.Equal(bids.Select(SqlCatalogCopiedRow.PurchaseOf),redo.Select(SqlCatalogCopiedRow.PurchaseOf));
    }

    [Fact]
    public void RefusesWrongNativeOrReceiptOrdinalsForeignSessionDriftedCellAndPartialState()
    {
        var cmd=Create(2); var d=Document(2); var shown=CreatedBasis(2);
        var ids=new Command.FirstSectionIds(97,[97,18]);
        var ack=Confirm(cmd,SqlWriteGeneratedIds.Encode(cmd.Intent,Nonce,[97,97,18],independentParent:true));
        Assert.Null(cmd.PreviewFirstSectionHistory(d,shown,Session,ack,new(97,[18,97]),false));
        Assert.Null(cmd.PreviewFirstSectionHistory(d,shown,Guid.NewGuid(),ack,ids,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(d,shown,Session,new(SqlWriteExecutionState.Unconfirmed),ids,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(d,shown,Session,Confirm(cmd),ids,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(d with {NativePositionOrders=null},shown,Session,ack,ids,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(d with {Locked=true},shown,Session,ack,ids,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(d,shown with {ParentSystemId=3},Session,ack,ids,false));
        var changed=d.Rows.Select(r=>r.Id==18?r with {PurchasePrice=null}:r).ToArray();
        Assert.Null(cmd.PreviewFirstSectionHistory(d with {Rows=changed,PositionsInOrder=changed.Skip(1).ToArray()},shown,Session,ack,ids,false));
        var orders=d.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        orders[18]=(97,null,7,null,false);
        Assert.Null(cmd.PreviewFirstSectionHistory(d with {NativePositionOrders=orders},shown,Session,ack,ids,false));
        var undo=cmd.CreateUndo(Session,ack,Guid.NewGuid(),ids);
        Assert.Null(undo.PreviewFirstSectionHistory(Document(0),Original,Session,Confirm(undo),new(97,[18,97]),true));
        Assert.Null(undo.PreviewFirstSectionHistory(d,Original,Session,Confirm(undo),ids,true));
    }

    [Fact]
    public void DetachedFirstSectionGraphsCannotPublishOnOnlyMatchingFirstIdOrObsoleteOffer()
    {
        var cmd=Create(2);
        var receipt=Confirm(cmd,SqlWriteGeneratedIds.Encode(cmd.Intent,Nonce,[97,97,18],independentParent:true));
        var ids=new Command.FirstSectionIds(97,[97,18]);
        var hide=Assert.IsType<Command.FirstSectionDisplay>(cmd.PrepareFirstSectionHistory(Document(2),CreatedBasis(2),Session,receipt));
        var undo=cmd.CreateUndo(Session,receipt,Guid.NewGuid(),ids);
        var show=Assert.IsType<Command.FirstSectionDisplay>(undo.PrepareFirstSectionHistory(Document(0),Original,Session,Confirm(undo)));
        foreach (var draft in new[]{hide,show})
        {
            Assert.False(draft.MatchesJournal(new(45,[97,18]),true));
            Assert.False(draft.MatchesJournal(new(97,[97,19]),true));
            Assert.False(draft.MatchesJournal(new(97,[97]),true));
            Assert.False(draft.MatchesJournal(new(97,[18,97]),true));
        }
        Assert.True(hide.MatchesJournal(ids,false));
        Assert.False(show.MatchesJournal(ids,false));
        Assert.True(show.MatchesJournal(ids,true));
    }

    [Fact]
    public void IncompleteOrStageBasisAndForeignOrInvalidDraftsNeverAcquireAFirstSectionAmount()
    {
        var before=Document(0); var h=Header(-1); var draft=Position(Offers[0],-2,-1,1);
        Assert.Null(Command.PreviewFirstCatalogMoney(before with {MoneyFromStages=true},h,[Offers[0]],[draft]));
        Assert.Null(Command.PreviewFirstCatalogMoney(before with {NativeSectionOrders=null},h,[Offers[0]],[draft]));
        Assert.Null(Command.PreviewFirstCatalogMoney(before with {Totals=before.Totals with {Total=0}},h,[Offers[0]],[draft]));
        Assert.Null(Command.PreviewFirstCatalogMoney(before,h,[Offers[0]],[draft with {SystemId=-3}]));
        Assert.Null(Command.PreviewFirstCatalogMoney(before,h,[Offers[0]],[draft with {Id=10}]));
        Assert.Null(Command.PreviewFirstCatalogMoney(before,h,[Offers[0]],[draft with {Id=-1}]));
        Assert.Null(Command.PreviewFirstCatalogMoney(before,h,[Offers[0]],[draft with {Price=0}]));
    }

    [Fact]
    public void PickerAndOwnHistoryPublishThroughTheOriginalFifoAndUndoReceipt()
    {
        var picker=AppResourceSource.ReadSource("EstimateView.ScopedCatalogFirstSection.cs");
        Assert.Contains("systemId: null, projectBatchMoney: true",picker);
        var accepted=picker.IndexOf("MessageBox.Show(shell",StringComparison.Ordinal);
        Assert.True(accepted>=0 && picker.IndexOf("displayAccepted: display.Begin, cellOutcome: display.Settle",StringComparison.Ordinal)>accepted);
        var history=AppResourceSource.ReadSource("EstimateView.ScopedRootInsert.cs");
        Assert.Contains("root.ResolveFirstSectionHistoryAsync(",history);
        var started=history.IndexOf("var reading=root.ResolveFirstSectionHistoryAsync(",StringComparison.Ordinal);
        var prepare=history.IndexOf("root.PrepareFirstSectionHistory(snapshot,firstBasis,owner,previous.Result)",StringComparison.Ordinal);
        var join=history.IndexOf("await Task.WhenAll(reading,preparing)",StringComparison.Ordinal);
        var validated=history.IndexOf("draft.MatchesJournal(firstIds,actual.RedoOffersCurrent)",StringComparison.Ordinal);
        var publish=history.IndexOf("displayAccepted: BeginDeleteDisplay",StringComparison.Ordinal);
        Assert.True(started>=0 && prepare>started && join>prepare && validated>join && publish>validated);
        Assert.Contains("PublishPreparedDeletePreview(batchDelete,batchMoneyPending)",history);
        Assert.Contains("RestoreRejectedDelete(snapshot, restore)",history);
    }
}

internal static class FirstSectionProjectionTest
{
    // Exercise the same detached preparation + SQL-result authorization as the dispatcher.
    internal static Command.FirstSectionDisplay? PreviewFirstSectionHistory(this Command command,EstimateDocument document,
        Command.Original shown,Guid session,SqlWriteExecutionResult result,Command.FirstSectionIds journal,bool offersCurrent)
    {
        var draft=command.PrepareFirstSectionHistory(document,shown,session,result);
        return draft is not null && draft.MatchesJournal(journal,offersCurrent) ? draft : null;
    }
}
