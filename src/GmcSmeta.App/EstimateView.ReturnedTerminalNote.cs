using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

// One terminal text reservation after an exact, bounded four- or thirty-input
// linked numeric prefix (the actual native anchor plus its owned tail).
// It is not a second writer, a mixed generic queue, or permission to edit
// another text after this terminal one. The final numeric receipt, not A's
// receipt, owns the later fresh native note capture.
public partial class EstimateView
{
    private sealed record ReturnedTerminalNote(DeferredLinkedNoteTail Tail,DeferredLinkedNavigation Navigation,
        IReadOnlyList<DeferredFinancialTail> NumericEntries);
    private sealed record ReturnedTerminalNoteHandoff(ReturnedTerminalNote Reservation,DeferredFinancialDrain Drain,
        DeferredDrainPublication Final,EditableEstimateRow Row,EstimateRow Source,object? Items,long Visit)
    {
        internal DeferredLinkedNoteTransfer? Transfer;
    }
    private ReturnedTerminalNoteHandoff? _returnedTerminalNoteHandoff;
    private bool ReturnedTerminalNotePending=>
        _scopedCellBurst?.DeferredFinancial?.TerminalNote is not null||
        _deferredFinancialReadback?.Tail.TerminalNote is not null||
        _deferredFinancialDrain?.Origin.TerminalNote is not null||
        _returnedTerminalNoteHandoff is not null||_scopedCellBurst?.DeferredLinkedNoteTransfer is {ReturnedTerminal:true};

    private bool TryReturnedTerminalNote(EditableEstimateRow row,out DeferredFinancialTail? origin,
        out SqlNoteWriteBaseline? note,out long copy)
    {
        origin=null;note=null;copy=0;
        bool Refuse(string reason){StartupTrace.Mark("returned_terminal_note_offer_refused_"+reason);return false;}
        if(_deferredLinkedNavigation is not {Mode:"estimate"} nav||!DeferredReturnedParentQuantityCurrent(nav)||
            ReturnedTerminalNotePending||nav.Origin.Following.Count is not (2 or 28)||
            _scopedCellBurst is not {Running:true,Accepted:[var prior],DeferredFinancial:{} head,DeferredLinkedNote:null,
                DeferredLinkedLabel:null,ReverseNoteQty:null,ReverseLabelQty:null,LinkedQuantities:{} series} burst||
            !ReferenceEquals(head,nav.Origin)||head.Reservation is not {Offer.FixedRootOnly:false}||
            _estimate is not {Locked:false,MoneyFromStages:true,SmrMode:"sum"} document||
            _scopedEstimateIdentity is not {} identity||!ReferenceEquals(head.Basis,_scopedEstimateFinancial)||
            identity.Owner!=head.Basis.Original.Identity||!ReferenceEquals(head.Basis.LinkedQuantities,series)||
            !LinkedPhysicalRootEditor(row)||_scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)!=true)
            return Refuse("returned_prefix");
        if(head.Basis.Original.Graph.CachedLinkedTopology is not {} topology||
            topology.Incoming(prior.Id) is not [var priorCopy]||topology.Incoming(row.Id) is not [var child]||
            new[]{prior.Id,priorCopy,(long)row.Id,child}.Distinct().Count()!=4||
            head.Ordered().Any(t=>t.FixedRootOnly||t.Source.Id==row.Id||t.Source.Id==child||t.Copy==row.Id||t.Copy==child))
            return Refuse("native_pair_overlap");
        if(_scopedCells?.Notes.TryGetValue(row.Id,out var displayed)!=true||!displayed.IsIndependentCompanyRootNote||
            displayed.NoteOwner!=head.Basis.Original.Identity||!AddressedNoteNative(head.Basis,row.Id,displayed)||
            row.Source.Note!=(displayed.OriginalNote.Value as string??"")||
            !EstimateEditorPolicy.CellAllowed("note",row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,row.IsAreaSummary,
                false,document.SmrMode=="pos",document.BasisAllowed,_serverConflict,0))
            return Refuse("note_original");
        origin=head;note=displayed;copy=child;
        StartupTrace.Mark("returned_terminal_note_offer_exact");
        return true;
    }

    // The newly admitted returned note is LostFocus TwoWay, not the
    // Explicit quantity editor. Its own unsubmitted Escape restores only
    // that exact field before WPF closes or writes its lost-focus value.
    private bool TryDiscardReturnedTerminalNote(DataGridCellEditEndingEventArgs e)
    {
        if(e.EditAction!=DataGridEditAction.Cancel||!ReferenceEquals(e.Column,NoteColumn)||
            e.Row.Item is not EditableEstimateRow row||_estimateTabDraft is not {Restore:{} restore,Document:{} document} draft||
            _scopedTextEdit is not {PreserveUntouched:true} text||
            GridEditInteraction.FindTextEditor(e.EditingElement) is not {} editor||
            editor.GetBindingExpression(TextBox.TextProperty) is not {} binding||
            binding.ParentBinding.Mode!=System.Windows.Data.BindingMode.TwoWay||
            binding.ParentBinding.UpdateSourceTrigger!=System.Windows.Data.UpdateSourceTrigger.LostFocus||
            binding.ParentBinding.Path?.Path!=nameof(EditableEstimateRow.Note)||
            !TryReturnedTerminalNote(row,out var origin,out var note,out _)||
            _deferredLinkedNavigation is not {} nav||!ReferenceEquals(nav.Origin,origin))return false;
        string original=note!.OriginalNote.Value as string??"";
        var source=row.Source;var items=EstimateGrid.ItemsSource;string raw=editor.Text;
        if(text.InitialInput!=original||source.Note!=original||row.Note!=original&&row.Note!=raw)return false;
        bool Owner()=>ReferenceEquals(nav,_deferredLinkedNavigation)&&ReferenceEquals(draft,_estimateTabDraft)&&ReferenceEquals(text,_scopedTextEdit)&&
            ReferenceEquals(draft.Row,row)&&ReferenceEquals(draft.Column,e.Column)&&ReferenceEquals(draft.Element,e.EditingElement)&&
            ReferenceEquals(draft.Document,document)&&ReferenceEquals(document,_estimate)&&ReferenceEquals(draft.Cursor,_scopedCursor)&&
            draft.Nonce==_scopedReadNonce&&draft.Visit==_scopedEstimateVisit&&ReferenceEquals(text.Row,row)&&
            ReferenceEquals(text.Column,e.Column)&&ReferenceEquals(text.Editor,editor)&&ReferenceEquals(text.Original,note)&&
            text.Contract==_contractId&&text.Nonce==_scopedReadNonce&&text.Connection==_sqlConnectionString&&text.Session==_scopedSession&&
            ReferenceEquals(text.Cursor,_scopedCursor)&&ReferenceEquals(row.Source,source)&&ReferenceEquals(EstimateGrid.ItemsSource,items)&&
            ReferenceEquals(EstimateGrid.CurrentCell.Item,row)&&ReferenceEquals(EstimateGrid.CurrentCell.Column,e.Column)&&
            ReferenceEquals(editor.DataContext,row)&&ReferenceEquals(GridEditInteraction.EditingCellContent(EstimateGrid),e.EditingElement)&&
            ReferenceEquals(editor.GetBindingExpression(TextBox.TextProperty),binding)&&
            ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(row.Id),row);
        bool Ready()=>Owner()&&TryReturnedTerminalNote(row,out var sameOrigin,out var sameNote,out _)&&
            ReferenceEquals(sameOrigin,origin)&&ReferenceEquals(sameNote,note)&&row.Source.Note==original&&
            (row.Note==original||row.Note==raw)&&!ReturnedTerminalNotePending;
        if(!Ready())return false;
        restore(); // exact old field only; never clear another row's pending numeric paint
        if(!Owner())return true; // do not touch replacement created by a synchronous callback
        if(!Ready()||row.Note!=original)return false;
        binding.UpdateTarget(); // prevent a later LostFocus of this exact editor writing discarded text
        if(!Owner())return true;
        if(!Ready()||row.Note!=original||editor.Text!=original)return false;
        _estimateTabDraft=null;EndScopedTextEdit();
        StartupTrace.Mark("returned_terminal_note_cancel_exact");
        return true;
    }

    private bool ReserveReturnedTerminalNote(EditableEstimateRow row,string input,Func<bool>? editorCurrent)
    {
        if(!TryReturnedTerminalNote(row,out var origin,out var note,out var copy)||editorCurrent?.Invoke()!=true||
            _deferredLinkedNavigation is not {} nav||!ReferenceEquals(nav.Origin,origin)||
            _scopedEstimateIdentity is not {} identity||_scopedTextEdit is not {} edit||
            !ReferenceEquals(edit.Row,row)||!ReferenceEquals(edit.Column,NoteColumn)||Field(edit.Column)!="note"||
            !ReferenceEquals(edit.Original,note)||!ReferenceEquals(edit.Cursor,origin!.Basis.Cursor)||
            edit.Session!=_scopedSession||edit.Contract!=_contractId||edit.Nonce!=_scopedReadNonce||edit.Connection!=_sqlConnectionString||
            !ReferenceEquals(edit.Editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(EstimateGrid)))||
            !ReferenceEquals(EstimateGrid.CurrentCell.Item,row)||!ReferenceEquals(EstimateGrid.CurrentCell.Column,edit.Column)||
            !ReferenceEquals(edit.Editor.DataContext,row)||
            edit.Editor.GetBindingExpression(TextBox.TextProperty) is not {} binding||
            binding.ParentBinding.Mode!=System.Windows.Data.BindingMode.TwoWay||
            binding.ParentBinding.UpdateSourceTrigger!=System.Windows.Data.UpdateSourceTrigger.LostFocus||
            binding.ParentBinding.Path?.Path!=nameof(EditableEstimateRow.Note)||
            (row.Note!=(note!.OriginalNote.Value as string??"")&&row.Note!=input))return false;
        try
        {
            var desired=note!.DesiredFromInput(input);
            if(desired.Equals(note.OriginalNote))return true;
            // Freeze the exact accepted tail objects, in FIFO order. The
            // anchor is not a tail entry; its existing receipt owner remains
            // mandatory. Later collection may not substitute, append or drop
            // a numeric slot before handing this single note to its writer.
            var entries=origin.Ordered().ToArray();
            if(entries.Length is not (3 or 29)||!ReferenceEquals(entries[0],origin)||
                entries.Distinct(ReferenceEqualityComparer.Instance).Count()!=entries.Length||
                !TryReturnedTerminalNote(row,out var exactOrigin,out var exactNote,out var exactCopy)||
                !ReferenceEquals(exactOrigin,origin)||!ReferenceEquals(exactNote,note)||exactCopy!=copy||
                !entries.SequenceEqual(origin.Ordered(),ReferenceEqualityComparer.Instance))return false;
            var burst=origin.Burst;
            var tail=new DeferredLinkedNoteTail(burst,origin.Basis,identity,burst.Accepted.Single(),row,row.Source,copy,note,
                EstimateGrid.ItemsSource,_scopedEstimateVisit,_scopedSession,input,desired,_cellRecovery.Begin([row.Id],"note",input,row.Source.Name));
            origin.TerminalNote=new(tail,nav,Array.AsReadOnly(entries)); // no ticket; normal WPF note binding still owns its accepted preview
            StartupTrace.Mark("returned_terminal_note_reserved");
            return true;
        }
        catch(Exception ex){SetStatus(ex.Message,true);return false;}
    }

    // Only the same physical note and its unchanged native source may
    // receive a presentation on a newly published numeric document.
    private EditableEstimateRow? ReturnedTerminalNoteDisplay(ReturnedTerminalNote reservation,ScopedFinancialBasis basis)
    {
        var tail=reservation.Tail;var nav=reservation.Navigation;
        if(!ReferenceEquals(nav,_deferredLinkedNavigation)||!DeferredNavigationSessionCurrent(nav)||!nav.Visits.Current||
            nav.Mode!="estimate"||!EstimateTablePanel.IsVisible||_visibleEstimateMode!="estimate"||
            tail.Visit!=_scopedEstimateVisit||tail.Session!=_scopedSession||
            tail.Burst.Nonce!=_scopedReadNonce||tail.Burst.Connection!=_sqlConnectionString||
            !ReferenceEquals(basis,_scopedEstimateFinancial)||basis.Original.Identity!=tail.Opening.Original.Identity||
            !basis.Cursor.IsCompletedContinuationOf(tail.Opening.Cursor)||
            basis.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(tail.Source.Id) is not [var copy]||copy!=tail.Copy||
            RowViewIndex.ByPositionId.GetValueOrDefault(tail.Source.Id) is not {} row||!LinkedPhysicalRootEditor(row)||
            row.Source.Id!=tail.Source.Id||row.Source.SystemId!=tail.Source.SystemId||row.Source.Name!=tail.Source.Name||
            row.Source.Unit!=tail.Source.Unit||row.Source.Note!=tail.Source.Note||
            _scopedCells?.Notes.TryGetValue(row.Id,out var current)!=true||!current.IsIndependentCompanyRootNote||
            !SqlPlainPositionRead.SameIdentity(current,tail.Note)||!current.OriginalNote.Equals(tail.Note.OriginalNote)||
            !current.DesiredFromInput(tail.Input).Equals(tail.Desired)||!AddressedNoteNative(basis,row.Id,current))return null;
        return row;
    }
    private void RepaintReturnedTerminalNote(DeferredFinancialTail origin,ScopedFinancialBasis basis)
    {
        if(origin.TerminalNote is not {} reservation)return;
        if(ReturnedTerminalNoteDisplay(reservation,basis) is not {} row||
            row.Note!=reservation.Tail.Source.Note&&row.Note!=reservation.Tail.Input)
        {RejectReturnedTerminalNote(origin,"Terminal note lost its unchanged native display after numeric publication.");return;}
        row.Note=reservation.Tail.Input;
        StartupTrace.Mark("returned_terminal_note_numeric_publication_paint");
    }
    private void RejectReturnedTerminalNote(DeferredFinancialTail origin,string error)
    {
        if(origin.TerminalNote is not {} reservation)return;
        origin.TerminalNote=null;
        RejectReturnedTerminalNote(reservation,error);
    }
    private void RejectReturnedTerminalNote(ReturnedTerminalNote reservation,string error)
    {
        var tail=reservation.Tail;
        if(_scopedEstimateFinancial is {} basis&&ReturnedTerminalNoteDisplay(reservation,basis) is {} row&&row.Note==tail.Input)
            row.Note=tail.Note.OriginalNote.Value as string??"";
        // Do not call the legacy A-only rejection helper: it can restore a
        // detached old row. Only the exact current mounted row above is ours.
        _cellRecovery.RecordFailure(tail.Recovery,false,error);ScheduleCellRecoveryReport();
        StartupTrace.Mark("returned_terminal_note_definite_unsent");
    }

    // Every numeric slot was actually dispatched and verified before this
    // call; still require the final reference-bound exact publication and
    // its actual confirmed own native receipt. This is the barrier transfer.
    private void StageReturnedTerminalNote(DeferredFinancialDrain drain)
    {
        if(drain.Origin.TerminalNote is not {} reservation)return;
        if(_returnedTerminalNoteHandoff is not null||drain.Next!=drain.Entries.Count-1||
            !ReferenceEquals(reservation.Navigation.Origin,drain.Origin)||reservation.NumericEntries.Count is not (3 or 29)||
            !drain.Entries.SequenceEqual(reservation.NumericEntries,ReferenceEqualityComparer.Instance)||
            _scopedEstimateFinancial is not {} basis||!DeferredDrainPublishedCurrent(drain,basis)||
            drain.Published is not {} final||!ReferenceEquals(final.Load.Financial,basis)||
            ReturnedTerminalNoteDisplay(reservation,basis) is not {} row||row.Note!=reservation.Tail.Input||
            HasActiveEstimateEdit()||HasCellRecovery||_scopedCells is null)
        {RejectReturnedTerminalNote(drain.Origin,"Terminal note lost its exact final numeric publication.");return;}
        _returnedTerminalNoteHandoff=new(reservation,drain,final,row,row.Source,EstimateGrid.ItemsSource,_scopedEstimateVisit);
        drain.Origin.TerminalNote=null;
        StartupTrace.Mark("returned_terminal_note_final_numeric_publication");
    }

    private bool OwnsReturnedTerminalNoteDispatch(DeferredLinkedNoteTransfer? transfer)=>
        transfer is {ReturnedTerminal:true}&&_returnedTerminalNoteHandoff is {} h&&ReferenceEquals(h.Transfer,transfer)&&
        ReferenceEquals(h.Reservation.Tail,transfer.Tail)&&transfer.Owner();

    private async Task DrainReturnedTerminalNoteAsync(ReturnedTerminalNoteHandoff h)
    {
        var reservation=h.Reservation;var tail=reservation.Tail;
        var basis=h.Final.Load.Financial!;var doc=h.Final.Load.Estimate!;var cursor=h.Final.Load.ScopedCursor!;
        var row=h.Row;var kinds=_scopedFeedKinds;var nav=reservation.Navigation;
        bool Owner()=>ReferenceEquals(nav,_deferredLinkedNavigation)&&DeferredNavigationSessionCurrent(nav)&&nav.Visits.Current&&
            nav.Mode=="estimate"&&_visibleEstimateMode=="estimate"&&EstimateTablePanel.IsVisible&&h.Visit==_scopedEstimateVisit&&
            ReferenceEquals(doc,_estimate)&&ReferenceEquals(basis,_scopedEstimateFinancial)&&ReferenceEquals(cursor,_scopedCursor)&&
            ReferenceEquals(cursor,_scopedIdentityCursor)&&ReferenceEquals(h.Final.Load.IdentityCells,_scopedEstimateIdentity)&&
            ReferenceEquals(h.Items,EstimateGrid.ItemsSource)&&ReferenceEquals(row.Source,h.Source)&&
            ReferenceEquals(ReturnedTerminalNoteDisplay(reservation,basis),row)&&row.Note==tail.Input;
        bool Current()=>ReferenceEquals(h,_returnedTerminalNoteHandoff)&&Owner()&&!HasActiveEstimateEdit()&&!HasCellRecovery&&
            _deferredFinancialDrain is null&&_deferredFinancialReadback is null&&_scopedCellBurst is null&&
            !_serverConflict&&_saveError is null&&_scopedUnresolved is null&&_scopedQueue?.Blocked!=true&&!_scopedWritePending&&
            Volatile.Read(ref _pendingWrites)==0&&ScopedQueuePending==0&&!_saveAwaitingReadback&&!_refreshing&&_reloadCancellation is null&&
            !_estimateReadbackPublicationPending&&_publishedEstimateRevision==_serverRevision&&
            _scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,h.Final.Command)&&
            ReferenceEquals(_scopedUndo[^1].Result.Receipt,h.Final.Receipt)&&
            SqlWriteReceipt.IsConfirmed(_scopedSession,h.Final.Command.Intent,_scopedUndo[^1].Result);
        DeferredLinkedNoteTransfer? transfer=null;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Terminal note lost final numeric owner.");
            var native=await SqlFeedSnapshot.RunOwnedSchema32Async(tail.Burst.Connection,tail.Burst.Nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor,sealLinkedRead:true);
                if(checkpoint.HistoryLost||!checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)||
                    kinds is null||!checkpoint.EnabledKinds.SetEquals(kinds)||!checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind))return null;
                var fresh=SqlFinancialGraphOriginal.Capture(conn,tx,basis.Original.Identity.ContractId,tail.Burst.Nonce,estimateCells:true,token:ct,sealLinkedRead:true);
                if(fresh.Identity!=basis.Original.Identity||!SqlLinkedFinancialGraph.Same(fresh.Graph,basis.Original.Graph)||
                    !fresh.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx)||fresh.Graph.LinkedTopology(ct).Incoming(tail.Source.Id) is not [var copy]||copy!=tail.Copy)return null;
                var note=SqlPlainPositionRead.ReadSchema32Notes(conn,tx,[(fresh.Identity.ContractId,(long)tail.Source.Id)],ct,field:"note",estimateScalarOnly:true).SingleOrDefault();
                if(note is null||!note.IsIndependentCompanyRootNote||!SqlPlainPositionRead.SameIdentity(note,tail.Note)||
                    !note.OriginalNote.Equals(tail.Note.OriginalNote)||!note.DesiredFromInput(tail.Input).Equals(tail.Desired)||
                    SqlFinancialGraphCommand.AddressedPurchase.Capture(conn,tx,fresh,tail.Source.Id) is not {} proof||!proof.MatchesNoteNative(fresh,note))return null;
                using var command=new SqlCommand("SELECT TOP (2) id FROM dbo.positions WHERE stage_src=@root ORDER BY id",conn,tx);
                command.Parameters.Add("@root",System.Data.SqlDbType.BigInt).Value=tail.Source.Id;
                using var cancel=SqlReadCancellation.Register(command,ct);
                using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,ct);
                return reader.Read()&&reader.GetInt64(0)==tail.Copy&&!reader.Read()?note:null;
            },CancellationToken.None);
            if(native is null||!Current()||!AddressedNoteNative(basis,tail.Source.Id,native)||
                _scopedCells?.Notes.TryGetValue(tail.Source.Id,out var shown)!=true||!SqlPlainPositionRead.SameIdentity(shown,native)||
                !shown.OriginalNote.Equals(native.OriginalNote))throw new SqlWriteDependencyException("Terminal note native role changed.");
            transfer=new(tail,native,Owner,ReturnedTerminal:true);h.Transfer=transfer;
            // Keep the sidecar barrier installed until the one addressed
            // queue has actually adopted the exact transfer and started.
            if(!QueueCompanyRow(row,row.Id,row.Source.Name,tail.Input,basis,null,addressedNote:native,deferredNote:transfer))
                throw new SqlWriteDependencyException("Terminal note transfer refused.");
            if(_scopedCellBurst is not {AddressedPurchaseLane:true,Running:true,CompanyRows:{} roots} adopted||
                !ReferenceEquals(adopted.DeferredLinkedNoteTransfer,transfer)||!roots.SetEquals([tail.Source.Id]))
                throw new SqlWriteDependencyException("Terminal note queue adoption unverified.");
            if(!ReferenceEquals(_returnedTerminalNoteHandoff,h))
                throw new SqlWriteDependencyException("Terminal note handoff retired during queue adoption.");
            _returnedTerminalNoteHandoff=null;
            StartupTrace.Mark("returned_terminal_note_transferred");
        }
        catch(Exception ex)
        {
            if(ReferenceEquals(_returnedTerminalNoteHandoff,h))_returnedTerminalNoteHandoff=null;
            if(transfer is not null&&_scopedCellBurst is {AddressedPurchaseLane:true,CompanyRows:{} adoptedRoots} adopted&&
                ReferenceEquals(adopted.DeferredLinkedNoteTransfer,transfer)&&adoptedRoots.SetEquals([tail.Source.Id])&&
                ReferenceEquals(adopted.Document,doc)&&ReferenceEquals(adopted.Cursor,cursor)&&
                adopted.Nonce==tail.Burst.Nonce&&adopted.Connection==tail.Burst.Connection)
            {
                _serverConflict=true;_saveError??="Terminal note transfer outcome requires reconciliation.";
                _cellRecovery.RecordFailure(tail.Recovery,true,ex.Message);ScheduleCellRecoveryReport();
                if(Owner())RequestRefresh();
                return;
            }
            RejectReturnedTerminalNote(reservation,ex.Message);
            UpdateUndoButtons();if(!HasScopedCloseBarrier&&!_serverConflict&&_saveError is null)DetachSaveCloseGuard();
            CompleteDeferredLinkedNavigation();
        }
    }
}
