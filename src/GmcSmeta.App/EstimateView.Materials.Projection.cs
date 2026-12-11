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
        Dictionary<long, CostMaterialsPosition> ById, Dictionary<long, string> Labels,
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Counts, List<MaterialsRow> Rows,
        MaterialsProjectionOptions Options, MaterialsTileTotals.GroupedCounts? KpCounts = null,
        MaterialsTileTotals.TotalCounts? OrderedCounts = null,
        MaterialsVisibleRows? InitialVisibility = null);

    private static MaterialsPreparedProjection PrepareMaterialsProjection(CostMaterialsData data,
        MaterialsProjectionOptions options, CancellationToken token, MaterialsFilterOptions? initialFilter = null)
    {
        token.ThrowIfCancellationRequested();
        var top = new List<CostMaterialsPosition>();
        var byId = new Dictionary<long, CostMaterialsPosition>();
        foreach (var p in data.Positions)
        {
            token.ThrowIfCancellationRequested();
            if (p.ParentId is null) top.Add(p);
            byId[p.Id] = p;
        }
        var labels = MaterialsProjection.SystemLabels(data.Systems);
        MaterialsVisibleRows? PrepareVisibility(List<MaterialsRow> rows) => initialFilter is { } filter
            ? MaterialsVisibleRows.PrepareDetached(rows, filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId, token)
            : null;
        if (options.Mode == "kp" && options.Sort == "kp")
        {
            var grouped = MaterialsTileTotals.CountBySystem(data.Positions);
            var rows = MaterialsBuildKp(data, top, labels, grouped.BySystem, token);
            return new(data, top, byId, labels, grouped.Total, rows, options, grouped,
                InitialVisibility: PrepareVisibility(rows));
        }

        var counts = MaterialsTileTotals.CountSnapshot(data.Positions, token);
        var ordered = options.Order.Order(options.Contract, options.Mode, options.Sort, top, MatRowColors);
        var built = MaterialsBuildOrderedRows(ordered, labels, options.Mode, token);
        token.ThrowIfCancellationRequested();
        return new(data, top, byId, labels, counts.Total, built, options, OrderedCounts: counts,
            InitialVisibility: PrepareVisibility(built));
    }

    private CancellationTokenSource? _materialsViewProjection;

    private void CancelMaterialsViewProjection()
    {
        var cancellation = _materialsViewProjection;
        _materialsViewProjection = null;
        if (cancellation is null) return;
        cancellation.Cancel();
        if (!_detached) UpdateUndoButtons();
    }

    private async Task RequestMaterialsViewProjectionAsync(string mode, string sort)
    {
        if (_detached || _visibleEstimateMode != "materials" || _materialsData is not { } data ||
            _materialsLoading || _materialsBusy || _refreshing || _serverConflict ||
            _costTabSavingMode is not null || Volatile.Read(ref _pendingWrites) != 0 ||
            HasUnsettledCacheWrites || HasGridEdit(MaterialsGrid)) return;

        CancelMaterialsViewProjection();
        CancelMaterialsSearchProjection();
        _materialsSearchDebounce?.Stop();
        var version = _materialsLoadVersion;
        var orderVersion = _materialsOrderVersion;
        var revision = _materialsRevision;
        var serverRevision = _serverRevision;
        var options = new MaterialsProjectionOptions(_contractId, mode, sort,
            orderVersion + 1, new MaterialsOrder());
        using var cancellation = new CancellationTokenSource();
        _materialsViewProjection = cancellation;
        var token = cancellation.Token;
        try
        {
            UpdateUndoButtons();
            SetStatus("Материалы: подготовка вида…", false);
            using var timing = StartupTrace.MeasureElapsed("embedded_materials_view_projection");
            var prepared = await Task.Run(() => PrepareMaterialsProjection(data, options, token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_materialsViewProjection, cancellation) ||
                _detached || _visibleEstimateMode != "materials" ||
                version != _materialsLoadVersion || orderVersion != _materialsOrderVersion ||
                revision != _materialsRevision || serverRevision != _serverRevision ||
                options.Contract != _contractId || !ReferenceEquals(data, _materialsData) ||
                _materialsLoading || _materialsBusy || _refreshing || _serverConflict ||
                _costTabSavingMode is not null || Volatile.Read(ref _pendingWrites) != 0 ||
                HasUnsettledCacheWrites || HasGridEdit(MaterialsGrid)) return;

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
            if (ReferenceEquals(_materialsViewProjection, cancellation) && !_detached)
            {
                _materialsPreparedProjection = null;
                SetStatus("Материалы: ошибка подготовки вида — " + ex.Message, true);
            }
        }
        finally
        {
            if (ReferenceEquals(_materialsViewProjection, cancellation))
            {
                _materialsViewProjection = null;
                if (!_detached)
                {
                    if (_materialsSearchDirty) _materialsSearchDebounce?.Start();
                    UpdateUndoButtons();
                }
            }
        }
    }

    private CancellationTokenSource? _materialsSearchProjection;
    private sealed record MaterialsFilterOptions(string Query, bool NoCost, bool NoPrice, long? SystemId);

    private MaterialsFilterOptions CaptureMaterialsFilter() => new(MaterialsSearch?.Text ?? "",
        MaterialsNoCostToggle?.IsChecked == true, MaterialsNoPriceToggle?.IsChecked == true,
        (MaterialsSystemFilter?.SelectedItem as MatSystemOption)?.Id);

    private void CancelMaterialsSearchProjection()
    {
        var cancellation = _materialsSearchProjection;
        _materialsSearchProjection = null;
        cancellation?.Cancel();
    }

    private async void RequestMaterialsSearchProjection()
    {
        _materialsSearchDebounce?.Stop();
        CancelMaterialsSearchProjection();
        if (_detached || _visibleEstimateMode != "materials" || _materialsLoading || _materialsBusy ||
            _materialsViewProjection is not null || MaterialsGrid is null || HasGridEdit(MaterialsGrid)) return;
        var index = _materialsVisibleRows;
        var options = CaptureMaterialsFilter();
        var version = _materialsLoadVersion;
        var revision = _materialsRevision;
        using var cancellation = new CancellationTokenSource();
        _materialsSearchProjection = cancellation;
        var token = cancellation.Token;
        try
        {
            var expansion = index.CaptureExpansion();
            using var timing = StartupTrace.MeasureElapsed("embedded_materials_search_projection");
            var result = await Task.Run(() => index.Filter(options.Query, options.NoCost, options.NoPrice,
                options.SystemId, expanded: expansion, token: token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_materialsSearchProjection, cancellation) ||
                _detached || _visibleEstimateMode != "materials" || _materialsLoading || _materialsBusy ||
                version != _materialsLoadVersion || revision != _materialsRevision ||
                !ReferenceEquals(index, _materialsVisibleRows) || options != CaptureMaterialsFilter() ||
                !_materialsSearchDirty || HasGridEdit(MaterialsGrid)) return;
            if (!index.TryRememberFilter(options.Query, options.NoCost, options.NoPrice,
                    options.SystemId, expansion, result))
            {
                // A disclosure change superseded this worker. Re-run only
                // the still-dirty search, never publish its obsolete rows.
                if (_materialsSearchDirty) _materialsSearchDebounce?.Start();
                return;
            }
            PublishMaterialsFilter(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_materialsSearchProjection, cancellation) && !_detached)
                SetStatus("Материалы: ошибка поиска — " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_materialsSearchProjection, cancellation)) _materialsSearchProjection = null;
        }
    }
}
