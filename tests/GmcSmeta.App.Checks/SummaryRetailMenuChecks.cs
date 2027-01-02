using System.Collections;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App.Checks;

internal static class SummaryRetailMenuChecks
{
    internal sealed class Observed<T>(T[] items) : IReadOnlyList<T>
    {
        internal Action? Enumerating;
        public int Count => items.Length;
        public T this[int i] => items[i];
        public IEnumerator<T> GetEnumerator()
        {
            Enumerating?.Invoke();
            return ((IEnumerable<T>)items).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static void Run(CostSummaryData data, EstimateView.SummaryProjection expected)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        bool a1258 = Environment.GetEnvironmentVariable("GMC_A1258_MOUNTED") == "1";
        bool a1262 = Environment.GetEnvironmentVariable("GMC_A1262_MOUNTED") == "1";
        bool a1268 = Environment.GetEnvironmentVariable("GMC_A1268_MOUNTED") == "1";
        bool a1432 = Environment.GetEnvironmentVariable("GMC_A1432_MOUNTED") == "1";
        if ((a1258 || a1262 || a1268 || a1432) && (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION"))))
            throw new InvalidOperationException("Staged Summary acceptance requires isolated test desktop and no configured SQL connection.");
        var previous = EstimateUiSettings.CheckProfileDirectory;
        var profile = Path.Combine(Path.GetTempPath(), "summary-retail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory = profile;
        var window = new Window { Width = 1350, Height = 650, ShowInTaskbar = false };
        try
        {
            // The constructor refuses master before opening a SQL connection.
            const string connection = "Data Source=invalid.invalid;Initial Catalog=master;Integrated Security=true";
            using var conn = new SqlConnection(connection);
            var page = new EstimateView(conn, new DocRow(7, 1, "kp", "КП", "", "", "", "", false, 0, 0, 0, 0), connection);
            var panel = EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"), page);
            page.RetentionCostMode("summary");
            window.Content = page; window.Show();
            FieldInfo Field(string key) => typeof(EstimateView).GetField(key, flags)!;
            Program.PumpUntil(() => !(bool)Field("_refreshing").GetValue(page)!, "settled offline estimate");
            Field("_costSummaryData").SetValue(page, data);
            Field("_summaryRevision").SetValue(page, "offline");
            Field("_serverRevision").SetValue(page, "offline");
            ((HashSet<long>)Field("_collapsedSummarySystems").GetValue(page)!).Add(1);
            typeof(EstimateView).GetMethod("SummaryRebuild", flags)!.Invoke(page, [false, null]);
            var grid = panel.SummaryGrid;
            void Layout() { page.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
            Layout();
            var header = (Row)grid.Items[0];
            var cell = new DataGridCellInfo(header, grid.Columns[1]);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
            scroll.ScrollToTop(); Layout();
            var systems = (Observed<(long, string, bool)>)data.Systems;
            var ui = Environment.CurrentManagedThreadId;
            var workerPasses = 0;
            systems.Enumerating = () =>
            {
                if (Environment.CurrentManagedThreadId == ui) throw new Exception("Retail sort formatted systems on Dispatcher.");
                Interlocked.Increment(ref workerPasses);
            };
            var changes = new List<object?>();
            var descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
            void Changed(object? _, EventArgs __) => changes.Add(grid.ItemsSource);
            descriptor.AddValueChanged(grid, Changed);
            try
            {
                if (header.MemberIds.SequenceEqual(expected.Rows[0].MemberIds))
                    throw new Exception("Warm fixture has no changed retail ranks.");
                CostTabToolbarChecks.Choose(panel.SummarySortButton, "По рознице");
                if ((string?)Field("_summarySort").GetValue(page) != "sell")
                    throw new Exception("The real menu did not request the retail sort.");
                Program.PumpUntil(() => !((GridSearchRequestSlot)Field("_summarySearchProjection").GetValue(page)!).IsPending,
                    "confirmed retail order");
                Layout();
                if (workerPasses != 1 || changes.Count != 1 || changes[0] is null ||
                    !SummaryRowSequence.Same(grid.Items.Cast<Row>().ToList(), expected.Rows) ||
                    panel.SummaryTileSellValue.Text != Money.Format(expected.Amounts.DocumentSell) ||
                    grid.CurrentCell.Item is not Row current || !current.IsSystemHeader || current.SystemId != header.SystemId ||
                    !grid.SelectedCells.Any(selected => ReferenceEquals(selected.Item, current)) || scroll.VerticalOffset > 1)
                    throw new Exception("Changed retail order, group targets, money, selected header or viewport anchor.");
            }
            finally { systems.Enumerating = null; descriptor.RemoveValueChanged(grid, Changed); }
            var pickerData = a1268 ? RunA1268Picker(page, panel, window) : null;
            if (a1258 || a1262 || a1268 || a1432)
            {
                // The old warm-menu regression is done. It must not lend a
                // writable or current data owner to any cold opening below.
                Field("_costSummaryData").SetValue(page, null);
                Field("_summaryRevision").SetValue(page, null);
                Field("_summaryLoading").SetValue(page, true);
                if (a1258)
                    foreach (var scenario in SummaryWideProjectionChecks.A1258Cases())
                        RunStagedMounted(page, panel, window, scenario);
                if (a1262)
                    foreach (var scenario in SummaryWideProjectionChecks.A1262Cases())
                        RunStagedMounted(page, panel, window, scenario);
                if (pickerData is not null)
                    foreach (var scenario in SummaryWideProjectionChecks.A1268Cases(pickerData))
                        RunStagedMounted(page, panel, window, scenario);
                if (a1432)
                    foreach (var scenario in SummaryWideProjectionChecks.A1432Cases())
                        RunStagedMounted(page, panel, window, scenario);
            }
        }
        finally
        {
            window.Content = null; window.Close();
            EstimateUiSettings.CheckProfileDirectory = previous;
            Directory.Delete(profile, true);
        }
    }

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static FieldInfo PageField(string name) => typeof(EstimateView).GetField(name, Private)!;
    private static object? Property(object value, string name) => value.GetType().GetProperty(name,
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(value);
    private static object? InvokePage(EstimateView page, string name, params object?[] args) =>
        typeof(EstimateView).GetMethod(name, Private)!.Invoke(page, args);
    private static HashSet<long> PickerSelection(EstimateView page) => (HashSet<long>)PageField("_summarySelectedSystems").GetValue(page)!;
    private static void SetPickerSelection(EstimateView page, IEnumerable<long> selected)
    { var raw = PickerSelection(page); raw.Clear(); raw.UnionWith(selected); }
    private static object PrepareOpening(CostSummaryData data, object options, Action<Row[]>? offer, int budget) =>
        typeof(EstimateView).GetMethod("PrepareSummaryProjection", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [data, options, CancellationToken.None, null, offer, budget, true, null, false, null, null, null])!;

    // This is the actual product button/captured popup, not a local fake
    // list or a callback reimplementation. Test empty and populated native
    // Без системы independently before returning the original empty owner.
    private static CostSummaryData RunA1268Picker(EstimateView page, EstimateSummaryPanel panel, Window window)
    {
        var data = SummaryWideProjectionChecks.A1268Data();
        var populated = SummaryWideProjectionChecks.A1268Data(populatedWithoutSystem: true);
        var grid = panel.SummaryGrid;
        void Need(bool condition, string problem) { if (!condition) throw new Exception("A1268 picker: " + problem); }
        void Layout() { window.UpdateLayout(); grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
        void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        IEnumerable<T> Popup<T>() where T : FrameworkElement => PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s => s.RootVisual is not Window and not null).SelectMany(s => CostTabToolbarChecks.Walk<T>(s.RootVisual))
            .Where(e => e.IsVisible);
        Button Done() => Popup<Button>().Single(b => Equals(b.Content, "Готово"));
        Button All() => Popup<Button>().Single(b => Equals(b.Content, "Все системы"));
        CheckBox Choice(string title) => Popup<CheckBox>().Single(b => Equals(b.ToolTip, title));
        void Open(bool withoutSystem)
        {
            Need(panel.SummarySystemFilter.IsVisible && panel.SummarySystemFilter.IsEnabled, "actual picker button inaccessible");
            Click(panel.SummarySystemFilter);
            Program.PumpUntil(() => Popup<Button>().Any(b => Equals(b.Content, "Готово")), "A1268 actual picker popup");
            Need(Popup<CheckBox>().Any(b => Equals(b.ToolTip, "Пусто")) &&
                Popup<CheckBox>().Any(b => Equals(b.ToolTip, "Без системы")) == withoutSystem,
                "ordinary empty or synthetic system choice incorrect");
        }
        long[] Headers() => grid.Items.OfType<Row>().Where(r => r.IsSystemHeader).SelectMany(r => r.MemberIds).Order().ToArray();
        void Confirm(CostSummaryData owner, long[] raw, params long[] selectedSystems)
        {
            var expected = owner.Rows.Where(r => selectedSystems.Length == 0 || selectedSystems.Contains(r.SystemId)).Select(r => r.Id).Order().ToArray();
            Program.PumpUntil(() => !((GridSearchRequestSlot)PageField("_summarySearchProjection").GetValue(page)!).IsPending &&
                Headers().SequenceEqual(expected), "A1268 mounted selected systems");
            Layout();
            Need(ReferenceEquals(PageField("_costSummaryData").GetValue(page), owner) && PickerSelection(page).SetEquals(raw) &&
                Headers().SequenceEqual(expected) && grid.Items.OfType<Row>().Any(r => r.IsTotalRow), "picker did not publish exact native member set");
        }
        void SetData(CostSummaryData owner, long[] raw)
        {
            PageField("_costSummaryData").SetValue(page, owner);
            PageField("_summaryLoading").SetValue(page, false);
            PageField("_summaryMode").SetValue(page, "kp");
            PageField("_summarySort").SetValue(page, "sell");
            ((HashSet<long>)PageField("_collapsedSummarySystems").GetValue(page)!).Clear();
            InvokePage(page, "PublishSummaryIndices", EstimateView.RefreshSummaryIndices(owner, null, default));
            SetPickerSelection(page, raw);
            InvokePage(page, "SummaryFillSystemFilter");
            InvokePage(page, "SummaryRebuild", true, null);
            Layout();
        }
        SetData(populated, [9]);
        Confirm(populated, [9], 9);
        Open(true); Need(Choice("Без системы").IsChecked == true, "populated synthetic system was not retained"); Click(Done());
        SetData(data, [9,99]);
        Confirm(data, []);
        Need(panel.SummarySystemFilterText.Text == "Все системы", "all stale choices did not normalize to all");
        SetData(data, [1,9,99]);
        Confirm(data, [1], 1, 2);
        Open(false);
        Need(Choice("Родитель").IsChecked == true, "mixed stale selection lost valid parent");
        Click(All()); var child = Choice("Родитель › Дочерний"); child.IsChecked = true; Click(child); Click(Done());
        Confirm(data, [2], 2);
        Open(false); Click(All()); var parent = Choice("Родитель"); parent.IsChecked = true; Click(parent); Click(Done());
        Confirm(data, [1], 1, 2);
        Open(false); Click(All()); Click(Done()); Confirm(data, []);
        Open(false); var empty = Choice("Пусто"); empty.IsChecked = true; Click(empty); Click(Done());
        Confirm(data, [8], 8);
        Need(grid.Items.OfType<Row>().Count() == 1 && grid.Items.OfType<Row>().Single().IsTotalRow,
            "ordinary empty system fabricated a position/header");
        Open(false); var obsolete = Choice("Родитель"); var source = grid.ItemsSource;
        InvokePage(page, "SummaryFillSystemFilter"); // retire the actual popup options owner
        obsolete.IsChecked = true; Click(obsolete);
        Program.PumpUntil(() => !Popup<Button>().Any(b => Equals(b.Content, "Готово")), "A1268 stale picker closed");
        Need(PickerSelection(page).SetEquals([8]) && ReferenceEquals(grid.ItemsSource, source), "stale popup changed a new options owner");
        Console.WriteLine("A1268_PICKER_PASS populated_without_system=true empty_without_system_excluded=true ordinary_empty=true parent_child=true child_only=true all_stale_all=true stale_popup_refused=true sql=NONE");
        return data;
    }

    private static void CheckA1268Prepared(SummaryWideProjectionChecks.StagedSummaryCase scenario, object prepared)
    {
        var input = (EstimateView.SummaryProjectionInput)Property(prepared, "Input")!;
        var requested = (HashSet<long>)Property(Property(prepared, "RequestedOptions")!, "Systems")!;
        var reconciled = (HashSet<long>)Property(Property(prepared, "Options")!, "Systems")!;
        var exactNative = input.Index.OwnsOpening(input.Data, input.Labels, default);
        bool exactOpening = scenario.Id != "A1432" ? exactNative :
            !exactNative && input.Data.Rows is not SqlServerCostSummary.OpeningRows &&
            input.CheckedOpeningPicker && input.OpeningSource is { } borrowed &&
            ReferenceEquals(input.Data, borrowed.Data) && ReferenceEquals(input.Index, borrowed.Search) &&
            ReferenceEquals(input.Labels, borrowed.Labels) &&
            scenario.Input.Labels.Count == input.Labels.Count &&
            scenario.Input.Labels.All(p => input.Labels.TryGetValue(p.Key, out var label) && label == p.Value) &&
            input.Index.Filter(input.Search, input.SystemIds, false, CostMissingPrice.None, default, input.Data)
                .SequenceEqual(scenario.NativeMatches, ReferenceEqualityComparer.Instance);
        if (!ReferenceEquals(input.Data, scenario.Input.Data) || !requested.SetEquals(scenario.RequestedSystems!) ||
            !reconciled.SetEquals(scenario.ReconciledSystems!) ||
            (scenario.Input.SystemIds is null ? input.SystemIds is not null : input.SystemIds is null || !input.SystemIds.SetEquals(scenario.Input.SystemIds)) ||
            input.Mode != scenario.Input.Mode || input.Sort != scenario.Input.Sort || input.Search != scenario.Input.Search ||
            !exactOpening)
            throw new Exception(scenario.Id + " " + scenario.Name + ": actual preparation lost raw/reconciled picker or exact index owner.");
    }

    private static void CheckA1268Latest(EstimateView page, DataGrid grid, SummaryWideProjectionChecks.StagedSummaryCase scenario,
        object original, Func<bool> ownsView)
    {
        var ownedSource = grid.ItemsSource;
        var originalInput = (EstimateView.SummaryProjectionInput)Property(original, "Input")!;
        var systems = (Observed<(long, string, bool)>)originalInput.Data.Systems;
        int formatterPasses = 0;
        systems.Enumerating = () =>
        {
            if (new System.Diagnostics.StackTrace().GetFrames().Any(f => f.GetMethod()?.Name == "BuildSummaryProjection"))
                Interlocked.Increment(ref formatterPasses);
        };
        object Latest()
        {
            var work = (Task)InvokePage(page, "PrepareLatestOpeningSummaryAsync", original, ownsView)!;
            Program.PumpUntil(() => work.IsCompleted, "A1268 latest opening formatter");
            work.GetAwaiter().GetResult();
            return Property(work, "Result")!;
        }
        object changed;
        try
        {
            if (!ReferenceEquals(Latest(), original) || formatterPasses != 0)
                throw new Exception("A1268 unchanged requested options reformatted the exact prepared frame.");
            SetPickerSelection(page, [2,9,99]);
            changed = Latest();
            if (changed is null || ReferenceEquals(changed, original) || formatterPasses != 1 ||
                !ownsView() || !ReferenceEquals(grid.ItemsSource, ownedSource))
                throw new Exception("A1268 changed latest options did not run exactly one formatter on the owned visit.");
        }
        finally { systems.Enumerating = null; }
        var input = (EstimateView.SummaryProjectionInput)Property(changed, "Input")!;
        var result = (EstimateView.SummaryProjection)Property(changed, "Result")!;
        var expectedInput = scenario.Input with { SystemIds = new() { 2 } };
        var expected = EstimateView.BuildSummaryProjection(expectedInput with { Data = expectedInput.Data with { Rows = expectedInput.Data.Rows }, OpeningSource = null }, default);
        var latest = scenario with { Name = "latest-child", RequestedSystems = [2,9,99], ReconciledSystems = [2], Input = expectedInput,
            Expected = expected, NativeMatches = expectedInput.Data.Rows.Where(r => r.SystemId == 2).ToArray() };
        CheckA1268Prepared(latest, changed);
        SummaryWideProjectionChecks.CheckStagedResult(latest, result);
        if (!ReferenceEquals(input.SearchIndex, originalInput.SearchIndex) || !ReferenceEquals(input.Labels, originalInput.Labels))
            throw new Exception("A1268 changed latest options discarded exact native indexes/labels.");
        Console.WriteLine("A1268_LATEST_PASS unchanged_same_prepared=true unchanged_formatters=0 changed_formatters=1 same_owner_index_labels=true stale_ids_normalized=true source_retained=true sql=NONE");
    }

    // Actual staged collection on the existing real mounted Summary panel.
    // The production formatter's offer is held, not a separately fabricated
    // prefix; first viewport and authoritative amount publication are observed
    // before allowing any tail append from that very worker's returned rows.
    private static void RunStagedMounted(EstimateView page, EstimateSummaryPanel panel, Window window,
        SummaryWideProjectionChecks.StagedSummaryCase scenario)
    {
        var grid = panel.SummaryGrid;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        bool NoEditableOwner() => typeof(EstimateView).GetField("_costSummaryData", flags)!.GetValue(page) is null &&
            !(bool)typeof(EstimateView).GetProperty("SummarySnapshotReady", flags)!.GetValue(page)!;
        object? options = null, lease = null, prepared = null, replacementLease = null;
        SqlWriteFeedCursor? replacementCursor = null;
        SqlWriteFeedCursor? leaseCursor = null;
        var leaseField = PageField("_summaryOpening");
        if (scenario.RequestedSystems is { } raw)
        {
            PageField("_summaryMode").SetValue(page, scenario.Input.Mode);
            PageField("_summarySort").SetValue(page, scenario.Input.Sort);
            PageField("_summaryMissingOn").SetValue(page, false);
            ((HashSet<long>)PageField("_collapsedSummarySystems").GetValue(page)!).Clear();
            ((HashSet<string>)PageField("_collapsedSummarySuppliers").GetValue(page)!).Clear();
            SetPickerSelection(page, raw);
            panel.SummarySearch.Text = scenario.Input.Search;
            options = InvokePage(page, "CaptureSummaryProjectionOptions")!;
            var input = scenario.Input with { MarkKinds = (HashSet<string>)Property(options, "MarkKinds")!,
                CollapsedSystems = (HashSet<long>)Property(options, "CollapsedSystems")!,
                CollapsedSuppliers = (HashSet<string>)Property(options, "CollapsedSuppliers")! };
            scenario = scenario with { Input = input, Expected = EstimateView.BuildSummaryProjection(input with
                { Data = input.Data with { Rows = input.Data.Rows }, OpeningSource = null }, default) };
            leaseCursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
            if (scenario.Id == "A1432")
            {
                var equalCheckpoint = new SqlWriteFeedCursor(leaseCursor.ProtocolEpoch, 12, 1, 8);
                var later = new SqlWriteFeedCursor(leaseCursor.ProtocolEpoch, 13, 1, 8);
                var foreign = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
                var otherTable = new SqlWriteFeedCursor(leaseCursor.ProtocolEpoch, 12, 1, 9);
                var partial = new SqlWriteFeedCursor(leaseCursor.ProtocolEpoch, 12, 1, 8, 14, 13, Guid.NewGuid());
                if (!equalCheckpoint.IsSameCompletedCheckpoint(leaseCursor) || !later.IsCompletedContinuationOf(leaseCursor) ||
                    later.IsSameCompletedCheckpoint(leaseCursor) || foreign.IsSameCompletedCheckpoint(leaseCursor) ||
                    otherTable.IsSameCompletedCheckpoint(leaseCursor) || partial.IsSameCompletedCheckpoint(leaseCursor))
                    throw new Exception("A1432 loan requires an exact completed cursor; later, foreign, journal and partial checkpoints are not equivalent.");
            }
            lease = leaseField.FieldType.GetConstructors(flags | BindingFlags.Public).Single().Invoke([scenario.Input.Data, leaseCursor]);
            leaseField.SetValue(page, lease);
        }
        void Need(bool condition, string problem) { if (!condition) throw new Exception($"{scenario.Id} {scenario.Name}: {problem}"); }
        void Layout() { window.UpdateLayout(); grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
        grid.SelectedCells.Clear();
        grid.ItemsSource = null;
        panel.SummaryOpeningTiles.Visibility = Visibility.Hidden;
        Layout();
        GridViewportOffsets.FindScrollViewer(grid)!.ScrollToTop();
        Layout();
        int budget = OpeningGridRows.MeasuredViewportBudget(grid);
        Need(grid.IsVisible && budget > 4 && NoEditableOwner(), "actual measured cold read-only viewport missing");
        var offered = new TaskCompletionSource<Row[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var formatterRelease = new ManualResetEventSlim();
        var tailRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tilesReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Offer(Row[] rows)
        {
            Need(offered.TrySetResult(rows), "duplicate projection offer");
            if (!formatterRelease.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException(scenario.Id + " held formatter");
        }
        var worker = Task.Run(() =>
        {
            if (options is null) return EstimateView.BuildSummaryProjection(scenario.Input, CancellationToken.None, Offer, budget);
            prepared = PrepareOpening(scenario.Input.Data, options, Offer, budget);
            CheckA1268Prepared(scenario, prepared);
            return (EstimateView.SummaryProjection)Property(prepared, "Result")!;
        });
        var undo = lease is null ? new Stack<Action>() : (Stack<Action>)lease.GetType().GetField("Undo", flags)!.GetValue(lease)!;
        ObservableCollection<Row>? source = null;
        Task<bool>? binding = null;
        bool retained = false, active = true;
        bool Live() => active && (lease is null || ReferenceEquals(leaseField.GetValue(page), lease) &&
            !(bool)lease.GetType().GetField("ViewChanged", flags)!.GetValue(lease)!);
        bool Owns() => Live() && source is not null && ReferenceEquals(grid.ItemsSource, source) &&
            (lease is null || ReferenceEquals(lease.GetType().GetField("Source", flags)!.GetValue(lease), source));
        bool LeaseExact(bool keep, IReadOnlyList<Row>? rows) => lease is null ||
            ReferenceEquals(leaseField.GetValue(page), lease) &&
            ReferenceEquals(lease.GetType().GetField("Data", flags)!.GetValue(lease), scenario.Input.Data) &&
            ReferenceEquals(lease.GetType().GetField("Cursor", flags)!.GetValue(lease), leaseCursor) &&
            ReferenceEquals(lease.GetType().GetField("Source", flags)!.GetValue(lease), source) &&
            ReferenceEquals(lease.GetType().GetField("Rows", flags)!.GetValue(lease), rows) &&
            (bool)lease.GetType().GetField("Retain", flags)!.GetValue(lease)! == keep;
        bool staleCursor = scenario.Id == "A1432" && scenario.Name.EndsWith("stale-cursor", StringComparison.Ordinal);
        bool stale = staleCursor || scenario.Name.EndsWith("stale-source", StringComparison.Ordinal);
        try
        {
            Program.PumpUntil(() => offered.Task.IsCompleted || worker.IsCompleted, scenario.Id + " native formatter first offer");
            Need(offered.Task.IsCompletedSuccessfully && !worker.IsCompleted, "full projection returned before prefix");
            var prefix = offered.Task.GetAwaiter().GetResult();
            Need(prefix.Length == budget && SummaryRowSequence.Same(prefix, scenario.Expected.Rows.Take(budget).ToArray()),
                "offered prefix was provisional, incomplete or in wrong order");
            SummaryWideProjectionChecks.CheckStagedRowMoney(scenario, prefix);
            async Task<IReadOnlyList<Row>> Complete()
            {
                Need(source is not null && OpeningGridRows.TryTrimToViewport(grid, source, Owns), "real viewport trim failed");
                var projected = await worker;
                if (Owns())
                {
                    var fill = typeof(EstimateView).GetMethod("SummaryFillTiles", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    Need((bool)fill.Invoke(page, [projected.MCost, projected.MSell, projected.WCost, projected.WSell,
                        scenario.Input.Data, projected.Amounts, projected.Filtered, scenario.Input.Data.Rows.Count(r => r.NoCost),
                        projected.FoldedVisible ?? projected.Shown, scenario.Input.Data.Rows.Count,
                        projected.FoldedVisible.HasValue ? projected.Shown : null, (Func<bool>)Owns, null])!, "tile owner refused");
                    if (Owns()) panel.SummaryOpeningTiles.Visibility = Visibility.Visible;
                    tilesReady.TrySetResult(Owns());
                }
                else tilesReady.TrySetResult(false);
                await tailRelease.Task;
                return projected.Rows;
            }
            binding = OpeningGridRows.Bind(grid, prefix, Live, undo, Complete, () => retained,
                static rows => new EstimateGridRowUpdates.BatchRows<Row>(rows), measuredPrefix: budget,
                mounted: mounted =>
                {
                    source = mounted;
                    if (lease is not null) lease.GetType().GetField("Source", flags)!.SetValue(lease, mounted);
                });
            Layout();
            Need(Owns() && LeaseExact(false, null) && source is not null && !binding.IsCompleted && !worker.IsCompleted,
                "prefix not held on exact source/data/cursor lease");
            var actualSource = source!;
            int visible = GridViewportOffsets.VisibleItems(grid).Count(), first = actualSource.Count;
            Need(visible >= 4 && first >= visible && first <= visible + 4 && first < scenario.Expected.Rows.Count &&
                actualSource.Select((row, i) => ReferenceEquals(row, prefix[i])).All(x => x) &&
                panel.SummaryOpeningTiles.Visibility == Visibility.Hidden, $"unstable/unmeasured prefix {first}/{visible}");
            var visibleRows = GridViewportOffsets.VisibleItems(grid).OfType<Row>().Where(r => r.IsPositionRow).ToArray();
            var leaf = visibleRows.FirstOrDefault(r => r.MemberIds.Length == 1) ?? visibleRows.FirstOrDefault();
            var qty = grid.Columns.Single(c => c.SortMemberPath == "qty");
            Need(leaf is not null && grid.ItemContainerGenerator.ContainerFromItem(leaf) is DataGridRow &&
                qty.Visibility == Visibility.Visible && !qty.IsReadOnly, "actual editable column/realized position missing");
            var cell = new DataGridCellInfo(leaf!, qty);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            Layout();
            Need(NoEditableOwner() && ReferenceEquals(grid.CurrentCell.Item, leaf) && ReferenceEquals(grid.CurrentCell.Column, qty) &&
                grid.SelectedCells.Contains(cell) && !grid.BeginEdit() && !((IEditableCollectionView)grid.Items).IsEditingItem &&
                Owns() && actualSource.Count == first && !worker.IsCompleted, "mounted incomplete source admitted an editor or changed owner");
            int changes = 0;
            actualSource.CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Add) changes += e.NewItems!.Count; };
            var fresh = new EstimateGridRowUpdates.BatchRows<Row>([new Row { PositionId = 9999, Name = "Новый источник", MemberIds = [9999] }]);
            if (staleCursor)
            {
                Need(lease is not null && leaseCursor is not null, "stale cursor requires an actual mounted opening lease");
                replacementCursor = new SqlWriteFeedCursor(leaseCursor!.ProtocolEpoch,
                    leaseCursor.Version + 1, leaseCursor.TrackingStartVersion, leaseCursor.JournalTableObjectId);
                Need(replacementCursor.IsCompletedContinuationOf(leaseCursor) &&
                    !replacementCursor.IsSameCompletedCheckpoint(leaseCursor), "new cursor must retire the old loan");
                replacementLease = leaseField.FieldType.GetConstructors(flags | BindingFlags.Public).Single()
                    .Invoke([scenario.Input.Data, replacementCursor]);
                replacementLease.GetType().GetField("Source", flags)!.SetValue(replacementLease, fresh);
                leaseField.SetValue(page, replacementLease);
            }
            if (stale) grid.ItemsSource = fresh;
            formatterRelease.Set();
            Program.PumpUntil(() => tilesReady.Task.IsCompleted || binding.IsCompleted || worker.IsFaulted, scenario.Id + " exact amount publication");
            Need(worker.IsCompletedSuccessfully && tilesReady.Task.IsCompletedSuccessfully, "formatter/amount publication refused");
            var result = worker.GetAwaiter().GetResult();
            SummaryWideProjectionChecks.CheckStagedResult(scenario, result);
            Need(prefix.Select((r, i) => ReferenceEquals(r, result.Rows[i])).All(x => x) && actualSource.Count == first && changes == 0,
                "full projection changed the offer or appended before release");
            if (stale)
                Need(!tilesReady.Task.Result && ReferenceEquals(grid.ItemsSource, fresh) && panel.SummaryOpeningTiles.Visibility == Visibility.Hidden,
                    "obsolete projection repainted another source");
            else
            {
                bool filtered = result.Filtered;
                Need(tilesReady.Task.Result && Owns() && NoEditableOwner() && panel.SummaryOpeningTiles.Visibility == Visibility.Visible &&
                    panel.SummaryTileMatValue.Text == Money.Format(filtered ? result.MSell : result.Amounts.DocumentMaterialSell) &&
                    panel.SummaryTileWorkValue.Text == Money.Format(result.WSell) &&
                    panel.SummaryTileCostValue.Text == Money.Format(filtered ? result.MCost + result.WCost : result.Amounts.TotalCost) &&
                    panel.SummaryTileSellValue.Text == Money.Format(filtered ? result.MSell + result.WSell : result.Amounts.DocumentSell),
                    "actual tiles are not the complete authoritative amounts");
                if (filtered)
                {
                    var matchCount = scenario.NativeMatches.Count;
                    var totalCount = scenario.Input.Data.Rows.Count;
                    var note = result.FoldedVisible is int visibleCount
                        ? $"Под фильтр подходит: {matchCount} поз. из {totalCount}; сейчас в таблице: {visibleCount}."
                        : $"Показано по фильтру: {matchCount} поз. из {totalCount}; транспорт и прочие затраты не входят.";
                    Need(panel.SummaryNote.Text == note && panel.SummaryTileCostDetail.Text == "По фильтру, без общих расходов" &&
                        panel.SummaryTileSellDetail.Text == "По позициям фильтра", "filtered tiles leaked document extras or lost exact match count");
                }
            }
            if (scenario.Id == "A1432" && scenario.Name == "kp-name-selected")
            {
                // Use the actual prepared capture while the original prefix
                // is still mounted. A foreign data/index/label/picker cannot
                // produce a borrowed first frame or displace its real source.
                var exactInput = (EstimateView.SummaryProjectionInput)Property(prepared!, "Input")!;
                var refused = new (string Name, EstimateView.SummaryProjectionInput Input)[]
                {
                    ("clone-owner", exactInput with { Data = exactInput.Data with { } }),
                    ("foreign-index", exactInput with { SearchIndex = new CostSummarySearchIndex(exactInput.Data.Rows.ToArray(), exactInput.Labels) }),
                    ("equal-label-copy", exactInput with { Labels = new(exactInput.Labels) }),
                    ("changed-label", exactInput with { Labels = new(exactInput.Labels) { [1] = "Чужая метка" } }),
                    ("unchecked-picker", exactInput with { CheckedOpeningPicker = false }),
                    ("no-capture", exactInput with { OpeningSource = null }),
                };
                var negative = Task.Run(() =>
                {
                    foreach (var rejected in refused)
                        EstimateView.BuildSummaryProjection(rejected.Input, default,
                            _ => throw new Exception($"A1432 {rejected.Name}: foreign borrowed prefix published."), budget);
                });
                Program.PumpUntil(() => negative.IsCompleted, "A1432 foreign opening fallback");
                negative.GetAwaiter().GetResult();
                Need(Owns() && LeaseExact(false, null) && NoEditableOwner() && actualSource.Count == first &&
                    changes == 0 && !binding.IsCompleted, "foreign projection changed the actual mounted exact source");
                Console.WriteLine($"A1432_FOREIGN_PASS cases={refused.Length} no_prefix=true exact_mounted_source_unchanged=true sql=NONE");
            }
            tailRelease.TrySetResult(true);
            Program.PumpUntil(() => binding.IsCompleted, scenario.Id + " actual staged tail");
            retained = binding.GetAwaiter().GetResult();
            if (lease is not null && retained)
            {
                lease.GetType().GetField("Rows", flags)!.SetValue(lease, result.Rows);
                lease.GetType().GetField("Retain", flags)!.SetValue(lease, true);
            }
            while (undo.TryPop(out var release)) release();
            Layout();
            if (stale)
                Need(!retained && ReferenceEquals(grid.ItemsSource, fresh) && fresh.Count == 1 && actualSource.Count == first && changes == 0,
                    "obsolete tail mutated another source");
            else
                Need(retained && Owns() && actualSource.Count == result.Rows.Count && changes == result.Rows.Count - first &&
                    actualSource.Select((r, i) => ReferenceEquals(r, result.Rows[i])).All(x => x), "confirmed tail replaced/reordered same source");
            if (staleCursor)
                Need(!retained && ReferenceEquals(leaseField.GetValue(page), replacementLease) &&
                    ReferenceEquals(replacementLease!.GetType().GetField("Cursor", flags)!.GetValue(replacementLease), replacementCursor) &&
                    ReferenceEquals(replacementLease.GetType().GetField("Source", flags)!.GetValue(replacementLease), fresh) &&
                    replacementLease.GetType().GetField("Rows", flags)!.GetValue(replacementLease) is null,
                    "obsolete loan replaced the newly mounted cursor/source");
            else Need(LeaseExact(retained, retained ? result.Rows : null), "terminal lease data/cursor/source/rows/retain changed");
            if (scenario.Name == "parent-retail" && prepared is not null && retained)
            {
                CheckA1268Latest(page, grid, scenario, prepared, () => Owns() && LeaseExact(true, result.Rows));
                Need(Owns() && LeaseExact(true, result.Rows), "latest preparation displaced original terminal lease");
            }
            Console.WriteLine($"{scenario.Id}_MOUNTED_PASS case={scenario.Name} mode={scenario.Input.Mode} sort={scenario.Input.Sort} " +
                $"visible={visible} prefix={first} rows={result.Rows.Count} adds={changes} refs=exact full_amounts=true edit_refused=true member_count={leaf!.MemberIds.Length} stale_refused={stale} matches={scenario.NativeMatches.Count} filtered={result.Filtered} lease_exact={lease is not null} sql=NONE");
        }
        finally
        {
            active = false;
            formatterRelease.Set(); tailRelease.TrySetResult(true);
            Program.PumpUntil(() => worker.IsCompleted && (binding?.IsCompleted ?? true), scenario.Id + " settle fixture");
            while (undo.TryPop(out var release)) release();
            if ((lease is not null && ReferenceEquals(leaseField.GetValue(page), lease)) ||
                (replacementLease is not null && ReferenceEquals(leaseField.GetValue(page), replacementLease)))
                leaseField.SetValue(page, null);
            grid.ItemsSource = null;
            panel.SummaryOpeningTiles.Visibility = Visibility.Visible;
        }
    }
}
