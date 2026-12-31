using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private SqlSectionCreateCommand.Original? _scopedSystemCreateOriginal;
    private bool _scopedSystemCreatePrompt;

    private bool CanStartScopedSystemCreate() => CanStartScopedSectionCreate(false);
    private bool CanStartScopedSubsectionCreate() => CanStartScopedSectionCreate(true);

    // Section commands address a physical system, not individual positions.
    // A real multi-selection is unambiguous only when every selected row
    // belongs to that very same system. Preserve the entire selection witness
    // across modal prompts and workers; never choose one of several systems.
    private sealed record ScopedSystemSelection(EditableEstimateRow? Primary,
        EditableEstimateRow[] Rows, int? SystemId);

    private ScopedSystemSelection? CaptureScopedSystemSelection(EditableEstimateRow? target)
    {
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (target is not null && !selected.Any(row => ReferenceEquals(row, target))) return null;
        var scope = new ScopedSystemSelection(EstimateGrid.SelectedItem as EditableEstimateRow,
            selected, target?.Source.SystemId);
        return ScopedSystemSelectionCurrent(scope) ? scope : null;
    }

    private bool ScopedSystemSelectionCurrent(ScopedSystemSelection scope) =>
        ReferenceEquals(scope.Primary, EstimateGrid.SelectedItem) &&
        (scope.Primary is null
            ? scope.SystemId is null && scope.Rows.Length == 0 && GridSelectionScope.MatchesRows(EstimateGrid, scope.Rows)
            : scope.SystemId is > 0 && scope.Primary.Source.SystemId == scope.SystemId &&
                scope.Rows.Any(row => ReferenceEquals(row, scope.Primary)) &&
                scope.Rows.All(row => row.Source.SystemId == scope.SystemId) && CommandSelectionCurrent(scope.Rows));

    private string? ScopedSystemSelectionIssue() => !ScopedOrderViewReady
        ? "Верните обычный порядок сметы без поиска и группировки."
        : EstimateGrid.SelectedItems.Count > 0 && CaptureScopedSystemSelection(EstimateGrid.SelectedItem as EditableEstimateRow) is null
            ? "Выберите одну систему или реальные строки одного подраздела/системы."
            : null;

    private string ScopedSystemCreateUnavailableReason() => _estimate?.Locked == true
        ? "Смета подписана и заблокирована."
        : ScopedSystemSelectionIssue() ?? (_scopedStructureIdentity is { } owner && !SqlSectionCreateCommand.Supports(owner)
            ? "Создание систем доступно в обычном КП без защищённых и юридических связей."
            : "Нет подтверждённого состава систем либо выполняется сохранение. Обновите смету (F5).");

    private EditableEstimateRow? ScopedSubsectionFallback() => EstimateGrid.Items.OfType<EditableEstimateRow>()
        .FirstOrDefault(row => row.IsSystem && row.Level == 0 && IsRealCommandRow(row));

    private bool CanStartScopedSectionCreate(bool subsection)
    {
        if (_blankBurst is { StartsWithSection:true } burst)
            return subsection && CanExtendSection(burst,EstimateGrid.SelectedItem as EditableEstimateRow,true);
        if (_scopedSystemCreatePrompt || _estimate is not { } snapshot ||
            _scopedSystemCreateOriginal is not { } original || original.Identity != _scopedStructureIdentity ||
            original.Sections.Count >= SqlSectionOrderOriginal.MaxSections ||
            _scopedFeedKinds?.Contains(SqlSectionCreateCommand.FixtureKind) != true ||
            !ScopedStructureContextReady(snapshot) || !ScopedOrderViewReady || HasNestedCacheActivity)
            return false;
        if (CaptureScopedSystemSelection(EstimateGrid.SelectedItem as EditableEstimateRow) is not { } selection) return false;
        return selection.Primary is null
            ? !subsection || ScopedSubsectionFallback() is { } first && original.Sections.Any(section => section.Id == first.Source.SystemId)
            : selection.Rows.Any(row => ReferenceEquals(EstimateGrid.CurrentItem, row)) &&
                original.Sections.Any(section => section.Id == selection.SystemId);
    }

    private async Task CreateScopedSystemAsync(bool subsection)
    {
        if (subsection && _blankBurst is { StartsWithSection:true } active)
        {
            PromptDependentSection(active);
            return;
        }
        if (!CanStartScopedSectionCreate(subsection) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial: false } cursor || _scopedSystemCreateOriginal is not { } original ||
            CaptureScopedSystemSelection(EstimateGrid.SelectedItem as EditableEstimateRow) is not { } selection)
        {
            SetStatus(ScopedSystemCreateUnavailableReason(), true);
            return;
        }
        var snapshot = _estimate;
        var visit = _scopedEstimateVisit;
        var owner = _scopedSession;
        var connection = _sqlConnectionString;
        var window = Window.GetWindow(this);
        var selected = selection.Primary;
        var currentItem = EstimateGrid.CurrentItem;
        var selectedColumn = EstimateGrid.CurrentCell.Column;
        var anchorRow = selected ?? (subsection ? ScopedSubsectionFallback() : null);
        var selectedSource = anchorRow?.Source;
        long? anchor = selectedSource?.SystemId;
        var action = subsection ? "Создание подраздела" : "Создание системы";
        string? submittedName = null;
        BlankBurst? burst = null;
        bool SameOwner() => ReferenceEquals(snapshot, _estimate) && _scopedSession == owner &&
            _scopedReadNonce == nonce && _sqlConnectionString == connection &&
            _scopedCursor?.IsCompletedContinuationOf(cursor) == true;
        // Submit updates UI state before it takes its FIFO ticket. Check
        // the frozen context there without reapplying the idle-writer gate
        // (by then this submission is already counted as a pending write).
        bool OwnerBeforeAdmission() => SameOwner() && visit == _scopedEstimateVisit && !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) && !_serverConflict &&
            ReferenceEquals(original, _scopedSystemCreateOriginal) && original.Identity == _scopedStructureIdentity &&
            _publishedEstimateRevision == _serverRevision && _visibleEstimateMode == "estimate" &&
            !_inlineStagesOn && EstimateWriteStateCurrent() && ScopedOrderViewReady &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlSectionCreateCommand.FixtureKind) == true &&
            ScopedSystemSelectionCurrent(selection) &&
            ReferenceEquals(anchorRow, selected ?? (subsection ? ScopedSubsectionFallback() : null)) &&
            ReferenceEquals(selectedSource, anchorRow?.Source) &&
            (selected is null || ReferenceEquals(currentItem, EstimateGrid.CurrentItem));
        bool Current() => OwnerBeforeAdmission() && CanStartScopedSectionCreate(subsection);
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || !Current()) return;

        try
        {
            var prompt = new PromptDialog(subsection ? "Новый подраздел" : "Новая система",
                subsection ? "Наименование подраздела" : "Наименование системы", "")
                { Owner = window };
            _scopedSystemCreatePrompt = true;
            try
            {
                if (prompt.ShowDialog() != true) return;
                submittedName = prompt.Value;
            }
            finally { _scopedSystemCreatePrompt = false; }
            if (!Current()) throw new SqlWriteDependencyException("Смета или выделение изменились.");
            var command = new SqlSectionCreateCommand(nonce, original, Guid.NewGuid(), owner, submittedName, anchor, subsection);
            EditableEstimateRow? displayedDraft = null;
            var display = ScopedInsertDisplay(OwnerBeforeAdmission, visible =>
            {
                var parent = checked((int?)command.CreatedParentId);
                if (parent is int p && !visible.Any(r => r.IsSystem && !r.IsCollapsed && r.Source.SystemId == p)) return null;
                var index = visible.Count;
                if (command.FollowingSectionId is long next)
                {
                    var following = visible.FirstOrDefault(r => r.IsSystem && r.Source.SystemId == next);
                    if (following is null) return null;
                    index = visible.IndexOf(following);
                }
                var local = checked(_nextPendingInsertId--);
                var draft = new EditableEstimateRow(new EstimateRow(RowKind.System,parent.HasValue ? 1 : 0,0,local,
                    false,"",submittedName.Trim(),"",0,0,0,null,false,"") { SystemId = local, ParentSystemId = parent })
                    { IsPendingInsert = true, DisplayNum = "…" };
                displayedDraft = draft;
                bool VisitCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled && !_serverConflict &&
                    _saveError is null && _scopedUnresolved is null && !_inlineStagesOn &&
                    _scopedEstimateVisit == visit && ReferenceEquals(window, Window.GetWindow(this)) &&
                    EstimateTablePanel.IsVisible && _visibleEstimateMode == "estimate" && CanShowPendingInsert &&
                    _scopedSession == owner && _sqlConnectionString == connection && _scopedReadNonce == nonce &&
                    _scopedCursor?.IsCompletedContinuationOf(cursor) == true && _scopedStructureIdentity == original.Identity &&
                    _estimate?.Locked == false && EstimateWriteStateCurrent() && !HasActiveEstimateEdit();
                burst = _blankBurst = new(null,local,VisitCurrent) { PaintDocument=snapshot, Following=command.FollowingSectionId };
                burst.Entries.Add(new(command.Intent.OperationId,anchor,draft));
                // Pin the original selection before the collection Add can
                // synchronously move WPF's current item (especially an empty КП).
                // This projection only runs after the exact FIFO admission.
                CaptureScopedInsertFocus(command.Intent.OperationId, visit, draft);
                return (index, draft);
            });
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                action, SqlSectionCreateCommand.CreationField, submittedName, ownerBeforeAdmission: OwnerBeforeAdmission,
                displayAccepted: () =>
                {
                    display.Begin();
                    UpdateUndoButtons();
                    if (!OwnerBeforeAdmission()) return;
                    if (displayedDraft is not { } draft)
                    {
                        CaptureScopedInsertFocus(command.Intent.OperationId, visit);
                        return;
                    }
                    var source = EstimateGrid.ItemsSource;
                    bool FocusOwner() => SameOwner() && visit == _scopedEstimateVisit && !_serverConflict &&
                        ReferenceEquals(window, Window.GetWindow(this)) && ReferenceEquals(source, EstimateGrid.ItemsSource) &&
                        _scopedInsertFocus?.Operation == command.Intent.OperationId && ScopedInsertEditorMayFocus &&
                        GridSelectionScope.IsCurrentRow(EstimateGrid,draft);
                    // This is a read-only local heading, not a SQL system ID.
                    // Transfer both selection and keyboard cell only within
                    // this accepted visit; a later selection owns itself.
                    if (!FocusOwner() || !GridSelectionScope.SelectSingleRow(EstimateGrid,draft) || !FocusOwner() ||
                        EstimateGrid.SelectedItems.Count != 1 || !ReferenceEquals(EstimateGrid.SelectedItem,draft) ||
                        !GridSelectionScope.RestoreCurrentCell(EstimateGrid,draft,NameColumn) || !FocusOwner() ||
                        !ReferenceEquals(EstimateGrid.CurrentCell.Item,draft) || !ReferenceEquals(EstimateGrid.SelectedItem,draft)) return;
                    EstimateGrid.ScrollIntoView(draft,NameColumn);
                }, cellOutcome: outcome =>
                {
                    // Only a selection still owned by this chain may return to its original anchor.
                    var source = EstimateGrid.ItemsSource;
                    bool RestoreOwner() => SameOwner() && visit == _scopedEstimateVisit &&
                        ReferenceEquals(window, Window.GetWindow(this)) && ReferenceEquals(source, EstimateGrid.ItemsSource) &&
                        ScopedInsertEditorMayFocus;
                    var restore = outcome != PendingCellOutcome.Confirmed && selection.Rows.Length == 1 && displayedDraft is { } draft &&
                        selected is not null && RestoreOwner() && EstimateGrid.SelectedItems.Count == 1 &&
                        ReferenceEquals(EstimateGrid.SelectedItem,EstimateGrid.CurrentCell.Item) &&
                        (ReferenceEquals(EstimateGrid.SelectedItem,draft) ||
                            burst?.Entries.Any(e=>ReferenceEquals(e.Draft,EstimateGrid.SelectedItem))==true);
                    if (outcome!=PendingCellOutcome.Confirmed && burst is not null)
                    {
                        burst.PaintDocument=null;
                        RemoveOwnedInsertDrafts(burst.Entries.Skip(1).Select(e=>e.Draft).ToArray());
                    }
                    if (outcome != PendingCellOutcome.Confirmed && _scopedInsertFocus?.Operation == command.Intent.OperationId)
                        _scopedInsertFocus = null;
                    display.Settle(outcome);
                    if (restore && RestoreOwner() && selected is not null &&
                        (EstimateGrid.SelectedItem is null || ReferenceEquals(EstimateGrid.SelectedItem,selected)) &&
                        GridSelectionScope.SelectSingleRow(EstimateGrid,selected) && RestoreOwner() &&
                        ReferenceEquals(EstimateGrid.SelectedItem,selected) && EstimateGrid.SelectedItems.Count == 1)
                        GridSelectionScope.RestoreCurrentCell(EstimateGrid,selected,selectedColumn);
                });
            if (burst is not null) await DrainSectionStepsAsync(burst,nonce,owner);
        }
        catch (Exception ex)
        {
            if (submittedName is not null && burst is null)
            {
                _cellRecovery.RecordFailure(_cellRecovery.BeginContract(checked((int)original.Identity.ContractId),
                    SqlSectionCreateCommand.CreationField, submittedName, action), false, ex.Message);
                ScheduleCellRecoveryReport();
            }
            if (SameOwner() || burst?.Current() == true) SetStatus(ex.Message, true);
        }
        finally
        {
            if (burst is not null) await CompleteSectionStepsAsync(burst);
        }
    }

    private async Task CompleteSectionStepsAsync(BlankBurst burst)
    {
        if (ReferenceEquals(burst,_blankBurst))
        {
            var compensate=burst.UndoActive && burst.FirstVisual==burst.Active+1 && burst.Current() &&
                ReferenceEquals(burst.PaintDocument,_estimate) && _scopedUndo.Count>0 &&
                _scopedUndo[^1].Command.Intent.OperationId==burst.Entries[burst.Active].Operation;
            FinishSectionSteps(burst);
            if (compensate && _scopedUndo.Count>0 && _scopedUndo[^1].Command.Intent.OperationId==burst.Entries[burst.Active].Operation)
                await ScopedUndoRedoAsync(true);
        }
    }

    // The worker has checked the generated ID, native order/tree and name. The proof
    // belongs only to those exact readback objects, not to an equal-looking later document.
    private sealed record CreatedSystemRead(EstimateDocument Document, SqlWriteReceipt Receipt, long Id)
    {
        internal bool Matches(EstimateDocument? document, SqlWriteReceipt receipt, Guid operation) =>
            ReferenceEquals(document, Document) && ReferenceEquals(receipt, Receipt) && Receipt.OperationId == operation;
    }

    private bool PrepareScopedCreatedSystemSelection(EstimateLoad loaded, bool continuous)
    {
        if (!continuous || _serverConflict || loaded.CreatedSystem is not { } proof ||
            proof.Id is <= 0 or > int.MaxValue ||
            _scopedConfirmedReadback is not { Command.Adapter: SqlSectionCreateCommand command } pending ||
            !proof.Matches(loaded.Estimate, pending.Receipt, pending.Command.Intent.OperationId) ||
            pending.Command.Intent.ClientSessionId != _scopedSession ||
            command.FixtureNonce != _scopedReadNonce || loaded.ScopedCursor?.ProtocolEpoch != command.Intent.ProtocolEpoch ||
            loaded.Estimate?.ContractId != _contractId || !pending.HistoryOwnerCurrent)
            return false;
        if (_blankBurst is { StartsWithSection:true } b && b.Entries[b.Active].Operation == pending.Command.Intent.OperationId)
            b.JustRead = (b.Entries[b.Active].Draft.Id,proof.Id);
        // Returning to the original anchor after selecting a draft is a new choice.
        if (!TakeScopedInsertFocus(pending.Command.Intent.OperationId) ||
            _blankBurst is { StartsWithSection:true } active &&
            (!ReferenceEquals(EstimateGrid.SelectedItem,active.Entries[active.Active].Draft) ||
             !ReferenceEquals(EstimateGrid.CurrentCell.Column,NameColumn)))
            return false;
        _focusSystemAfterReload = (int)proof.Id;
        _focusAfterReload = null;
        _editAfterReload = false;
        return true;
    }
}
