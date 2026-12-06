using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

// Opt-in via --layout-performance-check. Use the compiled panes and dialogs,
// not a substitute GroupStyle, with no SQL connection or document mutations.
internal static class GroupedAndDynamicGridChecks
{
    internal static void Run(string directory)
    {
        using var output = new StreamWriter(Path.Combine(directory, "grouped-dynamic-grid.csv"));
        output.WriteLine("case,items,phase,elapsed_ms,realized_rows,realized_cells,viewport_height,vertical_offset,status");
        int failures = 0;
        var owner = new Window
        {
            Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false
        };
        owner.Show();
        try
        {
            var buy = new ProcurementPane("", 0, "Synthetic layout");
            var shipments = new ShipmentsPane("", 0, "Synthetic layout");
            SuppressInitialRead(buy);
            SuppressInitialRead(shipments);
            var buyGrid = (DataGrid)buy.FindName("BuyGrid");
            var shipGrid = (DataGrid)shipments.FindName("LinesGrid");

            foreach (var count in new[] { 300, 2500, 10000, 25000 })
            {
                foreach (var singleGroup in new[] { true, false })
                {
                    int Group(int index) => singleGroup ? 0 : index / 250;
                    var buyingRows = Enumerable.Range(0, count).Select(i => new ProcurementPreviewRow
                    {
                        PositionId = i + 1, SystemId = Group(i) + 1, Name = i % 5 == 0 ? "Material " + i + "\nLong imported description: " + new string('A', 180) : "Material " + i,
                        BuyName = "Material " + i, EstimateName = "Material " + i,
                        Qty = "1", Unit = "шт", GroupLabel = "System " + Group(i),
                        GroupTitle = "System " + Group(i), GroupIdentity = "system:" + (Group(i) + 1)
                    }).ToArray();
                    var shipmentRows = Enumerable.Range(0, count).Select(i => new ShipmentPreviewRow
                    {
                        PositionId = i + 1, ContractId = 1, SystemId = Group(i) + 1,
                        Name = "Material " + i, Unit = "шт", Qty = "1", SystemLabel = "System " + Group(i)
                    }).ToArray();
                    var suffix = singleGroup ? "_one_group" : "_many_groups";
                    GroupCase("procurement" + suffix, buy, buyGrid, buyingRows, nameof(ProcurementPreviewRow.GroupLabel));
                    GroupCase("shipment" + suffix, shipments, shipGrid, shipmentRows, nameof(ShipmentPreviewRow.SystemGroup));
                }

                var changes = Enumerable.Range(1, count).Select(i => new SpecUpdateChange(
                    "qty", "System", "Material " + i, "шт", 1m, 2m, 100m, i,
                    new long[] { i }, "System", "", i)).ToArray();
                var preview = new SpecSqlPreview("synthetic",
                    new SpecUpdateDiff(changes, new Dictionary<string, int>(), new[] { "System" }), null);
                DialogCase("spec_preview", new SpecUpdatePreviewWindow(owner, "synthetic.xlsx", preview), count);
                var history = Enumerable.Range(1, count).Select(i => new SpecSqlHistory(
                    i, new DateTime(2026, 11, 29), "QA", "synthetic.xlsx", "Revision " + i, 100m, 200m, "{}")).ToArray();
                DialogCase("spec_history", new SpecUpdateHistoryWindow(owner, history), count);
            }
        }
        finally { owner.Close(); }
        output.Flush();
        if (failures != 0)
            throw new InvalidOperationException($"Grouped/dynamic grid checks: {failures} failed assertions.");

        void GroupCase(string name, UserControl pane, DataGrid grid, IList items, string property)
        {
            // Moving a pane between hosts fires Unloaded, which normally requests
            // another read. Clear only the private initial-load flag on each attach.
            SuppressInitialRead(pane);
            var view = new ListCollectionView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(property));
            grid.ItemsSource = view;
            owner.Content = pane;
            try
            {
                Flush(owner);
                CheckGrid(name, owner, grid, items.Count, grouped: true);
            }
            finally
            {
                grid.ItemsSource = null;
                owner.Content = null;
                Flush(owner);
            }
        }

        void DialogCase(string name, Window window, int count)
        {
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Show();
            try
            {
                Flush(window);
                var grid = Descendants(window).OfType<DataGrid>().Single();
                CheckGrid(name, window, grid, count, grouped: false);
            }
            finally { window.Close(); }
        }

        void CheckGrid(string name, Window window, DataGrid grid, int count, bool grouped)
        {
            var first = grid.Items[0];
            var last = grid.Items[count - 1];
            var column = grid.Columns.First(c => c.Visibility == Visibility.Visible);
            var stopwatch = Stopwatch.StartNew();
            grid.ScrollIntoView(first, column);
            Flush(window);
            stopwatch.Stop();
            Record("top", first, stopwatch.Elapsed.TotalMilliseconds, true);
            if (grouped)
                grid.SelectedCells.Add(new DataGridCellInfo(first, column));
            stopwatch.Restart();
            grid.ScrollIntoView(last, column);
            Flush(window);
            stopwatch.Stop();
            Record("last", last, stopwatch.Elapsed.TotalMilliseconds,
                !grouped || grid.SelectedCells.Any(cell => ReferenceEquals(cell.Item, first) &&
                    ReferenceEquals(cell.Column, column)));
            if (grouped)
            {
                stopwatch.Restart();
                grid.ScrollIntoView(first, column);
                Flush(window);
                stopwatch.Stop();
                Record("return", first, stopwatch.Elapsed.TotalMilliseconds,
                    grid.SelectedCells.Any(cell => ReferenceEquals(cell.Item, first)));
                if (name.StartsWith("procurement", StringComparison.Ordinal) &&
                    grid.Template?.FindName("DG_ScrollViewer", grid) is ScrollViewer scroll)
                {
                    for (int step = 0; step < 12; step++)
                    {
                        stopwatch.Restart();
                        scroll.LineDown();
                        Flush(window);
                        stopwatch.Stop();
                        var realized = Descendants(grid).OfType<DataGridRow>().Count();
                        var ok = realized > 0 && realized < Math.Min(count, 200);
                        if (!ok) failures++;
                        output.WriteLine(FormattableString.Invariant(
                            $"{name},{count},wheel_{step},{stopwatch.Elapsed.TotalMilliseconds:F4},{realized},{Descendants(grid).OfType<DataGridCell>().Count()},{scroll.ViewportHeight:F2},{scroll.VerticalOffset:F2},{(ok ? "PASS" : "FAIL")}"));
                    }
                }
            }

            void Record(string phase, object target, double elapsed, bool selectionRetained)
            {
                var realized = Descendants(grid).OfType<DataGridRow>().ToArray();
                var cells = Descendants(grid).OfType<DataGridCell>().Count();
                var viewer = grid.Template?.FindName("DG_ScrollViewer", grid) as ScrollViewer ??
                    Descendants(grid).OfType<ScrollViewer>().FirstOrDefault();
                var ok = grid.Items.Count == count && realized.Any(row => ReferenceEquals(row.Item, target)) &&
                    realized.Length > 0 && realized.Length < Math.Min(count, 200) &&
                    viewer is { CanContentScroll: true, ViewportHeight: > 0 } &&
                    grid.EnableRowVirtualization && grid.EnableColumnVirtualization &&
                    VirtualizingPanel.GetIsVirtualizing(grid) &&
                    VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                    (!grouped || VirtualizingPanel.GetIsVirtualizingWhenGrouping(grid)) && selectionRetained;
                if (!ok) failures++;
                output.WriteLine(FormattableString.Invariant(
                    $"{name},{count},{phase},{elapsed:F4},{realized.Length},{cells},{viewer?.ViewportHeight ?? 0:F2},{viewer?.VerticalOffset ?? 0:F2},{(ok ? "PASS" : "FAIL")}"));
                output.Flush();
            }
        }
    }

    private static void SuppressInitialRead(UserControl pane)
    {
        // Fail closed on implementation changes; never supply a real connection.
        var field = pane.GetType().GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Initial SQL read guard was renamed.");
        field.SetValue(pane, false);
    }

    private static void Flush(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                stack.Push(VisualTreeHelper.GetChild(node, i));
        }
    }
}
