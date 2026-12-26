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

    private sealed class CheckedMaterialsOpening(int version, CostMaterialsData data, Func<bool> current, CancellationToken token)
    {
        internal readonly int Version = version;
        internal readonly CostMaterialsData Data = data;
        internal readonly Stack<Action> Undo = new();
        internal object? Source;
        internal readonly Func<bool> Current = current;
        internal readonly CancellationToken Token = token;
        internal MaterialsProjectionOptions? Choice;
        internal Task<MaterialsPreparedProjection?>? Sorted;
        internal Exception? SortError;
        internal Action? CancelSort;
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

    // A sort changes presentation, not the native read. Stop its old tail,
    // start the canonical projection immediately, and keep the mounted rows
    // read-only until this same source and the latest choice can be handed on.
    private void ChooseColdMaterialsView(string mode, string sort)
    {
        if (_checkedMaterialsOpening is not { Source: not null } opening || !opening.Current() ||
            !ReferenceEquals(MaterialsGrid.ItemsSource, opening.Source) ||
            GridEditInteraction.EditingCellContent(MaterialsGrid) is not null || !DeferColdMaterialsFilter()) return;
        var options = new MaterialsProjectionOptions(_contractId, mode, sort, _materialsOrderVersion + 1, new());
        var filter = CaptureMaterialsFilter();
        opening.Choice = options;
        opening.SortError = null;
        var sorted = Sort();
        if (ReferenceEquals(opening.Choice, options)) opening.Sorted = sorted;
        async Task<MaterialsPreparedProjection?> Sort()
        {
            using var request = _materialsViewProjection.Begin();
            if (ReferenceEquals(opening.Choice, options))
                opening.CancelSort = () => { if (request.IsCurrent) _materialsViewProjection.Cancel(); };
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(request.Token, opening.Token);
            try { return await Task.Run(() => PrepareMaterialsProjection(opening.Data, options, cancel.Token, filter), cancel.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
            catch (Exception ex)
            {
                if (ReferenceEquals(opening.Choice, options)) opening.SortError = ex;
                return null;
            }
        }
    }

    private async Task<MaterialsPreparedProjection?> LatestMaterialsOpeningAsync(MaterialsPreparedProjection original,
        Func<bool> owner, CancellationToken token)
    {
        var opening = _checkedMaterialsOpening;
        var source = MaterialsGrid?.ItemsSource;
        // The producer's owner callback already fences the active grid editor.
        bool Current() => owner() && !token.IsCancellationRequested && opening?.Current() != false && ReferenceEquals(opening, _checkedMaterialsOpening) &&
            ReferenceEquals(source, MaterialsGrid?.ItemsSource);
        while (Current())
        {
            var choice = opening?.Choice;
            var sorted = opening?.Sorted;
            var prepared = sorted is null ? original : await sorted;
            if (!Current()) return null;
            if (!ReferenceEquals(choice, opening?.Choice)) continue;
            if (opening?.SortError is { } error) throw new InvalidOperationException("Не удалось подготовить выбранный вид материалов.", error);
            if (prepared is null || !ReferenceEquals(prepared.Data, original.Data)) return null;
            bool SameChoice() => Current() && ReferenceEquals(choice, opening?.Choice);
            var filtered = await PrepareLatestOpeningMaterialsFilterAsync(prepared, SameChoice, token);
            if (!Current()) return null;
            if (!SameChoice()) continue;
            if (!filtered) return null;
            if (choice is not null)
            {
                if (!ReferenceEquals(prepared.Options, choice) || !ReferenceEquals(original.Data, opening!.Data) ||
                    choice.OrderVersion != _materialsOrderVersion + 1) return null;
                _materialsMode = choice.Mode;
                _materialsSort = choice.Sort;
                _materialsOrder = choice.Order;
                _materialsOrderVersion = choice.OrderVersion;
            }
            return prepared;
        }
        return null;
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
        if (budget == 0 && (prewarm || nativeRead is not null || grid.IsVisible))
            budget = EstimateRowViewIndex.OpeningViewportRowBudget(DocumentBodyRow.ActualHeight, 0, OpeningGridRows.RowHeightBound(grid));
        // All three producers include the active-editor guard in their owner check. Do not
        // walk the same realized WPF cell again on every tail CollectionChanged.
        bool Current() => ownerAndEditorIdle() && !token.IsCancellationRequested && _materialsLoading && !_detached &&
            !_materialsBusy && !_serverConflict && _costTabSavingMode is null && !_saveAwaitingReadback &&
            _materialsData is null && ReferenceEquals(grid, MaterialsGrid) &&
            _materialsBuilt.Count == 0 && _materialsOrderVersion == options.OrderVersion &&
            _materialsMode == options.Mode && _materialsSort == options.Sort;
        // The native read may finish after a search typed into an empty grid.
        // Capture the current options, not the dirty flag of the unmounted view.
        if (filter is not null && grid.ItemsSource is null && Current()) filter = CaptureMaterialsFilter();
        bool Eligible() => Current() && filter == ExportFilter();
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
        var visit = _checkedMaterialsOpening = new(version, data, Current, token);
        bool Live() => !work.IsFaulted && !work.IsCanceled && ReferenceEquals(visit, _checkedMaterialsOpening) &&
            !visit.ViewChanged && Visible() && Eligible();
        async Task<IReadOnlyList<MaterialsRow>> Full() => (await work).InitialVisibility!.PreparedVisibleRows;
        async Task Paint()
        {
            if (!Live() || grid.ItemsSource is not null) return;
            var measured = VisibleBudget();
            if (measured == 0)
            {
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded, token);
                measured = VisibleBudget();
            }
            if (measured <= 0 || !Live() || grid.ItemsSource is not null) return;
            IReadOnlyList<MaterialsRow> prefix = first.Task.Result;
            // A larger viewport may use more rows if already prepared. Never hold
            // back the available prefix for a full projection after a resize.
            if (prefix.Count == budget && measured > budget && work.IsCompletedSuccessfully)
                prefix = work.Result.InitialVisibility!.PreparedVisibleRows;
            if (!Live() || grid.ItemsSource is not null) return;
            async Task<IReadOnlyList<MaterialsRow>> Complete()
            {
                if (!(grid.RowHeight > 0) && Live() && visit.Source is ObservableCollection<MaterialsRow> mounted &&
                    !OpeningGridRows.TryTrimToViewport(grid, mounted, Live) && Live())
                    HideMaterialsOpeningViewport(version);
                return await Full();
            }
            var paint = BindOpeningRows(grid, prefix, Live, visit.Undo, Complete, () => visit.Retain,
                static rows => new EstimateGridRowUpdates.BatchRows<MaterialsRow>(rows), measuredPrefix: measured, mounted: source => visit.Source = source,
                interacted: () => SupersedeAcceptedColdView("materials", grid));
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
            visit.CancelSort?.Invoke();
            while (visit.Undo.TryPop(out var release)) release();
        }
        if (_prewarmedMaterialsOpening?.Version == version) _prewarmedMaterialsOpening = null;
    }
}
