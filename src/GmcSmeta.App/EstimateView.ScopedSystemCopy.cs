using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedSystemCopyPreparing;

    private bool CanStartScopedSystemCopy(EditableEstimateRow? row) =>
        !_scopedSystemCopyPreparing && _estimate is { } snapshot && _scopedReadNonce is not null &&
        _scopedCursor is { IsPartial: false } && _scopedStructureIdentity is { } owner &&
        SqlSystemCopyCommand.Supports(owner) && _scopedFeedKinds?.Contains(SqlSystemCopyCommand.FixtureKind) == true &&
        ScopedStructureContextReady(snapshot) && ScopedOrderViewReady && !HasNestedCacheActivity &&
        row is not null && CommandSelectionCurrent([row]) && CopySourceSystem(row) is { } system &&
        SqlSystemCopyCommand.SupportsPlainSystem(snapshot, system.Source.SystemId);

    private async Task CopyScopedSystemAsync()
    {
        var row = EstimateGrid.SelectedItem as EditableEstimateRow;
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || !CanStartScopedSystemCopy(row) ||
            _estimate is not { } snapshot || _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            _scopedStructureIdentity is not { } owner || CopySourceSystem(row) is not { } source ||
            Window.GetWindow(this) is not { } window) return;
        var sourceId = source.Source.SystemId;
        var visit = _scopedEstimateVisit;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        bool OwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) && visit == _scopedEstimateVisit &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            session == _scopedSession && nonce == _scopedReadNonce && owner == _scopedStructureIdentity &&
            connection == _sqlConnectionString && _scopedFeedKinds?.Contains(SqlSystemCopyCommand.FixtureKind) == true &&
            _visibleEstimateMode == "estimate" && !_inlineStagesOn && !_serverConflict &&
            _publishedEstimateRevision == _serverRevision && EstimateWriteStateCurrent() &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && ScopedOrderViewReady &&
            row is not null && CommandSelectionCurrent([row]) && ReferenceEquals(source, CopySourceSystem(row));

        _scopedSystemCopyPreparing = true;
        try
        {
            var names = _rows.Where(r => r.IsSystem).Select(r => r.Name).ToArray();
            var dialog = new PromptDialog("Копировать систему в текущее КП",
                source.ParentSystemId is null ? "Название копии системы" : "Название копии подраздела",
                SqlServerSystemCopy.SuggestName(source.Name, names)) { Owner = window };
            if (dialog.ShowDialog() != true || !OwnerCurrent()) return;
            var basis = await SqlSystemCopyCommand.CaptureAsync(connection, nonce, owner, snapshot, sourceId, cursor);
            if (!OwnerCurrent() || !ScopedStructureContextReady(snapshot)) return;
            var command = SqlSystemCopyCommand.Create(nonce, basis, dialog.Value, Guid.NewGuid(), session);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                "Копирование системы", SqlSystemCopyCommand.CopyField, dialog.Value, ownerBeforeAdmission: OwnerCurrent);
        }
        catch (Exception ex) { if (OwnerCurrent()) SetStatus(ex.Message, true); }
        finally { _scopedSystemCopyPreparing = false; }
    }

    private bool CanDeleteOwnScopedSystemCopy(EditableEstimateRow? row) =>
        row is { IsSystem: true } &&
        ReferenceEquals(EstimateGrid.SelectedItem, row) && CommandSelectionCurrent([row]) &&
        _estimate is { } snapshot && ScopedStructureContextReady(snapshot) && ScopedOrderViewReady &&
        !HasNestedCacheActivity && ScopedHistoryReady(undo: true) &&
        _scopedUndo[^1] is { Command.Adapter: SqlSystemCopyCommand copy } previous &&
        copy.MatchesOwnCreatedCopy(row.Source.SystemId, _scopedSession, previous.Result);

    private async Task DeleteOwnScopedSystemCopyAsync(EditableEstimateRow row)
    {
        if (!CanDeleteOwnScopedSystemCopy(row) || Window.GetWindow(this) is not { } window) return;
        var previous = _scopedUndo[^1];
        var snapshot = _estimate;
        var visit = _scopedEstimateVisit;
        var source = row.Source;
        var name = row.Name;
        bool TargetCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) && _visibleEstimateMode == "estimate" &&
            visit == _scopedEstimateVisit && ReferenceEquals(snapshot, _estimate) &&
            ReferenceEquals(row.Source, source) && row.Name == name &&
            ReferenceEquals(EstimateGrid.SelectedItem, row) && CommandSelectionCurrent([row]) &&
            _scopedUndo.Count != 0 && ReferenceEquals(_scopedUndo[^1].Command, previous.Command) &&
            ReferenceEquals(_scopedUndo[^1].Result, previous.Result);
        if (!TargetCurrent() || MessageBox.Show(window,
            $"Удалить свою копию «{name}» со всеми скопированными строками? Исходная система останется.",
            "Удалить свою копию системы", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes || !TargetCurrent() || !CanDeleteOwnScopedSystemCopy(row)) return;
        try
        {
            await TryRunScopedSystemCopyHistoryAsync(undo: true, previous, TargetCurrent, source.SystemId);
        }
        catch (Exception ex) { if (TargetCurrent()) SetStatus(ex.Message, true); }
    }

    private async Task<bool> TryRunScopedSystemCopyHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous,
        Func<bool>? commandOwner = null, long? expectedRemovedCopy = null)
    {
        if (previous.Command.Adapter is not SqlSystemCopyCommand command) return false;
        var steps = undo ? _scopedUndo : _scopedRedo;
        var visit = _scopedEstimateVisit;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var snapshot = _estimate;
        var cursor = _scopedCursor;
        bool Current() => commandOwner?.Invoke() != false && steps.Count != 0 &&
            ReferenceEquals(steps[^1].Command, previous.Command) &&
            ReferenceEquals(steps[^1].Result, previous.Result) && visit == _scopedEstimateVisit &&
            session == _scopedSession && command.FixtureNonce == _scopedReadNonce && connection == _sqlConnectionString &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            _scopedFeedKinds?.Contains(SqlSystemCopyCommand.FixtureKind) == true &&
            !_detached && IsLoaded && IsVisible && IsEnabled && _visibleEstimateMode == "estimate" &&
            !_inlineStagesOn && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
        if (!Current() || snapshot is null || cursor is null || !ScopedStructureContextReady(snapshot)) return true;
        var next = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, command.FixtureNonce, (conn, tx, token) =>
        {
            var live = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, cursor);
            if (!live.IsCompletedContinuationOf(cursor)) throw SqlSystemCopyCommand.Changed();
            return command.CreateHistory(conn, tx, session, previous.Result, Guid.NewGuid(), token);
        }, default);
        if (!Current() || !ScopedStructureContextReady(snapshot)) return true;
        if (expectedRemovedCopy is long id && !next.RemovesCopyWithId(id)) throw SqlSystemCopyCommand.Changed();
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(next.Intent, next),
            undo ? "Отмена копирования системы" : "Повтор копирования системы",
            SqlSystemCopyCommand.CopyField, "Проверенная собственная копия", undo ? -1 : 1, ownerBeforeAdmission: Current);
        return true;
    }
}
