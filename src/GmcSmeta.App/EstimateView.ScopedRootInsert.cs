using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? _scopedPositionInsertOriginals;
    private bool _scopedBlankInsertPreparing;

    // Presentation only. A committed insert and its own history do not depend
    // on whether the original selection still wants an automatic name editor.
    private (Guid Operation, Func<bool> Current)? _scopedInsertFocus;

    private bool ScopedInsertEditorMayFocus => !_detached && EstimateGrid.IsVisible && EstimateTablePanel.IsVisible &&
        Window.GetWindow(this)?.IsActive == true && ScopedOrderViewReady && !_inlineStagesOn &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivity && !EstimateSearch.IsKeyboardFocusWithin;

    private void CaptureScopedInsertFocus(Guid operation, long visit, EditableEstimateRow? displayedDraft = null)
    {
        var grid = EstimateGrid;
        var column = grid.CurrentCell.Column;
        var window = Window.GetWindow(this);
        (bool System, int Section, int Id)? Anchor() => grid.SelectedItem is EditableEstimateRow { IsVirtual: false } row
            ? (row.IsSystem, row.Source.SystemId, row.Id) : null;
        var anchor = Anchor();
        bool SingleOrEmpty() => ReferenceEquals(grid.SelectedItem, grid.CurrentItem) &&
            (grid.SelectedItem is null ? grid.SelectedItems.Count == 0 : anchor.HasValue && grid.SelectedItems.Count == 1);
        bool Current() => visit == _scopedEstimateVisit && ReferenceEquals(window, Window.GetWindow(this)) &&
            ScopedInsertEditorMayFocus && (SingleOrEmpty() && Anchor() == anchor &&
            ReferenceEquals(column, grid.CurrentCell.Column) || displayedDraft is not null &&
            grid.SelectedItems.Count == 1 && ReferenceEquals(grid.SelectedItem, displayedDraft) &&
            ReferenceEquals(grid.CurrentItem, displayedDraft));
        _scopedInsertFocus = SingleOrEmpty() ? (operation, Current) : null;
    }

    private bool TakeScopedInsertFocus(Guid operation)
    {
        if (_scopedInsertFocus is not { } owner || owner.Operation != operation) return false;
        _scopedInsertFocus = null;
        return owner.Current();
    }

    private int? ScopedInsertedPositionFocus(EstimateLoad? loaded)
    {
        if(_serverConflict || loaded?.Estimate is not { } displayed || displayed.ContractId!=_contractId ||
            loaded.CreatedPosition is not long createdId || createdId is <=0 or >int.MaxValue ||
            _scopedConfirmedReadback is not { } pending ||
            pending.Command.Adapter is not SqlRootPositionInsertCommand { RemovesRoot:false } root ||
            pending.Command.Intent.ClientSessionId!=_scopedSession || root.FixtureNonce!=_scopedReadNonce ||
            loaded.ScopedCursor?.ProtocolEpoch!=pending.Command.Intent.ProtocolEpoch ||
            !pending.Receipt.Changes.All(change=>MatchesScopedStructuralChange(loaded,change)) ||
            !root.MatchesCreatedPositionProjection(displayed,createdId)) return null;
        // Components keep their existing presentation. An ordinary insert or
        // redo may focus only the confirmed ID for this request and visit.
        if (displayed.NativePositionOrders![(int)createdId].ParentId is null)
        {
            if (!TakeScopedInsertFocus(pending.Command.Intent.OperationId) || !pending.HistoryOwnerCurrent) return null;
        }
        return (int)createdId;
    }

    private bool CanStartScopedPositionInsert(EditableEstimateRow? row,bool component=false,IReadOnlyList<EditableEstimateRow>? selection=null)
    {
        if (_scopedReadNonce is null || _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) != true ||
            _estimate is not { } snapshot || row is null ||
            row.Source.SystemId<=0 ||
            _scopedStructureIdentity is not { Schema32Fixture:true,Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null,Form:"" } ||
            !ScopedStructureContextReady(snapshot) || !ScopedOrderViewReady ||
            (selection is null
                ? !ReferenceEquals(EstimateGrid.SelectedItem,row) || !ReferenceEquals(EstimateGrid.CurrentItem,row) ||
                    !CommandSelectionCurrent(new[] { row })
                : component || !selection.Contains(row) || !CommandSelectionCurrent(selection)))
            return false;
        if(_scopedPositionInsertOriginals is not { } originals || !originals.TryGetValue(row.Source.SystemId,out var original) ||
            original.Identity!=_scopedStructureIdentity ||
            (original.Members?.Count??0)>=SqlPositionOrderOriginal.MaxPositions ||
            original.Members?.Any(entry=>entry.StageSource is not null)==true) return false;
        var index=CurrentMoneyRowIndex;
        var section=index?.MountedSections is not null ? index.FindSection(row.Source.SystemId) :
            _rows.FirstOrDefault(item=>item.IsSystem && item.Source.SystemId==row.Source.SystemId);
        if(section is null || original.Name!=section.Source.Name || original.ParentSystemId!=section.ParentSystemId) return false;
        if(!row.IsSystem && original.Members?.Any(entry=>entry.Id==row.Id && entry.ParentId==row.Source.ParentPositionId &&
            (entry.Outside==true)==row.Source.OutOfKp)!=true) return false;
        if(!component) return true;
        if(row.IsSystem || row.Source.OutOfKp) return false;
        var parent=row.Source.ParentPositionId??row.Id;
        return index?.MountedPosition(parent) is { } mounted
            ? !mounted.IsAreaSummary && !mounted.Source.OutOfKp
            : _rows.Any(item=>!item.IsSystem && item.Id==parent && !item.IsAreaSummary && !item.Source.OutOfKp);
    }

    // Right-click already selects its actual row through GridSelectionScope.
    // The toolbar must establish the same exact anchor itself. Restore the
    // old ordinary first-section behavior only when no row has been selected.
    private bool PrepareScopedToolbarInsertAnchor()
    {
        var grid=EstimateGrid;
        using var timing=GridEditInteraction.MeasureInputPhase(grid,"estimate_toolbar_insert_anchor");
        bool Refuse(string reason) { SetStatus(reason,true); return false; }
        if(grid.SelectedItems.Count>1)return Refuse("Выберите одну позицию или раздел для добавления строки.");
        var selected=grid.SelectedItem as EditableEstimateRow;
        if(selected is not null && ReferenceEquals(grid.CurrentItem,selected))return true;
        if(!ScopedOrderViewReady)return Refuse("Верните обычный порядок КП без группировки и поиска для добавления строки.");
        if(_estimate is not {Locked:false} snapshot || _scopedReadNonce is not {} nonce ||
            _scopedCursor is not {IsPartial:false} cursor || _scopedPositionInsertOriginals is not {} originals ||
            _scopedStructureIdentity is not {} identity)return Refuse("Нет подтверждённого раздела для добавления строки.");
        var burst=_blankBurst;
        var target=selected;
        if(target is null && grid.SelectedItems.Count==0 && burst is null)
            target=grid.CurrentItem is EditableEstimateRow current && IsRealCommandRow(current) && GridSelectionScope.IsCurrentRow(grid,current)
                ? current : grid.Items.OfType<EditableEstimateRow>().FirstOrDefault(row=>row.IsSystem && IsRealCommandRow(row));
        if(target is null || !GridSelectionScope.IsCurrentRow(grid,target) ||
            !target.IsPendingInsert && (!IsRealCommandRow(target) || !originals.ContainsKey(target.Source.SystemId)))
            return Refuse("Выберите существующий раздел или обычную позицию КП для добавления строки.");
        var source=grid.ItemsSource; var model=target.Source; var visit=_scopedEstimateVisit;
        var session=_scopedSession; var connection=_sqlConnectionString; var cell=grid.CurrentCell;
        var beforeCurrent=grid.CurrentItem; var selectedCount=grid.SelectedItems.Count;
        bool Current()=>!_detached && IsLoaded && IsVisible && IsEnabled && EstimateActionSurface(false) &&
            ReferenceEquals(snapshot,_estimate) && ReferenceEquals(cursor,_scopedCursor) && _scopedReadNonce==nonce &&
            _scopedSession==session && _sqlConnectionString==connection && _scopedEstimateVisit==visit &&
            ReferenceEquals(originals,_scopedPositionInsertOriginals) && _scopedStructureIdentity==identity &&
            ReferenceEquals(source,grid.ItemsSource) && ReferenceEquals(model,target.Source) && ReferenceEquals(burst,_blankBurst) &&
            ScopedOrderViewReady && GridSelectionScope.IsCurrentRow(grid,target);
        if(!Current() || !GridEditInteraction.TryCommitEditor(grid) || !Current() ||
            grid.SelectedItems.Count!=selectedCount || !ReferenceEquals(grid.SelectedItem,selected) ||
            !ReferenceEquals(grid.CurrentItem,beforeCurrent) || !grid.CurrentCell.Equals(cell) ||
            !(burst is null?ScopedStructureContextReady(snapshot):burst.Current()))
            return Refuse("Выбор или данные изменились. Выберите строку повторно.");
        if(!GridSelectionScope.SelectSingleRow(grid,target) || !Current() ||
            grid.SelectedItems.Count!=1 || !ReferenceEquals(grid.SelectedItem,target))
            return Refuse("Выбор изменился при добавлении строки.");
        var column=cell.Column is {} preferred && grid.Columns.Contains(preferred) && preferred.Visibility==Visibility.Visible
            ? preferred : NameColumn;
        if(!ReferenceEquals(grid.CurrentItem,target) && !GridSelectionScope.RestoreCurrentCell(grid,target,column) ||
            !Current() || grid.SelectedItems.Count!=1 || !ReferenceEquals(grid.SelectedItem,target) ||
            !ReferenceEquals(grid.CurrentItem,target))return Refuse("Не удалось выбрать текущую строку для добавления.");
        return true;
    }

    private async Task InsertScopedPositionAsync(bool component=false)
    {
        if (_blankBurst is { } active)
        {
            if (!component && EstimateGrid.SelectedItem is EditableEstimateRow target && CanBufferBlank(target,active))
                BufferBlank(target,active);
            else SetStatus("Выберите строку того же раздела для следующего добавления.",true);
            return;
        }
        if (_scopedBlankInsertPreparing)
        {
            SetStatus("Первая строка ещё подготавливается. Следующее добавление пока не принято.",true);
            return;
        }
        BlankBurst? burst = null;
        Action<PendingCellOutcome>? settleVisual = null;
        bool visualSettled = false, handingOff = false, ownPreparation = false;
        // CommitEdit raises edit-ending callbacks and may pump the dispatcher.
        // Capture the actual command target before it can change selection or owner.
        if (_estimate is not { } snapshot || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial:false } cursor || _scopedStructureIdentity is not { } identity ||
            EstimateGrid.SelectedItem is not EditableEstimateRow row ||
            !ReferenceEquals(EstimateGrid.CurrentItem,row) ||
            _scopedPositionInsertOriginals is not { } originals ||
            !originals.TryGetValue(row.Source.SystemId,out var original) || original.Identity!=identity)
        {
            SetStatus("Выберите подтверждённый раздел или позицию КП для добавления строки.",true);
            return;
        }
        var owner=_scopedSession;
        var cs=_sqlConnectionString;
        var source=row.Source;
        var visit = _scopedEstimateVisit;
        var window = Window.GetWindow(this);
        long? after=row.IsSystem?null:row.Id;
        long? parent=component?source.ParentPositionId??row.Id:null;
        _scopedBlankInsertPreparing=ownPreparation=true;
        try
        {
            if(!GridEditInteraction.TryCommitEditor(EstimateGrid)) return;
            bool TargetChanged() => !ReferenceEquals(snapshot,_estimate) || _scopedCursor?.IsCompletedContinuationOf(cursor)!=true ||
                _scopedReadNonce!=nonce || _scopedSession!=owner || _sqlConnectionString!=cs ||
                _scopedStructureIdentity!=identity || !ReferenceEquals(originals,_scopedPositionInsertOriginals) ||
                !ReferenceEquals(row.Source,source);
            if (TargetChanged() || !CanStartScopedPositionInsert(row,component))
                throw new SqlWriteDependencyException("Выделение или раздел изменились. Обновите смету.");
            var operation=Guid.NewGuid();
            // A proved local draft reserves this exact click; the user may
            // select another anchor in its section for the existing blank burst.
            // Before the first SQL ticket, the original owner must still exist.
            bool LocallyReserved() => burst is not null && ReferenceEquals(burst,_blankBurst) &&
                burst.Entries.Count>0 && burst.Entries[0].Operation==operation &&
                EstimateGrid.Items.Contains(burst.Entries[0].Draft) && _rows.Contains(row);
            bool prepainted=false;
            // Submit may run UI callbacks before taking its FIFO ticket. Its own
            // pending write must not trip the initial idle-editor predicate.
            bool RootOwnerBeforeAdmission() => !TargetChanged() && !_detached && IsLoaded && IsVisible && IsEnabled &&
                visit == _scopedEstimateVisit && EstimateTablePanel.IsVisible && ReferenceEquals(window, Window.GetWindow(this)) &&
                !snapshot.Locked && !_serverConflict && _publishedEstimateRevision == _serverRevision &&
                _visibleEstimateMode == "estimate" && !_inlineStagesOn && EstimateWriteStateCurrent() && ScopedOrderViewReady &&
                !HasActiveEstimateEdit() && !HasNestedCacheActivity && _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true &&
                (prepainted ? LocallyReserved() : EstimateGrid.SelectedItems.Count == 1 && ReferenceEquals(EstimateGrid.SelectedItem, row) &&
                    ReferenceEquals(EstimateGrid.CurrentItem,row) && CommandSelectionCurrent([row]));
            int? afterRoot=null;
            if (!component) CaptureScopedInsertFocus(operation, visit);
            var display = ScopedInsertDisplay(RootOwnerBeforeAdmission, visible =>
            {
                if (component && _ordinaryComponentsCollapsed ||
                    visible.FirstOrDefault(r => r.IsSystem && r.Source.SystemId == source.SystemId) is not { IsCollapsed: false } section)
                    return null;
                var index = PendingInsertIndex(visible, source.SystemId, afterRoot);
                if (index < 0) return null;
                var draft = BlankInsertDraft(row, section, component, afterRoot);
                if (!component && original.RequiresProtectedIdentity && (row.IsSystem ||
                    !row.IsSub && !row.IsAreaSummary && row.Source.ParentPositionId is null && afterRoot == row.Id))
                {
                    bool VisitCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled && !_serverConflict &&
                        _saveError is null && _scopedUnresolved is null && !_inlineStagesOn &&
                        _scopedEstimateVisit == visit && ReferenceEquals(window, Window.GetWindow(this)) &&
                        EstimateTablePanel.IsVisible && _visibleEstimateMode == "estimate" && CanShowPendingInsert &&
                        _scopedSession == owner && _sqlConnectionString == cs && _scopedReadNonce == nonce &&
                        _scopedCursor?.IsCompletedContinuationOf(cursor) == true && _scopedStructureIdentity == identity &&
                        _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true &&
                        _estimate?.Locked == false && EstimateWriteStateCurrent() && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
                    burst = _blankBurst = new(row.IsSystem ? null : row.Id,source.SystemId,VisitCurrent) { PaintDocument=snapshot };
                    burst.Entries.Add(new(operation,after,draft));
                }
                return (index,draft);
            });
            settleVisual=display.Settle;
            // Exactly the same native slot rule as the writer. Early rows are
            // local drafts only (as for scoped clipboard preparation); never
            // infer a generated ID or put a draft in the SQL edit buffer.
            if (!component && original.RequiresProtectedIdentity && CanShowPendingInsert &&
                (row.IsSystem || !row.IsSub && !row.IsAreaSummary && source.ParentPositionId is null))
            {
                afterRoot=checked((int?)SqlRootPositionInsertCommand.PreviewBlankRootBefore(original,after));
                if (row.IsSystem || afterRoot==row.Id)
                {
                    display.Begin();
                    prepainted=LocallyReserved();
                    if (prepainted) GmcSmeta.Core.StartupTrace.LiveMark("live_ui_estimate_blank_local_draft");
                    if (burst is not null && !prepainted)
                        throw new SqlWriteDependencyException("Выбор изменился при подготовке строки.");
                }
            }
            var (command,prepared,confirmedSlot)=await Task.Run(() =>
            {
                using var timing=GmcSmeta.Core.StartupTrace.LiveMeasure("live_ui_estimate_blank_prepare");
                var created=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,original,operation,owner,after,parent);
                return (created,SqlWriteExecutor.Prepare(created.Intent,created),
                    checked((int?)(component?parent:created.RootBeforeInsertion)));
            });
            if ((prepainted && afterRoot!=confirmedSlot) || !RootOwnerBeforeAdmission() || !ScopedEstimateReady(snapshot))
                throw new SqlWriteDependencyException("Строка не отправлена: смета или выделение изменились во время подготовки.");
            afterRoot=confirmedSlot;
            handingOff=true;
            await SubmitScopedEstimateAsync(prepared,
                component?"Добавление комплектующей":"Добавление позиции", "root_position_creation", row.Name,
                ownerBeforeAdmission: RootOwnerBeforeAdmission, displayAccepted: () =>
                {
                    _scopedBlankInsertPreparing=ownPreparation=false; // actual FIFO ticket
                    GmcSmeta.Core.StartupTrace.LiveMark("live_ui_estimate_blank_admitted");
                    display.Begin();
                }, cellOutcome: outcome =>
                {
                    _scopedBlankInsertPreparing=ownPreparation=false;
                    display.Settle(outcome);
                    visualSettled=true;
                });
            if (burst is not null && burst.Entries.Count > 1)
                await DrainBlankInsertsAsync(burst,command);
        }
        catch(Exception ex) { SetStatus(!handingOff && burst is {Entries.Count:>1}
            ? $"Не отправлено строк: {burst.Entries.Count}. {ex.Message}" : ex.Message,true); }
        finally
        {
            if (ownPreparation) _scopedBlankInsertPreparing=false;
            if (!visualSettled) settleVisual?.Invoke(PendingCellOutcome.Rejected);
            if (burst is not null) FinishBlankBurst(burst);
        }
    }

    private async Task<bool> TryRunScopedRootHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        if(previous.Command.Adapter is not SqlRootPositionInsertCommand root) return false;
        if(!ScopedHistoryReady(undo) || _estimate is not { } snapshot ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            !ScopedStructureContextReady(snapshot) || undo==root.RemovesRoot)
            throw new SqlWriteDependencyException("Контекст отмены вставки изменился.");
        var cs=_sqlConnectionString;
        var owner=_scopedSession;
        var window = Window.GetWindow(this);
        var visit = _scopedEstimateVisit;
        var source = undo ? _scopedUndo : _scopedRedo;
        bool SameHistoryOwner() =>
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            _scopedReadNonce == nonce && _sqlConnectionString == cs && _scopedSession == owner &&
            visit == _scopedEstimateVisit && source.Count != 0 && ReferenceEquals(source[^1].Command, previous.Command) &&
            ReferenceEquals(source[^1].Result, previous.Result);
        SqlRootPositionInsertCommand.FirstSectionIds? firstIds=null;
        long id=0;
        var wantFirstDisplay = root.CreatesFirstSection && root.FixtureNonce == nonce &&
            root.Intent.ProtocolEpoch == cursor.ProtocolEpoch && CanShowScopedPriceDiscount;
        EstimateDocument? batchDelete = null;
        bool batchMoneyPending = false;
        Action? beginRedo = null;
        Action<PendingCellOutcome>? settleRedo = null;
        var originals = _scopedPositionInsertOriginals;
        var emptyOriginal = _scopedFirstSectionOriginal;
        var replay = !undo && (_sectionReplayIds.Count!=0 || _blankReplayIds.Count!=0)
            ? root.RemapBlankRedo(owner,previous.Result,_sectionReplayIds,_blankReplayIds,originals) : null;
        bool BatchViewCurrent() => SameHistoryOwner() && ReferenceEquals(emptyOriginal, _scopedFirstSectionOriginal) && ReferenceEquals(originals, _scopedPositionInsertOriginals) &&
            CanShowPendingInsert && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
            _scopedFeedCursor.Version == cursor.Version && _publishedEstimateRevision == _serverRevision;
        Func<bool>? batchAdmission=null; // pinned to the final UI selection only after journal resolution
        if (root.CreatesFirstSection)
        {
            var reading=root.ResolveFirstSectionHistoryAsync(cs,owner,previous.Result,cursor,
                checkRedoOffers: !undo && wantFirstDisplay);
            var firstBasis=!undo ? emptyOriginal : snapshot.Rows.Count==0 ? null :
                originals?.GetValueOrDefault((long)snapshot.Rows[0].SystemId);
            if (firstBasis is not null && wantFirstDisplay && BatchViewCurrent())
            {
                var display=ScopedPasteDisplay(()=>batchAdmission?.Invoke()==true,systemId:null,projectBatchMoney:true,firstClipboard:root.IsClipboardInsert);
                var preparing=Task.Run(() =>
                {
                    var projection=root.PrepareFirstSectionHistory(snapshot,firstBasis,owner,previous.Result);
                    if (projection?.Redo is { } rows) display.Prepare(rows,null);
                    return projection;
                });
                await Task.WhenAll(reading,preparing);
                var actual=await reading;
                firstIds=actual.Ids;
                if (await preparing is { } draft && draft.MatchesJournal(firstIds,actual.RedoOffersCurrent))
                {
                    batchDelete=draft.Removed;
                    if (draft.Redo is not null) { beginRedo=display.Begin; settleRedo=display.Settle; }
                }
            }
            else firstIds=(await reading).Ids;
        }
        else if (replay is null)
        {
            // Validate/price the detached clipboard block while reading the mandatory native journal.
            // Neither task publishes rows; only displayAccepted below may show the joined result.
            var reading=root.ResolveConfirmedNativeIdAsync(cs,owner,previous.Result,cursor);
            Task<long?>? preparing=null;
            if (previous.Result.Receipt?.GeneratedIdentity is not null && root.DisplayBatchSection is int system &&
                originals?.TryGetValue(system,out var basis)==true && BatchViewCurrent())
            {
                var display=ScopedPasteDisplay(()=>batchAdmission?.Invoke()==true,system,projectBatchMoney:true);
                preparing=Task.Run(() =>
                {
                    if (root.DisplayPlainBatchHistory(snapshot,basis,owner,previous.Result,resolvedFirstId:null) is not { } batch) return (long?)null;
                    if (undo)
                    {
                        batchDelete=batch.FamilyMoneyVerified || SqlRootPositionInsertCommand.BatchMoneyBasis(snapshot)
                            ? EstimateDeletePreview.TryCreate(snapshot,batch.Ids) : null;
                        batchMoneyPending=batchDelete is null;
                        batchDelete??=EstimateDeletePreview.TryHideRows(snapshot,batch.Ids);
                    }
                    else
                    {
                        display.Prepare(batch.Rows,root.RootBeforeInsertion);
                        beginRedo=display.Begin;
                        settleRedo=display.Settle;
                    }
                    return batch.Ids[0];
                });
            }
            id=preparing is null ? await reading : await SqlRootPositionInsertCommand.JoinBatchHistoryAsync(reading,preparing);
        }
        if(!ScopedHistoryReady(undo) || !SameHistoryOwner() || !ScopedStructureContextReady(snapshot) ||
            HasNestedCacheActivity || !ReferenceEquals(window, Window.GetWindow(this)))
            throw new SqlWriteDependencyException("История или смета изменились.");

        // Undo targets the confirmed step, not the selection. Only pin the
        // final selection across the synchronous UI-to-FIFO handoff.
        var grid = EstimateGrid;
        var selection = grid.SelectedItems.Cast<object>().ToArray();
        var currentItem = grid.CurrentItem;
        var currentColumn = grid.CurrentCell.Column;
        bool OwnerBeforeAdmission() => SameHistoryOwner() && !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) && EstimateTablePanel.IsVisible &&
            !snapshot.Locked && !_serverConflict && _publishedEstimateRevision == _serverRevision &&
            _visibleEstimateMode == "estimate" && !_inlineStagesOn && EstimateWriteStateCurrent() &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
            _scopedFeedKinds?.Contains(root.Kind) == true && ReferenceEquals(grid, EstimateGrid) &&
            ReferenceEquals(currentItem, grid.CurrentItem) && ReferenceEquals(currentColumn, grid.CurrentCell.Column) &&
            grid.SelectedItems.Cast<object>().SequenceEqual(selection, ReferenceEqualityComparer.Instance);

        batchAdmission=OwnerBeforeAdmission;
        var prepared = await Task.Run(() =>
        {
            var command=undo?(firstIds is not null
                    ?root.CreateUndo(owner,previous.Result,Guid.NewGuid(),firstIds)
                    :root.CreateUndo(owner,previous.Result,Guid.NewGuid(),id)):
                replay ?? root.CreateRedo(owner,previous.Result,Guid.NewGuid());
            return SqlWriteExecutor.Prepare(command.Intent,command);
        });
        if (!SameHistoryOwner() || !ScopedHistoryReady(undo) || !OwnerBeforeAdmission()) throw new SqlWriteDependencyException("Undo/Redo context changed before admission.");
        // Remapped append history belongs to the replayed section. Starting a
        // new editor would steal the user's current cell and block its next Redo.
        long previewId = 0;
        if (!root.IsPlainAppend)
        {
            if (!undo && !root.IsCatalogInsert && !root.IsClipboardInsert) CaptureScopedInsertFocus(prepared.Intent.OperationId, visit);
            previewId = undo && firstIds is null && !root.IsClipboardInsert ? id : 0;
        }
        EstimateDocument? shownDelete = null;
        EditableEstimateRow[]? afterBatchSelection = null;
        bool DisplayCurrent() => !_detached && visit == _scopedEstimateVisit &&
            EstimateTablePanel.IsVisible && ReferenceEquals(snapshot, _estimate);
        void BeginDeleteDisplay()
        {
            if (!DisplayCurrent() || _deletePreview is not null) return;
            if (BatchViewCurrent() && (!root.CreatesFirstSection || CanShowScopedPriceDiscount))
            {
                if (beginRedo is not null) { beginRedo(); return; }
                if (batchDelete is not null)
                {
                    try { PublishPreparedDeletePreview(batchDelete,batchMoneyPending); }
                    finally
                    {
                        shownDelete = _deletePreview;
                        afterBatchSelection = grid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
                    }
                    return;
                }
            }
            if (previewId <= 0) return;
            try { ShowDeletePreview(snapshot, [previewId]); }
            finally { shownDelete = _deletePreview; }
        }
        void CompleteDeleteDisplay(PendingCellOutcome outcome)
        {
            NotifyPendingCellOutcome(settleRedo, outcome);
            if (outcome != PendingCellOutcome.Confirmed && shownDelete is not null &&
                ReferenceEquals(shownDelete, _deletePreview) && DisplayCurrent())
            {
                var restore = selection.OfType<EditableEstimateRow>().ToArray();
                var current = grid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
                if (afterBatchSelection is not null && !afterBatchSelection.SequenceEqual(current,ReferenceEqualityComparer.Instance))
                    restore = current.Select(r => RowViewIndex.BySortKey.GetValueOrDefault(r.SortKey))
                        .OfType<EditableEstimateRow>().ToArray();
                RestoreRejectedDelete(snapshot, restore);
            }
        }
        await SubmitScopedEstimateAsync(prepared,
            undo?"Отмена вставки":"Повтор вставки","root_position_creation","",undo?-1:1,
            ownerBeforeAdmission: OwnerBeforeAdmission, displayAccepted: BeginDeleteDisplay,
            cellOutcome: CompleteDeleteDisplay);
        return true;
    }
}
