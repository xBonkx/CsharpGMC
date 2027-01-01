using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryOpeningStabilityChecks
{
    internal static void Run()
    {
        A1358FocusWitness.VerifyAdmission();
        using var host = new GmcSmeta.App.Checks.ViewportColumnFitChecks.Host();
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, MinRowHeight = 24,
            EnableRowVirtualization = true, SelectionUnit = DataGridSelectionUnit.Cell };
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);
        var wrap = new Style(typeof(TextBlock));
        wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        var name = new DataGridTextColumn { Header = "Имя", SortMemberPath = "name", Binding = new Binding("Name"), ElementStyle = wrap };
        var money = new DataGridTextColumn { Header = "Розница", SortMemberPath = "t_cost", Binding = new Binding("TotalCostText") };
        grid.Columns.Add(name); grid.Columns.Add(money);
        SummaryColumnFit? fit = null;
        int applies = 0;
        fit = new SummaryColumnFit(grid, column =>
        {
            if (column == name && ++applies > 120) fit!.Suspended = true; // bound a broken implementation in this check
            return SummaryColumnFit.DefaultPreferred(column.SortMemberPath);
        });
        var version = typeof(SummaryColumnFit).GetField("_measurementVersion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        long Epoch() => (long)version.GetValue(fit)!;
        var rows = Enumerable.Range(1, 3300).Select(i => new Row
            { Name = $"Раздел / строка {i} " + new string('я', 45), TotalCostText = "1" }).ToList();
        var old = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(grid.Dispatcher));
        try
        {
            host.Layout(grid);
            var completion = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var undo = new Stack<Action>();
            bool retain = false;
            Task<IReadOnlyList<Row>> Complete()
            {
                var prefix=(ObservableCollection<Row>)grid.ItemsSource;
                if (!double.IsNaN(grid.RowHeight) || !OpeningGridRows.TryTrimToViewport(grid,prefix,()=>true))
                    throw new Exception("Wrapped Summary did not measure its real viewport.");
                int shown=GridViewportOffsets.VisibleItems(grid).Count();
                if(shown<=0 || prefix.Count<shown || prefix.Count>shown+4 || prefix.Count>=48)
                    throw new Exception($"Wrapped Summary prefix was not trimmed to visible rows + 4: {prefix.Count}/{shown}.");
                return completion.Task;
            }
            var cascade = OpeningGridRows.Bind(grid, rows.Take(48).ToArray(), () => true, undo, Complete, () => retain);
            host.Layout(grid);
            var source = (ObservableCollection<Row>)grid.ItemsSource;
            var cell = new DataGridCellInfo(source[1], money);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            var before = Epoch(); var initialApplies = applies;
            completion.SetResult(rows);
            Program.PumpUntil(() => cascade.IsCompleted, "Summary cascade without SQL");
            retain = cascade.GetAwaiter().GetResult();
            while (undo.TryPop(out var release)) release();
            host.Layout(grid);
            var invalidations = Epoch() - before;
            if (!retain || invalidations > 8 || applies - initialApplies > 8 || source.Count != rows.Count ||
                !ReferenceEquals(source, grid.ItemsSource) || !grid.SelectedCells.Contains(cell))
                throw new Exception($"Stationary cascade churned: rows={source.Count}, invalidations={invalidations}, fits={applies-initialApplies}.");

            // Make the last visible value much wider. Growing an earlier row then
            // reproduces lower-edge loss under wrapping without scrolling or touching
            // the source. It must not narrow the money column and bring its own input back.
            var visible = GridViewportOffsets.VisibleItems(grid).Cast<Row>().ToArray();
            if (visible.Length < 4) throw new Exception("Test viewport missing.");
            var edge = visible.MaxBy(item => rows.IndexOf(item))!;
            edge.TotalCostText = "-123 456 789 012 345 678 901,99";
            fit.InvalidateMeasurements();
            host.Layout(grid);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(grid);
            double Minimum() => fit.GetMinimums(dpi.DpiScaleX, dpi.PixelsPerDip)[money];
            var wide = Minimum();
            var first = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rows[0]);
            first.Height = first.ActualHeight + 125;
            host.Layout(grid);
            if (GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, edge)) ||
                Minimum() < wide || !ReferenceEquals(GridViewportOffsets.VisibleItems(grid).First(), rows[0]))
                throw new Exception("A lower-edge value oscillated out of a stationary wrapped viewport.");
            first.ClearValue(FrameworkElement.HeightProperty);
            host.Layout(grid);
            var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
            scroll.ScrollToEnd();
            host.Layout(grid);
            if (Minimum() != wide) throw new Exception("Scrolling resized a column already fitted for this source.");
            grid.ItemsSource = rows.Take(3).ToArray();
            host.Layout(grid);
            if (Minimum() >= wide || fit.Suspended)
                throw new Exception("The previous Summary geometry leaked into a different source.");
            Console.WriteLine($"Summary opening: {source.Count} rows, {invalidations} tail invalidations, bounded fitting and stable selection (no SQL).");

            // The cold accepted projection already owns its complete row list,
            // so it uses Bind without a completion callback. It must still
            // trim the same actual adaptive viewport before background append.
            var cold=new DataGrid {AutoGenerateColumns=false,CanUserAddRows=false,EnableRowVirtualization=true};
            VirtualizingPanel.SetScrollUnit(cold,ScrollUnit.Pixel);
            cold.Columns.Add(new DataGridTextColumn{Header="Имя",Width=140,Binding=new Binding("Name"),ElementStyle=wrap});
            AdaptiveGridRowHeight.SetEnabled(cold,true);
            AdaptiveGridRowHeight.SetAutoForWrappedValues(cold,true);
            host.Layout(cold);
            var coldUndo=new Stack<Action>();bool coldRetain=false;
            var accepted=OpeningGridRows.Bind(cold,rows,()=>true,coldUndo,retained:()=>coldRetain);
            var coldSource=(ObservableCollection<Row>)cold.ItemsSource;
            int coldShown=GridViewportOffsets.VisibleItems(cold).Count();
            if(!double.IsNaN(cold.RowHeight) || coldShown<=0 || coldSource.Count<coldShown || coldSource.Count>coldShown+4 ||
                !ReferenceEquals(coldSource[0],rows[0])) throw new Exception("Already prepared adaptive first viewport lost its measured rows.");
            Program.PumpUntil(()=>accepted.IsCompleted,"Prepared adaptive viewport without SQL");
            coldRetain=accepted.GetAwaiter().GetResult();
            while(coldUndo.TryPop(out var releaseCold)) releaseCold();
            if(!coldRetain || coldSource.Count!=rows.Count || !ReferenceEquals(cold.ItemsSource,coldSource))
                throw new Exception("Already prepared adaptive tail replaced its original source.");
            CheckReplacedLease(rows, staged: true, changedSource: true, duringAdd: false, lightweightVisit: false);
            CheckReplacedLease(rows, staged: true, changedSource: false, duringAdd: false, lightweightVisit: true);
            CheckReplacedLease(rows, staged: true, changedSource: true, duringAdd: true, lightweightVisit: true);
            CheckReplacedLease(rows, staged: false, changedSource: true, duringAdd: true, lightweightVisit: false);
            CheckCompetingMount(rows);
            CheckColdAcceptedTargets(rows);
            CheckKeyedViewport(host);
            CheckMountedSummaryOpening();
            if (Environment.GetEnvironmentVariable("GMC_A1252_VIEWPORT_MATRIX") == "1")
                CheckMountedAdaptiveHeight();
        }
        finally { SynchronizationContext.SetSynchronizationContext(old); }
    }

    // A1252: actual prepared adaptive Summary (the production panel, not a
    // surrogate grid). Bind itself measures/trims the automatic first page
    // before its background continuation. Finite height is a helper regression,
    // not a user-toggle mode: Summary's AutoForWrappedValues deliberately stays on.
    private static void CheckMountedAdaptiveHeight()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("A1252 requires isolated Summary and no SQL target.");
        var oldProfile = EstimateUiSettings.CheckProfileDirectory;
        var oldTableProfile = TableColumnMenu.TestProfileDirectory;
        var profile = Path.Combine(Path.GetTempPath(), "gmc-summary-height-" + Guid.NewGuid().ToString("N"));
        bool oldWrap = NameWrapPreference.Current.IsEnabled;
        EstimateUiSettings.CheckProfileDirectory = profile;
        TableColumnMenu.TestProfileDirectory = profile;
        try
        {
            NameWrapPreference.Current.SetEnabled(true);
            foreach (bool fixedHeight in new[] { false, true })
            {
                var panel = new EstimateSummaryPanel();
                var grid = panel.SummaryGrid;
                var window = new Window { Width = 1250, Height = 720, Content = panel, ShowInTaskbar = false };
                var undo = new Stack<Action>();
                bool retained = false;
                bool current = true;
                void Need(bool condition, string problem)
                {
                    if (!condition) throw new InvalidOperationException("A1252 Summary " + problem);
                }
                try
                {
                    window.Show();
                    if (fixedHeight) grid.SetCurrentValue(DataGrid.RowHeightProperty, Math.Max(30d, grid.MinRowHeight));
                    window.UpdateLayout();
                    grid.UpdateLayout();
                    Need(grid.IsVisible && AdaptiveGridRowHeight.GetEnabled(grid) &&
                        AdaptiveGridRowHeight.GetAutoForWrappedValues(grid), "real adaptive panel unavailable");
                    var budget = OpeningGridRows.MeasuredViewportBudget(grid);
                    var bound = OpeningGridRows.RowHeightBound(grid);
                    var rows = Enumerable.Range(1, 3300).Select(i => new Row
                    {
                        PositionId = i, Name = $"Position {i}\nA long wrapped position name for the actual opening row",
                        Unit = "m", QtyText = "1", QtyRaw = "1", TotalCostText = "1", TotalSellText = "1"
                    }).ToArray();
                    Need(budget > 4 && budget < rows.Length, "no measured viewport budget");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var task = OpeningGridRows.Bind(grid, rows, () => current, undo, retained: () => retained);
                    // Layout creates the actual containers first; dispatch only
                    // Loaded (above Background) to observe their real Loaded event.
                    // The initial prefix and suspended continuation must not change.
                    grid.UpdateLayout();
                    var offeredSource = grid.ItemsSource as ObservableCollection<Row>;
                    var offeredCount = offeredSource?.Count;
                    grid.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    grid.UpdateLayout();
                    var source = grid.ItemsSource as ObservableCollection<Row>;
                    var visible = GridViewportOffsets.VisibleItems(grid).Cast<Row>().ToArray();
                    var physical = source is { Count: > 0 }
                        ? grid.ItemContainerGenerator.ContainerFromItem(source[0]) as DataGridRow : null;
                    Need(!task.IsCompleted && source is not null && physical is { IsLoaded: true } &&
                        ReferenceEquals(source, offeredSource) && source.Count == offeredCount &&
                        visible.Length > 1 && visible.Any(row => ReferenceEquals(row, source[0])) &&
                        source.SequenceEqual(rows.Take(source.Count), ReferenceEqualityComparer.Instance) &&
                        (fixedHeight ? double.IsFinite(grid.RowHeight) && grid.RowHeight > 0 &&
                            Math.Abs(physical!.ActualHeight - bound) <= 1 && source.Count == budget :
                            double.IsNaN(grid.RowHeight) && physical!.ActualHeight > bound + 1 &&
                            source.Count == visible.Length + 4 && source.Count < budget),
                        $"actual height/prefix fixed={fixedHeight} row={physical?.ActualHeight:F1} bound={bound:F1} offered={budget} shown={visible.Length} prefix={source?.Count}; dp={grid.RowHeight} loaded={physical?.IsLoaded} pending={!task.IsCompleted} same={ReferenceEquals(source, offeredSource)} before_loaded={offeredCount} visible_first={source is { Count: > 0 } && visible.Any(row => ReferenceEquals(row, source[0]))} refs={source is not null && source.SequenceEqual(rows.Take(source.Count), ReferenceEqualityComparer.Instance)}");
                    var prefix = source!.Count;
                    var firstRowHeight = physical!.ActualHeight;
                    var firstMs = clock.ElapsedMilliseconds;
                    var selected = visible[1];
                    var column = grid.Columns.Single(c => c.SortMemberPath == "name");
                    grid.CurrentCell = new DataGridCellInfo(selected, column);
                    if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
                    Need(!task.IsCompleted && ReferenceEquals(grid.ItemsSource, source) && !grid.BeginEdit(),
                        "unfinished actual prefix allowed an editor or already completed");
                    Program.PumpUntil(() => task.IsCompleted, "A1252 actual Summary height tail");
                    retained = task.GetAwaiter().GetResult();
                    while (undo.TryPop(out var release)) release();
                    window.UpdateLayout();
                    Need(retained && ReferenceEquals(grid.ItemsSource, source) && source.Count == rows.Length &&
                        source.SequenceEqual(rows, ReferenceEqualityComparer.Instance) &&
                        ReferenceEquals(grid.CurrentCell.Item, selected) && ReferenceEquals(grid.CurrentCell.Column, column) &&
                        grid.SelectedCells.Any(c => ReferenceEquals(c.Item, selected) && ReferenceEquals(c.Column, column)),
                        "background tail changed source/order/selection");
                    Console.WriteLine($"A1252_SUMMARY_FIRST height={(fixedHeight ? "fixed-helper" : "auto-policy")} row={firstRowHeight:F1} bound={bound:F1} offered={budget} shown={visible.Length} prefix={prefix} elapsed_ms={firstMs} full={source.Count} exact_tail=true");
                }
                finally
                {
                    current = false;
                    while (undo.TryPop(out var release)) release();
                    window.Close();
                }
            }
        }
        finally
        {
            NameWrapPreference.Current.SetEnabled(oldWrap);
            EstimateUiSettings.CheckProfileDirectory = oldProfile;
            TableColumnMenu.TestProfileDirectory = oldTableProfile;
            if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
        }
    }

    // A1012: run the same staged opening on the actual Summary panel, including
    // its production TableColumnMenu/SummaryColumnFit attachment. These are local
    // presentation rows, not a SQL acceptance or a synthetic replacement grid.
    private static void CheckMountedSummaryOpening()
    {
        const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
        var oldProfile = TableColumnMenu.TestProfileDirectory;
        var profile = Path.Combine(Path.GetTempPath(), "gmc-summary-opening-" + Guid.NewGuid().ToString("N"));
        TableColumnMenu.TestProfileDirectory = profile;
        var window = new Window { Width = 1800, Height = 720, ShowActivated = true, ShowInTaskbar = false,
            Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
        var undo = new Stack<Action>();
        var complete = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool retained = false;
        try
        {
            var panel = new EstimateSummaryPanel();
            var grid = panel.SummaryGrid;
            window.Content = panel;
            window.Show();
            void Layout()
            {
                window.UpdateLayout();
                grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }
            void Need(bool condition, string problem)
            {
                if (!condition) throw new InvalidOperationException("A1012 actual Summary: " + problem);
            }
            static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is T match) yield return match;
                    foreach (var nested in Descendants<T>(child)) yield return nested;
                }
            }
            Layout();
            var layouts = typeof(TableColumnMenu).GetField("Layouts", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            object?[] lookup = [grid, null];
            Need((bool)layouts.GetType().GetMethod("TryGetValue")!.Invoke(layouts, lookup)! && lookup[1] is not null,
                "the actual grid has no column profile");
            var fit = lookup[1]!.GetType().GetField("_summaryFit", priv)!.GetValue(lookup[1]) as SummaryColumnFit;
            Need(fit is not null, "the production Summary fit was not attached");
            object? FitField(string field) => typeof(SummaryColumnFit).GetField(field, priv)!.GetValue(fit);
            long Version() => (long)FitField("_measurementVersion")!;
            object? Minima() => FitField("_minimums");
            void Settled()
            {
                Layout();
                Program.PumpUntil(() => !(bool)FitField("_queued")! && !(bool)FitField("_running")! && Minima() is not null,
                    "actual Summary column fit settled");
                Layout();
            }
            var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToArray();
            Need(columns.Length > 10, "actual Summary columns missing");
            var qty = columns.Single(c => c.SortMemberPath == "qty");
            var money = columns.Single(c => c.SortMemberPath == "t_cost");
            var name = columns.Single(c => c.SortMemberPath == "name");
            double[] Widths() => columns.Select(c => c.ActualWidth).ToArray();
            bool SameWidths(double[] a, double[] b) => a.Zip(b).All(p => Math.Abs(p.First - p.Second) <= 1);
            double Viewport() => GridViewportOffsets.FindScrollViewer(grid)?.ViewportWidth ?? 0;
            var rows = Enumerable.Range(1, 3300).Select(i => new Row { PositionId = i, Name = $"Position {i} " + new string('W', 48),
                Unit = "m", QtyText = "1", QtyRaw = "1", TotalCostText = "1", TotalSellText = "1" }).ToArray();
            var task = OpeningGridRows.Bind(grid, rows.Take(48).ToArray(), () => true, undo, () => complete.Task, () => retained);
            Layout();
            var source = (ObservableCollection<Row>)grid.ItemsSource;
            Need(OpeningGridRows.TryTrimToViewport(grid, source, () => ReferenceEquals(grid.ItemsSource, source)), "viewport trim refused");
            Settled();
            var visible = GridViewportOffsets.VisibleItems(grid).Cast<Row>().ToArray();
            int prefix = source.Count;
            Need(!task.IsCompleted && visible.Length >= 4 && prefix >= visible.Length && prefix <= visible.Length + 4 && prefix < rows.Length,
                $"first actual viewport {visible.Length}/{prefix}");
            var selected = visible[1];
            var cell = new DataGridCellInfo(selected, name);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            Layout();
            bool SelectionExact() => ReferenceEquals(grid.CurrentCell.Item, selected) && ReferenceEquals(grid.CurrentCell.Column, name) &&
                grid.SelectedCells.Any(c => ReferenceEquals(c.Item, selected) && ReferenceEquals(c.Column, name));
            Need(SelectionExact(), "initial real current/selected cell missing");
            var target = Descendants<DataGridCell>(grid).Single(c => ReferenceEquals(c.Column, name) && ReferenceEquals(c.DataContext, selected));
            window.Activate();
            target.Focus();
            Settled();
            Need(SelectionExact(), "initial focus attempt displaced the actual selected cell");
            // The private QA desktop is not necessarily the input desktop.
            // A1012 concerns column geometry, not A1358 keyboard focus. Verify
            // exact keyboard retention when actually exercised; never infer it
            // from selection or from a failed focus attempt on this desktop.
            var focused = target.IsKeyboardFocusWithin && grid.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
            string focusResult = focused is null ? "NOT_EXERCISED" : "OBSERVED";
            var pixel=A1359ViewportWitness.Arm(grid,selected,name,"Summary","checked-opening",true);
            if (pixel is not null) Settled();
            var firstWidths = Widths();
            var firstVersion = Version();
            var measured = Minima();
            var viewport = Viewport();
            Need(viewport > 0 && columns.All(c => c.ActualWidth >= c.MinWidth - 1), "first frame has invalid widths");
            int adds = 0, frames = 0, drift = 0;
            void Changed(object? _, NotifyCollectionChangedEventArgs e)
            {
                if (e.Action == NotifyCollectionChangedAction.Add) adds += e.NewItems!.Count;
            }
            void Frame(object? _, EventArgs e)
            {
                if (source.Count <= prefix || !ReferenceEquals(grid.ItemsSource, source) || Math.Abs(Viewport() - viewport) > .5) return;
                frames++;
                if (!SameWidths(firstWidths, Widths())) drift++;
            }
            source.CollectionChanged += Changed;
            grid.LayoutUpdated += Frame;
            CompositionTarget.Rendering += Frame;
            try
            {
                complete.SetResult(rows);
                Program.PumpUntil(() => task.IsCompleted, "actual Summary staged tail");
                retained = task.GetAwaiter().GetResult();
                while (undo.TryPop(out var release)) release();
                Settled();
            }
            finally
            {
                source.CollectionChanged -= Changed;
                grid.LayoutUpdated -= Frame;
                CompositionTarget.Rendering -= Frame;
            }
            Need(retained && source.Count == rows.Length && adds == rows.Length - prefix && source.Zip(rows).All(p => ReferenceEquals(p.First,p.Second)) &&
                ReferenceEquals(grid.ItemsSource, source), "tail changed the original row sequence or collection");
            Need(frames > 0 && drift == 0 && Version() - firstVersion <= 8 && ReferenceEquals(measured, Minima()) && SameWidths(firstWidths, Widths()),
                $"stationary tail changed its committed geometry: frames={frames}, drift={drift}, invalidations={Version()-firstVersion}");
            Need(SelectionExact(), "tail displaced the selected real cell");
            if (focused is not null)
                Need(target.IsKeyboardFocusWithin && ReferenceEquals(Keyboard.FocusedElement, focused), "tail displaced observed real keyboard focus");
            if (A1358FocusWitness.Enabled)
            {
                Need(focused is not null && target.IsKeyboardFocusWithin && grid.IsKeyboardFocusWithin,
                    "A1358 Summary keyboard focus NOT_EXERCISED");
                Console.WriteLine("A1358_FOCUS_PASS panel=Summary phase=opening-tail current=true selection=true focus=OBSERVED same_source=true");
            }
            pixel?.Verify(selected,"opening-tail",sameSource:true);
            Console.WriteLine($"A1012 ACTUAL_CASCADE rows={source.Count} first_visible={visible.Length} first_mounted={prefix} adds={adds} same_viewport_frames={frames} drift={drift} invalidations={Version()-firstVersion} selection_exact=true keyboard_focus={focusResult}");

            // A confirmed change to the presentation is allowed to widen a
            // displayed value; merely moving it out of the first frame must
            // not re-enter a widen/narrow loop. Do not query or change the fit
            // cache itself: inspect its published WPF column minima and widths.
            var edge = GridViewportOffsets.VisibleItems(grid).Cast<Row>().Last();
            var narrow = money.MinWidth;
            edge.TotalCostText = "-123 456 789 012 345 678 901,99";
            TableColumnMenu.QueueSummaryWidthRows(grid, [edge]);
            Program.PumpUntil(() => money.MinWidth > narrow + 10, "actual Summary accepted presentation width update");
            Settled();
            var wide = money.MinWidth;
            Need(wide > narrow + 10, "visible value did not trigger a new readable minimum");
            var top = GridViewportOffsets.VisibleItems(grid).Cast<Row>().First();
            var topRow = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(top);
            topRow.Height = topRow.ActualHeight + 200;
            Settled();
            Need(!GridViewportOffsets.VisibleItems(grid).Contains(edge) && money.MinWidth >= wide - .01,
                "lower-edge loss narrowed the displayed money column again");
            topRow.ClearValue(FrameworkElement.HeightProperty);
            Settled();
            var stable = Widths();
            var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
            scroll.ScrollToEnd();
            Settled();
            Need(GridViewportOffsets.VisibleItems(grid).Contains(rows[^1]) && SameWidths(stable, Widths()),
                "actual row scrolling changed the retained column frame");
            scroll.ScrollToTop();
            Settled();

            // Actual named header gripper and its normal persisted-profile
            // path, using a fresh temporary profile, not the user's settings.
            grid.ScrollIntoView(rows[0], qty);
            Settled();
            var header = Descendants<DataGridColumnHeader>(grid).Single(h => ReferenceEquals(h.Column, qty));
            header.ApplyTemplate();
            var thumb = Descendants<Thumb>(header).Single(t => t.Name == "PART_RightHeaderGripper");
            var beforeDrag = qty.ActualWidth;
            thumb.RaiseEvent(new DragStartedEventArgs(0,0) { RoutedEvent = Thumb.DragStartedEvent });
            thumb.RaiseEvent(new DragDeltaEventArgs(45,0) { RoutedEvent = Thumb.DragDeltaEvent });
            window.UpdateLayout();
            thumb.RaiseEvent(new DragCompletedEventArgs(45,0,false) { RoutedEvent = Thumb.DragCompletedEvent });
            Settled();
            var profilePath = Path.Combine(profile,"estimate-summary.json");
            Need(qty.ActualWidth > beforeDrag + 2 && File.Exists(profilePath),
                "actual Summary gripper did not change/persist the named width");
            using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(profilePath)))
            {
                string Identity(DataGridColumn c) => TableColumnMenu.GetStableId(c) is { Length: >0 } id ? id : c.SortMemberPath;
                var identity = Identity(qty);
                var id = identity + "#" + grid.Columns.TakeWhile(c=>!ReferenceEquals(c,qty)).Count(c=>Identity(c)==identity);
                var saved = json.RootElement.GetProperty("Widths").EnumerateObject().ToArray();
                Need(saved.Length == 1 && saved[0].Name == id && saved[0].Value.GetDouble() > beforeDrag + 2 &&
                    json.RootElement.GetProperty("SummaryWidthPriority").GetString() == id,
                    "manual gripper saved an unrelated width or lost its named priority");
            }
            var dragged = qty.ActualWidth;
            window.Width += 160;
            Settled();
            Need(Viewport() > viewport && columns.All(c => c.ActualWidth >= c.MinWidth - 1), "window resize did not fit the real viewport");
            var oldMetric = Version();
            var oldMinima = Minima();
            grid.FontSize += 3;
            Settled();
            Need((double)FitField("_measuredFontSize")! == grid.FontSize && !ReferenceEquals(oldMinima,Minima()),
                "changed actual grid font did not refresh its measurements");
            // New source intentionally discards the old money minimum, while
            // keeping the actual named manual preference. No SQL or SKU data.
            var replacement = new[] { new Row { PositionId = 4001, Name = "New source", QtyRaw = "1", QtyText = "1", TotalCostText = "1" } };
            grid.ItemsSource = replacement;
            Settled();
            Need(ReferenceEquals(grid.ItemsSource,replacement) && money.MinWidth < wide && Version() > oldMetric &&
                columns.All(c => c.ActualWidth >= c.MinWidth - 1) && fit!.Suspended == false,
                "new source retained a stale readable minimum or fit remained suspended");
            Console.WriteLine($"A1012 ACTUAL_SUMMARY PASS lower_edge_min={wide:F1} new_source_min={money.MinWidth:F1} gripper={beforeDrag:F1}->{dragged:F1} resize=true font=true scroll=true manual_profile=true no_sql=true");
            A1358FocusWitness.CheckCommonGuards();
        }
        finally
        {
            complete.TrySetCanceled();
            while (undo.TryPop(out var release)) release();
            window.Close();
            TableColumnMenu.TestProfileDirectory = oldProfile;
        }
    }

    private static void CheckKeyedViewport(GmcSmeta.App.Checks.ViewportColumnFitChecks.Host host)
    {
        var grid = new ProbeGrid { SelectionUnit = DataGridSelectionUnit.Cell, RowHeight = 28, EnableRowVirtualization = true };
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);
        var originals = Enumerable.Range(1, 120).Select(i => new Row { Name = i.ToString() }).ToArray();
        grid.ItemsSource = originals;
        host.Layout(grid);
        var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
        scroll.ScrollToVerticalOffset(1800); host.Layout(grid);
        var selected = GridViewportOffsets.VisibleItems(grid).Cast<Row>().Skip(1).First();
        var column = grid.Columns[0];
        grid.CurrentCell = new DataGridCellInfo(selected, column);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        host.Layout(grid);
        string? Key(object item) => item is Row row ? row.Name : null;
        var view = GridViewportOffsets.KeyedView.Capture(grid, Key);
        var next = originals.Select(r => new Row { Name = r.Name }).ToArray();
        grid.ItemsSource = next;
        host.Layout(grid);
        var unrelated = new DataGridCellInfo(next[0], column);
        if (!grid.SelectedCells.Contains(unrelated)) grid.SelectedCells.Add(unrelated);
        if (!view.Restore(grid, Key, () => ReferenceEquals(grid.ItemsSource, next)))
            throw new Exception("A same-owner refresh lost its view state.");
        host.Layout(grid);
        grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        host.Layout(grid);
        if (grid.CurrentCell.Item is not Row current || ReferenceEquals(current, selected) || current.Name != selected.Name ||
            grid.SelectedCells.Count != 1 || !grid.SelectedCells.Contains(grid.CurrentCell) ||
            !GridViewportOffsets.VisibleItems(grid).Contains(current))
            throw new Exception("Resolved viewport failed to preserve the same logical row / cell / scroll after refresh.");
        // An ambiguous old identity is not promoted into a unique new target.
        grid.ItemsSource = new[] { new Row { Name = "same" }, new Row { Name = "same" } };
        host.Layout(grid);
        grid.CurrentCell = new DataGridCellInfo(grid.Items[0], column);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        var ambiguous = GridViewportOffsets.KeyedView.Capture(grid, Key);
        if (ambiguous.CurrentKey is not null || ambiguous.Cells.Length != 0)
            throw new Exception("An ambiguous old row acquired a reusable viewport key.");
    }

    private sealed class ProbeGrid : DataGrid
    {
        internal ProbeGrid()
        {
            AutoGenerateColumns = false;
            CanUserAddRows = false;
            Columns.Add(new DataGridTextColumn { Header = "Имя", Binding = new Binding("Name") });
        }

        // Test the actual BeginningEdit event without letting synthetic rows
        // touch an application's native editor or SQL.
        internal bool Blocks(object item)
        {
            var args = new DataGridBeginningEditEventArgs(Columns[0], new DataGridRow { Item = item }, null);
            OnBeginningEdit(args);
            return args.Cancel;
        }
    }

    private static void CheckReplacedLease(IReadOnlyList<Row> rows, bool staged, bool changedSource,
        bool duringAdd, bool lightweightVisit)
    {
        var grid = new ProbeGrid();
        var completion = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var undo = new Stack<Action>();
        var fresh = new ObservableCollection<Row> { new() { Name = "Новый документ/версия" } };
        int generation = 1;
        bool Current() => generation == 1;
        var bind = OpeningGridRows.Bind(grid, staged ? rows.Take(24).ToArray() : rows,
            Current, undo, staged ? () => completion.Task : null,
            stillOwned: lightweightVisit ? Current : null);
        var old = (ObservableCollection<Row>)grid.ItemsSource;
        var before = old.Count;
        if (!grid.Blocks(old[0])) throw new Exception("An incomplete grid admitted an edit.");
        void Replace()
        {
            generation++;
            if (changedSource)
            {
                grid.ItemsSource = fresh;
                // The old asynchronous formatter has not completed/cleaned
                // up. Its event must not cancel the new owner's real editor.
                if (grid.Blocks(fresh[0])) throw new Exception("Obsolete opening blocked the newer grid's editor.");
            }
            else if (!grid.Blocks(old[0]))
                throw new Exception("An obsolete but still mounted incomplete source admitted an edit.");
        }
        if (duringAdd) old.CollectionChanged += (_, _) => { if (old.Count == before + 1) Replace(); };
        else Replace();
        completion.TrySetResult(rows);
        Program.PumpUntil(() => bind.IsCompleted, "obsolete opening source/generation");
        if (bind.GetAwaiter().GetResult() || old.Count != before + (duringAdd ? 1 : 0))
            throw new Exception("An obsolete tail appended into its abandoned visit.");
        while (undo.TryPop(out var release)) release();
        if (changedSource ? !ReferenceEquals(grid.ItemsSource, fresh) || grid.Blocks(fresh[0]) || fresh.Count != 1 :
            grid.ItemsSource is not null)
            throw new Exception("Obsolete cleanup changed the replacement view or left an incomplete one mounted.");
    }

    private static void CheckColdAcceptedTargets(IReadOnlyList<Row> rows)
    {
        // Origin remains owned in every case. Only the destination changes,
        // either before its worker finishes, synchronously during a tail Add,
        // or after the collection has been replaced by a newer read.
        foreach(var mode in new[]{"materials","summary","totals"})
        foreach(var change in new[]{"load","visit","checkpoint","source","filter"})
        {
            var grid=new ProbeGrid();
            var undo=new Stack<Action>();
            var fresh=new ObservableCollection<Row>{new(){Name="Новая версия"}};
            int load=1,visit=1,checkpoint=1,filter=1;
            var target=new EstimateView.AcceptedColdTarget(mode,grid,()=>load==1 && visit==1 && checkpoint==1,()=>filter==1);
            if(!target.Empty) throw new Exception("A truly cold destination could not receive its accepted projection.");
            var bind=OpeningGridRows.Bind(grid,rows,()=>target.Current,undo,mounted:target.Mount);
            var old=(ObservableCollection<Row>)grid.ItemsSource;
            var count=old.Count;
            if(!target.Painted || !grid.Blocks(old[0])) throw new Exception("An accepted cold prefix lost its source or admitted a write.");
            old.CollectionChanged+=(_,_)=>
            {
                if(old.Count!=count+1) return;
                switch(change)
                {
                    case "load": load++; break;
                    case "visit": visit++; break;
                    case "checkpoint": checkpoint++; break;
                    case "filter": filter++; break;
                    case "source": grid.ItemsSource=fresh; break;
                }
                if(change!="filter") grid.ItemsSource=fresh;
                if(change!="filter" && grid.Blocks(fresh[0])) throw new Exception("An obsolete accepted prefix blocked the replacement editor.");
            };
            Program.PumpUntil(()=>bind.IsCompleted,"accepted cold target revoked during append");
            if(bind.GetAwaiter().GetResult() || target.Current || old.Count!=count+1)
                throw new Exception($"{mode}: obsolete {change} appended after reentrant target change.");
            if (target.CanReproject != (change=="filter"))
                throw new Exception("Only a changed display option may reproject the same accepted native basis.");
            filter=1; // a restored filter must not revive the abandoned lease
            if(target.Current) throw new Exception("A retired cold view revived after restoring its old options.");
            while(undo.TryPop(out var release)) release();
            if(change=="filter" ? grid.ItemsSource is not null || !target.CanRestoreTiles :
                !ReferenceEquals(grid.ItemsSource,fresh) || grid.Blocks(fresh[0]) || target.CanRestoreTiles)
                throw new Exception($"{mode}: stale accepted cleanup replaced the newer grid or restored its tiles.");
        }
    }

    private static void CheckCompetingMount(IReadOnlyList<Row> rows)
    {
        var grid = new ProbeGrid();
        var undo = new Stack<Action>();
        var fresh = new ObservableCollection<Row> { new() { Name = "Новый источник" } };
        var offered = OpeningGridRows.Bind(grid, rows, () => true, undo, mounted: _ => grid.ItemsSource = fresh);
        if (!offered.IsCompleted || offered.GetAwaiter().GetResult() || !ReferenceEquals(grid.ItemsSource, fresh) || grid.Blocks(fresh[0]))
            throw new Exception("Reentrant mount changed the source before assignment, but the stale offer overwrote it.");
        while (undo.TryPop(out var release)) release();
        if (!ReferenceEquals(grid.ItemsSource, fresh)) throw new Exception("Old mount cleanup reset the newer collection.");
    }
}
