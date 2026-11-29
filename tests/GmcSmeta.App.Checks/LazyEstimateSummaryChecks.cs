using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using GmcSmeta.App;

internal static class LazyEstimateSummaryChecks
{
    internal static void Run()
    {
        var host = new Border { Visibility = Visibility.Collapsed };
        var first = EstimateView.EnsureSummaryView(host, null);
        if (!ReferenceEquals(host.Child, first) ||
            first.FindName("SummaryGrid") is not DataGrid grid ||
            grid.Columns.Count != 20 || grid.IsReadOnly ||
            !grid.EnableRowVirtualization || !grid.EnableColumnVirtualization)
            throw new Exception("Lazy summary grid lost editing, columns or virtualization.");
        var supplier = grid.Columns.Single(c => c.SortMemberPath == "supplier");
        if (supplier.Visibility != Visibility.Collapsed || supplier.IsReadOnly)
            throw new Exception("Optional supplier column must default hidden but allow editing.");
        if (first.FindName("SummarySearch") is not TextBox ||
            first.FindName("SummaryMissingToggle") is not ToggleButton ||
            first.FindName("SummarySystemFilter") is not Button ||
            first.FindName("SummaryTileMatValue") is not TextBlock ||
            first.FindName("SummaryTransferSmrButton") is not Button ||
            first.FindName("SummaryExcelButton") is not Button)
            throw new Exception("Missing named summary controls.");
        if (grid.Parent is not Grid frameContents ||
            frameContents.Parent is not SummaryTableFrame ||
            frameContents.Children.OfType<SummaryHeaderBands>().SingleOrDefault() is not { } bands ||
            BindingOperations.GetBindingExpression(bands, SummaryHeaderBands.SourceGridProperty)
                ?.ParentBinding.ElementName != "SummaryGrid")
            throw new Exception("Summary frame or two-tier header binding changed.");
        var firstColumn = new DataGridTextColumn { SortMemberPath = "name" };
        var secondColumn = new DataGridTextColumn { SortMemberPath = "qty" };
        var columns = new DataGridColumn[] { firstColumn, secondColumn };
        var geometry = new GmcSmeta.Core.Domain.SummaryHeaderLayout.Column[]
        {
            new("name", firstColumn.ActualWidth), new("qty", secondColumn.ActualWidth)
        };
        if (!SummaryHeaderBands.ColumnsMatch(columns, geometry) ||
            SummaryHeaderBands.ColumnsMatch(new[] { secondColumn, firstColumn }, geometry) ||
            SummaryHeaderBands.ColumnsMatch(new[] { firstColumn }, geometry))
            throw new Exception("Header geometry cache lost column order or count.");
        geometry[1] = geometry[1] with { Width = geometry[1].Width + 1 };
        if (SummaryHeaderBands.ColumnsMatch(columns, geometry))
            throw new Exception("Header geometry cache accepted a width change.");
        geometry[1] = new("qty", secondColumn.ActualWidth);
        secondColumn.SortMemberPath = "unit";
        if (SummaryHeaderBands.ColumnsMatch(columns, geometry))
            throw new Exception("Header geometry cache accepted a column-key change.");

        host.Visibility = Visibility.Visible;
        host.Visibility = Visibility.Collapsed;
        var second = EstimateView.EnsureSummaryView(host, null);
        if (!ReferenceEquals(first, second) || !ReferenceEquals(grid, second.FindName("SummaryGrid")))
            throw new Exception("Returning to summary must retain the existing visual tree.");
        Console.WriteLine("Lazy summary panel construction and reuse OK (no SQL).");
    }
}
