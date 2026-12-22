using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // The SQL receipt/readback, not a local ID or name match, owns the
    // batch lifetime. Edits before the receipt are buffered in input order.
    private sealed record BulkInsertPreview(int SystemId, int? AfterRootId,
        IReadOnlyList<EditableEstimateRow> Rows)
    {
        public Dictionary<int, EditableEstimateRow> ById { get; } = Rows.ToDictionary(r => r.Id);
        public Dictionary<(int Id, string Field), string> LastCommitted { get; } = new();
        public Queue<CellEditRecoveryLedger.Attempt> Buffered { get; } = new();
        public IReadOnlyDictionary<int, int>? ServerIds { get; set; }
    }
    private BulkInsertPreview? _bulkInsertPreview;

    private bool OwnsBulkDraft(EditableEstimateRow row) =>
        _bulkInsertPreview is { } batch && row.IsPendingInsert && row.Id < 0 &&
        ReferenceEquals(batch.ById.GetValueOrDefault(row.Id), row);

    internal static Dictionary<int, int>? MapBulkInsertIds(
        IReadOnlyList<EditableEstimateRow> drafts, IReadOnlyList<long> insertedIds)
    {
        if (drafts.Count == 0 || drafts.Count != insertedIds.Count) return null;
        var mapping = new Dictionary<int, int>(drafts.Count);
        var unique = new HashSet<long>();
        for (var i = 0; i < drafts.Count; i++)
        {
            var row = drafts[i];
            var serverId = insertedIds[i];
            if (!row.IsPendingInsert || row.Id >= 0 || serverId is <= 0 or > int.MaxValue ||
                !unique.Add(serverId) || !mapping.TryAdd(row.Id, (int)serverId))
                return null;
        }
        return mapping;
    }

    private static string InitialBulkDraftText(EditableEstimateRow row, string field) => field switch
    {
        "name" => row.Source.Name,
        "unit" => row.Source.Unit,
        "qty" => EstimateVisualPolicy.Quantity(row.Source.Qty),
        "price" => EstimateVisualPolicy.Money(row.Source.Price),
        "purchase_price" => EstimateVisualPolicy.Money(row.Source.PurchasePrice),
        "work_price" => EstimateVisualPolicy.Money(row.Source.WorkPrice),
        "note" => row.Source.Note,
        _ => ""
    };

    private bool CommitBulkDraftCell(EditableEstimateRow row, string field, string input)
    {
        if (_bulkInsertPreview is not { } batch || !OwnsBulkDraft(row) ||
            !ValidateDraftCellInput(field, input)) return false;
        var key = (row.Id, field);
        var previous = batch.LastCommitted.GetValueOrDefault(key) ?? InitialBulkDraftText(row, field);
        if (previous == input) return true;
        batch.LastCommitted[key] = input;
        if (batch.ServerIds is { } map)
            QueueSave(map[row.Id], field, input, row.Id);
        else
        {
            batch.Buffered.Enqueue(_cellRecovery.BeginDraft(row.Id, field, input, row.Name));
            TrackCellMoneyEdit(row.Id, field, input);
        }
        return true;
    }

    private bool ValidateDraftCellInput(string field, string input)
    {
        // A temporary row has no reliable cell-reference context yet.
        // Plain arithmetic can still use the normal SQL numeric parser.
        if (field is "qty" or "price" or "purchase_price" or "work_price")
        {
            var trimmed = input.Trim();
            if (trimmed.Length > 0 && (NumberText.Parse(trimmed) is not decimal number || number < 0m))
            {
                SetStatus("Недопустимое число или формула новой позиции.", true);
                return false;
            }
        }
        if (field == "unit" && input.Trim().Length > 32)
        {
            SetStatus("Единица измерения длиннее 32 символов.", true);
            return false;
        }
        return true;
    }

    // Call while the original insert still owns the ordered write gate.
    // Dependent edits can only target positive IDs from its confirmed receipt.
    private void ForgetAmbiguousDraftHistory()
    {
        // Do not republish queued history as if an ambiguous COMMIT were a
        // confirmed local edit during the subsequent authoritative reload.
        while (_cellUndoReceipts.TryDequeue(out _)) { }
        MainWindow.Undo?.Forget(_contractId);
    }

    private async Task AcceptBulkInsertReceiptAsync(SqlServerDatabase.SaveResult receipt)
    {
        if (!receipt.Saved || receipt.CellBefore is null || receipt.CellAfter is null ||
            receipt.CellBaseline?.ContractId != _contractId || receipt.Revision != _serverRevision)
        {
            ForgetAmbiguousDraftHistory();
            throw new InvalidOperationException("Не получён подтверждённый снимок вставки. Требуется сверка SQL.");
        }

        var batch = _bulkInsertPreview;
        var map = batch is null ? null : MapBulkInsertIds(batch.Rows, receipt.InsertedPositionIds);
        if (batch is not null && (map is null || map.Values.Any(RowViewIndex.ByPositionId.ContainsKey)))
        {
            ForgetAmbiguousDraftHistory();
            throw new InvalidOperationException("Вставка подтверждена не полностью: список новых ID не совпадает.");
        }

        // Do not advance the baseline or queue Undo before the published drafts
        // have a complete receipt. Reconcile a rejected ACK without replaying it.
        AcceptMoveReceipt(receipt);
        if (batch is null || map is null) return;
        batch.ServerIds = map;
        await FlushDraftEditsUnderLockAsync(batch.Buffered, id => map[id]);
    }

    private async Task FlushDraftEditsUnderLockAsync(Queue<CellEditRecoveryLedger.Attempt> buffered,
        Func<int, int> resolve)
    {
        while (buffered.TryDequeue(out var draftEdit))
        {
            var real = CellEditRecoveryLedger.ResolveDraft(draftEdit, resolve(checked((int)draftEdit.PositionIds[0])));
            ContractCellSaveQueue.Receipt saved;
            try
            {
                saved = await Task.Run(() => WriteCellUnderLock(new ContractCellSaveQueue.Edit(
                    checked((int)real.PositionIds[0]), real.Field, real.Input)));
            }
            catch (Exception ex)
            {
                _cellRecovery.RecordFailure(real, true, ex.Message);
                ForgetAmbiguousDraftHistory();
                throw;
            }
            if (!saved.Saved)
            {
                _cellRecovery.RecordFailure(real, saved.UnknownCommit, saved.Error);
                throw new InvalidOperationException(saved.Error ?? "Правка новой позиции не подтверждена.");
            }
        }
    }

    private void RecordUnsentBulkEdits(string error)
    {
        if (_bulkInsertPreview is not { } batch) return;
        RecordUnsentDraftEdits(batch.Buffered, id => batch.ServerIds?.GetValueOrDefault(id), error);
    }

    private void RecordUnsentDraftEdits(Queue<CellEditRecoveryLedger.Attempt> buffered,
        Func<int, int?> resolve, string error)
    {
        while (buffered.TryDequeue(out var edit))
        {
            if (resolve(checked((int)edit.PositionIds[0])) is int serverId && serverId > 0)
                edit = CellEditRecoveryLedger.ResolveDraft(edit, serverId);
            _cellRecovery.RecordFailure(edit, false, error);
        }
    }

    internal static List<EditableEstimateRow>? BuildBulkInsertRows(
        EditableEstimateRow section, IReadOnlyList<CopiedRow> rows, ref int nextId)
    {
        if (!section.IsSystem || section.Source.SystemId <= 0 ||
            SqlServerDatabase.ValidateCopiedRows(rows) is not null)
            return null;
        return BuildValidatedBulkInsertRows(section.Source, rows, ref nextId);
    }

    private static List<EditableEstimateRow> BuildValidatedBulkInsertRows(
        EstimateRow section, IReadOnlyList<CopiedRow> rows, ref int nextId)
    {
        var drafts = new List<EditableEstimateRow>();
        var id = nextId;
        foreach (var row in rows)
        {
            var rootId = checked(id--);
            drafts.Add(new EditableEstimateRow(new EstimateRow(
                RowKind.Position, section.Level + 1, section.SortKey, rootId,
                false, "", row.Name, row.Unit, row.Qty, row.Price, 0m,
                row.PurchasePrice, false, row.Note)
            {
                SystemId = section.SystemId,
                ParentSystemId = section.ParentSystemId,
                Formulas = row.Formulas,
                WorkPrice = row.WorkPrice
            }) { IsPendingInsert = true, IsAmountPending = true, DisplayNum = "…" });
            foreach (var child in row.Children ?? Array.Empty<CopiedChild>())
                drafts.Add(new EditableEstimateRow(new EstimateRow(
                    RowKind.Position, section.Level + 2, section.SortKey, checked(id--),
                    true, "", child.Name, child.Unit, child.Qty, 0m, 0m, null, false, child.Note)
                {
                    SystemId = section.SystemId,
                    ParentSystemId = section.ParentSystemId,
                    ParentPositionId = rootId
                }) { IsPendingInsert = true, IsAmountPending = true, DisplayNum = "…" });
        }
        nextId = id;
        return drafts;
    }

    // The target and original revision are frozen before publication. The
    // projection can replace section header instances and the user may move
    // selection while the gate is waiting; neither may retarget this command.
    private bool BulkInsertWriteCurrent(EstimateDocument snapshot, string revision,
        int systemId, long? afterId)
    {
        if (_bulkInsertPreview is not { } batch ||
            batch.SystemId != systemId || batch.AfterRootId != afterId ||
            _deletePreview is not null || _moveReadbackPending ||
            !ActiveEstimateDeleteWriter() || _visibleEstimateMode != "estimate" ||
            _serverConflict || _cellSaveQueue.Blocked || _saveError is not null ||
            !ReferenceEquals(snapshot, _estimate) || snapshot.Locked ||
            string.IsNullOrWhiteSpace(revision) || revision != _serverRevision ||
            revision != _publishedEstimateRevision || Volatile.Read(ref _pendingWrites) != (_draftDeleteRunning ? 2 : 1) ||
            _cellSaveQueue.PendingCount != 0 || HasNestedCacheActivity ||
            _pendingEstimateInserts.Count != 0 || !IsDragPilot()) return false;
        var index = RowViewIndex;
        if (index.FindSection(systemId) is null) return false;
        return afterId is null || (afterId is > 0 and <= int.MaxValue &&
            index.ByPositionId.TryGetValue((int)afterId.Value, out var anchor) &&
            !anchor.IsSub && anchor.Source.ParentPositionId is null && anchor.Source.SystemId == systemId);
    }

    private void TryPublishBulkInsertPreview(int systemId, long? afterId, IReadOnlyList<CopiedRow> rows)
    {
        // Start with the unfiltered ordinary grid. Stage/group/fold money and
        // nested editors require their own preview policy; retain safe SQL fallback.
        if (_bulkInsertPreview is not null || _pendingEstimateInserts.Count != 0 ||
            _visibleEstimateMode != "estimate" || _inlineStagesOn || _doc.IsStage ||
            HasNestedCacheActivity || !CanShowPendingInsert || _ordinaryComponentsCollapsed ||
            !IsDragPilot() || Volatile.Read(ref _pendingWrites) != 1)
            return;
        var index = RowViewIndex;
        if (afterId is long anchorId && (anchorId <= 0 || anchorId > int.MaxValue ||
            !index.ByPositionId.TryGetValue((int)anchorId, out var anchorRow) ||
            anchorRow.IsSub || anchorRow.Source.ParentPositionId is not null ||
            anchorRow.Source.SystemId != systemId)) return;
        var section = index.FindSection(systemId);
        if (section is null || section.IsCollapsed ||
            EstimateGrid.ItemsSource is not IEnumerable<EditableEstimateRow> visible)
            return;
        var rootId = afterId is long anchor ? checked((int)anchor) : (int?)null;
        if (PendingInsertIndex(visible, systemId, rootId) < 0 ||
            !visible.Any(row => ReferenceEquals(row, section)))
            return;
        var drafts = BuildBulkInsertRows(section, rows, ref _nextPendingInsertId);
        if (drafts is null) return;
        _bulkInsertPreview = new BulkInsertPreview(systemId, rootId, drafts);
        ApplyFilter();
        // The shared money worker is started by the caller once the frozen
        // batch has been published, or marks an invisible insert as unknown.
        UpdateUndoButtons();
    }

    private void IncludeBulkInsertPreview(List<EditableEstimateRow> visible)
    {
        if (_bulkInsertPreview is not { } batch) return;
        if (CanShowPendingInsert && !_inlineStagesOn && !_ordinaryComponentsCollapsed &&
            !_collapsedSectionIds.Contains(batch.SystemId) &&
            visible.Any(row => row.IsSystem && row.Source.SystemId == batch.SystemId))
        {
            var at = PendingInsertIndex(visible, batch.SystemId, batch.AfterRootId);
            // A single list insertion; ApplyFilter publishes at most one Reset on
            // the original observable collection, not 5000 individual Add events.
            if (at >= 0) visible.InsertRange(at, batch.Rows);
        }
        // Keep the real section view models: the shared money worker changes
        // only display properties, preserving selection and collapse state.
    }

    private void ReconcileBulkInsert(EstimateDocument document)
    {
        RecordUnsentBulkEdits(_saveError ?? "Правка черновика не отправлена до сверки.");
        if (_bulkInsertPreview is not { ServerIds: { } map } batch) return;
        var positions = document.PositionsInOrder.ToDictionary(r => r.Id);
        foreach (var draft in batch.Rows)
        {
            var id = map[draft.Id];
            if (ConfirmedDraftWasDeleted(draft.Id, positions.ContainsKey(id))) continue;
            var parent = draft.Source.ParentPositionId is int localParent
                ? (int?)map[localParent] : null;
            if (!positions.TryGetValue(id, out var actual) || actual.SystemId != batch.SystemId ||
                actual.ParentPositionId != parent)
            {
                _saveError ??= "Одна или несколько новых позиций изменились до подтверждённой сверки.";
                continue;
            }
            if (ReferenceEquals(EstimateGrid.SelectedItem, draft))
            {
                _focusAfterReload = id;
                _focusSystemAfterReload = null;
                _editAfterReload = false;
            }
        }
    }

    private void RestoreRejectedBulkInsert()
    {
        if (_bulkInsertPreview is not { } batch) return;
        RecordUnsentBulkEdits(_saveError ?? "Пакетная вставка отклонена; правки черновиков не отправлены.");
        ResetCellMoneyPreview();
        _bulkInsertPreview = null;
        try
        {
            ApplyFilter(bulkReadback: true);
            if (_estimate is { } snapshot) PublishEstimateMoney(snapshot);
        }
        catch (Exception ex)
        {
            // A failed local repaint must not suppress the original write
            // refusal or skip the authoritative reload scheduled by the caller.
            _bulkInsertPreview = batch;
            InvalidateCellMoneyPreview();
            System.Diagnostics.Trace.TraceError("Bulk insert rollback repaint: " + ex.Message);
        }
    }
}
