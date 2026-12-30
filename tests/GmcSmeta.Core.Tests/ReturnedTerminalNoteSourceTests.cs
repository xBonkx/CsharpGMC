namespace GmcSmeta.Core.Tests;
public sealed class ReturnedTerminalNoteSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }
    [Fact]
    public void ReturnedTerminalNoteOwnsOnlyExactFourOrThirtyNumericPrefixAndFreshFinalNativeReceipt()
    {
        var note=Source("EstimateView.ReturnedTerminalNote.cs");
        foreach(var fence in new[]{"DeferredReturnedParentQuantityCurrent(nav)", "nav.Origin.Following.Count is not (2 or 28)",
            "head.Ordered().Any", "topology.Incoming(prior.Id) is not [var priorCopy]",
            "displayed.IsIndependentCompanyRootNote", "displayed.NoteOwner!=head.Basis.Original.Identity",
            "ReferenceEquals(edit.Original,note)", "note!.DesiredFromInput(input)",
            "var entries=origin.Ordered().ToArray()", "entries.Length is not (3 or 29)",
            "ReferenceEquals(entries[0],origin)", "entries.Distinct(ReferenceEqualityComparer.Instance).Count()!=entries.Length",
            "ReferenceEquals(exactOrigin,origin)", "ReferenceEquals(exactNote,note)", "exactCopy!=copy",
            "entries.SequenceEqual(origin.Ordered(),ReferenceEqualityComparer.Instance)",
            "origin.TerminalNote=new(tail,nav,Array.AsReadOnly(entries))", "SqlPlainPositionRead.SameIdentity(current,tail.Note)",
            "current.OriginalNote.Equals(tail.Note.OriginalNote)", "DeferredDrainPublishedCurrent(drain,basis)",
            "drain.Next!=drain.Entries.Count-1", "ReferenceEquals(reservation.Navigation.Origin,drain.Origin)",
            "reservation.NumericEntries.Count is not (3 or 29)", "drain.Entries.SequenceEqual(reservation.NumericEntries,ReferenceEqualityComparer.Instance)", "ReferenceEquals(_scopedUndo[^1].Command,h.Final.Command)",
            "ReferenceEquals(_scopedUndo[^1].Result.Receipt,h.Final.Receipt)",
            "checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)", "SqlLinkedFinancialGraph.Same(fresh.Graph,basis.Original.Graph)",
            "proof.MatchesNoteNative(fresh,note)", "reader.GetInt64(0)==tail.Copy&&!reader.Read()",
            "ReferenceEquals(h.Transfer,transfer)", "ReturnedTerminal:true", "ReferenceEquals(adopted.DeferredLinkedNoteTransfer,transfer)",
            "QueueCompanyRow(row,row.Id", "RejectReturnedTerminalNote(reservation,ex.Message)"})
            Assert.Contains(fence,note);
        foreach(var fence in new[]{"TryDiscardReturnedTerminalNote", "ReferenceEquals(e.Column,NoteColumn)",
            "ReferenceEquals(draft.Element,e.EditingElement)", "ReferenceEquals(text.Original,note)",
            "binding.ParentBinding.UpdateSourceTrigger!=System.Windows.Data.UpdateSourceTrigger.LostFocus",
            "binding.ParentBinding.Path?.Path!=nameof(EditableEstimateRow.Note)", "row.Note!=original&&row.Note!=raw",
            "restore();", "if(!Owner())return true", "binding.UpdateTarget()", "editor.Text!=original",
            "_cellRecovery.RecordFailure(tail.Recovery,false,error)", "if(Owner())RequestRefresh()", "returned_terminal_note_cancel_exact", "row.Note!=(note!.OriginalNote.Value as string??\"\")&&row.Note!=input"})
            Assert.Contains(fence,note);
        Assert.Contains("if(TryDiscardReturnedTerminalNote(e))return;",Source("EstimateView.Cells.cs"));
        Assert.DoesNotContain("RejectDeferredLinkedNote(tail,error)",note);
        Assert.DoesNotContain("ExecutePrepared",note);
        Assert.DoesNotContain("new ContractCellSaveQueue",note);
        var fin=Source("EstimateView.DeferredFinancialCell.cs");
        Assert.Contains("StageReturnedTerminalNote(drain);",fin);
        Assert.Contains("RejectReturnedTerminalNote(drain.Origin,",fin);
        Assert.Contains("RejectReturnedTerminalNote(tail,error)",fin);
        Assert.Contains("ReferenceEquals(terminal.Drain,drain))_=DrainReturnedTerminalNoteAsync(terminal)",fin);
        Assert.Contains("||ReturnedTerminalNotePending",fin);
        Assert.Contains("DeferredLinkedNotePending||ReturnedTerminalNotePending",Source("EstimateView.ScopedCells.cs"));
        Assert.Contains("OwnsReturnedTerminalNoteDispatch(returnedNoteDispatch)",Source("EstimateView.ScopedDiscount.cs"));
        Assert.Contains("returnedNoteDispatch:returnedNoteDispatch",Source("EstimateView.CompanyQuantityQueue.cs"));
    }
}
