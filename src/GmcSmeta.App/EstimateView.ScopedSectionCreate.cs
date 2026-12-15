using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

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
        var owner = _scopedSession;
        var connection = _sqlConnectionString;
        var selected = EstimateGrid.SelectedItem as EditableEstimateRow;
        var anchorRow = selected ?? (subsection ? ScopedSubsectionFallback() : null);
        var selectedSource = anchorRow?.Source;
        long? anchor = selectedSource?.SystemId;
        var action = subsection ? "Создание подраздела" : "Создание системы";
        string? submittedName = null;
        bool SameOwner() => ReferenceEquals(snapshot, _estimate) && _scopedSession == owner &&
            _scopedReadNonce == nonce && _sqlConnectionString == connection &&
            _scopedCursor?.IsCompletedContinuationOf(cursor) == true;
        bool Current() => SameOwner() && ReferenceEquals(original, _scopedSystemCreateOriginal) &&
            ReferenceEquals(selected, EstimateGrid.SelectedItem) &&
            ReferenceEquals(anchorRow, selected ?? (subsection ? ScopedSubsectionFallback() : null)) &&
            ReferenceEquals(selectedSource, anchorRow?.Source) && CanStartScopedSectionCreate(subsection);
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || !Current()) return;

        try
        {
            var prompt = new PromptDialog(subsection ? "Новый подраздел" : "Новая система",
                subsection ? "Наименование подраздела" : "Наименование системы", "")
                { Owner = Window.GetWindow(this) };
            _scopedSystemCreatePrompt = true;
            try
            {
                if (prompt.ShowDialog() != true) return;
                submittedName = prompt.Value;
            }
            finally { _scopedSystemCreatePrompt = false; }
            if (!Current()) throw new SqlWriteDependencyException("Смета или выделение изменились.");
            var command = new SqlSectionCreateCommand(nonce, original, Guid.NewGuid(), owner, submittedName, anchor, subsection);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                action, SqlSectionCreateCommand.CreationField, submittedName);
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

    private void PrepareScopedCreatedSystemSelection(EstimateLoad loaded, bool continuous)
    {
        if (!continuous || _serverConflict || loaded.CreatedSystem is not { } proof ||
            proof.Id is <= 0 or > int.MaxValue ||
            _scopedConfirmedReadback is not { Command.Adapter: SqlSectionCreateCommand command } pending ||
            pending.Receipt.OperationId != proof.Operation || pending.Command.Intent.ClientSessionId != _scopedSession ||
            command.FixtureNonce != _scopedReadNonce || loaded.ScopedCursor?.ProtocolEpoch != command.Intent.ProtocolEpoch ||
            loaded.Estimate?.ContractId != _contractId ||
            !command.MatchesCreatedProjection(loaded.Estimate, proof.Id))
            return;
        _focusSystemAfterReload = (int)proof.Id;
        _focusAfterReload = null;
        _editAfterReload = false;
    }
}
