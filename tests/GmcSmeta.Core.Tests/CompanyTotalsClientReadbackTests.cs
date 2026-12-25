using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CompanyTotalsClientReadbackTests
{
    [Theory]
    [InlineData("sum",SqlTotalsArticle.PnrAmount,true)]
    [InlineData("sum",SqlTotalsArticle.TransportAmount,false)]
    [InlineData("percent",SqlTotalsArticle.PnrAmount,false)]
    [InlineData("percent",SqlTotalsArticle.TransportAmount,true)]
    [InlineData("pos",SqlTotalsArticle.PnrAmount,true)]
    [InlineData("pos",SqlTotalsArticle.TransportAmount,false)]
    [InlineData("systems",SqlTotalsArticle.PnrAmount,false)]
    [InlineData("systems",SqlTotalsArticle.TransportAmount,true)]
    public void CompanyClientArticleAndOwnUndoRedoUseOnlyOneNativeHeaderAndExactJournal(string mode,SqlTotalsArticle field,bool vatTop)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,mode,1);
        var example=f.Write(field,37m);
        var nonce=example.Command.FixtureNonce!;
        var epoch=f.End.ProtocolEpoch;var originalFloor=example.Published;
        var identity=new SqlSectionIdentity(10,20,epoch,"kp","kp",811,null,null,"",null,"КП-10",null,false,true);
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values,SqlSectionIdentity? owner=null,bool acts=false,bool stage=false,bool locked=false,bool stageTarget=false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single()
                .Invoke([10L,20L,epoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(locked),SqlWriteValue.From(mode),true,null,
                    owner ?? identity,acts,stage,false,stageTarget]);
        var native=Capture(f.Before);var before=example.Document!;
        decimal V(SqlTotalsArticle a)=>Money.FromDouble((double)f.Before[(int)a].Value!);
        var terms=new TotalsContract(10,"kp",before.Form,before.VatRate,mode,V(SqlTotalsArticle.SmrAmount),V(SqlTotalsArticle.SmrPercent),
            before.Transport,before.Pnr,before.DiscountPercent);
        var a=new EstimateRow(RowKind.Position,1,1,42,false,"1","Клапан","шт",3m,25.225m,Money.Amount(3m,25.225m),null,false,"")
            {SystemId=5,WorkPrice=1.53m};
        var b=a with {Id=43,SortKey=2,Qty=2.5m,Price=15.125m,Amount=Money.Amount(2.5m,15.125m),WorkPrice=2.337m};
        var section=new EstimateRow(RowKind.System,0,0,5,false,"","П1","",0m,0m,before.Materials,null,false,""){SystemId=5};
        var parent=new EstimateDocument(10,"КП","КП","","Организация",before.Form,before.VatRate,vatTop,false,"",1,2,[section,a,b],[a,b],before)
            {SmrMode=mode,RoundRows=vatTop,SmrPercent=V(SqlTotalsArticle.SmrPercent),Statistics=EstimateReader.Statistics(before)};
        var raw=parent.PositionsInOrder.Select(r=>new Totals.ClientRow(r.Id,r.SystemId,r.Qty,r.Price,r.WorkPrice??0m)
            {Native=Totals.NativeClientValues.Read((double)r.Qty,(double)r.Price,(double)r.WorkPrice!.Value)});
        var client=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,vatTop,vatTop,23.385m,2,raw,before));
        var extras=new List<(string,decimal,decimal,string)>{("Куплено вне КП",12.005m,0m,"mat"),("Прочие работы",4.337m,0m,"works")};
        var notes=new List<string>();CostArticleProjection.Append(extras,notes,V(SqlTotalsArticle.PnrCost),before.Pnr,V(SqlTotalsArticle.TransportCost),
            before.Transport,V(SqlTotalsArticle.ConsumablesCost),V(SqlTotalsArticle.OtherCost),V(SqlTotalsArticle.ReserveCost));
        var summary=new CostSummaryData([(5L,"П1",false)],parent.PositionsInOrder.Select(r=>new CostSummaryRow(r.Id,r.SystemId,r.Name,r.Unit,r.Qty,"",0m,
            r.Amount,0m,0m,true,false,true,true,null,r.Price,null,null,false,null,false,false){ProcurementIdentityKnown=true}).ToArray(),extras,notes,before.Smr)
            {DocumentTotals=before,RoundClientRows=vatTop};
        var amounts=CostSummaryAmounts.PrepareSnapshot(summary with {Rows=SqlServerCostSummary.OwnFinancialRows(summary.Rows,default)});
        var opening=new SqlServerCostTotals.SummaryOpening(nonce,summary,new TagRules(),null);
        var published=new SqlServerCostTotals.OwnedTotals(f.Grid,native,originalFloor,example.Kinds,false){Document=before,Opening=opening};
        Assert.Null(SqlFinancialArticleSnapshot.FromOpening(published,amounts,client,nonce,default)); // no mixed/writer promotion
        var header=Assert.IsType<SqlFinancialArticleSnapshot>(SqlFinancialArticleSnapshot.FromOpening(published,amounts,client,nonce,default,companyHeaderOnly:true));
        Assert.False(header.OwnsOpening(opening));
        Assert.Null(SqlFinancialArticleSnapshot.FromOpening(published with {Original=Capture(f.Before,acts:true)},amounts,client,nonce,default,companyHeaderOnly:true));
        published=published with {RetainedHeader=header};
        Assert.True(published.HasOwnHeaderBasis(nonce));Assert.Null(published.MixedFinancial);
        var command=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,native,Guid.NewGuid(),f.Session,new Dictionary<SqlTotalsArticle,decimal?>
            {[field]=vatTop?null:31.1250067m});
        Assert.True(command.CanQueueArticle(SqlTotalsArticlePolicy.Column(field)));
        Assert.False(command.IsIndependentArticle(SqlTotalsArticlePolicy.Column(field)));
        Assert.True(command.CanReadOwnArticle(SqlTotalsArticlePolicy.Column(field)));
        var values=f.Before.ToArray();
        for(int i=0;i<3;i++)
        {
            var change=Assert.Single(command.Intent.Changes);
            Assert.Equal(values[(int)field],change.Expected);
            var own=new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]);
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
            var ack=ContractCellSaveQueue.Receipt.Success("own") with {ScopedIntent=command.Intent,ScopedResult=result};
            var evidence=Assert.IsType<SqlServerCostTotals.OwnExpense>(SqlServerCostTotals.OwnExpense.AppendDirectFifo(published,null,0,f.Session,command,ack,own));
            var otherField=field==SqlTotalsArticle.PnrAmount?SqlTotalsArticle.TransportAmount:SqlTotalsArticle.PnrAmount;
            var other=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,published.Original!,Guid.NewGuid(),f.Session,new Dictionary<SqlTotalsArticle,decimal?>{[otherField]=41m});
            var otherChange=Assert.Single(other.Intent.Changes);
            var otherResult=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(other.Intent,[new(otherChange.Target,otherChange.Expected,otherChange.Desired)]));
            Assert.Null(evidence.PairWith(evidence with {Command=other,Result=otherResult})); // separate multi-receipt criterion
            var next=new SqlWriteFeedCursor(epoch,published.Cursor.Version+1,published.Cursor.TrackingStartVersion,published.Cursor.JournalTableObjectId);
            var evt=new SqlWriteNotification(own.OperationId,f.Session,epoch,own.RequestFingerprint,next.Version,[change.Target]);
            var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(next,evidence.Kinds,false,false){Window=new(next,[evt])};
            var basis=new SqlServerCostTotals.ParentBasis(parent,published.Cursor,nonce,[(command,own)]);
            var after=values.ToArray();after[(int)field]=change.Desired;
            int reads=0;
            SqlTotalsArticleOriginal Fresh(){reads++;return Capture(after);}
            Assert.Null((evidence with {DerivedBasis=null}).ProjectPublication(checkpoint,Fresh,basis));
            Assert.Null(evidence.ProjectPublication(checkpoint with {HistoryLost=true},Fresh,basis));
            Assert.Null(evidence.ProjectPublication(checkpoint with {Window=new(next,[evt],silentJournalEntries:true)},Fresh,basis));
            Assert.Null(evidence.ProjectPublication(checkpoint with {Window=new(next,[new SqlWriteNotification(Guid.NewGuid(),f.Session,epoch,own.RequestFingerprint,next.Version,[change.Target])])},Fresh,basis));
            Assert.Null(evidence.ProjectPublication(checkpoint,Fresh,basis with {Floor=next}));
            Assert.Null(evidence.ProjectPublication(checkpoint,Fresh,basis with {Document=parent with {MoneyFromStages=true}}));
            Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(published,null,0,f.Session,command,
                ack with {ScopedResult=new(SqlWriteExecutionState.ConfirmedApplied,own,alreadyRecorded:true)},own));
            Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(published,null,0,f.Session,command,
                ContractCellSaveQueue.Receipt.Reject("unknown",unknownCommit:true) with {ScopedIntent=command.Intent},own));
            Assert.Equal(0,reads);
            Assert.Null(evidence.ProjectPublication(checkpoint,()=>Capture(after,acts:true),basis));
            Assert.Null(evidence.ProjectPublication(checkpoint,()=>Capture(after,stage:true),basis));
            Assert.Null(evidence.ProjectPublication(checkpoint,()=>Capture(after,stageTarget:true),basis));
            Assert.Null(evidence.ProjectPublication(checkpoint,()=>Capture(after,locked:true),basis));
            Assert.Null(evidence.ProjectPublication(checkpoint,()=>Capture(after,identity with {CompanyId=812}),basis));
            var drift=after.ToArray();drift[(int)SqlTotalsArticle.SmrPercent]=SqlWriteValue.From(Math.BitIncrement((double)drift[(int)SqlTotalsArticle.SmrPercent].Value!));
            Assert.Null(evidence.ProjectPublication(checkpoint,()=>Capture(drift),basis));
            var projected=Assert.IsType<SqlServerCostTotals.OwnedTotals>(evidence.ProjectPublication(checkpoint,Fresh,basis));
            Assert.Equal(1,reads);Assert.Equal(f.Full(after).Document,projected.Document);Assert.True(f.Full(after).Grid.SameTotals(projected.Totals));
            Assert.Same(parent.Rows,projected.Parent!.Rows);Assert.Same(parent.PositionsInOrder,projected.Parent.PositionsInOrder);
            Assert.True(projected.HasOwnHeaderBasis(nonce));Assert.Null(projected.MixedFinancial);Assert.Null(projected.Opening);
            Assert.Same(projected.Document,projected.Parent.Totals);Assert.Equal(before.Smr,projected.Document!.Smr);
            command=command.CreateInverse(f.Session,result,Guid.NewGuid());
            Assert.Throws<InvalidOperationException>(()=>SqlWriteUndoStep.FromConfirmed(Guid.NewGuid(),evidence.Command.Intent,result));
            published=projected;parent=projected.Parent;values=after;
        }
        // Forward, undo, redo completed; each has its own receipt and restores the exact field only.
        Assert.Equal(vatTop?SqlTotalsArticlePolicy.Prepare(field,null):SqlTotalsArticlePolicy.Prepare(field,31.1250067m),values[(int)field]);
    }
}
