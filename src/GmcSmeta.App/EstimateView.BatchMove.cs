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
    private bool _moveMoneyPending;
    private readonly HashSet<int> _moveAutoExpandedSections = new();

    private void PublishMovePreview(EstimateDocument preview, bool moneyPending, long targetSystem)
    {
        var index = RowViewIndex;
        _moveMoneyPending = moneyPending;
        if (moneyPending && index.FindSection(checked((int)targetSystem)) is { } destination)
        {
            // Moving into a folded subsection must not make the selection
            // disappear. Expand only its branch; remember changes for rollback.
            void Expand(int id)
            {
                if (_collapsedSectionIds.Remove(id)) _moveAutoExpandedSections.Add(id);
            }
            Expand(destination.Source.SystemId);
            if (destination.ParentSystemId is int parent) Expand(parent);
        }
        var rows = preview.Rows.Select(row =>
        {
            var old = row.IsSystem ? index.FindSection(row.SystemId) : index.ByPositionId.GetValueOrDefault(row.Id);
            var amountPending = moneyPending && row.IsSystem;
            var collapsed = row.IsSystem ? _collapsedSectionIds.Contains(row.SystemId) : old?.IsCollapsed ?? false;
            return old is not null && old.Source == row && !amountPending && old.IsCollapsed == collapsed
                ? old : new EditableEstimateRow(row)
                {
                    IsCollapsed = collapsed,
                    IsAmountPending = amountPending
                };
        }).ToList();
        _movePreviewIndex = new EstimateRowViewIndex(rows);
        _movePreview = preview;
        ApplyFilter();
        if (moneyPending)
        {
            MaterialsText.Text = TotalText.Text = VatText.Text = "…";
            SmrEdit.Text = TransportEdit.Text = PnrEdit.Text = "…";
            TotalCaption.Text = "ИТОГО · СВЕРКА";
            DiscountTotalText.Visibility = SourceCheckChip.Visibility = System.Windows.Visibility.Collapsed;
            TotalsSummary.Text = "Порядок предварительный. Итоги уточняются в SQL Server…";
        }
        if (_inlineStagesOn)
        {
            InlineStagesCards.IsEnabled = false;
            InlineStagesSummary.Text = "Порядок предварительный · сверка с SQL Server…";
            RefreshInlineStagesSelectionButtons();
        }
    }

    private void RestoreRejectedMove()
    {
        if (_movePreview is null && !_moveMoneyPending && _moveAutoExpandedSections.Count == 0) return;
        _movePreview = null;
        _movePreviewIndex = null;
        var restoreMoney = _moveMoneyPending;
        _moveMoneyPending = false;
        foreach (var id in _moveAutoExpandedSections)
        {
            _collapsedSectionIds.Add(id);
            if (RowViewIndex.FindSection(id) is { } section) section.IsCollapsed = true;
        }
        _moveAutoExpandedSections.Clear();
        ApplyFilter(moveReadback: true);
        if (restoreMoney && _estimate is { } snapshot) PublishEstimateMoney(snapshot);
        if (_inlineStagesOn && _inlineStagesData is { } data && data.Revision == _serverRevision)
            DrawInlineStageCards();
    }

    private async Task MovePositionBlockAsync(EstimateDocument snapshot, string revision, long[] roots,
        long targetSystem, long? after, EditableEstimateRow[] selected, string caption)
    {
        if (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected) ||
            !CanAppendImport(revision) || !IsDragPilot() || roots.Length == 0) return;
        // A preview never updates _estimate, the revision, or the Undo/export
        // snapshot. Cross-system money is never inferred; stage modes retain
        // their conservative path and SQL still checks all dependent documents.
        var moneyPending = false;
        var preview = !HasNestedCacheActivity
            ? EstimateMovePreview.TryCreate(snapshot, roots, targetSystem, after,
                allowCrossSystem: !_inlineStagesOn && !_doc.IsStage, out moneyPending) : null;
        await RunMovePreviewAsync(snapshot, revision, preview, moneyPending, targetSystem, caption,
            () => SqlServerDatabase.DragPositions(
                _sqlConnectionString, _contractId, roots, targetSystem, after, revision));
    }

    private async Task MoveSinglePositionWithPreviewAsync(EditableEstimateRow row, int direction)
    {
        var revision = _publishedEstimateRevision;
        if (_estimate is not { } snapshot || !CanAppendImport(revision) ||
            !CommandSelectionCurrent(new[] { row }) || row.IsSystem ||
            direction is not (-1 or 1) || !IsDragPilot()) return;
        // Root fallback (oversized document) retains the original SQL route.
        // Components use their actual ID, not their parent's ID.
        var positionId = row.Id;
        var systemId = row.Source.SystemId;
        var preview = row.IsSub && !HasNestedCacheActivity
            ? EstimateMovePreview.TryCreateComponentStep(snapshot, positionId, direction) : null;
        await RunMovePreviewAsync(snapshot, revision, preview, false, systemId,
            "Перемещение позиции", () => SqlServerDatabase.MovePosition(
                _sqlConnectionString, _contractId, systemId, positionId, direction, revision));
    }

    // All move types share one write/rollback/readback lifecycle. The caller
    // must validate the current selection and document before entering.
    private async Task RunMovePreviewAsync(EstimateDocument snapshot, string revision,
        EstimateDocument? preview, bool moneyPending, long targetSystem, string caption,
        Func<SqlServerDatabase.SaveResult> write)
    {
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
            if (preview is not null) PublishMovePreview(preview, moneyPending, targetSystem);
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
            var result = await Task.Run(write);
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
