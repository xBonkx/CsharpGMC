using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record MaterialsProjectionOptions(int Contract, string Mode, string Sort,
        long OrderVersion, MaterialsOrder Order);

    private MaterialsProjectionOptions CaptureMaterialsProjectionOptions() =>
        new(_contractId, _materialsMode, _materialsSort, _materialsOrderVersion, _materialsOrder.Fork());

    private sealed record MaterialsPreparedProjection(CostMaterialsData Data, List<CostMaterialsPosition> Top,
        Dictionary<long, CostMaterialsPosition> ById, Dictionary<long, int> TopIndices, Dictionary<long, string> Labels,
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Counts, List<MaterialsRow> Rows,
        MaterialsProjectionOptions Options, MaterialsTileTotals.GroupedCounts? KpCounts = null,
        MaterialsTileTotals.TotalCounts? OrderedCounts = null,
        MaterialsVisibleRows? InitialVisibility = null);

    private sealed record MaterialsPreparationCounts(MaterialsTileTotals.GroupedCounts? Grouped,
        MaterialsTileTotals.TotalCounts? Total);

    private MaterialsPreparationCounts CaptureMaterialsPreparationCounts() =>
        new(_materialsKpContract == _contractId ? _materialsKpCounts : null,
            _materialsOrderedPublished is { } ordered && ordered.Contract == _contractId ? ordered.Counts : null);

    private static bool CanOfferMaterialsPrefix(MaterialsProjectionOptions options, MaterialsFilterOptions? filter) =>
        filter is not null && options.Mode is "kp" or "sup" or "same" or "sup_same";

    private static MaterialsFilterOptions OpeningMaterialsFilter(CostMaterialsData data, MaterialsFilterOptions filter) =>
        filter is { SystemId: long selected } && !data.Systems.Any(s => s.Id == selected)
            ? filter with { SystemId = null } : filter;

    private static MaterialsPreparedProjection PrepareMaterialsProjection(CostMaterialsData data,
        MaterialsProjectionOptions options, CancellationToken token, MaterialsFilterOptions? initialFilter = null,
        MaterialsPreparationCounts? previousCounts = null,
        int openingRows = 0,
        Action<MaterialsRow[]>? gridOpening = null, bool regroupPublished = false,
        Func<CostMaterialsPosition,OrdinarySaleEvidence?>? ordinarySaleOverride=null,
        Func<CostMaterialsPosition,OrdinarySaleForecast?>? ordinaryForecast=null)
    {
        token.ThrowIfCancellationRequested();
        var bands = options.Mode == "kp" && options.Sort == "kp" ? new MaterialsProjection.KpBands() : null;
        var (top, byId, topIndices) = MaterialsProjection.BuildLookup(data.Positions, token, bands);
        var labels = MaterialsProjection.SystemLabels(data.Systems);
        // The confirmed picker resets an obsolete single system to "Все системы".
        if (initialFilter is { } captured) initialFilter = OpeningMaterialsFilter(data, captured);
        var plain = initialFilter is { NoCost: false, NoPrice: false, SystemId: null } unfiltered &&
            string.IsNullOrWhiteSpace(unfiltered.Query);
        // The native section bands and ordered groups can prove qualifying
        // descendants without formatting the hidden branches first.
        var flat = bands is null && options.Mode == "kp";
        var orderedGroups = options.Mode is "sup" or "same" or "sup_same";
        var nativeHierarchy = bands is not null || orderedGroups;
        var stream = gridOpening is not null && initialFilter is not null && (plain || flat || nativeHierarchy);
        var leafFilter = stream && !plain && flat && initialFilter is { } active
            ? MaterialsVisibleRows.OpeningLeafFilter(active.Query, active.NoCost, active.NoPrice, active.SystemId) : null;
        var nativeFilter = stream && !plain && nativeHierarchy && initialFilter is { } selectedFilter
            ? MaterialsVisibleRows.OpeningNativeFilter(labels, selectedFilter.Query, selectedFilter.NoCost,
                selectedFilter.NoPrice, selectedFilter.SystemId) : null;
        MaterialsVisibleRows? PrepareVisibility(List<MaterialsRow> rows)
        {
            if (initialFilter is not { } filter) return null;
            var visible = MaterialsVisibleRows.PrepareDetached(rows, filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId, token, linked: stream);
            if (!stream && gridOpening is not null && openingRows > 0 && visible.PreparedVisibleRows.Count > 0)
                gridOpening(visible.PreparedVisibleRows.Take(openingRows).ToArray());
            return visible;
        }
        if (bands is not null)
        {
            var grouped = MaterialsTileTotals.TryReuseGrouped(data.Positions, previousCounts?.Grouped, token);
            MaterialsTileTotals.GroupedCounts ExactCounts() =>
                grouped ??= MaterialsTileTotals.CountBySystem(data.Positions, token, retainedTotal: previousCounts?.Total);
            var rows = MaterialsBuildKp(data, labels, ExactCounts, token, openingRows, bands, stream ? gridOpening : null,
                nativeFilter, initialFilter?.SystemId,ordinarySaleOverride,ordinaryForecast);
            var exact = ExactCounts();
            return new(data, top, byId, topIndices, labels, exact.Total, rows, options, exact,
                InitialVisibility: PrepareVisibility(rows));
        }

        var counts = MaterialsTileTotals.TryReuseTotal(data.Positions, previousCounts?.Total, previousCounts?.Grouped, token) ??
            MaterialsTileTotals.CountSnapshot(data.Positions, token);
        var ordered = options.Order.Order(options.Contract, options.Mode, options.Sort, top, MatRowColors, token);
        var built = MaterialsBuildOrderedRows(ordered, labels, options.Mode, token,
            regroupPublished: regroupPublished && initialFilter is null && gridOpening is null,
            openingRows: openingRows, gridOpening: stream ? gridOpening : null, openingLeafFilter: leafFilter,
            openingNativeFilter: nativeFilter,ordinarySale:ordinarySaleOverride??OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data),
            ordinaryForecast:ordinaryForecast);
        token.ThrowIfCancellationRequested();
        return new(data, top, byId, topIndices, labels, counts.Total, built, options, OrderedCounts: counts,
            InitialVisibility: PrepareVisibility(built));
    }

    private readonly GridSearchRequestSlot _materialsViewProjection = new();

    // The full canonical hierarchy already exists. Rapid changes while its
    // native read is pending supersede only the cold filter, not the table.
    private async Task<bool> PrepareLatestOpeningMaterialsFilterAsync(MaterialsPreparedProjection prepared,
        Func<bool> ownerAndEditorIdle, CancellationToken token)
    {
        if (prepared.InitialVisibility is not { } index) return true;
        var grid = MaterialsGrid;
        var opening = _checkedMaterialsOpening;
        var source = grid?.ItemsSource;
        bool Current() => ownerAndEditorIdle() && !token.IsCancellationRequested && !_detached &&
            _materialsData is null && _materialsBuilt.Count == 0 &&
            ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(opening, _checkedMaterialsOpening) &&
            ReferenceEquals(source, grid?.ItemsSource);
        while (Current())
        {
            var filter = OpeningMaterialsFilter(prepared.Data, CaptureMaterialsFilter());
            if (index.PreparedFilterMatches(filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId)) return true;
            using var request = _materialsSearchProjection.Begin();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, request.Token);
            try
            {
                await Task.Run(() => index.PrepareOpeningFilter(filter.Query, filter.NoCost, filter.NoPrice,
                    filter.SystemId, cancel.Token), cancel.Token);
                if (request.IsCurrent && Current() && filter == OpeningMaterialsFilter(prepared.Data, CaptureMaterialsFilter()))
                    return true;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        return false;
    }


    private void CancelMaterialsViewProjection()
    {
        if (!_materialsViewProjection.IsPending) return;
        _materialsViewProjection.Cancel();
        if (!_detached) UpdateUndoButtons();
    }

    private async Task RequestMaterialsViewProjectionAsync(string mode, string sort)
    {
        if (_materialsData is not { } data ||
            !CanPrepareCostViewInBackground("materials", _materialsLoading, _materialsBusy, HasGridEdit(MaterialsGrid))) return;

        CancelMaterialsViewProjection();
        CancelMaterialsSearchProjection();
        _materialsSearchDebounce?.Stop();
        var version = _materialsLoadVersion;
        var orderVersion = _materialsOrderVersion;
        var revision = _materialsRevision;
        var serverRevision = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var options = new MaterialsProjectionOptions(contract, mode, sort,
            orderVersion + 1, new MaterialsOrder());
        var previousCounts = CaptureMaterialsPreparationCounts();
        // Only a settled regroup of this exact published table may reuse formatted leaves.
        // Cold opens, SQL refreshes, pending overlays and exports always format complete rows.
        var published = _materialsBuilt;
        var filter = CaptureMaterialsFilter();
        bool SettledRows() => ReferenceEquals(published, _materialsBuilt) && MaterialsRowsPublished(data) &&
            _materialsSalePreviews.Count == 0 && _materialsPendingOrder is null && _materialsSupplierPublication is null &&
            !_materialsSearchDirty && !_materialsFilterDeferred && !_scopedWritePending && _scopedCellBurst is null &&
            !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsAggregatePainted &&
            filter == CaptureMaterialsFilter();
        var regroup = mode is ("same" or "sup_same") && SettledRows();
        using var request = _materialsViewProjection.Begin();
        var token = request.Token;
        try
        {
            UpdateUndoButtons();
            SetStatus("Материалы: подготовка вида…", false);
            using var timing = StartupTrace.MeasureElapsed("embedded_materials_view_projection");
            var prepared = await Task.Run(() => PrepareMaterialsProjection(data, options, token,
                previousCounts: previousCounts, regroupPublished: regroup), token);
            bool Obsolete() => !CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) ||
                orderVersion != _materialsOrderVersion ||
                revision != _materialsRevision || serverRevision != _serverRevision ||
                options.Contract != _contractId || !ReferenceEquals(data, _materialsData) ||
                !CanPrepareCostViewInBackground("materials", _materialsLoading, _materialsBusy, HasGridEdit(MaterialsGrid));
            if (Obsolete()) return;
            if (regroup && !SettledRows())
            {
                prepared = await Task.Run(() => PrepareMaterialsProjection(data, options, token,
                    previousCounts: previousCounts), token);
                if (Obsolete()) return;
            }

            _materialsMode = options.Mode;
            _materialsSort = options.Sort;
            _materialsOrder = options.Order;
            _materialsOrderVersion = options.OrderVersion;
            _materialsPreparedProjection = prepared;
            MaterialsPrepareCache();
            MaterialsRebuild(preserveRows: true);
            SetStatus("Материалы: вид обновлён.", false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) &&
                !_detached && _visibleEstimateMode == "materials" &&
                revision == _materialsRevision && serverRevision == _serverRevision &&
                orderVersion == _materialsOrderVersion && ReferenceEquals(data, _materialsData))
            {
                _materialsPreparedProjection = null;
                SetStatus("Материалы: ошибка подготовки вида — " + ex.Message, true);
            }
        }
        finally
        {
            if (request.IsCurrent)
            {
                request.Dispose();
                if (!_detached)
                {
                    if (_materialsSearchDirty) _materialsSearchDebounce?.Start();
                    UpdateUndoButtons();
                }
            }
        }
    }

    private readonly GridSearchRequestSlot _materialsSearchProjection = new();
    private readonly record struct MaterialsFilterOptions(string Query, bool NoCost, bool NoPrice, long? SystemId);

    private MaterialsFilterOptions CaptureMaterialsFilter()
    {
        var query = MaterialsSearch?.Text ?? "";
        _materialsSearchDisclosure.UpdateQuery(query);
        return new(query, MaterialsNoCostToggle?.IsChecked == true, MaterialsNoPriceToggle?.IsChecked == true,
            (MaterialsSystemFilter?.SelectedItem as MatSystemOption)?.Id);
    }

    private void CancelMaterialsSearchProjection()
    {
        if (!_materialsSearchProjection.IsPending) return;
        _materialsSearchProjection.Cancel();
        if (!_detached) UpdateUndoButtons();
    }

    private void RequestMaterialsSearchProjection() => RequestMaterialsSearchProjection(explicitView: false);

    private async void RequestMaterialsSearchProjection(bool explicitView)
    {
        _materialsSearchDebounce?.Stop();
        CancelMaterialsSearchProjection();
        if (_detached || _visibleEstimateMode != "materials" || _materialsLoading || _materialsBusy ||
            _materialsViewProjection.IsPending || MaterialsGrid is null || HasGridEdit(MaterialsGrid)) return;
        var index = _materialsVisibleRows;
        var options = CaptureMaterialsFilter();
        var version = _materialsLoadVersion;
        var revision = _materialsRevision;
        var serverRevision = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        using var request = _materialsSearchProjection.Begin();
        var token = request.Token;
        try
        {
            UpdateUndoButtons();
            var work = index.CaptureFilterWork(options.Query, options.NoCost, options.NoPrice,
                options.SystemId, _materialsSearchDisclosure.SearchCollapsed);
            using var timing = StartupTrace.MeasureElapsed("embedded_materials_search_projection");
            var prepared = await Task.Run(() => work(token), token);
            if (!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) ||
                _detached || _visibleEstimateMode != "materials" || _materialsLoading || _materialsBusy ||
                revision != _materialsRevision ||
                !ReferenceEquals(index, _materialsVisibleRows) || options != CaptureMaterialsFilter() ||
                !_materialsSearchDirty || HasGridEdit(MaterialsGrid) ||
                (explicitView && (serverRevision != _serverRevision || _materialsViewProjection.IsPending ||
                    _materialsProjection.IsPending ||
                    !CanPrepareCostViewInBackground("materials", _materialsLoading, _materialsBusy, HasGridEdit(MaterialsGrid))))) return;
            if (!index.TryRememberFilter(prepared, _materialsSearchDisclosure.SearchCollapsed))
            {
                // A disclosure change superseded this worker. Re-run only
                // the still-dirty search, never publish its obsolete rows.
                if (_materialsSearchDirty)
                {
                    if (explicitView) RequestMaterialsSearchProjection(explicitView: true);
                    else _materialsSearchDebounce?.Start();
                }
                return;
            }
            PublishMaterialsFilter(prepared.Rows);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) &&
                !_detached && _visibleEstimateMode == "materials" && revision == _materialsRevision &&
                ReferenceEquals(index, _materialsVisibleRows) && options == CaptureMaterialsFilter())
                SetStatus((explicitView ? "Материалы: ошибка фильтра — " : "Материалы: ошибка поиска — ") + ex.Message, true);
        }
        finally
        {
            if (request.IsCurrent)
            {
                request.Dispose();
                if (!_detached) UpdateUndoButtons();
            }
        }
    }
}
