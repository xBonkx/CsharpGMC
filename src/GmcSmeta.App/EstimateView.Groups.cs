using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Python kp_editor._build_view("same"/"type") presentation: synthetic header
/// rows exist only in WPF. Their negative IDs are never written to SQL Server.
/// </summary>
public partial class EstimateView
{
    private string _temporaryGroupMode = EstimateViewProjection.DocumentOrder;
    private readonly HashSet<string> _expandedGroupKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedTypeKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _frozenGroupedOrder = new(StringComparer.Ordinal);
    private EstimateGroups.Prepared? _preparedGroups;

    private bool? ApplyGroupedFilter(bool expandAllGroups, bool deleteReadback = false, bool moveReadback = false,bool bulkReadback=false)
    {
        var displayEstimate = _deletePreview ?? _movePreview ?? _estimate;
        if (_temporaryGroupMode is not (EstimateGroups.Same or EstimateGroups.Type) ||
            displayEstimate is null)
        {
            _preparedGroups = null;
            return null;
        }

        using var timing = GmcSmeta.Core.StartupTrace.Measure("estimate_ui_group_projection");
        using var liveProjection=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_group_projection_prepare");
        var moving=moveReadback || _moveReadbackPending;
        var deletionProjection=deleteReadback || _deletePreview is not null || moving;
        bool smallSameProjection=_temporaryGroupMode==EstimateGroups.Same && !deletionProjection && !bulkReadback &&
            !expandAllGroups && !_inlineStagesOn && !_cellMoneyPreviewActive && _bulkInsertPreview is null;
        var previousHeaders=smallSameProjection?EstimateGrid.ItemsSource as IReadOnlyList<EditableEstimateRow>:null;
        if (_preparedGroups is null || !ReferenceEquals(_preparedGroups.Rows, displayEstimate.Rows))
            _preparedGroups = EstimateGroups.Prepare(displayEstimate.Rows);
        var sections = EstimateGroups.BuildPrepared(_preparedGroups, _temporaryGroupMode,
            _temporarySort, EstimateSearch.Text, _noPriceTemporaryView,
            _frozenGroupedOrder, SearchIndexFor(displayEstimate.Rows));
        // Expand all uses this very projection; do not build groups twice.
        if (expandAllGroups)
            foreach (var group in sections.SelectMany(section => section.Groups))
                if (group.Members.Count > 1)
                    _expandedGroupKeys.Add(group.Key);

        var index = _deletePreviewIndex ?? _movePreviewIndex ?? RowViewIndex;
        var byId = index.ByPositionId;
        var projected = new List<EditableEstimateRow>(_rows.Count);
        var virtualKey = -1;
        var showPositionNumbers = EstimateViewProjection.SortField(_temporarySort) == EstimateViewProjection.ByNumber;
        var typeMode = _temporaryGroupMode == EstimateGroups.Type;

        void ShowPosition(EstimateRow source, int depth)
        {
            var original = byId[source.Id];
            var number = showPositionNumbers
                ? original.Num : index.SectionName(source.SystemId, original.Num);
            if (original.DisplayNum != number) original.DisplayNum = number;
            if (original.DisplayIndentLevel != depth) original.DisplayIndentLevel = depth;
            projected.Add(original);
        }

        foreach (var section in sections)
        {
            if (typeMode)
            {
                var typeHeader = new EditableEstimateRow(new EstimateRow(
                    RowKind.System, 0, virtualKey, virtualKey, false, "",
                    section.Title, "", 0, 0, section.Amount, null, false, ""))
                {
                    IsTypeHeader = true,
                    IsAmountPending = _deleteMoneyPending || _moveMoneyPending || _cellMoneyPreviewActive,
                    TypeKey = section.TypeKey,
                    IsCollapsed = _collapsedTypeKeys.Contains(section.TypeKey)
                };
                virtualKey--;
                projected.Add(typeHeader);
                if (typeHeader.IsCollapsed) continue;
            }

            foreach (var group in section.Groups)
            {
                if (_temporarySort != EstimateViewProjection.DocumentOrder &&
                    !_frozenGroupedOrder.ContainsKey(group.Key))
                    _frozenGroupedOrder.Add(group.Key, _frozenGroupedOrder.Count);

                var depth = typeMode ? 1 : 0;
                if (group.Members.Count <= 1)
                {
                    var only = group.Members[0];
                    ShowPosition(only, depth);
                    if (EstimateNestedVisibility.ShowComponents(only.IsAreaSummary,
                        _expandedAreaSummaries.Contains(only.Id), _ordinaryComponentsCollapsed))
                        foreach (var child in group.Components)
                            ShowPosition(child, depth + 1);
                    continue;
                }

                var systems = group.Members
                    .Select(p => index.SectionName(p.SystemId, ""))
                    .Where(label => label.Length > 0)
                    .Distinct(StringComparer.Ordinal).Take(9).ToArray();
                var note = $"{group.Members.Count} строк: " +
                    string.Join(", ", systems.Take(8)) +
                    (systems.Length > 8 ? " …" : "");

                var display = new EditableEstimateRow(new EstimateRow(
                    RowKind.Position, depth, virtualKey, virtualKey, false, "",
                    group.Name, group.Unit, group.Quantity, group.CommonPrice ?? 0m,
                    group.Amount, group.CommonPurchase, false, note)
                    { WorkPrice = group.CommonWork,
                      CostColor = RowColorPalette.Common(group.Members.Select(p => p.CostColor)) })
                {
                    GroupKey = group.Key,
                    IsAmountPending = _deleteMoneyPending || _moveMoneyPending || _cellMoneyPreviewActive,
                    GroupMemberIds = group.Members.Select(p => (long)p.Id).ToArray(),
                    GroupHasNoPrice = group.MissingPrice,
                    IsCollapsed = !_expandedGroupKeys.Contains(group.Key),
                    DisplayNum = "",
                    DisplayIndentLevel = depth
                };
                virtualKey--;
                if (group.CommonPrice is null) display.PriceText = "разные";
                if (group.MixedPurchase) display.PurchaseText = "разные";
                if (group.MixedWork) display.WorkText = "разные";
                // Keep the exact same virtual models when this authoritative
                // edit only changed an unrelated physical row. The subsequent
                // bounded Replace can then preserve the WPF collection/view.
                var slot=projected.Count;
                projected.Add(previousHeaders is not null && slot<previousHeaders.Count &&
                    previousHeaders[slot].CanReuseCleanGroupHeader(display)?previousHeaders[slot]:display);
                if (display.IsCollapsed) continue;

                // Collapsed groups never need a component lookup.
                var components = group.Components.Count == 0 ? null
                    : group.Components.ToLookup(x => x.ParentPositionId);
                foreach (var member in group.Members)
                {
                    ShowPosition(member, depth + 1);
                    if (EstimateNestedVisibility.ShowComponents(member.IsAreaSummary,
                        _expandedAreaSummaries.Contains(member.Id), _ordinaryComponentsCollapsed))
                        foreach (var child in components?[member.Id] ?? Enumerable.Empty<EstimateRow>())
                            ShowPosition(child, depth + 2);
                }
            }
        }

        projected = ApplyInlineStagesFilter(projected);
        liveProjection?.Dispose();timing?.Dispose();
        if (deletionProjection) _estimateMeasuredMinimums = null;
        using (GmcSmeta.Core.StartupTrace.Measure("estimate_ui_group_items_source"))
        using (GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_group_projection_publish"))
        {
            bool attempted=false;
            if(smallSameProjection && EstimateGridRowUpdates.TryReplace(EstimateGrid,projected,out attempted,allowSameGroupHeaders:true))
                GmcSmeta.Core.StartupTrace.LiveMark("ui_input_EstimateGrid_estimate_group_projection_delta");
            else
            {
                if(attempted || !EstimateGridRowUpdates.PublishFull(EstimateGrid, projected,
                    preserveViewport: true, selectNeighbor: _deletePreview is not null,
                    reuseSource: true, preserveAllSelection: moving))return false;
                GmcSmeta.Core.StartupTrace.LiveMark("ui_input_EstimateGrid_estimate_group_projection_full_path");
            }
        }

        // Materials has its own SQL snapshot, filter and row type.
        // Never publish the estimate's temporary projection to that grid.

        RefreshTemporaryViewControls();
        return true;
    }

    /// <summary>
    /// True only for a virtual group row. SQL Server checks target IDs again
    /// under SERIALIZABLE and rejects changed group composition.
    /// </summary>
    private async void QueueGroupSave(EditableEstimateRow group, string field, string input)
    {
        var ids = group.GroupMemberIds.ToArray();
        var key = group.GroupKey;
        // Capture at submission, before waiting for another local writer.
        // Never silently substitute a newer revision or a refreshed snapshot.
        var revision = _publishedEstimateRevision;
        var baseline = revision == _cellWriteBaselineRevision &&
            _cellWriteBaseline?.ContractId == _contractId ? _cellWriteBaseline : null;
        var recovery = _cellRecovery.Begin(ids, field, input, group.Name);
        if (!ActiveEstimateWriter() || _visibleEstimateMode != "estimate")
        {
            RejectUnsentLegacyInput(recovery);
            return;
        }
        var undo = MainWindow.Undo;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var count = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Групповое сохранение ({count})…", false);
        TrackGroupMoneyEdit(ids, field, input);
        var acquired = false;
        var dispatched = false;
        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            if (_serverConflict || baseline is null || _detached ||
                !AcceptedCostWriteCurrent(_contractId, _sqlConnectionString, undo))
            {
                InvalidateCellMoneyPreview();
                _saveError ??= "Данные на сервере изменились. Обнови смету.";
                _cellRecovery.RecordFailure(recovery, false, "Не отправлено: " + _saveError);
                return;
            }
            dispatched = true;
            var result = await Task.Run(() => SqlServerDatabase.SaveGroup(
                _sqlConnectionString, _contractId, key, ids,
                field, input, revision, baseline));
            if (!result.Saved)
            {
                InvalidateCellMoneyPreview();
                _saveError ??= result.Error ?? "Не удалось сохранить группу";
                _cellRecovery.RecordFailure(recovery, false, result.Error);
                _serverConflict = true;
            }
            else
            {
                if (result.WriteReceipt is { } receipt)
                    AcceptMoveReceipt(receipt);
                _serverRevision = result.Revision;
                _saveAwaitingReadback = true;
                SetStatus($"{field}: обновлено {result.Changed} одинаковых строк", false);
            }
        }
        catch (Exception ex)
        {
            InvalidateCellMoneyPreview();
            _cellRecovery.RecordFailure(recovery, dispatched, ex.Message);
            if (dispatched) MainWindow.Undo?.Forget(_contractId);
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError ??= dispatched ? "Исход записи группы неизвестен: " + ex.Message
                : "Групповая правка не отправлена: " + ex.Message;
        }
        finally
        {
            if (acquired) _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Группа сохранена ✓" : "Ошибка: " + _saveError,
                    _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }
}
