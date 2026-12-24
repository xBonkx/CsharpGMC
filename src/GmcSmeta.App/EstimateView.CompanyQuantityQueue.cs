using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CompanyQuantityAvailable(long id,string mode)=>CompanyRowAvailable(id,mode,addressed:false);
    private bool CompanyRowAvailable(long id, string mode,bool addressed) =>
        (addressed ? !_inlineStagesOn && _doc is { Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null } &&
            _estimate is { Locked:false } : OrdinaryEstimateMoneyOwner) && _estimate is { } document && _visibleEstimateMode == mode &&
        (_scopedCellBurst is null ? ScopedEstimateReady(document) :
            _scopedCellBurst is { CompanyRows: { } rows } burst && burst.AddressedPurchaseLane==addressed &&
            (burst.Running || _saveAwaitingReadback && burst.Next == burst.Accepted.Count &&
                burst.Preparation.IsCompletedSuccessfully && burst.Accepted.All(a => OwnCellReceipt(burst,a))) &&
            rows.Count < SqlWriteQueueMode.MaxPendingCommands && !rows.Contains(id) &&
            (ScopedCellBurstCurrent(burst, mode == "estimate" ? null : mode) ||
                addressed && mode=="estimate" && CanBeginAddressedPurchaseReadback(burst,id)));

    private bool CompanyEstimateQuantity(EditableEstimateRow row) =>
        !row.IsGroup && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp &&
        _scopedEstimateIdentity is { Owner: { CompanyId: > 0, AgreementId:null, StageOf:null } } identity &&
        !identity.HasChildren(row.Id) && identity.Rows.TryGetValue(row.Id, out var native) &&
        native is { Parent:null, StageSource:null, Outside:not true } &&
        NeedsIdentityQuantity(row.Id) && CompanyQuantityAvailable(row.Id, "estimate");

    private bool AddressedPurchaseEditorReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,out SqlFinancialGraphCommand.AddressedPurchase? proof)
    {
        basis=_scopedEstimateFinancial;proof=null;
        return !row.IsSystem && !row.IsGroup && !row.IsVirtual && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp &&
            RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) && ReferenceEquals(displayed,row) && FinancialBasisCurrent(basis,_scopedCursor) &&
            basis!.Original.AddressedPurchases?.TryGetValue(row.Id,out proof)==true &&
            proof.MatchesDisplay(basis.Original,row.Id,row.Source.SystemId,row.Source.Name,row.Source.Unit) &&
            CompanyRowAvailable(row.Id,"estimate",addressed:true);
    }
    // The linked owner already captured both exact native originals in one Snapshot.
    // Reuse the same bounded reservation lane for its note on a DIFFERENT root.
    private bool AddressedNoteEditorReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,out SqlNoteWriteBaseline? note)
    {
        note=null;
        return AddressedPurchaseEditorReady(row,out basis,out _) &&
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
            _scopedCells?.Notes.TryGetValue(row.Id,out note)==true &&
            AddressedNoteNative(basis!,row.Id,note) &&
            row.Source.Note==(note.OriginalNote.Value as string??"") &&
            EstimateEditorPolicy.CellAllowed("note",row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,
                row.IsAreaSummary,false,_estimate!.SmrMode=="pos",_estimate.BasisAllowed,_serverConflict,0);
    }

    // Reserve the cell on the dispatcher before building its native command. Only
    // the existing SQL FIFO writes. The reader waits for all reserved inputs.
    private bool QueueCompanyQuantity(object row,long id,string name,string input,ScopedFinancialBasis? basis) =>
        QueueCompanyRow(row,id,name,input,basis,null);
    private bool QueueCompanyRow(object row, long id, string name, string input, ScopedFinancialBasis? basis,SqlFinancialGraphCommand.AddressedPurchase? addressed,Func<bool>? costOwner=null,Func<Action<PendingCellOutcome>?>? costPreview=null,Func<SqlWritePreparedCommand,Action<PendingCellOutcome>?>? costPreparedPreview=null,
        SqlNoteWriteBaseline? addressedNote=null)
    {
        var mode = _visibleEstimateMode;
        bool addressedLane=addressed is not null || addressedNote is not null;
        var field=addressedNote is not null ? "note" : addressed is null ? "qty" : "purchase_price";
        if (!CompanyRowAvailable(id,mode,addressedLane) || _estimate is not { } doc || _scopedCursor is not { } cursor ||
            _scopedReadNonce is not { } nonce || !addressedLane && string.IsNullOrWhiteSpace(input) ||
            addressed is not null && mode!="estimate" && (costOwner is null || costPreview is null || !costOwner()) ||
            addressedNote is not null && (addressed is not null || mode!="estimate" || row is not EditableEstimateRow ||
                basis is null || !AddressedNoteNative(basis,id,addressedNote))) return false;
        var session = _scopedSession;
        var identity = _scopedEstimateIdentity;
        var grid = row is MaterialsRow ? MaterialsGrid : row is SummaryRow ? SummaryGrid : EstimateGrid;
        if (grid is null) return false;
        var source = grid.ItemsSource;
        var noteCells=_scopedCells;
        bool Owner() => ReferenceEquals(source, grid.ItemsSource) && ReferenceEquals(identity, _scopedEstimateIdentity) &&
            (addressedNote is null || ReferenceEquals(noteCells,_scopedCells)) &&
            (addressedLane ? ReferenceEquals(basis,_scopedEstimateFinancial) && (mode=="estimate" || costOwner?.Invoke()==true) :
                ReferenceEquals(basis, mode == "summary" ? _scopedSummaryFinancial : mode == "materials" ? _scopedMaterialsFinancial : null));
        var burst = _scopedCellBurst ?? new ScopedCellBurst(doc, cursor, nonce, _sqlConnectionString, null)
            { CompanyRows = new(), AddressedPurchaseLane=addressedLane, CostTabOwner = mode=="estimate" ? null : Owner };
        var queue = GetOrCreateScopedQueue(burst.Connection, cursor.ProtocolEpoch);
        // The existing TwoWay WPF note binding publishes the text at Enter. Keep
        // its exact original for a definitive refusal; unknown COMMIT still reconciles.
        Action<PendingCellOutcome>? preview = row is EditableEstimateRow kp
            ? addressedNote is not null ? outcome =>
            {
                if(outcome==PendingCellOutcome.Rejected && ReferenceEquals(doc,_estimate) &&
                    Owner() && _rows.Contains(kp) && kp.Note==input)
                    kp.Note=addressedNote.OriginalNote.Value as string??"";
            } : BeginScopedPricePreview(kp,field,input)
            : addressed is not null ? costPreview?.Invoke() : BeginCostTabQuantityPreview(row,input);
        if(addressedLane && preview is null)return false;
        var recovery = _cellRecovery.Begin([id],field,input,name);
        _scopedCellBurst = burst;
        burst.CompanyRows!.Add(id);
        burst.Preparation = Prepare(burst.Preparation);
        if (!burst.Running) StartCellBurst(burst,queue);
        return true;

        async Task Prepare(Task prior)
        {
            await Task.Yield();
            try
            {
                await prior;
                var original = basis?.Original;
                if (!addressedLane && burst.Accepted.LastOrDefault() is { } previous)
                {
                    var receipt = await previous.Completion;
                    if (receipt.ScopedResult is not { } result ||
                        !SqlWriteReceipt.IsConfirmed(session,previous.Command.Intent,result))
                        throw new SqlWriteDependencyException("Предыдущая запись не подтверждена.");
                    // The graph compares the entire original. Advance only through our exact receipt.
                    if (original is not null)
                        original = ((SqlFinancialGraphCommand)previous.Command.Adapter).Advance(session,result);
                }
                var prepared = await Task.Run(() =>
                {
                    if(addressedNote is not null)
                    {
                        var note=SqlSchema32NoteCommand.Create(nonce,addressedNote,Guid.NewGuid(),session,input);
                        return SqlWriteExecutor.Prepare(note.Intent,note);
                    }
                    if(addressed is not null)
                    {
                        var purchase=SqlFinancialGraphCommand.CreateAddressedPurchase(original!,addressed,input,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(purchase.Intent,purchase);
                    }
                    if (original is null)
                    {
                        var cell = SqlEstimateIdentityCommand.Create(identity!,"qty",[id],input,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(cell.Intent,cell);
                    }
                    var graph = SqlFinancialGraphCommand.CreateDirectCompanyQuantity(original,id,input,Guid.NewGuid(),session);
                    return SqlWriteExecutor.Prepare(graph.Intent,graph);
                });
                if (!Owner() || !ScopedCellBurstCurrent(burst,mode=="estimate" ? null : mode, reserved:true) ||
                    !ScopedQueueIntentCurrent(prepared,burst.Connection,nonce,cursor.ProtocolEpoch) ||
                    addressedLane && mode=="estimate" && burst.SupersededOwnRead is null && !CanAppendAddressedInputs(burst,prepared) ||
                    !EnqueueScopedBurstInput(burst,id,field,input,name,prepared,() => outcome => NotifyPendingCellOutcome(preview,outcome),
                        mode=="estimate" ? null : CaptureCostGridIdleRow(grid,row,Owner),preparedRecovery:recovery))
                    throw new SqlWriteDependencyException("Изменился исходный снимок количества.");
                if (mode!="estimate" && basis is not null && mode == _visibleEstimateMode)
                    try { if(addressed is null)preview=BeginPreparedCostTabQuantityPreview(row,[id],prepared)??preview;
                        else if(Owner())preview+=costPreparedPreview?.Invoke(prepared); }
                    catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            }
            catch (Exception ex)
            {
                NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);
                _cellRecovery.RecordFailure(recovery,false,ex.Message);
                _saveError ??= ex.Message;
                _serverConflict = true;
                ScheduleCellRecoveryReport();
            }
        }
    }
}
