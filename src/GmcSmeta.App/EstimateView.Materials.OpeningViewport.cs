using System.Windows;
using System.Collections.ObjectModel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private (int Version, Action Show)? _prewarmedMaterialsOpening;

    private void ShowPrewarmedMaterialsOpening()
    {
        if (_visibleEstimateMode != "materials" || _prewarmedMaterialsOpening is not { } pending) return;
        _prewarmedMaterialsOpening = null;
        if (pending.Version == _materialsLoadVersion) pending.Show();
    }

    private sealed class CheckedMaterialsOpening(int version, CostMaterialsData data)
    {
        internal readonly int Version = version;
        internal readonly CostMaterialsData Data = data;
        internal readonly Stack<Action> Undo = new();
        internal object? Source;
        internal bool Complete, Retain, ViewChanged;
    }

    private CheckedMaterialsOpening? _checkedMaterialsOpening;

    // A changed filter must stop the old tail, not remove the last exact
    // read-only rows and selection while its authoritative table is pending.
    private bool DeferColdMaterialsFilter()
    {
        if (!_materialsLoading || _materialsData is not null || _materialsBuilt.Count != 0 ||
            _detached || _visibleEstimateMode != "materials") return false;
        if (_checkedMaterialsOpening is { } opening) opening.ViewChanged = true;
        _materialsSearchDisclosure.UpdateQuery(MaterialsSearch.Text);
        _materialsSearchDirty = true;
        CancelMaterialsSearchProjection();
        return true;
    }

    // Both the completed read and the earlier display result use this formatter.
    // The early result never supplies an editable original: final publication also
    // needs the completed native read to confirm the same exact table.
    private async Task<MaterialsPreparedProjection> PrepareCheckedMaterialsGridAsync(CostMaterialsData data,
        MaterialsProjectionOptions options, MaterialsFilterOptions? filter, int version, Func<bool> ownerAndEditorIdle, CancellationToken token,
        bool prewarm = false, Task? nativeRead = null)
    {
        var grid = MaterialsGrid;
        if (grid is null) return await Task.Run(() => PrepareMaterialsProjection(data, options, token, filter), token);
        int VisibleBudget() => OpeningGridRows.MeasuredViewportBudget(grid);
        var budget = VisibleBudget();
        // A hidden prewarm has no grid viewport yet. Prepare an upper bound;
        // the first actual bind uses the measured height on the visible visit.
        if (budget == 0 && (nativeRead is not null || grid.IsVisible))
            budget = EstimateRowViewIndex.OpeningViewportRowBudget(DocumentBodyRow.ActualHeight, 0, OpeningGridRows.RowHeightBound(grid));
        // All three producers include the active-editor guard in their owner check. Do not
        // walk the same realized WPF cell again on every tail CollectionChanged.
        bool Current() => ownerAndEditorIdle() && !token.IsCancellationRequested && _materialsLoading && !_detached &&
            !_materialsBusy && !_serverConflict && _costTabSavingMode is null && !_saveAwaitingReadback &&
            _materialsData is null && ReferenceEquals(grid, MaterialsGrid) &&
            _materialsBuilt.Count == 0 && _materialsOrderVersion == options.OrderVersion &&
            _materialsMode == options.Mode && _materialsSort == options.Sort;
        bool Eligible() => Current() && !_materialsSearchDirty && filter == ExportFilter();
        bool Visible() => _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible && grid is { IsVisible: true };
        bool HiddenPrewarm() => prewarm && _visibleEstimateMode == "estimate";
        if (grid.ItemsSource is not null || budget <= 0 || !CanOfferMaterialsPrefix(options, filter) ||
            !(Visible() || HiddenPrewarm()) || !Eligible())
            return await Task.Run(() => PrepareMaterialsProjection(data, options, token, filter), token);

        var first = new TaskCompletionSource<MaterialsRow[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Task.Run(() => PrepareMaterialsProjection(data, options, token, filter,
            openingRows: budget, gridOpening: rows => first.TrySetResult(rows)), token);
        await Task.WhenAny(first.Task, work);
        if (!first.Task.IsCompletedSuccessfully || work.IsFaulted || work.IsCanceled || !Eligible())
            return await work;
        var visit = _checkedMaterialsOpening = new(version, data);
        bool Live() => !work.IsFaulted && !work.IsCanceled && ReferenceEquals(visit, _checkedMaterialsOpening) &&
            !visit.ViewChanged && Visible() && Eligible();
        async Task<IReadOnlyList<MaterialsRow>> Full() => (await work).InitialVisibility!.PreparedVisibleRows;
        async Task Paint()
        {
            if (!Live() || grid.ItemsSource is not null) return;
            if (VisibleBudget() == 0)
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded, token);
            var measured = VisibleBudget();
            if (measured <= 0 || !Live() || grid.ItemsSource is not null) return;
            IReadOnlyList<MaterialsRow> prefix = first.Task.Result;
            // A resized window may exceed the original worker budget.
            if (prefix.Count == budget && measured > budget) prefix = await Full();
            if (!Live() || grid.ItemsSource is not null) return;
            async Task<IReadOnlyList<MaterialsRow>> Complete()
            {
                if (!(grid.RowHeight > 0) && Live() && visit.Source is ObservableCollection<MaterialsRow> mounted &&
                    !OpeningGridRows.TryTrimToViewport(grid, mounted, Live) && Live())
                    HideMaterialsOpeningViewport(version);
                return await Full();
            }
            var paint = BindOpeningRows(grid, prefix, Live, visit.Undo, Complete, () => visit.Retain,
                collection: rows =>
                {
                    var mounted = new ObservableCollection<MaterialsRow>(rows);
                    visit.Source = mounted; // before synchronous ItemsSource notifications
                    return mounted;
                }, measuredPrefix: measured);
            if (Live() && ReferenceEquals(grid.ItemsSource, visit.Source)) StartupTrace.Mark("embedded_materials_opening_viewport_bound");
            visit.Complete = await paint;
        }
        Task painting = Task.CompletedTask;
        var confirmed = false;
        try
        {
            if (HiddenPrewarm()) _prewarmedMaterialsOpening = (version, () => painting = Paint());
            else painting = Paint();
            var prepared = await work;
            // Keep the first-click handoff alive while the rest of SQL is pending.
            if (nativeRead is not null) await nativeRead;
            confirmed = true;
            return prepared;
        }
        finally
        {
            if (_prewarmedMaterialsOpening?.Version == version) _prewarmedMaterialsOpening = null;
            try { await painting; }
            finally
            {
                var interrupted = visit.ViewChanged && visit.Source is not null &&
                    ReferenceEquals(grid.ItemsSource, visit.Source) && Visible() && Current();
                if ((!confirmed || !visit.Complete && !interrupted) && ReferenceEquals(visit, _checkedMaterialsOpening))
                    HideMaterialsOpeningViewport(version);
            }
        }
    }

    private void HideMaterialsOpeningViewport(int version)
    {
        if (_checkedMaterialsOpening is { } visit && visit.Version == version)
        {
            _checkedMaterialsOpening = null;
            while (visit.Undo.TryPop(out var release)) release();
        }
        if (_prewarmedMaterialsOpening?.Version == version) _prewarmedMaterialsOpening = null;
    }
}
