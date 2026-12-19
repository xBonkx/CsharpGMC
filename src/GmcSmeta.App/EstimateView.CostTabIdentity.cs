using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Do not infer identity admission from a financial writer. Legal
    // ownership and the exact native name/unit have their own snapshot.
    private SqlEstimateIdentityOriginal? CostTabRootIdentity(long id, long system, string name, string unit,
        string field, SqlWriteFeedCursor? visible, IReadOnlySet<string>? enabled)
    {
        if (field is not ("name" or "unit") || visible?.IsCompletedContinuationOf(_scopedCursor) != true ||
            _scopedCursor is not { IsPartial: false } owner || !ReferenceEquals(_scopedIdentityCursor, owner) ||
            _scopedEstimateIdentity is not { } native || native.Nonce != _scopedReadNonce ||
            native.Owner.ContractId != _contractId || native.Owner.ObjectId != _objectId ||
            native.Owner.ProtocolEpoch != owner.ProtocolEpoch ||
            enabled?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            _doc is not { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } ||
            _estimate is not { Locked: false, MoneyFromStages: false } ||
            !SqlEstimateIdentityCommand.SupportsCostTabRootText(native, id, field))
            return null;
        var source = native.Rows[id];
        return source.System == system && (source.Name.Value as string ?? "") == name &&
            (source.Unit.Value as string ?? "") == unit ? native : null;
    }

    private SqlEstimateIdentityOriginal? MaterialsCostTabIdentity(MaterialsRow row, string field, SqlWriteFeedCursor cursor) =>
        _materialsMode == "kp" && !row.IsGroup && !row.IsSub && !row.HasChildren &&
        row.Source is { ParentId: null, IsAreaSummary: false, Work: false } source &&
        source.Id == row.PositionId && ReferenceEquals(source, _materialsById.GetValueOrDefault(source.Id)) &&
        source.Name == row.Name && source.Unit == row.Unit
            ? CostTabRootIdentity(row.PositionId, source.SystemId, row.Name, row.Unit, field, cursor, _materialsFeedKinds)
            : null;

    // Summary indents regular positions under a system header; that is
    // presentation, not a component/ownership flag. SQL proves ParentId.
    private SqlEstimateIdentityOriginal? SummaryCostTabIdentity(SummaryRow row, string field) =>
        _summaryMode == "kp" && row.Kind == "pos" && !row.IsWork && !row.IsTransport && !row.IsFact &&
        !row.HasKids && row.MemberIds is [var id] && id == row.PositionId &&
        _summaryFeedObserved?.IsCompletedContinuationOf(_scopedSummaryCursor) == true
            ? CostTabRootIdentity(id, row.SystemId, row.Name, row.Unit, field, _scopedSummaryCursor, _summaryFeedKinds)
            : null;

    private void QueueMaterialsCostTabIdentity(ScopedMaterialsEditor editor, SqlEstimateIdentityOriginal original, string input)
    {
        var row = editor.Row;
        var observed = _materialsFeedObserved;
        var generation = _materialsLoadVersion;
        var order = _materialsOrderVersion;
        var owner = _scopedCursor;
        bool Current() => _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
            editor.Visit == _materialsFeedVisit && generation == _materialsLoadVersion && order == _materialsOrderVersion &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) &&
            ReferenceEquals(observed, _materialsFeedObserved) && ReferenceEquals(editor.Snapshot, _materialsData) &&
            ReferenceEquals(original, MaterialsCostTabIdentity(row, editor.Field, editor.Cursor)) &&
            MaterialsGrid.Items.Contains(row) &&
            !_materialsLoading && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending;
        _ = SubmitCostTabRootIdentityAsync(original, row.PositionId, editor.Field, input, row.Name, Current);
    }

    private async Task SubmitCostTabRootIdentityAsync(SqlEstimateIdentityOriginal original, long id, string field,
        string input, string name, Func<bool> capturedTab)
    {
        var snapshot = _estimate;
        var session = _scopedSession;
        var connection = _sqlConnectionString;
        var metadata = _doc;
        var cursor = _scopedCursor;
        var window = Window.GetWindow(this);
        var label = (_visibleEstimateMode == "summary" ? "Сводная: " : "Материалы: ") + name;
        var recovery = _cellRecovery.Begin([id], field, input, name);
        var preparing = false;
        bool Current() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            snapshot is { Locked: false, MoneyFromStages: false } && ReferenceEquals(snapshot, _estimate) &&
            session == _scopedSession && connection == _sqlConnectionString && original.Nonce == _scopedReadNonce &&
            ReferenceEquals(metadata, _doc) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(original, _scopedEstimateIdentity) && ReferenceEquals(window, Window.GetWindow(this)) &&
            capturedTab();
        try
        {
            if (_scopedWritePending || snapshot is null || !ScopedEstimateReady(snapshot) || !Current())
                throw new SqlWriteDependencyException("Изменился исходный редактор.");
            _scopedWritePending = true;
            preparing = true;
            var prepared = await Task.Run(() =>
            {
                var command = SqlEstimateIdentityCommand.CreateCostTabRootText(original, id, field, input, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            _scopedWritePending = false;
            preparing = false;
            if (!Current())
                throw new SqlWriteDependencyException("Данные изменились во время подготовки. Ввод не отправлен.");
            // The common owner has already counted this one edit when it calls
            // the gate; check the captured publication, not idle readiness.
            await SubmitScopedCellAsync(prepared, [id], label, field, input,
                ownerBeforeAdmission: () => Current() && ScopedIdentityHandoffReady());
        }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        finally { if (preparing) _scopedWritePending = false; }
    }
}
