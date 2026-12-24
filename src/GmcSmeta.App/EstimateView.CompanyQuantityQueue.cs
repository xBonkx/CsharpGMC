using GmcSmeta.Core.Db;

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
    // Reserve the cell on the dispatcher before building its native command. Only
    // the existing SQL FIFO writes. The reader waits for all reserved inputs.
    private bool QueueCompanyQuantity(object row,long id,string name,string input,ScopedFinancialBasis? basis) =>
        QueueCompanyRow(row,id,name,input,basis,null);
    private bool QueueCompanyRow(object row, long id, string name, string input, ScopedFinancialBasis? basis,SqlFinancialGraphCommand.AddressedPurchase? addressed,Func<bool>? costOwner=null,Func<Action<PendingCellOutcome>?>? costPreview=null,Func<SqlWritePreparedCommand,Action<PendingCellOutcome>?>? costPreparedPreview=null)
    {
        var mode = _visibleEstimateMode;
        var field=addressed is null ? "qty" : "purchase_price";
        if (!CompanyRowAvailable(id,mode,addressed is not null) || _estimate is not { } doc || _scopedCursor is not { } cursor ||
            _scopedReadNonce is not { } nonce || addressed is null && string.IsNullOrWhiteSpace(input) ||
            addressed is not null && mode!="estimate" && (costOwner is null || costPreview is null || !costOwner())) return false;
        var session = _scopedSession;
        var identity = _scopedEstimateIdentity;
        var grid = row is MaterialsRow ? MaterialsGrid : row is SummaryRow ? SummaryGrid : EstimateGrid;
        if (grid is null) return false;
        var source = grid.ItemsSource;
        bool Owner() => ReferenceEquals(source, grid.ItemsSource) && ReferenceEquals(identity, _scopedEstimateIdentity) &&
            (addressed is not null ? ReferenceEquals(basis,_scopedEstimateFinancial) && (mode=="estimate" || costOwner?.Invoke()==true) :
                ReferenceEquals(basis, mode == "summary" ? _scopedSummaryFinancial : mode == "materials" ? _scopedMaterialsFinancial : null));
        var burst = _scopedCellBurst ?? new ScopedCellBurst(doc, cursor, nonce, _sqlConnectionString, null)
            { CompanyRows = new(), AddressedPurchaseLane=addressed is not null, CostTabOwner = mode=="estimate" ? null : Owner };
        var queue = GetOrCreateScopedQueue(burst.Connection, cursor.ProtocolEpoch);
        var preview = row is EditableEstimateRow kp ? BeginScopedPricePreview(kp,field,input) :
            addressed is not null ? costPreview?.Invoke() : BeginCostTabQuantityPreview(row,input);
        if(addressed is not null && preview is null)return false;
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
                if (addressed is null && burst.Accepted.LastOrDefault() is { } previous)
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
