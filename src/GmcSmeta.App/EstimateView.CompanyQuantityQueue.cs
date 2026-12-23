using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CompanyQuantityAvailable(long id, string mode) =>
        OrdinaryEstimateMoneyOwner && _estimate is { } document && _visibleEstimateMode == mode &&
        (_scopedCellBurst is null ? ScopedEstimateReady(document) :
            _scopedCellBurst is { CompanyRows: { } rows } burst &&
            (burst.Running || _saveAwaitingReadback && burst.Next == burst.Accepted.Count &&
                burst.Preparation.IsCompletedSuccessfully && burst.Accepted.All(a => OwnCellReceipt(burst,a))) &&
            rows.Count < SqlWriteQueueMode.MaxPendingCommands && !rows.Contains(id) &&
            ScopedCellBurstCurrent(burst, mode == "estimate" ? null : mode));

    private bool CompanyEstimateQuantity(EditableEstimateRow row) =>
        !row.IsGroup && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp &&
        _scopedEstimateIdentity is { Owner: { CompanyId: > 0, AgreementId:null, StageOf:null } } identity &&
        !identity.HasChildren(row.Id) && identity.Rows.TryGetValue(row.Id, out var native) &&
        native is { Parent:null, StageSource:null, Outside:not true } &&
        NeedsIdentityQuantity(row.Id) && CompanyQuantityAvailable(row.Id, "estimate");

    // Reserve the cell on the dispatcher before building its native command. Only
    // the existing SQL FIFO writes. The reader waits for all reserved inputs.
    private bool QueueCompanyQuantity(object row, long id, string name, string input, ScopedFinancialBasis? basis)
    {
        var mode = _visibleEstimateMode;
        if (!CompanyQuantityAvailable(id, mode) || _estimate is not { } doc || _scopedCursor is not { } cursor ||
            _scopedReadNonce is not { } nonce || string.IsNullOrWhiteSpace(input)) return false;
        var session = _scopedSession;
        var identity = _scopedEstimateIdentity;
        var grid = row is MaterialsRow ? MaterialsGrid : row is SummaryRow ? SummaryGrid : EstimateGrid;
        if (grid is null) return false;
        var source = grid.ItemsSource;
        bool Owner() => ReferenceEquals(source, grid.ItemsSource) && ReferenceEquals(identity, _scopedEstimateIdentity) &&
            ReferenceEquals(basis, mode == "summary" ? _scopedSummaryFinancial : mode == "materials" ? _scopedMaterialsFinancial : null);
        var burst = _scopedCellBurst ?? new ScopedCellBurst(doc, cursor, nonce, _sqlConnectionString, null)
            { CompanyRows = new(), CostTabOwner = basis is null ? null : Owner };
        var queue = GetOrCreateScopedQueue(burst.Connection, cursor.ProtocolEpoch);
        var preview = row is EditableEstimateRow kp ? BeginScopedPricePreview(kp,"qty",input) :
            BeginCostTabQuantityPreview(row,input);
        var recovery = _cellRecovery.Begin([id],"qty",input,name);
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
                if (burst.Accepted.LastOrDefault() is { } previous)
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
                    if (original is null)
                    {
                        var cell = SqlEstimateIdentityCommand.Create(identity!,"qty",[id],input,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(cell.Intent,cell);
                    }
                    var graph = SqlFinancialGraphCommand.CreateDirectCompanyQuantity(original,id,input,Guid.NewGuid(),session);
                    return SqlWriteExecutor.Prepare(graph.Intent,graph);
                });
                if (!Owner() || !ScopedCellBurstCurrent(burst,basis is null ? null : mode, reserved:true) ||
                    !ScopedQueueIntentCurrent(prepared,burst.Connection,nonce,cursor.ProtocolEpoch) ||
                    !EnqueueScopedBurstInput(burst,id,"qty",input,name,prepared,() => outcome => NotifyPendingCellOutcome(preview,outcome),
                        basis is null ? null : CaptureCostGridIdleRow(grid,row,Owner),preparedRecovery:recovery))
                    throw new SqlWriteDependencyException("Изменился исходный снимок количества.");
                if (basis is not null && mode == _visibleEstimateMode)
                    try { preview = BeginPreparedCostTabQuantityPreview(row,[id],prepared) ?? preview; }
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
