namespace GmcSmeta.Core.Tests;

public sealed class DeferredLinkedNoteSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void NoteIsOneTerminalDisjointReservationOnTransferredCopiedQuantity()
    {
        var note=Source("EstimateView.DeferredLinkedNote.cs");
        foreach(var guard in new[]{"Running:true,CompanyRows:{Count:1} roots,LinkedQuantities:{} series,Accepted:[var prior]",
            "DeferredFinancial:null,DeferredLinkedNote:null","prior.Field!=\"qty\"","prior.Completion.IsCompleted||prior.ConfirmedReceipt is not null",
            "SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true} writer","ReferenceEquals(prior.Command.Intent,writer.Intent)","series.MatchesForwardCommand(writer,original,prior.Id)",
            "ScopedQueueIntentCurrent(prior.Command,active.Connection,active.Nonce,active.Cursor.ProtocolEpoch)",
            "new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4","displayedNote.IsIndependentCompanyRootNote",
            "AddressedNoteNative(parent,row.Id,displayedNote)","ReferenceEquals(edit.Original,note)","edit.Session!=_scopedSession",
            "note!.DesiredFromInput(input)","burst.DeferredLinkedNote=tail"})
            Assert.Contains(guard,note);
        Assert.DoesNotContain("new ContractCellSaveQueue",note);
        Assert.DoesNotContain("SqlWriteExecutor.Execute",note);
        var cells=Source("EstimateView.ScopedCells.cs");
        Assert.Contains("if(DeferredLinkedNotePending||ReturnedTerminalNotePending||_scopedCellBurst?.DeferredLinkedNoteTransfer is not null)return false;",cells);
        Assert.Contains("field==\"note\"&&DeferredLinkedNoteEditorReady(row)",cells);
        Assert.Contains("ReserveDeferredLinkedNote(row,input,",cells);
        Assert.Contains("RejectDeferredLinkedNoteTail(burst,",cells);
        Assert.Contains("||DeferredLinkedNotePending||ReturnedTerminalNotePending;",Source("EstimateView.DeferredFinancialCell.cs"));
    }

    [Fact]
    public void ExactOwnPublicationAndFreshNativeNoteBeforeOneExistingAddressedWriter()
    {
        var note=Source("EstimateView.DeferredLinkedNote.cs");
        foreach(var guard in new[]{"!continuation||burst.Running","!ReferenceEquals(accepted,prior)||!OwnCellReceipt(burst,prior)",
            "OwnReceipt(writer,receipt,tail.Session,tail.Identity)","proof.SetEquals([receipt.OperationId])",
            "FromOwnReadback:true","cursor.IsCompletedContinuationOf(burst.Cursor)","SqlLinkedFinancialGraph.IsExactCellChange(",
            "ReferenceEquals(loaded.Estimate,_estimate)","!_saveAwaitingReadback&&!_estimateReadbackPublicationPending",
            "_publishedEstimateRevision==_serverRevision","ReferenceEquals(_scopedUndo[^1].Command,tail.Anchor.Command)",
            "SqlWriteReceipt.IsConfirmed(_scopedSession,tail.Anchor.Command.Intent,_scopedUndo[^1].Result)",
            "checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)","checkpoint.EnabledKinds.SetEquals(kinds)",
            "fresh.IsLinkedReadIn(tx)","checkpoint.IsLinkedReadIn(tx)","SqlLinkedFinancialGraph.Same(fresh.Graph,basis.Original.Graph)",
            "SqlPlainPositionRead.SameIdentity(note,tail.Note)","note.OriginalNote.Equals(tail.Note.OriginalNote)",
            "SqlFinancialGraphCommand.AddressedPurchase.Capture(conn,tx,fresh,tail.Source.Id)",
            "proof.MatchesNoteNative(fresh,note)","reader.GetInt64(0)==tail.Copy&&!reader.Read()",
            "AddressedNoteNative(basis,tail.Source.Id,native)","shown.OriginalNote.Equals(native.OriginalNote)",
            "deferredNote:transfer","ReferenceEquals(adopted.DeferredLinkedNoteTransfer,transfer)","_cellRecovery.RecordFailure(tail.Recovery,true,ex.Message)"})Assert.Contains(guard,note);
        var queue=Source("EstimateView.CompanyQuantityQueue.cs");
        Assert.Contains("_scopedCellBurst?.DeferredLinkedNoteTransfer is null && (addressed",queue);
        Assert.Contains("noteTransfer.Tail.Recovery.PositionIds.SequenceEqual([id])",queue);
        Assert.Contains("deferredSale?.Recovery ?? deferredNote?.Tail.Recovery",queue);
        Assert.Contains("delta.Desired.Equals(transfer.Tail.Desired)",queue);
        Assert.Contains("CanAppendAddressedInputs(burst,prepared)",queue);
        var reload=Source("EstimateView.xaml.cs");
        Assert.Contains("StageDeferredLinkedNoteReadback(loaded,scopedContinuation,request)",reload);
        Assert.Contains("MarkDeferredLinkedNotePublished(loaded,request)",reload);
        Assert.Contains("FinishDeferredLinkedNoteReadback(request,token)",reload);
        var ready=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("_deferredFinancialReadback is null && !DeferredLinkedNotePending",ready);
        Assert.Contains("RejectDeferredLinkedNoteTail(noteBurst,",ready);
        Assert.Contains("HasScopedCloseBarrier",Source("EstimateView.QueueSave.cs"));
        Assert.Contains("|| DeferredFinancialPending || LinkedSummaryWorkPending",Source("EstimateView.QueueSave.cs"));
        Assert.Contains("CanTransferDocument => !HasHistoryInput && CanReadSettledEstimate && !HasCellRecovery",reload);
        Assert.Contains("!HasUnsettledCacheWrites && !HasActiveEstimateEdit()",reload);
    }
}
