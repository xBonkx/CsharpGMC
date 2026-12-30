namespace GmcSmeta.Core.Tests;

public sealed class DeferredLinkedQuantitySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void CopiedQuantityTailHasExactDisjointNativeAdmissionAndOneExistingWriter()
    {
        var qty=Source("EstimateView.DeferredLinkedQuantity.cs");
        foreach(var guard in new[]{"Running:true,CompanyRows:{Count:1}","origin.Reservation is not {Offer.FixedRootOnly:false}",
            "!ReferenceEquals(parent.LinkedQuantities,series)","!ScopedCellBurstCurrent(burst)","!NeedsIdentityQuantity(row.Id)",
            "!series.HasRestCopy(row.Id)","!series.CanReserve(original,parent.Original,document,parent.Cursor,row.Source)",
            "topology.Incoming(row.Id) is not [var child]", "row.Id==anchorCopy", "child==anchorCopy",
            "t.Source.Id==row.Id||t.Source.Id==child||t.Copy==row.Id||t.Copy==child",
            "origin.Following.Count+1>=MaxDeferredFinancialLiterals", "series.TryLiteral(identity!,basis.Original,document,basis.Cursor,row.Source,input,out var change)",
            "CaptureDeferredPositionPair(row.Id,copy)", "head.Following.Add(tail)",
            "series.Prepare(identity,basis.Original,document,basis.Cursor,source,reservation.Input,Guid.NewGuid(),session)",
            "SqlWriteExecutor.Prepare(writer.Intent,writer)", "deferredQuantityOwner:reservation"})Assert.Contains(guard,qty);
        Assert.DoesNotContain("new ContractCellSaveQueue",qty);
        Assert.DoesNotContain("SqlFinancialGraphCommand.CreateCells",qty);
        Assert.DoesNotContain("ExecutePrepared",qty);
        var navigation=Source("EstimateView.DeferredLinkedNavigation.cs");
        Assert.DoesNotContain("origin.Ordered().All(e=>e.Quantity is null)",navigation);
        Assert.Contains("e.Session==origin.Session&&e.Visit==origin.Visit&&ReferenceEquals(e.Items,origin.Items)",navigation);
        Assert.Contains("(requireTicket?DeferredLinkedAnchorTicketCurrent(origin,burst):burst.Accepted.Count==0)&&",navigation);
        Assert.Contains("burst.Accepted is [var prior]&&prior.Id==head.Offer.PriorRoot&&prior.Field==\"qty\"",navigation);
        Assert.Contains("!prior.Completion.IsCompleted&&prior.ConfirmedReceipt is null",navigation);
        Assert.Contains("series.MatchesForwardCommand(writer,identity,prior.Id)",navigation);
        Assert.Contains("ScopedQueueIntentCurrent(prior.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch)",navigation);
        Assert.Contains("e.PriceToken is {} token&&e.Row.OwnsPendingNumericEdit(e.Field,token)",navigation);
        Assert.Contains("nav.Origin.Ordered().Select(t=>t.Change)",navigation);
        Assert.Contains("nav.Origin.Ordered().Select(t=>t.Change)",Source("EstimateView.DeferredLinkedSummary.cs"));
        Assert.Contains("if(_deferredLinkedNavigation is not null||_deferredFinancialReadback is not null||_deferredFinancialDrain is not null||",qty);
    }

    [Fact]
    public void CopiedQuantityTailRechecksFreshNativeSeriesAndOwnReceiptBeforeFollowingSlot()
    {
        var qty=Source("EstimateView.DeferredLinkedQuantity.cs");
        foreach(var guard in new[]{"currentIdentity.Owner!=identity.Owner", "!current.Cursor.IsCompletedContinuationOf(opening.Cursor)",
            "raw.All(p=>current.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value))",
            "current.LinkedQuantities is not {} series||!series.HasRestCopy(row.Id)",
            "!series.TryLiteral(currentIdentity,current.Original,document,current.Cursor,row,input,out var checkedChange)||checkedChange!=change",
            "prepared.Adapter is SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}",
            "series.MatchesForwardCommand(writer,beforeIdentity,Source.Id)", "linked_qty_rest_copy",
            "OwnReceipt((SqlEstimateIdentityCommand)prepared.Adapter,receipt,session,beforeIdentity!)",
            "own.Before.Equals(change.Expected)&&own.After.Equals(change.Desired)",
            "SqlLinkedFinancialGraph.IsExactCellChange(before.Original.Graph,after.Original.Graph,change)"})Assert.Contains(guard,qty);
        var drain=Source("EstimateView.DeferredFinancialCell.cs");
        Assert.Contains("entry.MatchesReceipt(basis!,drain.BeforeIdentity,_scopedUndo[^1].Command,_scopedUndo[^1].Result.Receipt!,entry.Session)",drain);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(entry.Session,_scopedUndo[^1].Command.Intent,_scopedUndo[^1].Result)",drain);
        Assert.Contains("entry.MatchesReadback(basis!,after,_scopedUndo[^1].Command)",drain);
        Assert.Contains("foreach(var unsent in drain.Entries.Skip(i+1))RejectDeferredFinancial",drain);
        var submit=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("!OwnsDeferredQuantityDrain(deferredQuantityOwner)",submit);
        Assert.Contains("!deferredQuantityOwner.MatchesPrepared(qtyBasis,_scopedEstimateIdentity,prepared)",submit);
        Assert.Contains("qtyDrain.Remaining.Any(e=>e.Quantity is not null)",submit);
        Assert.Contains("qtyDrain.Active.MatchesPrepared(qtyBefore,displayedIdentity,qtyPredecessor.Command)",submit);
        Assert.Contains("ReferenceEquals(_scopedUndo[^1].Result.Receipt,qtyPredecessor.Receipt)",submit);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(literalSession,qtyPredecessor.Command.Intent,_scopedUndo[^1].Result)",submit);
        Assert.Contains("if(deferredQuantityNeedsNativeBasis)",submit);
        Assert.Contains("deferred_qty_fresh_native_graph",submit);
    }
}
