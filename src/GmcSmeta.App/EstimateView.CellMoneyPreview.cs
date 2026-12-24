using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // UI-thread state. Never substitute this projection for _estimate, export,
    // revision, Undo or a SQL receipt. Keep the whole accepted series until readback.
    private readonly List<EstimateEditPreview.Edit> _cellMoneyEdits = new();
    private long _cellMoneyGeneration;
    private readonly GridProjectionSlot _cellMoneyProjection = new();
    private readonly GridSearchRequestSlot _cellMoneyCalculation = new();
    private bool _cellMoneyPreviewActive, _cellMoneyUnknown, _cellMoneyWorkerRunning;
    private bool _cellMoneyWaiting;

    private void TrackCellMoneyEdit(int rowId, string field, string input)
    {
        if (_estimate is null || !EstimateEditPreview.AffectsMoney(field)) return;
        try
        {
            if (_cellMoneyEdits.Count < 10_000)
                _cellMoneyEdits.Add(new(rowId, field, input));
            else
                _cellMoneyUnknown = true;

            if (rowId < 0)
            {
                var draft = FindPendingInsert(rowId)?.Row ?? _bulkInsertPreview?.ById.GetValueOrDefault(rowId);
                draft?.SetEditAmountPreview(true);
            }
            _cellMoneyUnknown |= _doc.IsStage || _inlineStagesOn ||
                _deletePreview is not null || _moveReadbackPending;
            RequestCellMoneyPreview();
        }
        catch (Exception)
        {
            // A presentation error must not suppress or reclassify a SQL write.
            _cellMoneyUnknown = true;
            StartupTrace.Mark("estimate_edit_preview_failed");
        }
    }

    // In Same mode this admission owns one complete displayed group. All later
    // monetary inputs are proved singleton rows outside its selector; no other
    // group amount changes, and this view has no section/type headers.
    private bool _preparedSaleViewportOnly;
    // The full canonical group result is already available. Accumulate only
    // disjoint subsequent edits on it, not N copies of an input on the UI.
    private EstimateDocument? _bulkMoneyBasis;
    private bool PreparedGroupMoneyReady => !_cellMoneyPreviewActive && !_cellMoneyUnknown && !_cellMoneyWorkerRunning &&
        _cellMoneyEdits.Count == 0 && _pendingEstimateInserts.Count == 0 && _bulkInsertPreview is null &&
        _draftDeleteHiddenIds.Count == 0 && _deletePreview is null && !_moveReadbackPending;
    private bool PreparedSaleRowsCurrent => _preparedSaleViewportOnly && !_cellMoneyUnknown &&
        _temporaryGroupMode == EstimateGroups.Same && _scopedCellBurst is { PurchasePair.Projection.Prepared.Amount: not null } burst &&
        ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
        !_serverConflict && _saveError is null && !_detached;

    private void TrackGroupMoneyEdit(IReadOnlyCollection<long> ids, string field, string input, EstimateDocument? preparedMoney = null, bool bulk = false)
    {
        if (_estimate is null || !EstimateEditPreview.AffectsMoney(field)) return;
        try
        {
            if (bulk && preparedMoney is not null && _cellMoneyEdits.Count == 0) _bulkMoneyBasis = preparedMoney;
            else if (ids.Count <= 10_000 - _cellMoneyEdits.Count)
                _cellMoneyEdits.AddRange(ids.Select(id => new EstimateEditPreview.Edit(checked((int)id), field, input)));
            else
                _cellMoneyUnknown = true;
            _cellMoneyUnknown |= _doc.IsStage || _inlineStagesOn || _deletePreview is not null || _moveReadbackPending;
            if (preparedMoney is not null && !_cellMoneyUnknown)
            {
                _preparedSaleViewportOnly = _cellMoneyPreviewActive = true;
                ++_cellMoneyGeneration;
                PublishCellMoneyTotals(preparedMoney);
                return;
            }
            RequestCellMoneyPreview();
        }
        catch (Exception)
        {
            _cellMoneyUnknown = true;
            StartupTrace.Mark("estimate_group_edit_preview_failed");
        }
    }

    // Immutable draft sources are captured on the dispatcher. The worker
    // must not read WPF models or infer values from formatted editor text.
    private IEnumerable<EditableEstimateRow> MoneyDraftRows()
    {
        foreach (var pending in _pendingEstimateInserts)
            yield return pending.Row;
        if (_bulkInsertPreview is { } batch)
            foreach (var row in batch.Rows) yield return row;
    }

    private void RequestInsertMoneyPreview(bool visibleDraft)
    {
        if (_estimate is null) return;
        try
        {
            _cellMoneyUnknown |= !visibleDraft || _doc.IsStage || _inlineStagesOn ||
                _deletePreview is not null || _moveReadbackPending;
            RequestCellMoneyPreview();
        }
        catch (Exception)
        {
            _cellMoneyUnknown = true;
            StartupTrace.Mark("estimate_insert_preview_failed");
        }
    }

    private void InvalidateCellMoneyPreview()
    {
        if (_estimate is null) return;
        if (_preparedSaleViewportOnly) _cellMoneyWaiting = false; // hide the admitted postimage even mid-calculation
        _cellMoneyUnknown = true;
        try { RequestCellMoneyPreview(); }
        catch (Exception) { StartupTrace.Mark("estimate_edit_preview_failed"); }
    }

    private void RequestCellMoneyPreview()
    {
        ++_cellMoneyGeneration;
        _cellMoneyCalculation.Cancel();
        _cellMoneyPreviewActive = true;
        if (!_cellMoneyWaiting)
        {
            _cellMoneyWaiting = true;
            PublishCellMoneyWaiting();
        }
        if (_cellMoneyUnknown)
        {
            // An unsupported/failed operation invalidates all draft amounts;
            // normal edits mark only their own row, avoiding 5000 notifications.
            foreach (var draft in MoneyDraftRows()) draft.SetEditAmountPreview(true);
            return;
        }
        if (_cellMoneyWorkerRunning) return;
        // Coalesce only work already posted to the Dispatcher. No elapsed-time
        // debounce: the first calculation may start on the next UI turn.
        _cellMoneyProjection.Schedule(Dispatcher, () =>
        {
            if (_cellMoneyWorkerRunning || !_cellMoneyPreviewActive || _cellMoneyUnknown || _detached) return;
            _cellMoneyWorkerRunning = true;
            _ = RunCellMoneyPreviewAsync();
        });
    }

    private async Task RunCellMoneyPreviewAsync()
    {
        try
        {
            while (_cellMoneyPreviewActive && !_cellMoneyUnknown && !_detached)
            {
                var generation = _cellMoneyGeneration;
                if (_estimate is not { } snapshot || !_cellMoneyPreviewActive ||
                    _cellMoneyUnknown || _detached) return;
                var edits = _cellMoneyEdits.ToArray();
                var moneyBasis = _bulkMoneyBasis ?? snapshot;
                var draftModels = MoneyDraftRows().ToArray();
                var drafts = draftModels.Select(row => row.Source).ToArray();
                var deletedDraftIds = _draftDeleteHiddenIds.ToHashSet();
                using var request = _cellMoneyCalculation.Begin();
                var token = request.Token;
                EstimateDocument? result;
                try
                {
                    result = ReferenceEquals(snapshot,moneyBasis)
                        ? await Task.Run(() => EstimateEditPreview.TryCreate(snapshot, drafts, edits, deletedDraftIds, token), token)
                        : edits.Length == 0 && drafts.Length == 0 && deletedDraftIds.Count == 0 ? moneyBasis
                        : await Task.Run(() => EstimateEditPreview.TryCreate(moneyBasis,drafts,edits,deletedDraftIds,token),token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // The single worker advances to the latest generation;
                    // a cancelled display calculation is not a failed save.
                    continue;
                }

                // A new edit, failed receipt, detach or authoritative readback
                // invalidates this generation. Never publish an older calculation.
                if (generation != _cellMoneyGeneration || !request.IsCurrent) continue;
                if (!_cellMoneyPreviewActive || _cellMoneyUnknown || _detached ||
                    !ReferenceEquals(snapshot, _estimate) || _serverConflict ||
                    _saveError is not null || _cellSaveQueue.Blocked) return;
                if (result is null)
                {
                    foreach (var draft in draftModels) draft.SetEditAmountPreview(true);
                    return; // no safe financial prediction for this generation
                }
                using var publishTiming = StartupTrace.MeasureElapsed("ui_input_EstimateGrid_preview_publish");
                if (!PreparedSaleRowsCurrent)
                {
                    _preparedSaleViewportOnly = false;
                    var sections = OrdinaryCellMoneyView && draftModels.Length == 0 && deletedDraftIds.Count == 0
                        ? CurrentMoneyRowIndex?.CaptureMountedSectionAmounts(snapshot.Rows, result.Rows) : null;
                    if (sections is not null)
                    {
                        foreach (var (row, amount) in sections) row.SetEditAmountPreview(false, amount);
                    }
                    else
                    {
                        foreach (var section in result.Rows.Where(r => r.IsSystem))
                            RowViewIndex.FindSection(section.SystemId)?.SetEditAmountPreview(false, section.Amount);
                    }
                    var groups = MoneyVirtualHeaders().Where(row => row.IsGroup).ToArray();
                    if (groups.Length > 0)
                    {
                        var amounts = result.PositionsInOrder.ToDictionary(row => (long)row.Id, row => row.Amount);
                        foreach (var group in groups)
                            if (group.GroupMemberIds.All(amounts.ContainsKey))
                                group.SetEditAmountPreview(false, group.GroupMemberIds.Sum(id => amounts[id]));
                    }
                    if (draftModels.Length != 0)
                    {
                        var draftAmounts = result.PositionsInOrder.Where(row => row.Id < 0)
                            .ToDictionary(row => row.Id);
                        foreach (var draft in draftModels)
                            if (draftAmounts.TryGetValue(draft.Id, out var row))
                                draft.SetEditAmountPreview(false, row.Amount,
                                    row.WorkPrice is decimal work && work != 0m ? row.Qty * work : null);
                    }
                }
                PublishCellMoneyTotals(result);
                return;
            }
        }
        catch (Exception)
        {
            _cellMoneyUnknown = true;
            StartupTrace.Mark("estimate_edit_preview_failed");
        }
        finally { _cellMoneyWorkerRunning = false; }
    }

    private void PublishCellMoneyTotals(EstimateDocument result, bool preserveEditor = false)
    {
        if (!preserveEditor && _acceptedCellTab is { Mode: "estimate" } tab)
        {
            var generation = _cellMoneyGeneration;
            KeepAcceptedMoney(tab, result, () => generation == _cellMoneyGeneration && !_cellMoneyUnknown);
        }
        PublishEstimateMoney(result, preserveEditor);
        SourceCheckChip.Visibility = Visibility.Collapsed;
        SmrHintText.Text = result.SmrMode == "percent"
            ? $"= {N2(result.Totals.Smr)} ₽ · предварительно"
            : "Предварительно · ожидается сверка";
        SmrHintText.Visibility = Visibility.Visible;
        TotalCaption.Text += " (предварительно)";
        TotalsSummary.Text += " · Сверка с SQL Server…";
        _cellMoneyWaiting = false;
        if (!preserveEditor && _acceptedCellTab is {} accepted) _=OfferRetainedMixedRootAsync(accepted);
    }

    private EstimateRowViewIndex? CurrentMoneyRowIndex => _rowViewIndex is { } index &&
        ReferenceEquals(index.Rows, _rows) ? index : null;

    // ApplyGroupedFilter clears its prepared groups only for the ordinary
    // document projection. Never infer absence of virtual headers during a
    // deferred or interrupted projection or a structural preview.
    private bool OrdinaryCellMoneyView => SharedSaleLayout && _preparedGroups is null &&
        !_searchPending && !_estimateProjectionPublishing && _initialEstimateOpening is null &&
        _deletePreview is null && _movePreview is null && !_inlineStagesOn;

    private IEnumerable<EditableEstimateRow> MoneySections() =>
        CurrentMoneyRowIndex?.MountedSections ?? _rows.Where(row => row.IsSystem);

    private IEnumerable<EditableEstimateRow> MoneyVirtualHeaders() => OrdinaryCellMoneyView
        ? Enumerable.Empty<EditableEstimateRow>()
        : EstimateGrid.Items.OfType<EditableEstimateRow>().Where(row => row.IsGroup || row.IsTypeHeader);

    private void PublishCellMoneyWaiting()
    {
        if (!PreparedSaleRowsCurrent)
        {
            _preparedSaleViewportOnly = false;
            foreach (var row in MoneySections()) row.SetEditAmountPreview(true);
            foreach (var row in MoneyVirtualHeaders()) row.SetEditAmountPreview(true);
        }
        MaterialsText.Text = TotalText.Text = VatText.Text = "…";
        // Keep user-editable header inputs intact. Derived read-only values
        // must not masquerade as current amounts while the preview is unknown.
        if (SmrEdit.IsReadOnly) SmrEdit.Text = "…";
        if (TransportEdit.IsReadOnly) TransportEdit.Text = "…";
        SmrHintText.Text = "Ожидается сверка";
        SmrHintText.Visibility = Visibility.Visible;
        TotalCaption.Text = "ИТОГО · СВЕРКА";
        DiscountTotalText.Visibility = SourceCheckChip.Visibility = Visibility.Collapsed;
        TotalsSummary.Text = "Правки приняты в очередь · итоги уточняются…";
        if (_inlineStagesOn)
        {
            InlineStagesCards.IsEnabled = false;
            InlineStagesSummary.Text = "Распределение до правки · ожидается сверка с SQL Server…";
        }
    }

    private void ResetCellMoneyPreview()
    {
        _clearScopedDiscountDisplay?.Invoke();
        ++_cellMoneyGeneration;
        _cellMoneyCalculation.Cancel();
        if (_cellMoneyPreviewActive && !_preparedSaleViewportOnly)
        {
            foreach (var row in MoneySections()) row.SetEditAmountPreview(false);
            foreach (var row in MoneyVirtualHeaders()) row.SetEditAmountPreview(false);
            foreach (var row in MoneyDraftRows()) row.SetEditAmountPreview(false);
        }
        _bulkMoneyBasis = null;
        _cellMoneyEdits.Clear();
        _preparedSaleViewportOnly = _cellMoneyPreviewActive = _cellMoneyUnknown = _cellMoneyWaiting = false;
    }
}
