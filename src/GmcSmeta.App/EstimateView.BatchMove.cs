using System.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private async Task MoveSelectedBlockAsync(EditableEstimateRow[] selection, int direction)
    {
        if (!IsDragPilot() || !CommandSelectionCurrent(selection) || selection.Any(r => r.IsSystem) ||
            _estimate is not { } snapshot || !CanAppendImport(_publishedEstimateRevision))
        {
            SetStatus("Пакетный перенос доступен для обычных позиций в GmcSmetaPilot_*.", true);
            return;
        }
        var order = _rows.Where(r => !r.IsSystem && !r.IsVirtual)
            .Select(r => new EstimateDragPlan.Position(r.Id, r.Source.SystemId, r.Source.ParentPositionId, r.SortKey))
            .ToArray();
        var step = EstimateDragPlan.PlanStep(order, selection.Select(r => (long)r.Id).ToArray(), direction);
        if (step is null)
        {
            SetStatus("Нельзя переместить блок за границу системы или смешать разные системы.", true);
            return;
        }
        await MovePositionBlockAsync(snapshot, _publishedEstimateRevision, step.Roots.ToArray(),
            step.SystemId, step.AfterId, selection, $"Перемещение {step.Roots.Count} позиций");
    }

    private EstimateDocument? _movePreview;
    private EstimateRowViewIndex? _movePreviewIndex;
    private bool _moveReadbackPending;

    private void PublishMovePreview(EstimateDocument preview)
    {
        var index = RowViewIndex;
        var rows = preview.Rows.Select(row =>
        {
            var old = row.IsSystem ? index.FindSection(row.SystemId) : index.ByPositionId.GetValueOrDefault(row.Id);
            return old is not null && old.Source == row ? old : new EditableEstimateRow(row)
            {
                IsCollapsed = old?.IsCollapsed ?? false
            };
        }).ToList();
        _movePreviewIndex = new EstimateRowViewIndex(rows);
        _movePreview = preview;
        ApplyFilter();
        if (_inlineStagesOn)
        {
            InlineStagesCards.IsEnabled = false;
            InlineStagesSummary.Text = "Порядок предварительный · сверка с SQL Server…";
            RefreshInlineStagesSelectionButtons();
        }
    }

    private void RestoreRejectedMove()
    {
        if (_movePreview is null) return;
        _movePreview = null;
        _movePreviewIndex = null;
        ApplyFilter(moveReadback: true);
        if (_inlineStagesOn && _inlineStagesData is { } data && data.Revision == _serverRevision)
            DrawInlineStageCards();
    }

    private async Task MovePositionBlockAsync(EstimateDocument snapshot, string revision, long[] roots,
        long targetSystem, long? after, EditableEstimateRow[] selected, string caption)
    {
        if (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected) ||
            !CanAppendImport(revision) || !IsDragPilot() || roots.Length == 0) return;
        // A preview never updates _estimate, the revision, or the Undo/export
        // snapshot. Only pure within-system order changes have proven money parity.
        var preview = !HasNestedCacheActivity
            ? EstimateMovePreview.TryCreate(snapshot, roots, targetSystem, after) : null;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback();
        _moveReadbackPending = true;
        var acquired = false;
        var attempted = false;
        string? failure = null;
        try
        {
            if (preview is not null) PublishMovePreview(preview);
            SetStatus(caption + " · сохранение…", false);
            UpdateUndoButtons();
            await _writeLock.WaitAsync();
            acquired = true;
            // Do not revalidate the old row references against the preview.
            // Revalidate the authoritative snapshot, permission and revision.
            if (!ReferenceEquals(snapshot, _estimate) || !ActiveEstimateDeleteWriter() ||
                _visibleEstimateMode != "estimate" || (preview is not null && HasNestedCacheActivity) ||
                _serverConflict || _cellSaveQueue.Blocked ||
                _saveError is not null || revision != _serverRevision || revision != _publishedEstimateRevision ||
                Volatile.Read(ref _pendingWrites) != 1 || _cellSaveQueue.PendingCount != 0)
                throw new InvalidOperationException("Смета изменилась. Перенос не отправлен.");
            attempted = true;
            var result = await Task.Run(() => SqlServerDatabase.DragPositions(
                _sqlConnectionString, _contractId, roots, targetSystem, after, revision));
            if (!result.Saved)
            {
                attempted = false; // a definitive refusal, not an unknown COMMIT
                throw new InvalidOperationException(result.Error ?? "SQL Server отклонил перенос.");
            }
            if (string.IsNullOrWhiteSpace(result.Revision))
                throw new InvalidOperationException("SQL Server не подтвердил ревизию переноса.");
            _serverRevision = result.Revision;
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            failure = attempted ? "Перенос не подтверждён: " + ex.Message : ex.Message;
            _saveError = failure;
            if (!attempted)
            {
                try { RestoreRejectedMove(); }
                catch (Exception restoreError)
                {
                    _saveError = failure += "; восстановление отображения: " + restoreError.Message;
                }
            }
        }
        finally
        {
            if (acquired) _writeLock.Release();
            _saveAwaitingReadback = true;
            Interlocked.Decrement(ref _pendingWrites);
            _reloadTimer.Stop();
            SetStatus(failure ?? "Перенос записан · сверка с SQL Server…", failure is not null);
            _reloadTimer.Start();
        }
        // Never repeat an uncertain command. The authoritative reload owns the
        // clearing of the preview and restores the actual order and selection.
        _reloadTimer.Stop();
        await ReloadDocumentAsync();
    }
}
