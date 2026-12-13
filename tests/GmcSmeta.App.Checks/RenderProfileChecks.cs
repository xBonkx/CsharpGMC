using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

// Opt-in via --render-profile-check. Offline rendering profile of the compiled
// panes and dialogs: binding errors, visual tree, frozen resources and layout
// passes. No SQL connection and no document mutations.
internal static class RenderProfileChecks
{
    private static readonly BindingErrorListener Listener = new BindingErrorListener();

    internal static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var output = new StreamWriter(Path.Combine(directory, "render-profile.csv"));
        output.WriteLine("case,items,assign_ms,bind_ms,layout_passes,visual_nodes,max_depth,text_blocks,rows,cells,unfrozen_freezables,binding_errors,status");
        int failures = 0;
        var source = PresentationTraceSources.DataBindingSource;
        var previousLevel = source.Switch.Level;
        source.Listeners.Add(Listener);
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

            foreach (var count in new[] { 300, 2500 })
            {
                var buyingRows = Enumerable.Range(0, count).Select(i => new ProcurementPreviewRow
                {
                    PositionId = i + 1, SystemId = i / 250 + 1, Name = i % 5 == 0 ? "Material " + i + "\nLong imported description: " + new string('A', 180) : "Material " + i,
                    BuyName = "Material " + i, EstimateName = "Material " + i,
                    Qty = "1", Unit = "шт", GroupLabel = "System " + i / 250,
                    GroupTitle = "System " + i / 250, GroupIdentity = "system:" + (i / 250 + 1)
                }).ToArray();
                var shipmentRows = Enumerable.Range(0, count).Select(i => new ShipmentPreviewRow
                {
                    PositionId = i + 1, ContractId = 1, SystemId = i / 250 + 1,
                    Name = "Material " + i, Unit = "шт", Qty = "1", SystemLabel = "System " + i / 250
                }).ToArray();

                PaneCase("procurement", buy, buyGrid, buyingRows, nameof(ProcurementPreviewRow.GroupLabel));
                PaneCase("shipment", shipments, shipGrid, shipmentRows, nameof(ShipmentPreviewRow.SystemGroup));

                var changes = Enumerable.Range(1, count).Select(i => new SpecUpdateChange(
                    "qty", "System", "Material " + i, "шт", 1m, 2m, 100m, i,
                    new long[] { i }, "System", "", i)).ToArray();
                var preview = new SpecSqlPreview("synthetic",
                    new SpecUpdateDiff(changes, new Dictionary<string, int>(), new[] { "System" }), null);
                DialogCase("spec_preview", new SpecUpdatePreviewWindow(owner, "synthetic.xlsx", preview), count);

                var history = Enumerable.Range(1, count).Select(i => new SpecSqlHistory(
                    i, new DateTime(2026, 11, 29), "QA", "synthetic.xlsx", "Revision " + i, 100m, 200m, "{}")).ToArray();
                DialogCase("spec_history", new SpecUpdateHistoryWindow(owner, history), count);

                var materials = new EstimateMaterialsPanel();
                GridCase("materials", materials, (DataGrid)materials.FindName("MaterialsGrid"),
                    Enumerable.Range(1, count).Select(i => new EstimateView.MaterialsRow
                    {
                        PositionId = i, Num = i.ToString(), Name = "Синтетический материал " + i,
                        Unit = "шт", QtyText = "1", PriceText = "100", AmountText = "100",
                        CostText = "80", CostSumText = "80"
                    }).ToArray());
                var summary = new EstimateSummaryPanel();
                GridCase("summary", summary, (DataGrid)summary.FindName("SummaryGrid"),
                    Enumerable.Range(1, count).Select(i => new EstimateView.SummaryRow
                    {
                        PositionId = i, Name = "Синтетическая позиция " + i, Unit = "шт",
                        QtyText = "1", CostUnitText = "80", PriceUnitText = "100", MCostText = "80", MSellText = "100"
                    }).ToArray());
                var document = new DataGrid
                {
                    Style = (Style)Application.Current.FindResource("DocumentTable"),
                    AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false
                };
                for (var i = 0; i < 30; i++)
                    document.Columns.Add(new DataGridTextColumn
                    {
                        Header = "Колонка " + i, Binding = new Binding("."), Width = 140
                    });
                document.FrozenColumnCount = 1;
                GridCase("document_table_wide", document, document,
                    Enumerable.Range(1, count).Select(i => "Позиция " + i).ToArray());
                ProbeCase(count);
            }
        }
        finally
        {
            owner.Close();
            source.Listeners.Remove(Listener);
            source.Switch.Level = previousLevel;
        }
        output.Flush();
        Console.WriteLine("Render profile: " + Path.GetFullPath(Path.Combine(directory, "render-profile.csv")));
        if (failures != 0)
            throw new InvalidOperationException($"Render profile checks: {failures} failed assertions.");

        void PaneCase(string name, UserControl pane, DataGrid grid, IList items, string property)
        {
            // Moving a pane between hosts fires Unloaded, which normally requests another read.
            SuppressInitialRead(pane);
            Listener.Text.Clear();
            var view = new ListCollectionView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(property));
            grid.ItemsSource = view;
            owner.Content = pane;
            try { failures += Profile(name, owner, grid, items.Count, output, 0); }
            finally
            {
                grid.ItemsSource = null;
                owner.Content = null;
                Flush(owner);
            }
        }

        void DialogCase(string name, Window window, int count)
        {
            Listener.Text.Clear();
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Show();
            try
            {
                Flush(window);
                failures += Profile(name, window, Descendants(window).OfType<DataGrid>().Single(), count, output, 0);
            }
            finally { window.Close(); }
        }

        void GridCase(string name, FrameworkElement content, DataGrid grid, IList items)
        {
            var host = new Window
            {
                Content = content, Width = 1024, Height = 640,
                ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 20, Top = 20
            };
            host.Show();
            try
            {
                Listener.Text.Clear();
                var watch = Stopwatch.StartNew();
                grid.ItemsSource = items;
                watch.Stop();
                failures += Profile(name, host, grid, items.Count, output, watch.Elapsed.TotalMilliseconds);
            }
            finally
            {
                grid.ItemsSource = null;
                Flush(host);
                host.Close();
            }
        }

        void ProbeCase(int count)
        {
            // The listener must really see failed bindings; otherwise "0 errors"
            // above would prove nothing. A missing property on strings is a
            // guaranteed data-binding error.
            var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false };
            grid.Columns.Add(new DataGridTextColumn { Header = "probe", Binding = new Binding("NoSuchProperty") });
            var host = new Window { Content = grid, Width = 400, Height = 300, ShowInTaskbar = false, ShowActivated = false };
            host.Show();
            try
            {
                Listener.Text.Clear();
                grid.ItemsSource = Enumerable.Range(1, count).Select(i => "Позиция " + i).ToArray();
                var watch = Stopwatch.StartNew();
                Flush(host);
                watch.Stop();
                var seen = System.Text.RegularExpressions.Regex.Matches(Listener.Text.ToString(), "BindingExpression path error").Count;
                var pass = seen > 0;
                if (!pass) failures++;
                output.WriteLine(FormattableString.Invariant(
                    $"binding_listener_probe,{count},0,{watch.Elapsed.TotalMilliseconds:F4},0,0,0,0,0,0,0,{seen},{(pass ? "PASS" : "FAIL")}"));
                output.Flush();
            }
            finally { host.Close(); }
        }
    }

    // Returns the number of failed assertions.
    private static int Profile(string name, UIElement root, DataGrid grid, int count, StreamWriter output, double assignMs)
    {
        int passes = 0;
        void OnLayoutUpdated(object? sender, EventArgs e) => passes++;
        var stopwatch = Stopwatch.StartNew();
        root.LayoutUpdated += OnLayoutUpdated;
        try
        {
            Flush(root);
            root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            root.UpdateLayout();
        }
        finally
        {
            root.LayoutUpdated -= OnLayoutUpdated;
            stopwatch.Stop();
        }

        int nodes = 0, maxDepth = 0, textBlocks = 0, unfrozen = 0;
        Walk(grid, 1);
        var rows = Descendants(grid).OfType<DataGridRow>().Count();
        var cells = Descendants(grid).OfType<DataGridCell>().Count();
        int errorCount = System.Text.RegularExpressions.Regex.Matches(Listener.Text.ToString(), "BindingExpression").Count;
        var pass = errorCount == 0 && rows > 0 && rows < Math.Min(count, 200);
        output.WriteLine(FormattableString.Invariant(
            $"{name},{count},{assignMs:F4},{stopwatch.Elapsed.TotalMilliseconds:F4},{passes},{nodes},{maxDepth},{textBlocks},{rows},{cells},{unfrozen},{errorCount},{(pass ? "PASS" : "FAIL")}"));
        output.Flush();
        return pass ? 0 : 1;

        void Walk(DependencyObject node, int depth)
        {
            nodes++;
            maxDepth = Math.Max(maxDepth, depth);
            if (node is TextBlock) textBlocks++;
            if (node is Freezable freezable && !freezable.IsFrozen) unfrozen++;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i), depth + 1);
        }
    }

    private static void Flush(UIElement root)
    {
        // Application.Startup runs on the first dispatcher pump and resets the trace level.
        RaiseBindingTrace();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        root.UpdateLayout();
        RaiseBindingTrace();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        root.UpdateLayout();
    }

    // WPF reports failed bindings as Warning/Error events on this source.
    private static void RaiseBindingTrace() =>
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

    private sealed class BindingErrorListener : TraceListener
    {
        public readonly StringBuilder Text = new StringBuilder();
        public override void Write(string? message) => Text.Append(message);
        public override void WriteLine(string? message) => Text.AppendLine(message);
        public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? message) =>
            Text.AppendLine(type + ": " + message);
        public override void TraceData(TraceEventCache? cache, string source, TraceEventType type, int id, object? data) =>
            Text.AppendLine(type + ": " + data);
    }

    private static void SuppressInitialRead(UserControl pane)
    {
        // Fail closed on implementation changes; never supply a real connection.
        var field = pane.GetType().GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Initial SQL read guard was renamed.");
        field.SetValue(pane, false);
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
