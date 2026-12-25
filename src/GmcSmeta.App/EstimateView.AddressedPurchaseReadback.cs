using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static bool AddressedNoteNative(ScopedFinancialBasis basis,long id,SqlNoteWriteBaseline native) =>
        native.ProtocolEpoch==basis.Cursor.ProtocolEpoch && SqlFinancialGraphCommand.AddressedNoteNative(basis.Original,id,native);

    private long? AddressedInputTarget(ScopedFinancialBasis basis,SqlWritePreparedCommand prepared)
    {
        if(prepared.Adapter is SqlFinancialGraphCommand graph) return graph.AddressedPurchaseTarget(basis.Original);
        return prepared.Adapter is SqlSchema32NoteCommand note && ReferenceEquals(note.Intent,prepared.Intent)
            ? SqlFinancialGraphCommand.AddressedNoteTarget(basis.Original,note,_scopedCells?.Notes) : null;
    }

    private bool OwnAddressedInput(ScopedCellBurst burst,ScopedFinancialBasis basis,ScopedCellInput a) =>
        OwnCellReceipt(burst,a) && a.ConfirmedReceipt is {} own && AddressedInputTarget(basis,a.Command)==a.Id &&
        (a.Command.Adapter is SqlFinancialGraphCommand graph && a.Field=="purchase_price" &&
             graph.OwnAddressedPurchase(basis.Original,own,_scopedSession)?.Target.Id==a.Id ||
         a.Command.Adapter is SqlSchema32NoteCommand note && a.Field=="note" &&
             SqlFinancialGraphCommand.OwnAddressedNote(basis.Original,note,own,_scopedSession,_scopedCells?.Notes)?.Target.Id==a.Id);

    // Called only for this lane. Freeze actual submission order, not dictionary order;
    // a refused, unresolved or displaced ticket can neither replace its read nor prove it.
    private bool ExactAddressedInputPrefix(ScopedCellBurst burst)
    {
        if (!burst.AddressedPurchaseLane || burst.CostTabOwner is not null &&
            (!CostAddressedPurchaseOwnerCurrent(burst) || burst.Accepted.Any(a=>a.Field!="purchase_price")) || burst.Arrival is not null ||
            !burst.Preparation.IsCompletedSuccessfully || burst.CompanyRows is not {} ids || burst.Pending.Count!=0 ||
            ids.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || ids.Count!=burst.Accepted.Count ||
            ids.Count!=_scopedCellReadbacks.Count || burst.Next!=ids.Count || _scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch ||
            !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            _scopedEstimateFinancial is not {} basis || !ReferenceEquals(basis.Cursor,burst.Cursor) ||
            basis.Original.FixtureNonce!=burst.Nonce || basis.Original.Identity.ContractId!=_contractId ||
            basis.Original.Identity.ObjectId!=_objectId) return false;
        var seen=new HashSet<long>();
        bool exact=burst.Accepted.All(a=>ids.Contains(a.Id) && seen.Add(a.Id) && OwnAddressedInput(burst,basis,a));
        if(burst.CostTabOwner is not null)StartupTrace.Mark(exact?"addressed_cost_prefix_receipts_exact":"addressed_cost_prefix_receipts_refused");
        return exact;
    }

    // BeginningEdit still needs the mounted row's exact native candidate (AddressedPurchaseEditorReady).
    // Only the lease of *our pending read*, before publication, can be consumed by that editor.
    private bool CanBeginAddressedPurchaseReadback(ScopedCellBurst burst,long id,string mode) =>
        burst.AddressedPurchaseLane && burst.CompanyRows is {} ids && !ids.Contains(id) &&
        (mode=="estimate" ? burst.CostTabOwner is null :
            mode is ("materials" or "summary") && CostAddressedPurchaseOwnerCurrent(burst)) &&
        _inputReadback is {} lease && lease.Mode==mode && ReferenceEquals(lease.Burst,burst) &&
        lease.Count==ids.Count && InputVisitCurrent(lease) && _scopedEstimateFinancial?.Original.AddressedPurchases?.ContainsKey(id)==true &&
        CanContinueInputReadback(lease.Request,lease.Read,burst);

    // Extend only this exact reserved FIFO (both while a writer is running and
    // after an owned read was canceled). Same physical roots and *any* conflicting
    // domain scopes remain blocked, even if the labels happen to differ.
    private bool CanAppendAddressedInputs(ScopedCellBurst burst,SqlWritePreparedCommand next) =>
        burst is {AddressedPurchaseLane:true,Arrival:null,CompanyRows:{} ids} &&
        (burst.CostTabOwner is null ? _visibleEstimateMode=="estimate" :
            next.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:true} && CostAddressedPurchaseOwnerCurrent(burst) &&
            (burst.SupersededOwnRead is null || burst.SupersededOwnRead.Mode==_visibleEstimateMode)) &&
        _scopedEstimateFinancial is {} basis && ReferenceEquals(basis.Cursor,burst.Cursor) &&
        basis.Original.FixtureNonce==burst.Nonce && next.FixtureNonce==burst.Nonce &&
        ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
        AddressedInputTarget(basis,next) is long id && ids.Contains(id) &&
        burst.Accepted.All(a=>a.Id!=id && a.Command.Intent.OperationId!=next.Intent.OperationId &&
            a.Command.FixtureNonce==burst.Nonce && ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            AddressedInputTarget(basis,a.Command)==a.Id && PendingOrConfirmedPrice(a) &&
            !a.Command.DomainScope.ConflictsWith(next.DomainScope)) &&
        (burst.SupersededOwnRead is not {} lease ||
            InputVisitCurrent(lease) && lease.Count>0 && burst.Accepted.Count>=lease.Count &&
            burst.Accepted.Take(lease.Count).All(a=>OwnAddressedInput(burst,basis,a)));

    private static (CompanyScalarSparse Sparse,ScopedCells Cells)? TryReadOwnAddressedPurchaseSparse(
        SqlConnection conn,SqlTransaction tx,string nonce,int contract,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        SqlWriteFeedCursor cursor,CellReadback sparse,SqlEstimateIdentityOriginal? identity,ScopedFinancialBasis? prior,
        Guid session,CancellationToken token,bool history=false,bool allowSummaryAreaPurchase=false)
    {
        bool noteOnly=SqlFinancialGraphCommand.IsSingleAddressedNoteReadback(sparse.Writes);
        if ((!sparse.Writes.Any(w=>w.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:true}) && !noteOnly) ||
            noteOnly && !sparse.Document.MoneyFromStages || prior is null || !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) ||
            !cursor.IsCompletedContinuationOf(floor) || prior.Original.FixtureNonce!=nonce ||
            prior.Original.Identity.ContractId!=contract || identity is not {EstimateCells:true} ||
            identity.Nonce!=nonce || identity.Owner!=prior.Original.Identity ||
            sparse is not {Journal:null,Expense:null,HeaderOriginal:null,MixedTotals:null,Structure:null} ||
            sparse.Document.ContractId!=contract || sparse.Document.Locked || sparse.Document.Form!=identity.Owner.Form)
        { StartupTrace.Mark("addressed_purchase_sparse_owner_refused"); return null; }
        try
        {
            if (SqlFinancialGraphCommand.ReadOwnAddressedPurchaseSeries(conn,tx,prior.Original,floor,page,sparse.Writes,session,token,history:history,notes:sparse.Cells.Notes) is not {} verified)
            { StartupTrace.Mark("addressed_purchase_sparse_native_refused"); return null; }
            if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,token,renameAndOrder:true)!=identity.Owner)
            { StartupTrace.Mark("addressed_purchase_sparse_header_refused"); return null; }
            var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
            var document=sparse.Document;
            if (metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null} ||
                metadata.Id!=contract || metadata.ObjectId!=identity.Owner.ObjectId || metadata.CompanyId!=identity.Owner.CompanyId ||
                metadata.Title!=document.Title || metadata.KindTitle!=document.KindTitle || metadata.KpPhase!=document.KpPhase)
            { StartupTrace.Mark("addressed_purchase_sparse_metadata_refused"); return null; }
            return ProjectOwnPurchaseReadback(sparse,identity,prior,metadata,cursor,verified.Original,verified.Values,
                verified.Operations,verified.Notes,(old,native)=>
                    verified.Original.AddressedPurchases?.TryGetValue(old.Id,out var proof)==true &&
                    proof.MatchesDisplay(verified.Original,old.Id,old.SystemId,old.Name,old.Unit),
                token,allowSummaryAreaPurchase);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;} // stale evidence: use the canonical complete reader, never retry COMMIT
    }

    // Shared receipt-bound plan display: changing only an internal purchase
    // price does not change client sums, topology, or stage allocation. Keep
    // the same canonical display and update only the proven affected roots.
    private static (CompanyScalarSparse Sparse,ScopedCells Cells)? ProjectOwnPurchaseReadback(
        CellReadback sparse,SqlEstimateIdentityOriginal identity,ScopedFinancialBasis prior,DocRow metadata,
        SqlWriteFeedCursor cursor,SqlFinancialGraphOriginal terminal,IReadOnlyDictionary<long,SqlWriteAppliedChange> values,
        IReadOnlySet<Guid> operations,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? noteValues,
        Func<EstimateRow,SqlEstimateIdentityOriginal.Row,bool> matchesDisplay,CancellationToken token,bool allowSummaryAreaPurchase=false,Func<long,SqlNoteWriteBaseline,bool>? noteNative=null)
    {
        var document=sparse.Document;var contract=document.ContractId;
        var rows=document.Rows.ToArray();
        var positions=document.PositionsInOrder.ToArray();
        int p=0,applied=0,appliedNotes=0;
        Dictionary<(long Id,string Field),SqlScopedNumericCell>? numbers=null;
        Dictionary<long,SqlNoteWriteBaseline>? notes=null;
        for(int i=0;i<rows.Length;i++)
        {
            var old=rows[i];
            if(old.IsSystem) continue;
            if(p>=positions.Length || !ReferenceEquals(positions[p],old))
            { StartupTrace.Mark("addressed_purchase_sparse_order_refused"); return null; }
            if(values.TryGetValue(old.Id,out var value))
            {
                token.ThrowIfCancellationRequested();
                // An area root is only reachable through the exact mounted Summary
                // purchase route. Its verified native delta is purchase_price only:
                // the area/component operands, client amounts and raw formulas stay intact.
                // Never widen the estimate/Materials editor or admit another graph effect.
                if(old.IsSub || old.OutOfKp || old.IsAreaSummary && !allowSummaryAreaPurchase || old.ParentPositionId is not null)
                { StartupTrace.Mark("addressed_purchase_sparse_row_shape_refused"); return null; }
                if(!identity.Rows.TryGetValue(old.Id,out var native) || native is not {Parent:null,StageSource:null,Outside:false} ||
                    native.System!=old.SystemId || native.Purchase.Value is not null ||
                    old.IsAreaSummary!=SqlEstimateIdentityOriginal.Summary(native))
                { StartupTrace.Mark("addressed_purchase_sparse_row_identity_refused"); return null; }
                if(!matchesDisplay(old,native))
                { StartupTrace.Mark("addressed_purchase_sparse_row_proof_refused"); return null; }
                if(value.Target!=new SqlWriteTarget(SqlWriteEntity.Position,old.Id,"purchase_price") ||
                    old.PurchasePrice!=(value.Before.Value is double prev ? Money.FromDouble(prev) : (decimal?)null) ||
                    value.After.Value is not (null or double))
                { StartupTrace.Mark("addressed_purchase_sparse_row_price_refused"); return null; }
                var nextRow=(old with {PurchasePrice=value.After.Value is double next ? Money.FromDouble(next) : null})
                    .ConfirmUnchangedSaleReadback(old,prior.Original.Graph,terminal.Graph);
                if(nextRow is null) { StartupTrace.Mark("addressed_purchase_sparse_native_sale_refused"); return null; }
                rows[i]=positions[p]=nextRow;
                applied++;
                if(sparse.Cells.Numbers.TryGetValue((old.Id,"purchase_price"),out var cell))
                {
                    if(cell.Field!=SqlPositionNumericField.PurchasePrice || cell.ContractId!=contract ||
                        cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || cell.PositionId!=old.Id ||
                        cell.FormulaEvidence.Value is not null || !cell.Value.Equals(value.Before))
                    { StartupTrace.Mark("addressed_purchase_sparse_number_refused"); return null; }
                    (numbers??=new(sparse.Cells.Numbers))[(old.Id,"purchase_price")]=
                        new(cell.Identity,cell.Field,value.After,cell.FormulaEvidence);
                }
            }
            else if(noteValues?.TryGetValue(old.Id,out var note)==true)
            {
                if(old.IsSub || old.OutOfKp || old.IsAreaSummary || old.ParentPositionId is not null ||
                    !identity.Rows.TryGetValue(old.Id,out var native) || native is not {Parent:null,StageSource:null,Outside:false} ||
                    native.System!=old.SystemId || SqlEstimateIdentityOriginal.Summary(native) ||
                    !sparse.Cells.Notes.TryGetValue(old.Id,out var original) ||
                    old.Note!=(original.OriginalNote.Value as string??"") ||
                    !(noteNative?.Invoke(old.Id,original)??AddressedNoteNative(prior,old.Id,original)) ||
                    !(noteNative?.Invoke(old.Id,note)??AddressedNoteNative(prior,old.Id,note)))
                    { StartupTrace.Mark("addressed_purchase_sparse_note_refused"); return null; }
                var nextRow=(old with {Note=note.OriginalNote.Value as string??""})
                    .ConfirmUnchangedSaleReadback(old,prior.Original.Graph,terminal.Graph);
                if(nextRow is null) { StartupTrace.Mark("addressed_note_sparse_native_sale_refused"); return null; }
                rows[i]=positions[p]=nextRow;
                (notes??=new(sparse.Cells.Notes))[old.Id]=note;
                appliedNotes++;
            }
            p++;
        }
        if(applied!=values.Count || appliedNotes!=(noteValues?.Count??0) || p!=positions.Length)
        { StartupTrace.Mark("addressed_purchase_sparse_count_refused"); return null; }
        return (new(document with {Rows=rows,PositionsInOrder=positions},metadata,identity,new(cursor,terminal),operations),
            numbers is null && notes is null ? sparse.Cells : sparse.Cells with
            { Numbers=numbers is null?sparse.Cells.Numbers:numbers,Notes=notes is null?sparse.Cells.Notes:notes });

    }
}
