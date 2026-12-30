namespace GmcSmeta.Core.Tests;

public sealed class ReverseLinkedLabelQuantitySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }
    [Fact]
    public void OneTerminalDisjointCopiedQtyAfterExactOrdinaryNameOnly()
    {
        var source=Source("EstimateView.ReverseLinkedLabelQuantity.cs");
        foreach(var guard in new[]{"Running:true,CompanyRows:null,AddressedPurchaseLane:false,Accepted:[var prior]",
            "DeferredLinkedNote:null,ReverseNoteQty:null,ReverseLabelQty:null,DeferredLinkedLabel:null",
            "prior.Field!=\"name\"||prior.Completion.IsCompleted||prior.ConfirmedReceipt is not null",
            "writer.MatchesOrdinaryTextQueueOriginal(original,prior.Id,\"name\")","OrdinaryIdentityTextPrefix(active,row.Id)",
            "TryLinkedExistingKeyText(priorRow,\"name\",delta.Desired.Value as string??\"\",out var exact)",
            "new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4","series.HasRestCopy(prior.Id)||!series.HasRestCopy(row.Id)",
            "series.TryLiteral(identity!,parent.Original,document,parent.Cursor,row.Source,input,out var change)",
            "CaptureDeferredPositionPair(row.Id,copy)","_cellRecovery.Begin([row.Id],\"qty\",input,row.Source.Name)",
            "row.OwnsPendingNumericEdit(\"qty\",paint)","RejectDeferredFinancial(entry,ex.Message)"})Assert.Contains(guard,source);
        Assert.DoesNotContain("new ContractCellSaveQueue",source);
        Assert.DoesNotContain("SqlWriteExecutor.Execute",source);
        var cells=Source("EstimateView.ScopedCells.cs");
        Assert.Contains("if(ReverseNoteQtyPending||ReverseLabelQtyPending)return false;",cells);
        Assert.Contains("if(field==\"qty\"&&ReverseLabelQtyEditorReady(row))return true;",cells);
        Assert.Contains("ReserveReverseLabelQty(row,input,",cells);
        Assert.Contains("RejectReverseLabelQtyTail(burst,",cells);
        Assert.Contains("ReverseNoteQtyPending||ReverseLabelQtyPending||_deferredFinancialReadback",Source("EstimateView.DeferredFinancialCell.cs"));
        Assert.Contains("!ReverseNoteQtyPending && !ReverseLabelQtyPending",Source("EstimateView.CompanyQuantityQueue.cs"));
    }
    [Fact]
    public void ExactOwnGeneratedArtifactAndNativeFullGraphBeforeTypedQuantityDispatch()
    {
        var source=Source("EstimateView.ReverseLinkedLabelQuantity.cs");
        foreach(var guard in new[]{"OrdinaryIdentityTextPrefix(burst)","OwnCellReceipt(burst,prior)",
            "sparse is not null||_scopedCellReadbacks.Count!=1","_scopedCellReadbacks.TryGetValue(tail.Label.Target,out var own)","ReferenceEquals(own.Adapter,prior.Command.Adapter)","ReferenceEquals(own.Receipt,receipt)","FromOwnReadback:false","checkpoint.IsLinkedReadIn(tx)","basis.Original.IsLinkedReadIn(tx)",
            "ReferenceEquals(result.Receipt,receipt)","LinkedCompanyTextTerminal(identity,tail.Anchor.Command,result,tail.Entry.Session)",
            "SqlLinkedFinancialGraph.Same(tail.Entry.Basis.Original.Graph.ProjectCell(tail.Label),basis.Original.Graph)",
            "catalog.Before!=oldId||catalog.After is not long actualId||actualId<=0||actualId==oldId",
            "previous with {Name=tail.Label.Desired,Catalog=SqlWriteValue.From(actualId)}", "nativeId!=actualId",
            "quantity.Unchanged(basis,identity,document,document.Rows[quantity.Source.SortKey])",
            "page.ProvesCellWrites(floor,[receipt],exactFifo:true,ownedIdentityTextReceipts:[receipt])",
            "writes.SetEquals([prior.ConfirmedReceipt!.OperationId])","ReferenceEquals(proof.Receipt,prior.ConfirmedReceipt)",
            "ReferenceEquals(_scopedUndo[^1].Result.Receipt,native.Receipt)","reservation.MatchesPrepared(basis,identity,prepared)",
            "ReferenceEquals(h.Native.Tail.Entry.Quantity,reservation)","preparedRecovery:entry.Recovery,deferredQuantityOwner:reservation",
            "reservation.MatchesReceipt(basis,identity,prepared,own,entry.Session)","reservation.MatchesReadback(basis,after)",
            "_cellRecovery.RecordFailure(entry.Recovery,true,ex.Message)"})Assert.Contains(guard,source);
        var ready=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("reverseLabelQtyOpening is null && document is null",ready);
        Assert.Contains("reverseLabelQtyOpening is null && companySparse is null",ready);
        Assert.Contains("ConfirmReverseLabelQtyNative(reverseLabelQtyOpening,conn,tx,checkpoint,financialBasis,identityCells,document,cells,ct)",ready);
        Assert.Contains("!ReverseLabelQtyPending || deferredOwner is null && linkedWorkDispatch is null && OwnsReverseLabelQtyDispatch(deferredQuantityOwner)",ready);
        var reload=Source("EstimateView.xaml.cs");
        Assert.Contains("StageReverseLabelQtyReadback(loaded,scopedContinuation,request)",reload);
        Assert.Contains("MarkReverseLabelQtyPublished(loaded,request)",reload);
        Assert.Contains("FinishReverseLabelQtyReadback(request,token)",reload);
    }
}