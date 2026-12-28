using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CompanyTotalsClientReadbackTests
{
    private delegate SqlTotalsArticleOriginal NativeCapture(SqlWriteValue[] values,SqlSectionIdentity? owner=null,bool acts=false,bool stage=false,bool locked=false,bool stageTarget=false);
    private static (OwnTotalsBothClientReadbackTests.Publication Full,string Nonce,SqlSectionIdentity Identity,NativeCapture Capture,
        EstimateDocument Parent,SqlServerCostTotals.OwnedTotals Published,CostSummaryAmounts.Snapshot Amounts,Totals.ClientBasis Client)
        Fixture(string mode,bool vatTop,bool company,bool planned=false)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,mode,1);
        var example=f.Write(SqlTotalsArticle.PnrAmount,37m);
        var nonce=example.Command.FixtureNonce!;
        var epoch=f.End.ProtocolEpoch;var originalFloor=example.Published;
        var identity=new SqlSectionIdentity(10,20,epoch,"kp","kp",811,null,null,"",null,"КП-10",null,false,true);
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values,SqlSectionIdentity? owner=null,bool acts=false,bool stage=false,bool locked=false,bool stageTarget=false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single()
                .Invoke([10L,20L,epoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(locked),SqlWriteValue.From(mode),true,null,
                    company ? owner ?? identity : null,acts,stage,false,stageTarget]);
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
        var summary=new CostSummaryData([(5L,"П1",false)],parent.PositionsInOrder.Select(r=>new CostSummaryRow(r.Id,r.SystemId,r.Name,r.Unit,r.Qty,"",planned?r.Qty*5m:0m,
            r.Amount,0m,0m,!planned,false,true,true,planned?5m:null,r.Price,null,null,false,planned?5m:null,false,false)
            {ProcurementIdentityKnown=true,NativeProcurementId=planned?r.Id+500L:null}).ToArray(),extras,notes,before.Smr)
            {DocumentTotals=before,RoundClientRows=vatTop};
        var amounts=CostSummaryAmounts.PrepareSnapshot(summary with {Rows=SqlServerCostSummary.OwnFinancialRows(summary.Rows,default)});
        var opening=new SqlServerCostTotals.SummaryOpening(nonce,summary,new TagRules(),null);
        var grid=planned?SqlServerCostTotals.ApplyFinancialAmounts(f.Grid,amounts.Amounts,before,amounts.NoCost):f.Grid;
        var published=new SqlServerCostTotals.OwnedTotals(grid,native,originalFloor,example.Kinds,false){Document=before,Opening=opening};
        if(company)Assert.Null(SqlFinancialArticleSnapshot.FromOpening(published,amounts,client,nonce,default)); // no mixed/writer promotion
        var header=Assert.IsType<SqlFinancialArticleSnapshot>(SqlFinancialArticleSnapshot.FromOpening(published,amounts,client,nonce,default,headerOnly:true));
        Assert.False(header.OwnsOpening(opening));
        if(company)Assert.Null(SqlFinancialArticleSnapshot.FromOpening(published with {Original=Capture(f.Before,acts:true)},amounts,client,nonce,default,headerOnly:true));
        published=published with {RetainedHeader=header};
        Assert.True(published.HasOwnHeaderBasis(nonce));Assert.Null(published.MixedFinancial);
        return (f,nonce,identity,Capture,parent,published,amounts,client);
    }

    [Fact]
    public void RetiredSummaryFallbackCanMatchOnlyThePositiveExactCompanyArticleShape()
    {
        var (f,_,identity,capture,_,published,_,_)=Fixture("sum",false,true);
        var original=published.Original!;
        var loan=published with {RetainedHeader=null,Opening=null};
        var document=loan.Document!;
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(loan.Cursor,loan.EnabledKinds,true,false)
            {Window=new(loan.Cursor,[])};
        SqlTotalsArticleOriginal? Match(SqlServerCostTotals.OwnedTotals candidate,
            SqlFeedSnapshot.OwnedProjectionCheckpoint current,ContractTotals terms,
            bool stage=false,long company=811,int contract=10) =>
            SqlServerCostTotals.MatchRetiredSummaryArticle(candidate,company,contract,terms,current,stage);

        Assert.Same(original,Match(loan,checkpoint,document));
        Assert.Null(Match(loan,checkpoint,document,company:812));
        Assert.Null(Match(loan,checkpoint,document,contract:11));
        Assert.Null(Match(loan,checkpoint,document,stage:true));
        Assert.Null(Match(loan,checkpoint,document with {Transport=document.Transport+1}));
        Assert.Null(Match(loan,checkpoint,document with {Form="other"}));
        Assert.Null(Match(loan with {Original=null},checkpoint,document));
        Assert.Null(Match(loan with {HistoryLost=true},checkpoint,document));
        Assert.Null(Match(loan,checkpoint with {Unchanged=false},document));
        Assert.Null(Match(loan,checkpoint with {HistoryLost=true},document));
        Assert.Null(Match(loan,checkpoint with {EnabledKinds=new HashSet<string>()},document));
        var equivalent=new SqlWriteFeedCursor(loan.Cursor.ProtocolEpoch,loan.Cursor.Version,
            loan.Cursor.TrackingStartVersion,loan.Cursor.JournalTableObjectId);
        Assert.Null(Match(loan,checkpoint with {Cursor=equivalent},document));
        Assert.Null(Match(loan with {Original=capture(f.Before,identity,acts:true)},checkpoint,document));
        Assert.Null(Match(loan with {Original=capture(f.Before,identity,stage:true)},checkpoint,document));
        Assert.Null(Match(loan with {Original=capture(f.Before,identity,locked:true)},checkpoint,document));
        Assert.Null(Match(loan with {Original=capture(f.Before,identity,stageTarget:true)},checkpoint,document));
    }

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
        var (f,nonce,identity,Capture,parent,published,amounts,client)=Fixture(mode,vatTop,true);
        var native=published.Original!;var before=published.Document!;var epoch=f.End.ProtocolEpoch;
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
            Assert.NotNull(evidence.PairWith(evidence with {Command=other,Result=otherResult})); // same complete native header
            Assert.Null((evidence with {DerivedBasis=null}).PairWith(evidence with {Command=other,Result=otherResult}));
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
    [Theory]
    [InlineData("sum",false,true)]
    [InlineData("percent",false,false)]
    [InlineData("pos",false,true)]
    [InlineData("systems",false,false)]
    [InlineData("sum",true,false)]
    [InlineData("percent",true,true)]
    [InlineData("pos",true,false)]
    [InlineData("systems",true,true)]
    public async Task RepeatedAndMixedDirectArticlesUseOneTerminalHeaderAndOrderedReceipts(string mode,bool company,bool vatTop)
    {
        var (f,nonce,identity,Capture,parent,published,amounts,client)=Fixture(mode,vatTop,company);
        var native=published.Original!;
        // Both cold Summary loan and ordinary Totals proof retain only the
        // same exact header, never a new mixed-root or writer original.
        var borrowed=new SqlServerCostTotals.OwnedSummarySource(amounts,new TagRules(),published.Cursor,published.Cursor,published.EnabledKinds){HeaderClient=(nonce,client)};
        var empty=new SqlFeedSnapshot.OwnedProjectionCheckpoint(published.Cursor,published.EnabledKinds,true,false){Window=new(published.Cursor,[])};
        var bare=published with {Opening=null,RetainedHeader=null};
        Assert.Null(SqlServerCostTotals.RetainSummaryHeader(bare,borrowed with {HeaderClient=null},empty,nonce,default).RetainedHeader);
        Assert.Null(SqlServerCostTotals.RetainSummaryHeader(bare,borrowed,empty,Guid.NewGuid().ToString("N"),default).RetainedHeader);
        Assert.Null(SqlServerCostTotals.RetainSummaryHeader(bare,borrowed,empty with {HistoryLost=true},nonce,default).RetainedHeader);
        Assert.Null(SqlServerCostTotals.RetainSummaryHeader(bare,borrowed,empty with {Window=new(published.Cursor,[],silentJournalEntries:true)},nonce,default).RetainedHeader);
        var later=new SqlWriteFeedCursor(published.Cursor.ProtocolEpoch,published.Cursor.Version+1,published.Cursor.TrackingStartVersion,published.Cursor.JournalTableObjectId);
        Assert.Null(SqlServerCostTotals.RetainSummaryHeader(bare,borrowed with {Observed=later},empty,nonce,default).RetainedHeader);
        published=SqlServerCostTotals.RetainSummaryHeader(bare,borrowed,empty,nonce,default);
        Assert.True(published.HasOwnHeaderBasis(nonce));Assert.Null(published.MixedFinancial);Assert.Null(published.Opening);
        var root=mode=="sum" && !company?SqlTotalsArticle.SmrAmount:SqlTotalsArticle.TransportAmount;
        var internalCost=company?SqlTotalsArticle.PnrAmount:SqlTotalsArticle.PnrCost;
        SqlTotalsArticle[] sequence=[root,internalCost,root,SqlTotalsArticle.PnrAmount,root,internalCost,SqlTotalsArticle.PnrAmount];
        var gate=new OrderedWriteGate();using var hold=gate.Reserve();await hold.WaitAsync();
        var commands=new List<SqlTotalsArticleCommand>();var completions=new List<Task<ContractCellSaveQueue.Receipt>>();
        var dispatched=new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,native.ProtocolEpoch,entry=>
        {
            var cmd=Assert.IsType<SqlTotalsArticleCommand>(entry.Adapter);
            if(cmd.RequiresParentSeriesProof)Assert.NotNull(cmd.DirectArticleAcknowledgement());
            dispatched.Enqueue(cmd.Intent.OperationId);
            return Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(entry.Intent,entry.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))));
        }));
        var values=f.Before.ToArray();var last=new Dictionary<SqlTotalsArticle,int>();
        for(int i=0;i<sequence.Length;i++)
        {
            var field=sequence[i]; decimal? desired=i==5 && !company?null:21m+i*3.1250067m;
            SqlTotalsArticleCommand cmd;
            if(last.TryGetValue(field,out var prior))
            {
                var predecessor=commands[prior];
                Assert.True(predecessor.CanPrecedeArticle(field,native,f.Session,publication:published));
                if(company || mode is ("pos" or "systems") && (field!=SqlTotalsArticle.PnrAmount || predecessor.RequiresParentSeriesProof))
                    Assert.False(predecessor.CanPrecedeArticle(field,native,f.Session));
                cmd=SqlTotalsArticleCommand.FollowingArticle(nonce,native,field,predecessor,completions[prior],Guid.NewGuid(),f.Session,desired,
                    mixedPrefix:true,intervening:commands.Skip(prior+1).Select((c,j)=>new SqlTotalsArticleCommand.FifoInput(c,completions[prior+1+j])).ToArray(),publication:published);
                Assert.Null(cmd.DirectArticleAcknowledgement());Assert.True(cmd.BindsRepeatToMode);
            }
            else cmd=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,native,Guid.NewGuid(),f.Session,new Dictionary<SqlTotalsArticle,decimal?>{[field]=desired});
            var delta=Assert.Single(cmd.Intent.Changes);Assert.Equal(values[(int)field],delta.Expected);values[(int)field]=delta.Desired;
            last[field]=i;commands.Add(cmd);completions.Add(queue.EnqueueScoped(SqlWriteExecutor.Prepare(cmd.Intent,cmd),gate.Reserve()));
        }
        Assert.Empty(dispatched);Assert.All(completions,t=>Assert.False(t.IsCompleted));
        hold.Dispose();var acks=await Task.WhenAll(completions).WaitAsync(TimeSpan.FromSeconds(5));Assert.All(acks,a=>Assert.True(a.Saved));
        Assert.Equal(commands.Select(c=>c.Intent.OperationId),dispatched);
        SqlServerCostTotals.OwnExpense? ledger=null;var journal=new List<SqlWriteNotification>();
        var receipts=acks.Select(a=>a.ScopedResult!.Receipt!).ToArray();
        for(int i=0;i<commands.Count;i++)
        {
            ledger=Assert.IsType<SqlServerCostTotals.OwnExpense>(SqlServerCostTotals.OwnExpense.AppendDirectFifo(published,ledger,i,f.Session,commands[i],acks[i],receipts[i]));
            journal.Add(f.Event(ledger with {Command=commands[i],Result=acks[i].ScopedResult!},published.Cursor.Version+i+1));
        }
        var end=new SqlWriteFeedCursor(native.ProtocolEpoch,published.Cursor.Version+journal.Count,published.Cursor.TrackingStartVersion,published.Cursor.JournalTableObjectId);
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(end,published.EnabledKinds,false,false){Window=new(end,journal)};
        var basis=new SqlServerCostTotals.ParentBasis(parent,published.Cursor,nonce,commands.Select((c,i)=>((ISqlWriteAdapter)c,receipts[i])).ToArray());
        int reads=0;SqlTotalsArticleOriginal Fresh(){reads++;return Capture(values);}
        Assert.Null(ledger!.ProjectPublication(checkpoint with {Window=new(end,journal.Take(journal.Count-1).ToArray())},Fresh,basis));
        Assert.Null(ledger.ProjectPublication(checkpoint with {Window=new(end,journal.AsEnumerable().Reverse().ToArray())},Fresh,basis));
        Assert.Null(ledger.ProjectPublication(checkpoint with {Window=new(end,journal,silentJournalEntries:true)},Fresh,basis));
        Assert.Null(ledger.ProjectPublication(checkpoint with {HistoryLost=true},Fresh,basis));
        Assert.Equal(0,reads);
        var terminal=Assert.IsType<SqlServerCostTotals.OwnedTotals>(ledger.ProjectPublication(checkpoint,Fresh,basis));
        Assert.Equal(1,reads);Assert.Equal(f.Full(values).Document,terminal.Document);Assert.True(f.Full(values).Grid.SameTotals(terminal.Totals));
        Assert.True(terminal.HasOwnHeaderBasis(nonce));Assert.Same(parent.Rows,terminal.Parent!.Rows);Assert.Null(terminal.MixedFinancial);
        // Each earlier receipt remains separate; undo in reverse order using
        // its true native postimage and one confirmed header per step.
        for(int i=commands.Count-1;i>=0;i--)
        {
            var inverse=commands[i].CreateInverse(f.Session,acks[i].ScopedResult!,Guid.NewGuid());
            var change=Assert.Single(inverse.Intent.Changes);var field=sequence[i];
            Assert.Equal(values[(int)field],change.Expected);var after=values.ToArray();after[(int)field]=change.Desired;
            var own=new SqlWriteReceipt(inverse.Intent,[new(change.Target,change.Expected,change.Desired)]);
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
            var evidence=new SqlServerCostTotals.OwnExpense(terminal.Totals,terminal.Original!,terminal.Cursor,terminal.EnabledKinds,inverse,result,f.Session)
                {Document=terminal.Document,DerivedBasis=terminal.HeaderBasis};
            var next=new SqlWriteFeedCursor(native.ProtocolEpoch,terminal.Cursor.Version+1,terminal.Cursor.TrackingStartVersion,terminal.Cursor.JournalTableObjectId);
            var cp=new SqlFeedSnapshot.OwnedProjectionCheckpoint(next,evidence.Kinds,false,false){Window=new(next,[f.Event(evidence,next.Version)])};
            terminal=Assert.IsType<SqlServerCostTotals.OwnedTotals>(evidence.ProjectPublication(cp,()=>Capture(after),new(terminal.Parent!,terminal.Cursor,nonce,[(inverse,own)])));
            Assert.Equal(f.Full(after).Document,terminal.Document);Assert.True(terminal.HasOwnHeaderBasis(nonce));values=after;
        }
        Assert.Equal(f.Before,values);Assert.Equal(published.Document,terminal.Document);
    }

    [Theory]
    [InlineData("sum",true)]
    [InlineData("percent",false)]
    [InlineData("pos",true)]
    [InlineData("systems",false)]
    public void CompanyTotalsArticleDisplayBorrowsOnlyItsExactWarmSummary(string mode,bool vatTop)
    {
        var (f,nonce,identity,Capture,parent,published,amounts,client)=Fixture(mode,vatTop,true);
        var native=published.Original!;
        var p=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,native,Guid.NewGuid(),f.Session,new Dictionary<SqlTotalsArticle,decimal?>{[SqlTotalsArticle.PnrAmount]=43m});
        var t=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,native,Guid.NewGuid(),f.Session,new Dictionary<SqlTotalsArticle,decimal?>{[SqlTotalsArticle.TransportAmount]=17m});
        var changes=p.Intent.Changes.Concat(t.Intent.Changes).ToArray();
        Assert.Null(AcceptedMoneyImage.FromArticles(parent,native,changes));
        Assert.Null(AcceptedMoneyImage.FromArticles(parent,native,changes,companyRead:published,nonce:"foreign"));
        Assert.Null(AcceptedMoneyImage.FromArticles(parent,native,changes,companyRead:published with {RetainedHeader=null},nonce:nonce));
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(parent,native,changes,companyRead:published,nonce:nonce));
        Assert.True(image.HasCompanyArticles);
        var after=f.Before.ToArray();after[(int)SqlTotalsArticle.PnrAmount]=p.Intent.Changes[0].Desired;after[(int)SqlTotalsArticle.TransportAmount]=t.Intent.Changes[0].Desired;
        Assert.Equal(f.Full(after).Document,image.Document.Totals);Assert.Same(parent.Rows,image.Document.Rows);
        var summary=Assert.IsType<CostSummaryData>(image.Summary(amounts.Data,default));
        Assert.Equal(image.Document.Totals,summary.DocumentTotals);
        Assert.Null(image.Summary(amounts.Data with {Extra=[]},default));
        Assert.Null(image.Summary(amounts.Data with {Rows=amounts.Data.Rows.Select(r=>r with {Name=r.Name+" peer"}).ToArray()},default));
        Assert.Equal(published.Document,parent.Totals);Assert.Equal(amounts.Data.DocumentTotals,parent.Totals);
        // A subsequent authoritative header ACK need not keep Opening. The
        // retained native source still projects the exact cold Summary.
        var cold=published with {Opening=null};
        Assert.True(cold.HasOwnHeaderBasis(nonce));
        var loan=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(parent,native,changes,companyRead:cold,nonce:nonce));
        var header=cold.HeaderBasis!;
        var projected=Assert.IsType<CostSummaryAmounts.Snapshot>(loan.ProjectSummary(header.Summary,header.Amounts,default));
        Assert.Same(header.Summary.Rows,projected.Data.Rows);
        Assert.Equal(f.Full(after).Document,projected.Data.DocumentTotals);
        Assert.Equal(CostSummaryAmounts.PrepareSnapshot(summary).Amounts,projected.Amounts);
        Assert.Null(AcceptedMoneyImage.FromArticles(parent,native,changes,companyRead:cold with {HistoryLost=true},nonce:nonce));
        Assert.Null(AcceptedMoneyImage.FromArticles(parent,native,changes,companyRead:cold with {Cursor=f.End},nonce:nonce));
    }

    [Fact]
    public void CompanyColdSummaryReturnUsesActualPendingBatchAndRetainedHeaderWithoutAnotherReadOrWriter()
    {
        var display=AppResourceSource.ReadSource("EstimateView.CompanySummaryTotals.cs");
        foreach(var guard in new[]{"ReferenceEquals(tab,NavigableCellTab)","ExactTotalsArticleHeader(original)","ReferenceEquals(read,burst.TotalsBasis)",
            "ReferenceEquals(pending.Writer,burst)","batch.Count!=burst.Accepted.Count","PendingOrConfirmedPrice(entry)",
            "SqlTotalsArticlePolicy.Prepare(pair.First.Input).Equals(change.Desired)","ColdAcceptedAvailable(\"summary\",tab) && CompanyTotalsColdHeader(tab) is not null"})Assert.Contains(guard,display);
        Assert.DoesNotContain("EnqueueScoped",display);
        var money=AppResourceSource.ReadSource("EstimateView.AcceptedMoney.cs");
        Assert.Contains("var verifyCold = companyCold is null &&",money);
        Assert.Contains("companyCold?.Amounts ?? ownFinancial?.Amounts",money);
        Assert.Contains("ReferenceEquals(companyCold,CompanyTotalsColdHeader(tab))",money);
        Assert.Contains("delta.ProjectSummary(source, prior, token, components)",money);
    }

    [Fact]
    public void CompanySummaryDisplayRetainsOnlyPreparedFinancialRootsAndNeverRebasesWriterGuard()
    {
        var display=AppResourceSource.ReadSource("EstimateView.CompanySummaryTotals.cs");
        foreach(var guard in new[]{"FinancialRootLiteralContractInputs(burst)","burst.Accepted.Count!=reservations.Count",
            "ReferenceEquals(drafts[i]!.Inputs,a.Command.Intent.Changes)","PendingOrConfirmedPrice(a)","SummaryFinancialRootPaintCurrent(row,latest)",
            "MatchesCompanySummaryRootMoney", "CompanyClientReadback(target)","read.HasOwnHeaderBasis(burst.Nonce)","visits.Begin(from,to,Stable)"})
            Assert.Contains(guard,display);
        Assert.DoesNotContain("EnqueueScoped",display);
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("NavigableCellTab => CurrentAcceptedCellTab is {Burst:{LinkedPriceSeries:null,FinancialRootBasis:null}}",nav);
        Assert.Contains("CompanySummaryDisplayFor(mode)",nav);
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        Assert.Contains("FinancialRootWriterBasisCurrent(burst,readback:true)",roots);
        Assert.Contains("!FinancialRootWriterBasisCurrent(burst)",roots);
        var paint=AppResourceSource.ReadSource("EstimateView.AcceptedMoney.cs");
        Assert.Contains("PaintAcceptedWarmTotals(proof.Read.Totals,proof.Paint",paint);
        Assert.Contains("row.ClearPendingFigures(figures)",paint);
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("pos")]
    [InlineData("systems")]
    public void CompanySummaryNumericReturnChecksRawClientOperandsAndCanonicalTerminalHeader(string mode)
    {
        var (f,nonce,identity,Capture,parent,published,amounts,client)=Fixture(mode,false,true,planned:true);
        var native=published.HeaderBasis!;var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        void Put(long id,string field,object value)=>cells[P(id,field)]=SqlWriteValue.From(value);
        foreach(var row in parent.PositionsInOrder)
        {
            Put(row.Id,"system_id",(long)row.SystemId);Put(row.Id,"qty",(double)row.Qty);Put(row.Id,"price",(double)row.Price);
            Put(row.Id,"work_price",(double)row.WorkPrice!.Value);Put(row.Id,"purchase_price",5d);
        }
        var graph=new SqlFinancialGraphOriginal(nonce,identity,new(10,cells));
        SqlWriteChange Change(long id,string field,double amount)=>new(P(id,field),cells[P(id,field)],SqlWriteValue.From(amount));
        IReadOnlyList<SqlWriteChange>[] folded=[[Change(42,"qty",4d),Change(42,"price",31.25d)],[Change(43,"purchase_price",8d)]];
        decimal V(SqlTotalsArticle a)=>Money.FromDouble((double)f.Before[(int)a].Value!);
        var terms=new TotalsContract(10,"kp","kp",parent.VatRate,mode,V(SqlTotalsArticle.SmrAmount),V(SqlTotalsArticle.SmrPercent),
            parent.Totals.Transport,parent.Totals.Pnr,parent.Totals.DiscountPercent);
        var expected=Totals.CalculateOne(new TagRules(),terms,[new(5,23.385m)],
            [new(5,4m,31.25m,1.53m,false,false),new(5,2.5m,15.125m,2.337m,false,false)],2);
        Assert.True(native.MatchesCompanySummaryRootMoney(graph,amounts,folded,expected,default));
        Assert.False(native.MatchesCompanySummaryRootMoney(graph,amounts,folded,parent.Totals,default));
        Assert.False(native.MatchesCompanySummaryRootMoney(graph with {Identity=identity with {CompanyId=812}},amounts,folded,expected,default));
        var drift=cells.ToDictionary(p=>p.Key,p=>p.Value);drift[P(42,"work_price")]=SqlWriteValue.From(Math.BitIncrement((double)drift[P(42,"work_price")].Value!));
        Assert.False(native.MatchesCompanySummaryRootMoney(graph with {Graph=new(10,drift)},amounts,folded,expected,default));
        Assert.True(native.MatchesCompanySummaryRootMoney(graph,amounts,[[Change(43,"purchase_price",8d)]],parent.Totals,default));
        Assert.False(native.MatchesCompanySummaryRootMoney(graph,amounts,[[Change(43,"purchase_price",8d)]],expected,default));
        CostTotalsData? Cold(SqlFinancialGraphOriginal own,ContractTotals terminal,string key)=>
            SqlFinancialArticleSnapshot.CompanySummaryColdBaseline(published.Original!,client,key,new TagRules(),own,amounts,folded,terminal,default);
        var cold=Assert.IsType<CostTotalsData>(Cold(graph,expected,nonce));
        Assert.True(cold.SameTotals(published.Totals));
        Assert.Null(Cold(graph,expected,"foreign"));
        using var tagTable=new System.Data.DataTable();tagTable.Columns.Add("key",typeof(string));tagTable.Columns.Add("rules",typeof(string));
        tagTable.Rows.Add(parent.Form,"""{"vat_top":true,"round_rows":true}""");
        using var reader=tagTable.CreateDataReader();var contradictory=TagRules.Read(reader);
        Assert.Null(SqlFinancialArticleSnapshot.CompanySummaryColdBaseline(published.Original!,client,nonce,contradictory,
            graph,amounts,folded,expected,default));
        Assert.Null(Cold(graph,parent.Totals,nonce));
        Assert.Null(Cold(graph with {Identity=identity with {CompanyId=812}},expected,nonce));
        Assert.Null(Cold(graph with {Graph=new(10,drift)},expected,nonce));
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("pos")]
    [InlineData("systems")]
    public void OrdinarySummaryGroupUsesSameNativeColdAndWarmTotalsBaseline(string mode)
    {
        var (f,nonce,identity,Capture,parent,published,amounts,client)=Fixture(mode,false,false,planned:true);
        var original=published.Original!;var warm=published.HeaderBasis!;
        var cold=Assert.IsType<CostTotalsData>(SqlFinancialArticleSnapshot.OrdinarySummaryColdBaseline(original,client,new TagRules(),amounts));
        Assert.True(cold.SameTotals(published.Totals));
        Assert.True(warm.MatchesOrdinarySummarySource(original,amounts,default));
        var adjacent=f.Before.ToArray();adjacent[(int)SqlTotalsArticle.PnrCost]=SqlWriteValue.From(Math.BitIncrement((double)adjacent[(int)SqlTotalsArticle.PnrCost].Value!));
        Assert.False(warm.MatchesOrdinarySummarySource(Capture(adjacent),amounts,default));
        Assert.Null(SqlFinancialArticleSnapshot.OrdinarySummaryColdBaseline(Capture(f.Before,stage:true),client,new TagRules(),amounts));
        Assert.Null(SqlFinancialArticleSnapshot.OrdinarySummaryColdBaseline(Capture(f.Before,locked:true),client,new TagRules(),amounts));
        Assert.Null(SqlFinancialArticleSnapshot.OrdinarySummaryColdBaseline(Capture(f.Before,acts:true),client,new TagRules(),amounts));
        var shifted=f.Before.ToArray();shifted[(int)SqlTotalsArticle.PnrAmount]=SqlWriteValue.From(999d);
        Assert.Null(SqlFinancialArticleSnapshot.OrdinarySummaryColdBaseline(Capture(shifted),client,new TagRules(),amounts));
        using var tagTable=new System.Data.DataTable();tagTable.Columns.Add("key",typeof(string));tagTable.Columns.Add("rules",typeof(string));
        tagTable.Rows.Add(parent.Form,"""{"vat_top":true,"round_rows":true}""");
        using var reader=tagTable.CreateDataReader();var contradictory=TagRules.Read(reader);
        Assert.Null(SqlFinancialArticleSnapshot.OrdinarySummaryColdBaseline(original,client,contradictory,amounts));
        var stale=CostSummaryAmounts.PrepareSnapshot(amounts.Data with { Rows=amounts.Data.Rows.Select((r,i)=>i==0?r with { UPrice=r.UPrice+1m }:r).ToArray() });
        Assert.False(warm.MatchesOrdinarySummarySource(original,stale,default));
        var preview=amounts.Amounts with { MaterialCost=amounts.Amounts.MaterialCost+3m,WorkCost=amounts.Amounts.WorkCost+5m };
        Assert.True(SqlServerCostTotals.ApplyFinancialAmounts(cold,preview,parent.Totals,amounts.NoCost)
            .SameTotals(SqlServerCostTotals.ApplyFinancialAmounts(published.Totals,preview,parent.Totals,amounts.NoCost)));
        Assert.True(cold.SameTotals(published.Totals));
    }

    [Fact]
    public void StandaloneSummaryLogicalGroupUsesAdmittedTaskOneWorkerAndExistingBinderWithExactHiddenRollback()
    {
        var source=AppResourceSource.ReadSource("EstimateView.CompanySummaryTotals.cs");
        var group=source.Split("private void CaptureAdmittedSummaryGroup(")[1].Split("private bool CompanySummaryDisplayCandidate(")[0];
        foreach(var guard in new[]{"draft.AwaitStandaloneGroup","ReferenceEquals(draft.Inputs,writer.Intent.Changes)",
            "SetEquals(recovery.PositionIds)","command.MatchesOwnedGroupComposition(recovery.PositionIds)","!completion.IsCompleted && visits.Current && Stable()",
            "StartStandaloneMoney(doc,owner,nonce","visits.Begin(from,to,Stable)","ReferenceEquals(tab,_acceptedCellTab) && Mounted()",
            "_summaryMoneyRequest.Cancel()","RestoreSummaryMoneyShape(OwnedSource)","ClearSummarySalePreview(paint)",
            "PaintSummaryTileValues(baseline,_summaryMissingIndex","OrdinarySummaryColdBaseline(articles","MatchesOrdinarySummarySource(articles",
            "ReferenceEquals(held.Basis,now.Basis)","tab.CompanySummaryTotals=new(cold?null:read,before,projected,Stable)"}) Assert.Contains(guard,group);
        Assert.DoesNotContain("EnqueueScoped",group);Assert.DoesNotContain("RunOwnedSchema32",group);
        var actual=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("completion=>CaptureAdmittedSummaryGroup(prepared,completion,recovery,cellOutcome)",actual);
        var worker=AppResourceSource.ReadSource("EstimateView.CostSummary.Aggregates.cs");
        Assert.Contains("if(!deferRefresh && !awaitingStandalone) RefreshSummaryMoneyDrafts(baseline)",worker);
        Assert.Contains("CaptureStandaloneSummaryTotals(tab,baseline,groupAmounts,groupContract)",worker);
        var paint=AppResourceSource.ReadSource("EstimateView.AcceptedMoney.cs");
        Assert.Contains("if(!PendingOrConfirmedPrice(own))tab.WithdrawSummaryGroup?.Invoke()",paint);
        Assert.Contains("finally { RetireAcceptedCellTab(); }",paint);
    }

    [Fact]
    public void CompanySummaryColdTotalsUsesSameNativeOpeningAndReadOnlyDisplayBinder()
    {
        var display=AppResourceSource.ReadSource("EstimateView.CompanySummaryTotals.cs");
        foreach(var guard in new[]{"_summaryClientHeader","_scopedSummaryArticles","ReferenceEquals(current.Basis,held.Basis)",
            "held.Cursor.IsSameCompletedCheckpoint(burst.Cursor)","ReferenceEquals(articles,_scopedSummaryArticles)",
            "articles.LegalOwner==basis.Original.Identity","CompanySummaryColdBaseline(articles!","ColdAcceptedAvailable(\"totals\",tab)","PendingOrConfirmedPrice(a)","visits.Begin(from,to,Stable)"})
            Assert.Contains(guard,display);
        Assert.DoesNotContain("EnqueueScoped",display);
        var paint=AppResourceSource.ReadSource("EstimateView.AcceptedMoney.cs");
        Assert.Contains("PaintAcceptedColdTotals(cold,proof.Before,proof.Paint",paint);
        Assert.Contains("PaintAcceptedColdTotals(cold,originalTotals,projected",paint);
        Assert.Contains("ReferenceEquals(tab.SharedPrice,clear)",paint);
    }

}
