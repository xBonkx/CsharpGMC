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

    private EditableEstimateRow? ScopedSubsectionFallback() => EstimateGrid.Items.OfType<EditableEstimateRow>()
        .FirstOrDefault(row => row.IsSystem && row.Level == 0 && IsRealCommandRow(row));

    private bool CanStartScopedSectionCreate(bool subsection)
    {
        if (_scopedSystemCreatePrompt || _estimate is not { } snapshot ||
            _scopedSystemCreateOriginal is not { } original || original.Identity != _scopedStructureIdentity ||
            original.Sections.Count >= SqlSectionOrderOriginal.MaxSections ||
            _scopedFeedKinds?.Contains(SqlSectionCreateCommand.FixtureKind) != true ||
            !ScopedStructureContextReady(snapshot) || !ScopedOrderViewReady || HasNestedCacheActivity)
            return false;
        return EstimateGrid.SelectedItem switch
        {
            null => EstimateGrid.SelectedItems.Count == 0 && (!subsection ||
                ScopedSubsectionFallback() is { } first && original.Sections.Any(section => section.Id == first.Source.SystemId)),
            EditableEstimateRow row => EstimateGrid.SelectedItems.Count == 1 &&
                ReferenceEquals(EstimateGrid.CurrentItem, row) && CommandSelectionCurrent([row]) &&
                original.Sections.Any(section => section.Id == row.Source.SystemId),
            _ => false
        };
    }

    private async Task CreateScopedSystemAsync(bool subsection)
    {
        if (!CanStartScopedSectionCreate(subsection) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial: false } cursor || _scopedSystemCreateOriginal is not { } original)
        {
            SetStatus("Создание системы недоступно: нужна подтверждённая смета и обычное выделение.", true);
            return;
        }
        var snapshot = _estimate;
        var visit = _scopedEstimateVisit;
        var owner = _scopedSession;
        var connection = _sqlConnectionString;
        var window = Window.GetWindow(this);
        var selected = EstimateGrid.SelectedItem as EditableEstimateRow;
        var anchorRow = selected ?? (subsection ? ScopedSubsectionFallback() : null);
        var selectedSource = anchorRow?.Source;
        long? anchor = selectedSource?.SystemId;
        var action = subsection ? "Создание подраздела" : "Создание системы";
        string? submittedName = null;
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
            ReferenceEquals(selected, EstimateGrid.SelectedItem) &&
            ReferenceEquals(anchorRow, selected ?? (subsection ? ScopedSubsectionFallback() : null)) &&
            ReferenceEquals(selectedSource, anchorRow?.Source) &&
            (selected is null ? EstimateGrid.SelectedItems.Count == 0 :
                EstimateGrid.SelectedItems.Count == 1 && ReferenceEquals(EstimateGrid.CurrentItem, selected) &&
                CommandSelectionCurrent([selected]));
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
                return (index, draft);
            });
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                action, SqlSectionCreateCommand.CreationField, submittedName, ownerBeforeAdmission: OwnerBeforeAdmission,
                displayAccepted: () =>
                {
                    display.Begin();
                    if (OwnerBeforeAdmission()) CaptureScopedInsertFocus(command.Intent.OperationId, visit, displayedDraft);
                }, cellOutcome: outcome =>
                {
                    if (outcome != PendingCellOutcome.Confirmed && _scopedInsertFocus?.Operation == command.Intent.OperationId)
                        _scopedInsertFocus = null;
                    display.Settle(outcome);
                });
        }
        catch (Exception ex)
        {
            if (submittedName is not null)
            {
                _cellRecovery.RecordFailure(_cellRecovery.BeginContract(checked((int)original.Identity.ContractId),
                    SqlSectionCreateCommand.CreationField, submittedName, action), false, ex.Message);
                ScheduleCellRecoveryReport();
            }
            if (SameOwner()) SetStatus(ex.Message, true);
        }
    }

    // The worker has checked the generated ID, native order/tree and name. The proof
    // belongs only to those exact readback objects, not to an equal-looking later document.
    private sealed record CreatedSystemRead(EstimateDocument Document, SqlWriteReceipt Receipt, long Id)
    {
        internal bool Matches(EstimateDocument? document, SqlWriteReceipt receipt, Guid operation) =>
            ReferenceEquals(document, Document) && ReferenceEquals(receipt, Receipt) && Receipt.OperationId == operation;
    }

    private void PrepareScopedCreatedSystemSelection(EstimateLoad loaded, bool continuous)
    {
        if (!continuous || _serverConflict || loaded.CreatedSystem is not { } proof ||
            proof.Id is <= 0 or > int.MaxValue ||
            _scopedConfirmedReadback is not { Command.Adapter: SqlSectionCreateCommand command } pending ||
            !proof.Matches(loaded.Estimate, pending.Receipt, pending.Command.Intent.OperationId) ||
            pending.Command.Intent.ClientSessionId != _scopedSession ||
            command.FixtureNonce != _scopedReadNonce || loaded.ScopedCursor?.ProtocolEpoch != command.Intent.ProtocolEpoch ||
            loaded.Estimate?.ContractId != _contractId || !pending.HistoryOwnerCurrent ||
            !TakeScopedInsertFocus(pending.Command.Intent.OperationId))
            return;
        _focusSystemAfterReload = (int)proof.Id;
        _focusAfterReload = null;
        _editAfterReload = false;
    }
}
