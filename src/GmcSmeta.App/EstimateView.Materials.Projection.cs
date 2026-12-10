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
        MaterialsProjectionOptions Options, MaterialsTileTotals.GroupedCounts? KpCounts = null);

    private static MaterialsPreparedProjection PrepareMaterialsProjection(CostMaterialsData data,
        MaterialsProjectionOptions options, CancellationToken token)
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
        if (options.Mode == "kp" && options.Sort == "kp")
        {
            var grouped = MaterialsTileTotals.CountBySystem(data.Positions);
            var rows = MaterialsBuildKp(data, top, labels, grouped.BySystem, token);
            return new(data, top, byId, labels, grouped.Total, rows, options, grouped);
        }

        var counts = MaterialsTileTotals.Count(data.Positions);
        var ordered = options.Order.Order(options.Contract, options.Mode, options.Sort, top, MatRowColors);
        var built = MaterialsBuildOrderedRows(ordered, labels, options.Mode, token);
        token.ThrowIfCancellationRequested();
        return new(data, top, byId, labels, counts, built, options);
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
            MaterialsGrid is null || HasGridEdit(MaterialsGrid)) return;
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
