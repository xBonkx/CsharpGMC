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
        if (field is not ("name" or "unit" or "area_manual" or "qty") || _estimate is not { } document ||
            field == "qty" && (row.IsGroup || !NeedsIdentityQuantity(row.Id)) ||
            _scopedEstimateIdentity is not { } original || original.Owner.ContractId != _contractId ||
            original.Nonce != _scopedReadNonce || original.Owner.ProtocolEpoch != _scopedCursor?.ProtocolEpoch ||
            _scopedFeedKinds?.Contains(field is "qty" or "area_manual" ? SqlPurchasePriceKeyCommand.FixtureKind : SqlSchema32NoteCommand.CommandKind) != true ||
            _scopedCursor is not { IsPartial: false } || !ScopedEstimateReady(document) ||
            !ReferenceEquals(_scopedIdentityCursor, _scopedCursor) ||
            !ScopedInlineNoteReady ||
            _scopedCellBurst is not null || _visibleEstimateMode != "estimate" ||
            row.IsSystem || row.OutOfKp || !(row.IsGroup ? EstimateGrid.Items.Contains(row) : !row.IsVirtual && _rows.Contains(row)) ||
            !EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, document.Locked, document.SmrMode == "pos", document.BasisAllowed,
                _serverConflict, Volatile.Read(ref _pendingWrites))) return false;
        var ids = row.IsGroup ? row.GroupMemberIds : new[] { (long)row.Id };
        return ids.Count is >= 1 and <= EstimateDragPlan.MaxPositions && ids.All(id => original.Supports(id, field)) &&
            (!row.IsGroup || field is ("name" or "unit") && original.Group(row.GroupKey).SequenceEqual(ids.Order()));
    }

    private async Task SubmitIdentityInputAsync(EditableEstimateRow row, string field, string input,
        Func<bool>? editorCurrent)
    {
        var original = _scopedEstimateIdentity; var document = _estimate; var cursor = _scopedCursor;
        var connection = _sqlConnectionString; var session = _scopedSession;
        var ids = row.IsGroup ? row.GroupMemberIds.ToArray() : new[] { (long)row.Id };
        var groupKey = row.IsGroup ? row.GroupKey : null;
        var recovery = _cellRecovery.Begin(ids, field, input, row.Source.Name);
        var preparing = false;
        bool Current() => ReferenceEquals(original, _scopedEstimateIdentity) && ReferenceEquals(document, _estimate) &&
            ReferenceEquals(cursor, _scopedCursor) && connection == _sqlConnectionString && session == _scopedSession &&
            original?.Nonce == _scopedReadNonce && !_detached && CanEditIdentityCell(row, field) &&
            (!row.IsGroup || row.GroupMemberIds.SequenceEqual(ids));
        try
        {
            if (original is null || !Current() || editorCurrent?.Invoke() == false)
                throw new SqlWriteDependencyException("Изменился исходный редактор КП.");
            _scopedWritePending = true; preparing = true;
            SetStatus("Подготовка изменения КП…", false);
            // The input has now been copied from the verified editor. Reentrant
            // status events must still be checked before releasing that editor.
            _scopedWritePending = false; preparing = false;
            if (!Current() || editorCurrent?.Invoke() == false)
                throw new SqlWriteDependencyException("Изменился исходный редактор КП.");
            _scopedWritePending = true; preparing = true;
            var prepared = await Task.Run(() =>
            {
                var command = SqlEstimateIdentityCommand.Create(original, field, ids, input, Guid.NewGuid(), session, groupKey);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            _scopedWritePending = false; preparing = false;
            if (!Current()) throw new SqlWriteDependencyException("Данные КП изменились во время подготовки; ввод сохранён.");
            await SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input, Current);
        }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            SetStatus(ex.Message, true); ScheduleCellRecoveryReport();
        }
        finally { if (preparing) _scopedWritePending = false; }
    }
}
