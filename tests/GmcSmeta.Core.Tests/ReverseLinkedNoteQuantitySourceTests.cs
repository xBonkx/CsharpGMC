namespace GmcSmeta.Core.Tests;

public sealed class ReverseLinkedNoteQuantitySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }
    [Fact]
    public void OneExactDisjointCopiedLiteralAfterOrdinaryAddressedNoteOnly()
    {
        var source=Source("EstimateView.ReverseLinkedNoteQuantity.cs");
        foreach(var guard in new[]{"Running:true,CompanyRows:{Count:1} roots,AddressedPurchaseLane:true,Accepted:[var prior]",
            "LinkedQuantities:null,DeferredFinancial:null,DeferredLinkedNote:null,ReverseNoteQty:null",
            "prior.Field!=\"note\"||prior.Completion.IsCompleted||prior.ConfirmedReceipt is not null",
            "AddressedInputTarget(parent,prior.Command)!=prior.Id","AddressedNoteNative(parent,prior.Id,priorNote)",
            "new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4","series.HasRestCopy(row.Id)",
            "series.TryLiteral(identity!,parent.Original,document,parent.Cursor,row.Source,input,out var change)",
            "series.HasDisplayOperands(row.Source,change)","CaptureDeferredPositionPair(row.Id,copy)",
            "_cellRecovery.Begin([row.Id],\"qty\",input,row.Source.Name)","row.OwnsPendingNumericEdit(\"qty\",paint)",
            "RejectDeferredFinancial(entry,ex.Message)"})Assert.Contains(guard,source);
        Assert.DoesNotContain("new ContractCellSaveQueue",source);
        Assert.DoesNotContain("SqlWriteExecutor.Execute",source);
        var cells=Source("EstimateView.ScopedCells.cs");
        Assert.Contains("if(ReverseNoteQtyPending||ReverseLabelQtyPending)return false;",cells);
        Assert.Contains("field==\"qty\"&&ReverseNoteQtyEditorReady(row)",cells);
        Assert.Contains("ReserveReverseNoteQty(row,input,",cells);
        Assert.Contains("RejectReverseNoteQtyTail(burst,",cells);
        Assert.Contains("ReverseNoteQtyPending||ReverseLabelQtyPending||_deferredFinancialReadback",Source("EstimateView.DeferredFinancialCell.cs"));
        Assert.Contains("!ReverseNoteQtyPending && !ReverseLabelQtyPending && _scopedCellBurst?.DeferredLinkedNoteTransfer is null",Source("EstimateView.CompanyQuantityQueue.cs"));
    }
    [Fact]
    public void NativeOwnNoteAndFreshSealedPairThenExistingTypedQuantityWriterOnly()
    {
        var source=Source("EstimateView.ReverseLinkedNoteQuantity.cs");
        foreach(var guard in new[]{"ExactAddressedInputPrefix(burst)","OwnAddressedInput(burst,parent!,prior)",
            "ReferenceEquals(own,receipt)","FromOwnReadback:false","checkpoint.IsLinkedReadIn(tx)","basis.Original.IsLinkedReadIn(tx)",
            "checkpoint.EnabledKinds.SetEquals(tail.Kinds)","SqlLinkedFinancialGraph.Same(basis.Original.Graph,tail.Entry.Basis.Original.Graph)",
            "SqlPlainPositionRead.SameIdentity(actual,tail.Note)","writer.MatchesEstimateTextReadback(receipt,actual)",
            "quantity.Unchanged(basis,identity,document,document.Rows[quantity.Source.SortKey])",
            "page.ProvesCellWrites(floor,[receipt],exactFifo:true)","ReferenceEquals(proof.Receipt,prior.ConfirmedReceipt)",
            "ReferenceEquals(proof.Basis,loaded.Financial)","ReferenceEquals(proof.Identity,loaded.IdentityCells)",
            "ReferenceEquals(_scopedUndo[^1].Result.Receipt,native.Receipt)","reservation.MatchesPrepared(basis,identity,prepared)",
            "ReferenceEquals(h.Native.Tail.Entry.Quantity,reservation)","preparedRecovery:entry.Recovery,deferredQuantityOwner:reservation",
            "reservation.MatchesReceipt(basis,identity,prepared,own,entry.Session)","reservation.MatchesReadback(basis,after)",
            "_scopedFeedKinds is {} enabled&&enabled.SetEquals(native.Tail.Kinds)","EstimateTablePanel.IsVisible",
            "!_estimateProjectionPublishing&&!_estimateReadbackPublicationPending&&!_reloadAfterAttach&&!_saveAwaitingReadback",
            "_publishedEstimateRevision==_serverRevision","if(SameHandoffView())",
            "_cellRecovery.RecordFailure(entry.Recovery,true,ex.Message)"})Assert.Contains(guard,source);
        var ready=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("reverseNoteQtyOpening is null &&",ready);
        Assert.Contains("ConfirmReverseNoteQtyNative(reverseNoteQtyOpening,conn,tx,checkpoint,financialBasis,identityCells,document,cells,ct)",ready);
        Assert.Contains("!ReverseNoteQtyPending || deferredOwner is null && linkedWorkDispatch is null && OwnsReverseNoteQtyDispatch(deferredQuantityOwner)",ready);
        Assert.Contains("deferredQuantityOwner.MatchesPrepared(qtyBasis,_scopedEstimateIdentity,prepared)",ready);
        Assert.Contains("OwnsReverseNoteQtyDispatch(reservation)||OwnsReverseLabelQtyDispatch(reservation)||reservation is not null",Source("EstimateView.DeferredLinkedQuantity.cs"));
        var reload=Source("EstimateView.xaml.cs");
        Assert.Contains("StageReverseNoteQtyReadback(loaded,scopedContinuation,request)",reload);
        Assert.Contains("MarkReverseNoteQtyPublished(loaded,request)",reload);
        Assert.Contains("FinishReverseNoteQtyReadback(request,token)",reload);
        Assert.Contains("CanTransferDocument => !HasHistoryInput && CanReadSettledEstimate && !HasCellRecovery",reload);
        Assert.Contains("|| DeferredFinancialPending || LinkedSummaryWorkPending",Source("EstimateView.QueueSave.cs"));
    }
}
