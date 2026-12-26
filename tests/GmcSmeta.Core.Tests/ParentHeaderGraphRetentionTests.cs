using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ParentHeaderGraphRetentionTests
{
    [Theory]
    [InlineData("sum",false)]
    [InlineData("sum",true)]
    [InlineData("percent",false)]
    [InlineData("percent",true)]
    [InlineData("pos",false)]
    [InlineData("pos",true)]
    [InlineData("systems",false)]
    [InlineData("systems",true)]
    public void SameOwnerHeaderReadRetainsPhysicalGraphForEveryModeAndActualRepeat(string mode,bool repeat)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(true,mode,repeat?2:1);
        var first=f.Write(SqlTotalsArticle.PnrAmount,28.125m);
        var nonce=first.Command.FixtureNonce!; var floor=first.Published;
        var before=first.Before;
        var owner=new SqlSectionIdentity(before.ContractId,before.ObjectId,floor.ProtocolEpoch,(string)before.Form.Value!,
            "kp",null,null,null,"",null,null,null,false,true);
        SqlServerCostTotals.OwnExpense[] steps=[first];
        if(repeat)
        {
            var ack=Task.FromResult(ContractCellSaveQueue.Receipt.Success("") with
                {ScopedIntent=first.Command.Intent,ScopedResult=first.Result});
            var second=SqlTotalsArticleCommand.FollowingArticle(nonce,before,SqlTotalsArticle.PnrAmount,first.Command,ack,
                Guid.NewGuid(),f.Session,0m);
            var receipt=new SqlWriteReceipt(second.Intent,second.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            steps=[first,first with {Command=second,Result=new(SqlWriteExecutionState.ConfirmedApplied,receipt)}];
        }
        var writes=steps.Select(s=>((ISqlWriteAdapter)s.Command,s.Result.Receipt!)).ToArray();
        var events=steps.Select((s,i)=>f.Event(s,11+i)).ToArray();
        var page=f.Window(events).Window!;
        var native=f.Before.ToArray(); native[(int)SqlTotalsArticle.PnrAmount]=steps[^1].Command.Intent.Changes[0].Desired;
        var fresh=f.Capture(native);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var quantity=new SqlWriteTarget(SqlWriteEntity.Position,42,"qty");
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Contract,owner.ContractId,"smr_mode")]=before.SmrMode,
            [new(SqlWriteEntity.Contract,owner.ContractId,"object_id")]=V(owner.ObjectId),
            [new(SqlWriteEntity.Object,owner.ObjectId,"archived")]=V(false), [quantity]=V(Math.BitIncrement(8d)),
            [new(SqlWriteEntity.Position,42,"price")]=V(null), [new(SqlWriteEntity.Position,42,"formulas")]=V("{}")
        };
        foreach(var a in new[]{SqlTotalsArticle.PnrAmount,SqlTotalsArticle.TransportAmount,SqlTotalsArticle.SmrAmount,SqlTotalsArticle.SmrPercent})
            cells.Add(before.Target(a),before.Value(a));
        var graph=new SqlLinkedFinancialGraph.Snapshot(owner.ContractId,cells);
        var reads=0;
        bool Terms(SqlLinkedFinancialGraph.Snapshot current)
        {
            reads++;
            Assert.Equal(native[(int)SqlTotalsArticle.PnrAmount],current.Cells[before.Target(SqlTotalsArticle.PnrAmount)]);
            return true;
        }
        SqlLinkedFinancialGraph.Snapshot? Verify(SqlLinkedFinancialGraph.Snapshot prior,SqlTotalsArticleOriginal current,SqlWriteFeedPage window)
            => SqlLinkedFinancialGraph.AfterOwnHeader(prior,owner,before,current,floor,window,writes,nonce,f.Session,false,Terms);
        Assert.Null(Verify(graph,fresh,new(page.Cursor,events,silentJournalEntries:true)));
        Assert.Null(Verify(graph,fresh,new(page.Cursor,[..events.SkipLast(1)])));
        var peer=f.Event(f.Write(SqlTotalsArticle.TransportAmount,99m),events[^1].CommitVersion);
        Assert.Null(Verify(graph,fresh,new(page.Cursor,[..events.SkipLast(1),peer])));
        var drift=native.ToArray(); drift[(int)SqlTotalsArticle.OtherCost]=V(Math.BitIncrement((double)drift[(int)SqlTotalsArticle.OtherCost].Value!));
        Assert.Null(Verify(graph,f.Capture(drift),page));
        var linked=cells.ToDictionary(p=>p.Key,p=>p.Value); linked[new(SqlWriteEntity.Contract,999,"stage_of")]=V(owner.ContractId);
        Assert.Null(Verify(new(owner.ContractId,linked),fresh,page));
        linked=cells.ToDictionary(p=>p.Key,p=>p.Value); linked[new(SqlWriteEntity.Act,999,"signed")]=V(true);
        Assert.Null(Verify(new(owner.ContractId,linked),fresh,page));
        Assert.Equal(0,reads);
        var projected=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(Verify(graph,fresh,page));
        Assert.Equal(1,reads);
        Assert.Equal(graph.Cells.Count,projected.Cells.Count);
        Assert.Equal(before.Value(SqlTotalsArticle.PnrAmount),graph.Cells[before.Target(SqlTotalsArticle.PnrAmount)]);
        foreach(var (target,value) in graph.Cells)
            if(target!=before.Target(SqlTotalsArticle.PnrAmount)) Assert.Same(value,projected.Cells[target]);
        Assert.Equal(native[(int)SqlTotalsArticle.PnrAmount],projected.Cells[before.Target(SqlTotalsArticle.PnrAmount)]);
    }

    [Fact]
    public void ParentGraphReuseRunsOnlyAfterCheckedHeaderAndSeparateNativeTermsBeforeFullFallback()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("ReferenceEquals(document.Rows,headerSource.Document.Rows)",app);
        Assert.Contains("ReferenceEquals(document.PositionsInOrder,headerSource.Document.PositionsInOrder)",app);
        Assert.Contains("retainedHeader=(exactExpense.Evidence.Before,exactExpense.Original",app);
        Assert.Contains("retainedHeader=(originalHeader,exactPercent,exactFifo,true)",app);
        Assert.Contains("ReferenceEquals(previousHeader.Cursor,headerFloor)",app);
        Assert.Contains("SqlLinkedFinancialGraph.AfterOwnHeader(oldHeader.Graph",app);
        Assert.Contains("SqlLinkedFinancialGraph.LiteralSystemTermsCurrent(conn,tx,projected,ct)",app);
        Assert.Contains("SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,projected,ct)",app);
        Assert.Contains("unchanged.Nonce==nonce && unchanged.Owner==cellOwner",app);
        Assert.Contains("identityCells=unchanged",app);
        Assert.Contains("identityCells ??= identityRead?.Complete",app);
        Assert.Contains("retainedHeaderFinancial ?? retainedSystemFinancial ?? retainedMixedSupplierFinancial ?? ReadScopedFinancialBasisForMarkupPublication",app);
        Assert.DoesNotContain("dbo.positions",SqlLinkedFinancialGraph.LiteralTermsSql);
        Assert.DoesNotContain("dbo.act_lines",SqlLinkedFinancialGraph.LiteralTermsSql);
    }
}
