using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private DateTime _snapshotDay;
    private bool _restoringBuySelection;
    private bool _applyingBuySnapshot;
    private int _buyViewportGeneration;
    private ObservableCollection<ProcurementPreviewRow>? _buyDisplay;
    private bool _buyDisplayGrouped;
    private BuyDisplayKey[] _buyDisplayKeys = Array.Empty<BuyDisplayKey>();
    private HashSet<long> _buyVisibleIds = new();
    private Dictionary<long, int>? _buyRowIndex;

    private sealed record BuyFilterKey(string Category, string Systems, string? Supplier,
        string Search, bool OpenOnly, bool MissingCost, string Mode, string Sort);
    private BuyFilterKey? _publishedBuyFilter;
    private BuyFilterKey CurrentBuyFilter() => new(_activeCategory,
        string.Join(",", _selectedSystemIds.OrderBy(id => id)),
        (ProcurementSupplierFilter.SelectedItem as ProcurementSupplierFilterChoice)?.Key,
        ProcurementSearchBox.Text, _openOnly, _missingCost, _viewMode, _viewSort);

    // Keep this deliberately conservative: only unchanged view dependencies
    // can reuse a previous filter/group plan. Notes are not searched; prices
    // affect order only in cost sorts and membership in the missing-cost filter.
    internal static bool SameBuyPlanInputs(ProcurementPreviewRow old, ProcurementPreviewRow next,
        bool hasSearch, bool missingCost, string sort) =>
        old.PositionId == next.PositionId && old.SystemId == next.SystemId &&
        old.ParentSystemId == next.ParentSystemId && old.SystemName == next.SystemName &&
        old.BuyName == next.BuyName && old.Name == next.Name && old.Unit == next.Unit &&
        old.Supplier == next.Supplier && old.StatusCode == next.StatusCode &&
        old.Stage == next.Stage && old.Work == next.Work && old.Source == next.Source &&
        old.QuantityValue == next.QuantityValue && old.LastIssueDate == next.LastIssueDate &&
        old.OriginalIndex == next.OriginalIndex && old.FlagItems.SequenceEqual(next.FlagItems) &&
        (!hasSearch || (old.OrderRef == next.OrderRef && old.InvoiceRef == next.InvoiceRef &&
            old.Replacement == next.Replacement)) &&
        (!missingCost || string.IsNullOrWhiteSpace(old.CostPrice) == string.IsNullOrWhiteSpace(next.CostPrice)) &&
        (sort is not ("cost_up" or "cost_down") || old.CostValue == next.CostValue);

    private bool TryReuseBuyPlan(IReadOnlyList<(int Index, ProcurementPreviewRow Row)> replacements)
    {
        if (_buyDisplay is null || _publishedBuyFilter is null || _categoryRefreshPending ||
            _publishedBuyFilter != CurrentBuyFilter() ||
            BuyGrid.ItemsSource is not ListCollectionView view ||
            !ReferenceEquals(view.SourceCollection, _buyDisplay)) return false;
        var filter = _publishedBuyFilter;
        var hasSearch = ProcurementScopeFilter.PrepareSearch(filter.Search).Length > 0;
        if (!replacements.All(x => SameBuyPlanInputs(_allRows[x.Index], x.Row,
            hasSearch, filter.MissingCost, filter.Sort)))
            return false;
        foreach (var (i, row) in replacements)
        {
            var old = _allRows[i];
            row.GroupLabel = old.GroupLabel;
            row.GroupTitle = old.GroupTitle;
            row.GroupDisplayNumber = old.GroupDisplayNumber;
            row.GroupIdentity = old.GroupIdentity;
            _allRows[i] = row;
        }
        // An update to filtered-out IDs cannot change an otherwise identical plan.
        if (!replacements.Any(x => _buyVisibleIds.Contains(x.Row.PositionId)))
        {
            StartupTrace.Sample("procurement_delta_hidden_plan", replacements.Count, _buyDisplay.Count);
            return true;
        }
        var next = replacements.ToDictionary(x => x.Row.PositionId, x => x.Row);
        ApplyBuyDisplay(_buyDisplay.Select(row => next.GetValueOrDefault(row.PositionId, row)).ToList(),
            _buyDisplayGrouped);
        StartupTrace.Sample("procurement_delta_reused_plan", replacements.Count, _buyDisplay.Count);
        return true;
    }

    internal readonly record struct BuyDisplayKey(long Id, string Label, string Identity,
        string Title, string Number)
    {
        public static BuyDisplayKey Of(ProcurementPreviewRow row) =>
            new(row.PositionId, row.GroupLabel, row.GroupIdentity,
                row.GroupTitle, row.GroupDisplayNumber);
    }

    internal static bool SameBuyRowReferences(IList<ProcurementPreviewRow> current,
        IReadOnlyList<ProcurementPreviewRow> next)
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < next.Count; i++)
            if (!ReferenceEquals(current[i], next[i])) return false;
        return true;
    }

    /// <summary>Update the current view in place only when its membership, order and groups agree.
    /// Otherwise rebuild from the in-memory projection, not from SQL.</summary>
    private void ApplyBuyDisplay(List<ProcurementPreviewRow> display, bool grouped)
    {
        // The planner mutates group captions on reused row objects. Compare
        // detached keys (including header title/number), not the mutated rows.
        var keys = display.Select(BuyDisplayKey.Of).ToArray();
        var canReplace = _buyDisplay is not null &&
            BuyGrid.ItemsSource is ListCollectionView currentView &&
            ReferenceEquals(currentView.SourceCollection, _buyDisplay) &&
            _buyDisplayGrouped == grouped && _buyDisplay.Count == display.Count &&
            _buyDisplayKeys.SequenceEqual(keys);

        // A no-op filter or a committed update outside the visible subset
        // must not clear selection, queue scrolling or start another history
        // request. Snapshot callers still explicitly reload history at the
        // newly accepted revision after this method returns.
        if (canReplace && SameBuyRowReferences(_buyDisplay!, display))
            return;

        var selected = GridSelectionScope.CaptureCells<ProcurementPreviewRow>(BuyGrid, row => row.PositionId);
        var currentId = (BuyGrid.CurrentCell.Item as ProcurementPreviewRow)?.PositionId;
        var column = BuyGrid.CurrentCell.Column;
        var scroll = FindVisualChild<ScrollViewer>(BuyGrid);
        var vertical = scroll?.VerticalOffset ?? 0;
        var horizontal = scroll?.HorizontalOffset ?? 0;
        _restoringBuySelection = true;
        try
        {
            if (canReplace)
            {
                for (var i = 0; i < display.Count; i++)
                    if (!ReferenceEquals(_buyDisplay![i], display[i]))
                        _buyDisplay[i] = display[i];
            }
            else
            {
                _buyDisplay = new ObservableCollection<ProcurementPreviewRow>(display);
                _buyDisplayGrouped = grouped;
                var view = new ListCollectionView(_buyDisplay);
                if (grouped)
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ProcurementPreviewRow.GroupLabel)));
                BuyGrid.ItemsSource = view;
            }
            _buyDisplayKeys = keys;
            if (!canReplace) _buyVisibleIds = keys.Select(key => key.Id).ToHashSet();
            GridSelectionScope.RestoreCells(BuyGrid, display, selected, row => row.PositionId);
            if (column is not null && BuyGrid.Columns.Contains(column) &&
                display.FirstOrDefault(r => r.PositionId == currentId) is { } current)
                BuyGrid.CurrentCell = new DataGridCellInfo(current, column);
        }
        finally { _restoringBuySelection = false; }
        PublishBuySelection();
        var generation = ++_buyViewportGeneration;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!IsLoaded || generation != _buyViewportGeneration ||
                FindVisualChild<ScrollViewer>(BuyGrid) is not { } viewer) return;
            viewer.ScrollToVerticalOffset(vertical);
            viewer.ScrollToHorizontalOffset(horizontal);
        }));
    }



    private async Task<bool> TryPatchCommittedBuyRowsAsync(IReadOnlyList<long> ids, string revision,
        Func<bool>? permitPublication = null, CellWriteBaseline? committedBaseline = null)
    {
        if (!IsLoaded || _needsReloadAfterAttach || ids.Count == 0 || ids.Count > SqlServerProcurement.MaxIncrementalBuyRows ||
            _snapshotDay != DateTime.Today ||
            BuyGrid.ItemsSource is not ListCollectionView { IsEditingItem: false }) return false;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var day = _snapshotDay;
        using var operationTiming = StartupTrace.BeginOperation();
        using var readTiming = StartupTrace.MeasureElapsed("procurement_delta_read");
        var rows = await Task.Run(() =>
            SqlServerProcurement.ReadChangedBuyRows(_connectionString, _contractId, ids, revision));
        if (!IsLoaded || attachment != _attachmentGeneration || generation != _reloadGeneration ||
            rows is null || _snapshotDay != day ||
            !SqlServerProcurement.CanPublishBuyDelta(ids, rows.Select(row => row.PositionId).ToArray(), day, DateTime.Today) ||
            BuyGrid.ItemsSource is not ListCollectionView { IsEditingItem: false }) return false;
        readTiming?.Dispose();
        using var projectionTiming = StartupTrace.Measure("procurement_delta_prepare");
        // The full readback replaces the list and invalidates this index.
        // Incremental readback only replaces items at existing indices.
        var index = _buyRowIndex ??= _allRows.Select((row, i) => (row.PositionId, Index: i))
            .ToDictionary(x => x.PositionId, x => x.Index);
        var replacements = new List<(int Index, ProcurementPreviewRow Row)>();
        foreach (var row in rows)
        {
            if (row.Work || !index.TryGetValue(row.PositionId, out var i)) return false;
            var old = _allRows[i];
            if (old.SnapshotStructure != row.Structure ||
                old.SystemId != row.SystemId || old.ParentSystemId != row.ParentSystemId ||
                old.OutOfKp != row.OutOfKp || old.IsSub != (row.ParentPositionId is not null) ||
                old.SystemName != row.SystemName || old.EstimateName != row.Name) return false;
            replacements.Add((i, BuildBuyPreview(row, old.RowNumber, old.GroupNumber, old.OriginalIndex)));
        }
        if (replacements.Count != ids.Count) return false;
        // The inline queue may accept newer edits while SQL reads the checkpoint.
        // The caller can veto publication before we replace even one live row.
        if (permitPublication is not null && !permitPublication()) return false;
        projectionTiming?.Dispose();
        using var bindTiming = StartupTrace.Measure("procurement_delta_bind");
        _applyingBuySnapshot = true;
        try
        {
            if (!TryReuseBuyPlan(replacements))
            {
                var suppliersChanged = replacements.Any(x => _allRows[x.Index].Supplier != x.Row.Supplier);
                var categoriesChanged = replacements.Any(x =>
                    _allRows[x.Index].StatusCode != x.Row.StatusCode ||
                    _allRows[x.Index].Work != x.Row.Work || _allRows[x.Index].Source != x.Row.Source ||
                    !_allRows[x.Index].FlagItems.SequenceEqual(x.Row.FlagItems));
                foreach (var (i, row) in replacements) _allRows[i] = row;
                if (suppliersChanged || _buyCellSession is not null) RebuildScopeFilters();
                if (categoriesChanged || _categoryRefreshPending || _buyCellSession is not null) UpdateCategoryCounts();
                ApplyProcurementFilters();
            }
            _revision = revision;
            // A sparse read at the exact acknowledged revision can retain only
            // the evidence supplied by that transaction, never an older snapshot.
            _buyWriteBaseline = committedBaseline?.ContractId == _contractId ? committedBaseline : null;
            _buyWriteBaselineRevision = revision;
        }
        finally { _applyingBuySnapshot = false; }
        bindTiming?.Dispose();
        StartupTrace.Sample("procurement_delta_rows", ids.Count, _allRows.Count);
        if (MovementHistoryExpander?.IsExpanded == true) _ = LoadSelectedMovementHistoryAsync();
        return true;
    }

    private async Task RefreshCommittedBuyRowsAsync(IReadOnlyList<long> ids, string revision,
        bool forceFull = false, CellWriteBaseline? committedBaseline = null)
    {
        if (!IsLoaded)
        {
            _revision = "";
            _needsReloadAfterAttach = true;
            throw new InvalidOperationException("SQL-запись подтверждена, но окно закрыто до сверки. Не повторяйте запись.");
        }
        try
        {
            if (!forceFull && await TryPatchCommittedBuyRowsAsync(ids.Distinct().ToArray(), revision,
                committedBaseline: committedBaseline)) return;
        }
        catch (Exception)
        {
            // The write was already committed. Never repeat it because a display refresh failed.
            _revision = "";
        }
        StartupTrace.Sample("procurement_delta_fallback", ids.Count);
        try
        {
            if (!await ReloadAsync(preserveStatus: true))
                throw new InvalidOperationException("Снимок не опубликован: окно или запрос изменились.");
        }
        catch (Exception ex)
        {
            _revision = "";
            throw new InvalidOperationException("SQL-запись подтверждена, но не удалось перечитать закупки: " +
                ex.Message + ". Обновите таблицу, не повторяйте запись.", ex);
        }
    }
}
