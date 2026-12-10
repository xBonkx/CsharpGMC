using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;

namespace GmcSmeta.App;

public partial class EstimateView
{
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
