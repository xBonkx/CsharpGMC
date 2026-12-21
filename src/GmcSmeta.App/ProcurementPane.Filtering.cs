using System.Windows.Data;
using System.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private readonly GridSearchRequestSlot _buyFilterRequest = new();
    private GridSearchDebounce? _buySearchDebounce;
    private bool _buyFilterPending => _buyFilterRequest.IsPending;

    private void CancelBuyFilter()
    {
        _buySearchDebounce?.Stop();
        _buyFilterRequest.Cancel();
    }

    private void QueueBuySearch()
    {
        if (_rebuildingScopeFilters || ProcurementSearchBox is null) return;
        // New text invalidates an in-flight plan immediately, not at the
        // end of the typing debounce. Keep the requested view dirty on hide/edit.
        CancelBuyFilter();
        _categoryRefreshPending = true;
        RequestOwnHistoryToolbarUpdate();
        if (!IsLoaded || !IsVisible) return;
        _buySearchDebounce ??= GridSearchDebounce.Create(RequestBuyFilter,
            () => IsLoaded && IsVisible,
            () => _batchBusy || GridEditInteraction.HasLayoutBlockingEdit(BuyGrid), delayMs: 170);
        _buySearchDebounce.Schedule(ProcurementSearchBox.Text);
    }

    // Only the detached rows and captured filter values are read on the worker.
    // Never access WPF controls, the live list, or publish a view on that thread.
    private static IReadOnlyList<ProcurementViewEntry> BuildBuyFilterPlan(
        IReadOnlyList<ProcurementPreviewRow> snapshot, BuyFilterKey filter, HashSet<long> systems,
        CancellationToken token = default)
    {
        using var filterTiming = StartupTrace.Measure("procurement_filter");
        var words = ProcurementScopeFilter.PrepareSearch(filter.Search);
        IEnumerable<ProcurementPreviewRow> rows = snapshot.Where(row =>
        {
            token.ThrowIfCancellationRequested();
            return ProcurementViewFilter.Matches(filter.Category, row.StatusCode,
                row.Stage, row.Work, row.FlagItems, row.Source) &&
            ProcurementScopeFilter.MatchesPrepared(row.SystemId, row.ParentSystemId,
                row.SystemName, row.Supplier, systems, filter.Supplier,
                words, row.Name, row.OrderRef, row.InvoiceRef, row.Replacement);
        });
        if (filter.OpenOnly)
            rows = rows.Where(r => r.StatusCode is not ("zero" or "skip" or "issued"));
        if (filter.MissingCost)
            rows = rows.Where(r => !r.Work && string.IsNullOrWhiteSpace(r.CostPrice));
        var visible = rows.Select(row => new ProcurementViewSource(
            row.PositionId, row.SystemId, row.SystemName, row.BuyName,
            row.Unit, row.Supplier, row.StatusCode, row.QuantityValue,
            row.CostValue, row.LastIssueDate, row.OriginalIndex)).ToList();
        filterTiming?.Dispose();
        using var groupTiming = StartupTrace.Measure("procurement_group_plan");
        token.ThrowIfCancellationRequested();
        var plan = ProcurementViewPlanner.Build(visible, filter.Mode, filter.Sort, token);
        token.ThrowIfCancellationRequested();
        return plan;
    }

    // Publish only the validated current plan using the original editable rows.
    private void PublishBuyFilterPlan(IReadOnlyList<ProcurementViewEntry> plan, BuyFilterKey filter)
    {
        var index = _buyRowIndex ??= GridRowSequence.UniqueIndices(_allRows, row => row.PositionId);
        if (index is null)
            throw new InvalidOperationException("Снимок закупок содержит повторяющиеся ID позиций.");
        var display = new List<ProcurementPreviewRow>(plan.Count);
        foreach (var entry in plan)
        {
            var row = _allRows[index[entry.PositionId]];
            row.GroupLabel = entry.GroupLabel;
            row.GroupTitle = filter.Mode == "kp" ? row.SystemName : entry.GroupLabel;
            row.GroupDisplayNumber = filter.Mode == "kp" && filter.Sort == "kp" ? row.GroupNumber : "";
            row.GroupIdentity = filter.Mode switch
            {
                "kp" => "system:" + row.SystemId,
                "same" => "same:" + row.BuyName.Trim().ToUpperInvariant() + "\u001f" + row.Unit.Trim().ToUpperInvariant(),
                _ => "supplier:" + row.Supplier.Trim().ToUpperInvariant()
            };
            display.Add(row);
        }
        StartupTrace.Sample("procurement_filter_rows", _allRows.Count, display.Count);
        using var bindTiming = StartupTrace.Measure("procurement_filter_bind");
        ApplyBuyDisplay(display, !(filter.Mode == "kp" && filter.Sort != "kp"));
        _publishedBuyFilter = filter;
        _categoryRefreshPending = false;
        RequestOwnHistoryToolbarUpdate();
    }

    // Authoritative snapshot publication must remain atomic with the SQL revision.
    // Ordinary interactive filter/group changes use RequestBuyFilter below.
    private void ApplyProcurementFilters()
    {
        if (BuyGrid is null || ProcurementSearchBox is null || ProcurementSupplierFilter is null ||
            _rebuildingScopeFilters || GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
            throw new InvalidOperationException("Не удалось опубликовать снимок закупок: завершите редактирование и обновите таблицу.");
        CancelBuyFilter();
        using var operationTiming = StartupTrace.BeginOperation();
        var filter = CurrentBuyFilter();
        PublishBuyFilterPlan(BuildBuyFilterPlan(_allRows, filter, new HashSet<long>(_selectedSystemIds)), filter);
    }

    private async void RequestBuyFilter()
    {
        if (BuyGrid is null || ProcurementSearchBox is null || ProcurementSupplierFilter is null ||
            _rebuildingScopeFilters) return;
        _categoryRefreshPending = true;
        RequestOwnHistoryToolbarUpdate();
        if (!IsLoaded || !IsVisible || _batchBusy || !HasPublishedBuySnapshot ||
            GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return;

        CancelBuyFilter();
        using var request = _buyFilterRequest.Begin();
        var token = request.Token;
        var attachment = _attachmentGeneration;
        var reload = _reloadGeneration;
        var revision = _revision;
        var scoped = _scopedBuySnapshot;
        var liveRows = _allRows;
        var filter = CurrentBuyFilter();
        var systems = new HashSet<long>(_selectedSystemIds);
        using var operationTiming = StartupTrace.BeginOperation();
        try
        {
            // Copy mutable binding values on the Dispatcher; no WPF objects are copied.
            var snapshot = liveRows.Select(row => row.CopyForFilter()).ToArray();
            var plan = await Task.Run(() => BuildBuyFilterPlan(snapshot, filter, systems, token), token);
            if (!request.IsCurrent || attachment != _attachmentGeneration ||
                reload != _reloadGeneration || revision != _revision || !ReferenceEquals(scoped, _scopedBuySnapshot) || !IsLoaded || !IsVisible ||
                _batchBusy || !ReferenceEquals(liveRows, _allRows) || filter != CurrentBuyFilter() ||
                GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return;
            // Detail input can start while the view plan runs off the Dispatcher.
            // Regrouping the same row retains its draft; hiding it would clear it.
            if (_scopedBuyNonce is not null && HasUnsubmittedBuyDetails() &&
                _detailTarget is { } draftRow && ReferenceEquals(SelectedHistoryRow(), draftRow) &&
                !plan.Any(entry => entry.PositionId == draftRow.PositionId))
            {
                SetStatus("Сохраните изменения в деталях закупки перед применением фильтра.");
                return;
            }
            PublishBuyFilterPlan(plan, filter);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer filter or a new SQL snapshot superseded this worker.
        }
        catch (Exception ex)
        {
            if (request.IsCurrent && attachment == _attachmentGeneration &&
                reload == _reloadGeneration && revision == _revision && ReferenceEquals(scoped, _scopedBuySnapshot) &&
                IsLoaded && IsVisible && ReferenceEquals(liveRows, _allRows) &&
                filter == CurrentBuyFilter())
                SetStatus("Ошибка фильтра закупок: " + ex.Message);
        }
    }
}
