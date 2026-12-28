using System.Runtime.CompilerServices;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private SqlEstimateIdentityOriginal? _scopedEstimateIdentity;
    private SqlWriteFeedCursor? _scopedIdentityCursor;

    private bool NeedsIdentityQuantity(long id) => _scopedEstimateIdentity?.Supports(id, "qty") == true &&
        _scopedCells?.Numbers.ContainsKey((id, "qty")) != true &&
        !(FinancialBasisCurrent(_scopedEstimateFinancial, _scopedCursor) &&
            SqlFinancialGraphCommand.SupportsCell(_scopedEstimateFinancial!.Original, id, "qty"));

    private bool CanEditIdentityCell(EditableEstimateRow row, string? field)
    {
        var independent = !row.IsGroup && !row.IsAreaSummary &&
            (field == "qty" && _scopedCellBurst is not null ? CompanyEstimateQuantity(row) :
                IdentityBurstReady(_scopedEstimateIdentity, row.Id, field, "estimate"));
        if (field is not ("name" or "unit" or "area_manual" or "qty") || _estimate is not { } document ||
            field == "qty" && (row.IsGroup || !NeedsIdentityQuantity(row.Id)) ||
            _scopedEstimateIdentity is not { } original || original.Owner.ContractId != _contractId ||
            original.Nonce != _scopedReadNonce || original.Owner.ProtocolEpoch != _scopedCursor?.ProtocolEpoch ||
            _scopedFeedKinds?.Contains(field is "qty" or "area_manual" ? SqlPurchasePriceKeyCommand.FixtureKind : SqlSchema32NoteCommand.CommandKind) != true ||
            _scopedCursor is not { IsPartial: false } || !independent && !ScopedEstimateReady(document) ||
            !ReferenceEquals(_scopedIdentityCursor, _scopedCursor) ||
            !ScopedInlineNoteReady ||
            !independent && _scopedCellBurst is not null || _visibleEstimateMode != "estimate" ||
            row.IsSystem || row.OutOfKp || !(row.IsGroup ? EstimateGrid.Items.Contains(row) : !row.IsVirtual && _rows.Contains(row)) ||
            !EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, document.Locked, document.SmrMode == "pos", document.BasisAllowed,
                _serverConflict, independent ? 0 : Volatile.Read(ref _pendingWrites))) return false;
        var ids = row.IsGroup ? row.GroupMemberIds : new[] { (long)row.Id };
        return ids.Count is >= 1 and <= EstimateDragPlan.MaxPositions && ids.All(id => original.Supports(id, field)) &&
            (!row.IsGroup || field is ("name" or "unit") && original.Group(row.GroupKey).SequenceEqual(ids.Order()));
    }

    // Called after CanEditIdentityCell proved the complete original group.
    // Even direct typing of its existing raw label is not a request to create
    // a journal/Undo entry. Similar normalized names are not equal raw labels.
    private static bool ExactUnchangedEstimateGroupLabel(SqlEstimateIdentityOriginal original,
        IReadOnlyList<long> ids,string field,string input)
    {
        if(ids.Count<2 || field is not ("name" or "unit") ||
            SqlServerDatabase.ValidateCellInput(field,input,out _,out var trimmed,out _) is not null)return false;
        return ids.All(id=>original.Rows.TryGetValue(id,out var native) &&
            (field=="name"?native.Name:native.Unit).Value is (null or string) &&
            ((field=="name"?native.Name:native.Unit).Value as string??"")==trimmed &&
            Catalog.Key(native.Name.Value as string,native.Unit.Value as string).Length<=600);
    }

    private static bool HasManualAreaPrefix(ScopedCellBurst burst) =>
        burst.Accepted.FirstOrDefault()?.Command.Adapter is SqlEstimateIdentityCommand {IsOrdinaryManualArea:true};

    private bool CanEditAfterManualArea(ScopedCellBurst burst,EditableEstimateRow row,string? field) =>
        field=="price" && burst.Accepted.Count==1 && _visibleEstimateMode=="estimate" &&
        PhysicalRootMoneyView && row is {IsVirtual:false,IsSystem:false,IsGroup:false,IsSub:false,IsAreaSummary:false,
            OutOfKp:false,Source.ParentPositionId:null} &&
        ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) &&
        IndependentRootCandidate(burst,row.Id,field,"estimate");

    private bool CanAppendAfterManualArea(ScopedCellBurst burst,SqlWritePreparedCommand prepared,string field) =>
        field=="price" && burst.Accepted.Count==1 && _visibleEstimateMode=="estimate" &&
        prepared.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} &&
        CanAppendIndependentRootInput(burst,prepared,"estimate");

    // Same exact native writer as the general area route, but only one
    // ordinary physical leaf. Neither the owning row nor its catalog is
    // inferred from a painted grid or the user's rounded editor text.
    private bool? TryQueueOrdinaryManualArea(EditableEstimateRow row,string input,Func<bool>? editorCurrent)
    {
        if(_estimate is not {} document || _scopedCursor is not {IsPartial:false} cursor ||
            _scopedReadNonce is not {} nonce || _scopedEstimateIdentity is not {} original ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || !PhysicalRootMoneyView ||
            !ReferenceEquals(cursor,_scopedIdentityCursor) || _scopedCellBurst is not null ||
            row is not {IsVirtual:false,IsSystem:false,IsGroup:false,IsSub:false,IsAreaSummary:false,
                OutOfKp:false,Source.ParentPositionId:null} ||
            !ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) ||
            !original.EstimateCells || original.Owner.Kind!="kp" || original.Owner.CompanyId is not null ||
            original.Owner.AgreementId is not null || original.Owner.BaseContractId is not null ||
            original.Owner.StageOf is not null || original.Owner.AnnexNumber!="" ||
            original.HasChildren(row.Id) || !original.Rows.TryGetValue(row.Id,out var prior) ||
            prior is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} ||
            !prior.Manual.MatchesNative(row.Source.AreaManual))return null;
        var source=row.Source;var visit=_scopedEstimateVisit;var metadata=_doc;var session=_scopedSession;
        bool Current()=>editorCurrent?.Invoke()!=false && visit==_scopedEstimateVisit &&
            ReferenceEquals(metadata,_doc) && ReferenceEquals(document,_estimate) &&
            ReferenceEquals(source,row.Source) && ReferenceEquals(original,_scopedEstimateIdentity) &&
            ReferenceEquals(cursor,_scopedCursor) && session==_scopedSession &&
            _scopedAreaEdit?.Visit==visit && CanEditIdentityCell(row,"area_manual");
        if(!Current())return false;
        var command=SqlEstimateIdentityCommand.Create(original,"area_manual",[row.Id],input,Guid.NewGuid(),session,null);
        if(command.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)))
        {
            row.FillArea();
            return true;
        }
        if(!command.IsOrdinaryManualArea)return null;
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        if(!Current() || !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch) ||
            IndependentRootInput(original,"estimate",prepared,row.Id,"area_manual") is null)return false;
        var burst=new ScopedCellBurst(document,cursor,nonce,_sqlConnectionString,null);
        return EnqueueScopedBurstInput(burst,row.Id,"area_manual",input,row.Source.Name,prepared,
            ()=>row.BeginManualAreaPreview(command.Intent.Changes[0].Desired.Value as double?));
    }

    // The shared handoff already counted this one write. Requiring an idle
    // editor here would reject every edit, including on an unchanged page.
    private bool ScopedIdentityHandoffReady() =>
        _scopedWritePending && Volatile.Read(ref _pendingWrites) == 1 &&
        !_serverConflict && _saveError is null && !_saveAwaitingReadback && !_refreshing && _reloadCancellation is null &&
        _scopedUnresolved is null && _scopedCellBurst is null && _scopedQueue?.Blocked != true && ScopedQueuePending == 0;

    // Replace the tentative editor label only after the actual command owns
    // its existing FIFO slot. Both exclusive and company identity quantities
    // use this same selected-cell display, never the derived family quantity.
    private Action<PendingCellOutcome>? BeginAdmittedIdentityQuantityPreview(EditableEstimateRow row,EstimateDocument document,
        EstimateRow source,SqlEstimateIdentityOriginal original,SqlWritePreparedCommand prepared,string input,
        Action<PendingCellOutcome>? tentative,Func<bool> ownerCurrent)
    {
        var cursor=_scopedCursor;var visit=_scopedEstimateVisit;var session=_scopedSession;
        bool SameRow()=>!_detached && ReferenceEquals(document,_estimate) && ReferenceEquals(source,row.Source) &&
            ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(original,_scopedEstimateIdentity) &&
            visit==_scopedEstimateVisit && session==_scopedSession && _visibleEstimateMode=="estimate" && _rows.Contains(row);
        void RestoreOwnText()
        {
            // Never replace a different unfinished editor. The recovery ledger
            // still owns our typed input; the displayed number awaits readback.
            if(SameRow() && !ReferenceEquals(GridEditInteraction.EditingCellContent(EstimateGrid)?.DataContext,row))
                row.RestoreRejectedNumericText("qty",input);
        }
        NotifyPendingCellOutcome(tentative,PendingCellOutcome.Rejected);
        if(!SameRow() || !ownerCurrent())return null;
        if(prepared.Adapter is not SqlEstimateIdentityCommand command || !ReferenceEquals(prepared.Intent,command.Intent) ||
            command.PreparedEstimateQuantity(original,document,source) is not {} quantity)
        { RestoreOwnText(); return null; }
        var complete=BeginScopedPricePreview(row,"qty",input,nativeChange:quantity);
        return outcome=>
        {
            NotifyPendingCellOutcome(complete,outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
            if(outcome!=PendingCellOutcome.Confirmed)RestoreOwnText();
        };
    }

    // A receipt, reconciliation or an older FIFO worker must not be attributed
    // to whichever edit happens to be active on that thread.
    private static readonly ConditionalWeakTable<SqlWritePreparedCommand, StartupTrace.CorrelatedOperation> IdentityQuantityTraces = new();
    private static StartupTrace.CorrelatedOperation? IdentityQuantityTrace(SqlWritePreparedCommand prepared) =>
        StartupTrace.Enabled && IdentityQuantityTraces.TryGetValue(prepared, out var trace) ? trace : null;

    private async Task SubmitIdentityInputAsync(EditableEstimateRow row, string field, string input,
        Func<bool>? editorCurrent)
    {
        var trace = field == "qty" ? StartupTrace.NewCorrelatedOperation() : null;
        using var lifetime = trace?.Phase("identity_qty_input");
        SqlWritePreparedCommand? tracedCommand = null;
        var original = _scopedEstimateIdentity; var document = _estimate; var cursor = _scopedCursor;
        var source=row.Source;
        var connection = _sqlConnectionString; var session = _scopedSession;
        var ids = row.IsGroup ? row.GroupMemberIds.ToArray() : new[] { (long)row.Id };
        var groupKey = row.IsGroup ? row.GroupKey : null;
        var recovery = _cellRecovery.Begin(ids, field, input, row.Source.Name);
        var preparing = false;
        Action<PendingCellOutcome>? inputPreview = null;
        var metadata = _doc;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        var rootManualArea = field == "area_manual" && row.Source.ParentPositionId is null &&
            original?.Rows.GetValueOrDefault(row.Id) is { Parent: null, StageSource: null };
        var cells = _scopedCells;
        // Name/unit entries in this projection exist only for reviewed, independent roots.
        var ordinaryText = field is ("name" or "unit") && !row.IsVirtual && !row.IsAreaSummary &&
            cells?.AdditionalText.ContainsKey((row.Id, field)) == true;
        var ordinaryHandoff = !_inlineStagesOn &&
            document is { Locked: false, MoneyFromStages: false } &&
            original?.Owner is { Kind: "kp", Locked: false, StageOf: null, AgreementId: null, BaseContractId: null } &&
            (ordinaryText || field is ("qty" or "area_manual") &&
                (rootManualArea || row.Source.ParentPositionId is int parent && original.Rows.TryGetValue(parent, out var summary) &&
                    SqlEstimateIdentityOriginal.Summary(summary)));
        var contractHandoff = original?.EstimateCells == true && !_inlineStagesOn;
        bool OwnerCurrent() => ReferenceEquals(original, _scopedEstimateIdentity) && ReferenceEquals(document, _estimate) &&
            ReferenceEquals(cursor, _scopedCursor) && connection == _sqlConnectionString && session == _scopedSession &&
            original?.Nonce == _scopedReadNonce && !_detached && (!row.IsGroup || row.GroupMemberIds.SequenceEqual(ids)) &&
            (!ordinaryText || ReferenceEquals(cells, _scopedCells)) &&
            (!(ordinaryHandoff || contractHandoff) || visit == _scopedEstimateVisit && EstimateTablePanel.IsVisible &&
                !_inlineStagesOn && stageVisit == _inlineStagesVersion && ReferenceEquals(metadata, _doc) &&
                metadata is { Kind: "kp" or "main" or "dop", IsStage: false, StageRest: false, IsKpArchived: false });
        bool Current() => OwnerCurrent() && CanEditIdentityCell(row, field);
        bool HandoffCurrent() => OwnerCurrent() && ScopedIdentityHandoffReady() &&
            IsLoaded && IsVisible && IsEnabled && _visibleEstimateMode == "estimate" &&
            (row.IsGroup ? EstimateGrid.Items.Contains(row) && row.GroupMemberIds.SequenceEqual(ids) : _rows.Contains(row)) &&
            ReferenceEquals(cursor, _scopedIdentityCursor) && original!.Owner.ContractId == _contractId &&
            _scopedFeedKinds?.Contains(field is "name" or "unit" ? SqlSchema32NoteCommand.CommandKind : SqlPurchasePriceKeyCommand.FixtureKind) == true &&
            (field != "qty" || NeedsIdentityQuantity(row.Id)) && _publishedEstimateRevision == _serverRevision;
        try
        {
            if (original is null || !Current() || editorCurrent?.Invoke() == false ||
                ordinaryHandoff && rootManualArea && _scopedAreaEdit?.Visit != visit)
            {
                trace?.Sample("identity_qty_owner_refused_entry");
                throw new SqlWriteDependencyException("Изменился исходный редактор КП.");
            }
            _scopedWritePending = true; preparing = true;
            SetStatus("Подготовка изменения КП…", false);
            // The input has now been copied from the verified editor. Reentrant
            // status events must still be checked before releasing that editor.
            _scopedWritePending = false; preparing = false;
            if (!Current() || editorCurrent?.Invoke() == false)
            {
                trace?.Sample("identity_qty_owner_refused_release");
                throw new SqlWriteDependencyException("Изменился исходный редактор КП.");
            }
            _scopedWritePending = true; preparing = true;
            using (trace?.Phase("identity_qty_preview"))
                inputPreview = BeginScopedPricePreview(row, field, input);
            using var awaitingPreparation = trace?.Phase("identity_qty_prepare_await");
            var prepared = await Task.Run(() =>
            {
                using var preparation = trace?.Phase("identity_qty_prepare_worker");
                using var create = trace?.Phase("identity_qty_create_command");
                var command = SqlEstimateIdentityCommand.Create(original, field, ids, input, Guid.NewGuid(), session, groupKey);
                create?.Dispose();
                using var validate = trace?.Phase("identity_qty_prepare_executor");
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            awaitingPreparation?.Dispose();
            _scopedWritePending = false; preparing = false;
            if (!Current())
            {
                trace?.Sample("identity_qty_owner_refused_prepared");
                throw new SqlWriteDependencyException("Данные КП изменились во время подготовки; ввод сохранён.");
            }
            if (trace is not null)
            {
                IdentityQuantityTraces.Add(prepared, trace);
                tracedCommand = prepared;
            }
            await SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input,
                ordinaryHandoff || contractHandoff ? HandoffCurrent : Current,
                field=="qty" ? outcome=>NotifyPendingCellOutcome(inputPreview,outcome) : inputPreview,displayAccepted:field!="qty" ? null : ()=>
                {
                    var tentative=inputPreview;inputPreview=null;
                    if(document is not null && original is not null)
                        inputPreview=BeginAdmittedIdentityQuantityPreview(row,document,source,original,prepared,input,tentative,OwnerCurrent);
                    else NotifyPendingCellOutcome(tentative,PendingCellOutcome.Rejected);
                });
        }
        catch (Exception ex)
        {
            trace?.Sample("identity_qty_input_exception");
            NotifyPendingCellOutcome(inputPreview, PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            SetStatus(ex.Message, true); ScheduleCellRecoveryReport();
        }
        finally
        {
            if (preparing) _scopedWritePending = false;
            if (tracedCommand is not null) IdentityQuantityTraces.Remove(tracedCommand);
        }
    }
}
