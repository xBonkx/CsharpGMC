using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Reflection;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsDerivedHeaderReadbackTests
{
    [Theory]
    [InlineData("pos",SqlTotalsArticle.PnrAmount,true)]
    [InlineData("pos",SqlTotalsArticle.TransportAmount,false)]
    [InlineData("pos",SqlTotalsArticle.PnrCost,false)]
    [InlineData("systems",SqlTotalsArticle.PnrAmount,false)]
    [InlineData("systems",SqlTotalsArticle.TransportAmount,true)]
    [InlineData("systems",SqlTotalsArticle.OtherCost,true)]
    public void OneOwnDirectArticleAndItsInverseKeepTheExactDerivedSmrWithoutReadingPositions(string mode,SqlTotalsArticle kind,bool roundRows)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(roundRows,mode,1);
        var first=f.Write(kind,27.12m);
        var before=first.Document!;
        var a=new EstimateRow(RowKind.Position,1,1,42,false,"1","Клапан","шт",3m,25.225m,Money.Amount(3m,25.225m),null,false,"")
            {SystemId=5,WorkPrice=1.53m};
        var b=a with {Id=43,SortKey=2,Qty=2.5m,Price=15.125m,Amount=Money.Amount(2.5m,15.125m),WorkPrice=2.337m};
        var section=new EstimateRow(RowKind.System,0,0,5,false,"","П1","",0m,0m,before.Materials,null,false,"") {SystemId=5};
        var parent=new EstimateDocument(10,"КП","КП","","",before.Form,before.VatRate,roundRows,false,"",1,2,[section,a,b],[a,b],before)
            {SmrMode=mode,RoundRows=roundRows,SmrPercent=Money.FromDouble((double)f.Before[(int)SqlTotalsArticle.SmrPercent].Value!),
                Statistics=EstimateReader.Statistics(before)};
        decimal V(SqlTotalsArticle article)=>Money.FromDouble((double)f.Before[(int)article].Value!);
        var terms=new TotalsContract(10,"kp",before.Form,before.VatRate,mode,V(SqlTotalsArticle.SmrAmount),parent.SmrPercent,
            before.Transport,before.Pnr,before.DiscountPercent);
        var raw=parent.PositionsInOrder.Select(r=>new Totals.ClientRow(r.Id,r.SystemId,r.Qty,r.Price,r.WorkPrice ?? 0m)
            {Native=Totals.NativeClientValues.Read((double)r.Qty,(double)r.Price,(double)r.WorkPrice!.Value)});
        var basis=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,roundRows,roundRows,23.385m,2,raw,before));
        var extras=new List<(string,decimal,decimal,string)> { ("Куплено вне КП",12.005m,0m,"mat"),("Прочие работы",4.337m,0m,"works") };
        var notes=new List<string>();
        CostArticleProjection.Append(extras,notes,V(SqlTotalsArticle.PnrCost),before.Pnr,V(SqlTotalsArticle.TransportCost),before.Transport,
            V(SqlTotalsArticle.ConsumablesCost),V(SqlTotalsArticle.OtherCost),V(SqlTotalsArticle.ReserveCost));
        var summary=new CostSummaryData([(5L,"П1",false)],parent.PositionsInOrder.Select(r=>
            new CostSummaryRow(r.Id,r.SystemId,r.Name,r.Unit,r.Qty,"",0m,r.Amount,0m,0m,true,false,true,true,
                null,r.Price,null,null,false,null,false,false){ProcurementIdentityKnown=true}).ToArray(),extras,notes,before.Smr)
            {DocumentTotals=before,RoundClientRows=roundRows};
        var amounts=CostSummaryAmounts.PrepareSnapshot(summary);
        var view=SqlNoteFeedView.ForFinancialRows(10,summary.Rows.Select(r=>r.Id),new Dictionary<long,long>(),true);
        var source=(SqlFinancialArticleSnapshot)typeof(SqlFinancialArticleSnapshot).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single()
            .Invoke([first.Before,view,first.Published,amounts,first.Data,basis,first.Command.FixtureNonce,null]);
        var evidence=first with { DerivedBasis=source };
        var parentBasis=new SqlServerCostTotals.ParentBasis(parent,first.Published,first.Command.FixtureNonce!,[(first.Command,first.Result.Receipt!)]);
        var checkpoint=f.Window(f.Event(first,f.End.Version));
        var values=f.Before.ToArray(); values[(int)kind]=first.Command.Intent.Changes[0].Desired;
        var reads=0;
        SqlTotalsArticleOriginal Fresh() { reads++; return f.Capture(values); }
        Assert.Null(first.ProjectPublication(checkpoint,Fresh,parentBasis)); // no exact native client basis
        Assert.Null(evidence.ProjectPublication(checkpoint with {HistoryLost=true},Fresh,parentBasis));
        Assert.Null(evidence.ProjectPublication(checkpoint,Fresh,parentBasis with {Document=parent with {Statistics=new(1m,1m,0m)}}));
        Assert.Equal(0,reads);
        var drift=values.ToArray(); drift[(int)SqlTotalsArticle.SmrAmount]=SqlWriteValue.From(Math.BitIncrement((double)drift[(int)SqlTotalsArticle.SmrAmount].Value!));
        Assert.Null(evidence.ProjectPublication(checkpoint,()=>f.Capture(drift),parentBasis));
        var projected=Assert.IsType<SqlServerCostTotals.OwnedTotals>(evidence.ProjectPublication(checkpoint,Fresh,parentBasis));
        Assert.Equal(1,reads); Assert.Equal(f.Full(values).Document,projected.Document);
        Assert.True(f.Full(values).Grid.SameTotals(projected.Totals));
        Assert.Equal(before.Smr,projected.Document!.Smr); Assert.Same(parent.Rows,projected.Parent!.Rows);
        Assert.Same(parent.PositionsInOrder,projected.Parent.PositionsInOrder);
        Assert.True(projected.HasDerivedHeaderBasis(first.Command.FixtureNonce));
        Assert.Null(projected.MixedFinancial); Assert.Null(projected.Opening); // no new mixed-writer admission

        var inverse=first.Command.CreateInverse(f.Session,first.Result,Guid.NewGuid());
        var ch=Assert.Single(inverse.Intent.Changes);
        var own=new SqlWriteReceipt(inverse.Intent,[new(ch.Target,ch.Expected,ch.Desired)]);
        var undo=new SqlServerCostTotals.OwnExpense(projected.Totals,projected.Original!,projected.Cursor,projected.EnabledKinds,inverse,
            new(SqlWriteExecutionState.ConfirmedApplied,own),f.Session) {Document=projected.Document,DerivedBasis=projected.HeaderBasis};
        var undoBasis=new SqlServerCostTotals.ParentBasis(projected.Parent,projected.Cursor,inverse.FixtureNonce!,[(inverse,own)]);
        var next=new SqlWriteFeedCursor(projected.Cursor.ProtocolEpoch,projected.Cursor.Version+1,projected.Cursor.TrackingStartVersion,projected.Cursor.JournalTableObjectId);
        var undoCheckpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(next,undo.Kinds,false,false){Window=new(next,[f.Event(undo,next.Version)])};
        var restored=Assert.IsType<SqlServerCostTotals.OwnedTotals>(undo.ProjectPublication(undoCheckpoint,()=>f.Capture(f.Before),undoBasis));
        Assert.Equal(before,restored.Document); Assert.True(first.Data.SameTotals(restored.Totals));
        Assert.Same(parent.Rows,restored.Parent!.Rows); Assert.True(restored.HasDerivedHeaderBasis(inverse.FixtureNonce));
    }
}
