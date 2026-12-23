using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // At most a viewport, never a partial Materials projection or editable row.
    internal sealed record MaterialsOpeningRow(string Number, string Name, string Unit, string Quantity,
        string Sale, string Purchase, bool Header);
    private int? _materialsOpeningViewportVersion;
    private (int Version, Action Show)? _prewarmedMaterialsOpening;

    private void OfferMaterialsOpeningViewport(int version, IReadOnlyList<MaterialsOpeningRow> rows, Func<bool> current, bool prewarm)
    {
        if (!current()) return;
        // The first click may arrive after the formatter produced its prefix, but before SQL finishes.
        if (prewarm && _visibleEstimateMode == "estimate")
            _prewarmedMaterialsOpening = (version, () => ShowMaterialsOpeningViewport(version, rows, current));
        else ShowMaterialsOpeningViewport(version, rows, current);
    }

    private void ShowPrewarmedMaterialsOpening()
    {
        if (_visibleEstimateMode != "materials" || _prewarmedMaterialsOpening is not { } pending) return;
        _prewarmedMaterialsOpening = null;
        if (pending.Version == _materialsLoadVersion) pending.Show();
    }

    private void ShowMaterialsOpeningViewport(int version, IReadOnlyList<MaterialsOpeningRow> rows, Func<bool> current)
    {
        if (!current() || !_materialsLoading || _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible ||
            _materialsData is not null || _materialsBuilt.Count != 0 || MaterialsGrid?.ItemsSource is not null ||
            MaterialsView is not { } view || !string.IsNullOrWhiteSpace(MaterialsSearch.Text) ||
            MaterialsNoCostToggle.IsChecked == true || MaterialsNoPriceToggle.IsChecked == true ||
            MaterialsSystemFilter.SelectedItem is MatSystemOption { Id: not null })
            return;

        _materialsOpeningViewportVersion = version;
        view.MaterialsOpeningRows.ItemsSource = rows;
        if (_materialsOpeningViewportVersion != version || !current())
        {
            HideMaterialsOpeningViewport(version);
            return;
        }
        view.MaterialsOpeningLayer.Visibility = Visibility.Visible;
        StartupTrace.Mark("embedded_materials_opening_viewport_bound");
    }

    private sealed class CheckedMaterialsOpening(int version, CostMaterialsData data)
    {
        internal readonly int Version = version;
        internal readonly CostMaterialsData Data = data;
        internal readonly Stack<Action> Undo = new();
        internal object? Source;
        internal bool Complete, Retain;
    }

    private CheckedMaterialsOpening? _checkedMaterialsOpening;

    // This route starts only after the authoritative read completed. Before the
    // normal publication neither the snapshot evidence nor edit readiness is installed.
    private async Task<MaterialsPreparedProjection> PrepareCheckedMaterialsGridAsync(CostMaterialsData data,
        MaterialsProjectionOptions options, MaterialsFilterOptions? filter, int version, Func<bool> owner, CancellationToken token)
    {
        var grid = MaterialsGrid;
        var budget = grid is { IsVisible: true, IsArrangeValid: true, ItemsSource: null }
            ? EstimateRowViewIndex.OpeningViewportRowBudget(grid.ActualHeight, 64) : 0;
        bool Current() => owner() && _materialsLoading && !_detached && !_materialsBusy && !_serverConflict &&
            _costTabSavingMode is null && !_saveAwaitingReadback && !_materialsSearchDirty &&
            _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible && _materialsData is null &&
            grid is { IsVisible: true } && ReferenceEquals(grid, MaterialsGrid) && _materialsBuilt.Count == 0 &&
            !HasGridEdit(grid) && _materialsOrderVersion == options.OrderVersion && _materialsMode == options.Mode &&
            _materialsSort == options.Sort && string.IsNullOrWhiteSpace(MaterialsSearch.Text) &&
            MaterialsNoCostToggle.IsChecked != true && MaterialsNoPriceToggle.IsChecked != true &&
            MaterialsSystemFilter.SelectedItem is not MatSystemOption { Id: not null };
        if (grid is null || budget <= 0 || options is not { Mode: "kp", Sort: "kp" } ||
            filter is not { NoCost: false, NoPrice: false, SystemId: null } || !string.IsNullOrWhiteSpace(filter.Query) || !Current())
            return await Task.Run(() => PrepareMaterialsProjection(data, options, token, filter), token);

        var first = new TaskCompletionSource<MaterialsRow[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Task.Run(() => PrepareMaterialsProjection(data, options, token, filter,
            openingRows: budget, gridOpening: rows => first.TrySetResult(rows)), token);
        await Task.WhenAny(first.Task, work);
        try
        {
            if (first.Task.IsCompletedSuccessfully && !work.IsFaulted && !work.IsCanceled && Current() && grid.ItemsSource is null)
            {
                var visit = _checkedMaterialsOpening = new(version, data);
                bool Live() => !work.IsCanceled && !work.IsFaulted && !token.IsCancellationRequested &&
                    ReferenceEquals(visit, _checkedMaterialsOpening) && Current();
                async Task<IReadOnlyList<MaterialsRow>> Full() => (await work).InitialVisibility!.PreparedVisibleRows;
                var paint = BindOpeningRows(grid, await first.Task, Live, visit.Undo, Full, () => visit.Retain);
                visit.Source = grid.ItemsSource;
                visit.Complete = await paint;
                if (!visit.Complete) HideMaterialsOpeningViewport(version);
            }
        }
        catch { await work; throw; } // observe the detached worker even after a binding failure
        return await work;
    }

    private void HideMaterialsOpeningViewport(int version)
    {
        if (_checkedMaterialsOpening is { } visit && visit.Version == version)
        {
            _checkedMaterialsOpening = null;
            while (visit.Undo.TryPop(out var release)) release();
        }
        if (_prewarmedMaterialsOpening?.Version == version) _prewarmedMaterialsOpening = null;
        if (_materialsOpeningViewportVersion != version) return;
        _materialsOpeningViewportVersion = null;
        if (MaterialsView is not { } view) return;
        view.MaterialsOpeningLayer.Visibility = Visibility.Collapsed;
        view.MaterialsOpeningRows.ItemsSource = null;
    }
}
