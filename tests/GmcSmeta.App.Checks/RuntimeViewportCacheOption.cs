using System.Globalization;
using System.Windows.Controls;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

// A/B measurement only. The product always uses EstimateViewportDataGrid;
// the control run reinstates the previous WPF 1-page-before/after metadata.
// Do not use a larger cache or force realization in the timing harness.
internal static class RuntimeViewportCacheOption
{
    internal static bool Legacy=>Environment.GetEnvironmentVariable("GMC_INPUT_GRID_CACHE_LEGACY")=="1";

    internal static void Apply(DataGrid grid)
    {
        if(grid.Name is not ("EstimateGrid" or "MaterialsGrid" or "SummaryGrid"))return;
        if(Legacy)
        {
            VirtualizingPanel.SetCacheLengthUnit(grid,VirtualizationCacheLengthUnit.Page);
            VirtualizingPanel.SetCacheLength(grid,new VirtualizationCacheLength(1,1));
        }
        // In the normal run no properties are set. Fail if the tested style
        // is not really active instead of silently turning A/B into A/A.
        var cache=VirtualizingPanel.GetCacheLength(grid);
        var unit=VirtualizingPanel.GetCacheLengthUnit(grid);
        var expected=Legacy?1d:4d;
        if(cache.CacheBeforeViewport!=expected || cache.CacheAfterViewport!=expected ||
            unit!=(Legacy?VirtualizationCacheLengthUnit.Page:VirtualizationCacheLengthUnit.Item) ||
            !grid.EnableRowVirtualization || !grid.EnableColumnVirtualization ||
            !VirtualizingPanel.GetIsVirtualizing(grid) ||
            VirtualizingPanel.GetVirtualizationMode(grid)!=VirtualizationMode.Recycling ||
            VirtualizingPanel.GetScrollUnit(grid)!=ScrollUnit.Pixel || !ScrollViewer.GetCanContentScroll(grid))
            throw new InvalidOperationException("Unexpected effective estimating-grid virtualization/cache policy: "+Sample(grid,"apply"));
        Console.WriteLine(Sample(grid,"apply"));
    }

    // Read the already mounted visual tree, never ScrollIntoView, UpdateLayout,
    // a generator realization request, nor any SQL. Capture outside measured
    // phases; callers may queue the string and log it after the timings.
    internal static string Sample(DataGrid grid,string phase)
    {
        var cache=VirtualizingPanel.GetCacheLength(grid);
        var unit=VirtualizingPanel.GetCacheLengthUnit(grid);
        var realized=GridViewportOffsets.RealizedRows(grid).Count();
        var visible=GridViewportOffsets.VisibleItems(grid).Count();
        var scroll=GridViewportOffsets.FindScrollViewer(grid);
        return string.Create(CultureInfo.InvariantCulture,
            $"GRID_CACHE grid={grid.Name} phase={phase} legacy={Legacy} before={cache.CacheBeforeViewport:F1} after={cache.CacheAfterViewport:F1} unit={unit} realized={realized} visible={visible} virtual={VirtualizingPanel.GetIsVirtualizing(grid)} rows={grid.Items.Count} x={scroll?.HorizontalOffset:F1} y={scroll?.VerticalOffset:F1}");
    }

    internal static void Report(DataGrid grid,string phase)=>Console.WriteLine(Sample(grid,phase));
}
