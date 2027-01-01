using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KsActGridOpeningChecks
{
    internal static void Run()
    {
        A1358FocusWitness.VerifyAdmission();
        using var strictProfile=A1358FocusWitness.EnterPrivateProfile();
        // No connection or document binding: exercise the native row formatter, actual WPF
        // grid, measured first frame and normal UI handoff on a synthetic 2601-row act.
        bool a1252 = Environment.GetEnvironmentVariable("GMC_A1252_VIEWPORT_MATRIX") == "1";
        if (a1252 && (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION"))))
            throw new InvalidOperationException("A1252 requires private KS and no SQL target.");
        var positions = Enumerable.Range(1, 2600).Select(i => new SqlServerActs.ActSheetRow(
            i, 1, i.ToString(), $"Длинная позиция {i} " + new string('я', 45) +
                (a1252 ? "\nA long wrapped position name" : ""), "шт",
            8m, 12.31m, 0m, false, "", i, 2m, "", 12.31m, 0m, 1m, 0m, false)).ToArray();
        var sheet = new SqlServerActs.ActSheetData([new(1, "Раздел", false, 0)], positions,
            new Dictionary<long, string>(), new Dictionary<long, string>(), false, "");
        CheckExtraPresence(positions);
        CheckOpeningOwner(sheet);
        CheckOpeningMemberPass(sheet);
        CheckSectionLabelFormatting(sheet);
        var all = ActsEditorView.PrepareActGridRows(sheet, null, false, default);
        if (all.Count != 2601 || !all[0].IsSection || all[1].DisplayAmount.Length == 0)
            throw new Exception("КС: incomplete synthetic sheet.");
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
        var previous = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            CheckActPropertiesModalValidation();
            CheckCloseSectionsModalSelection();
            CheckScopedExtraDeleteReentry(sheet);
            var oldProfile = EstimateUiSettings.CheckProfileDirectory;
            var oldWrap = NameWrapPreference.Current.IsEnabled;
            var heightProfile = a1252 && oldProfile is null
                ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gmc-ks-height-" + Guid.NewGuid().ToString("N")) : null;
            if (heightProfile is not null) EstimateUiSettings.CheckProfileDirectory = heightProfile;
            try
            {
            foreach (var mode in a1252 ? new[] { "accept", "accept-fixed", "cursor", "cancel", "newSource" } :
                new[] { "accept", "cursor", "cancel", "newSource" })
            {
                bool accepting = mode is "accept" or "accept-fixed";
                bool fixedHeight = mode == "accept-fixed";
                if (a1252) NameWrapPreference.Current.SetEnabled(!fixedHeight);
                var owner = new ActsEditorView();
                var window = new Window { Width = 900, Height = 620, Content = owner, ShowInTaskbar = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var grid = (DataGrid)owner.FindName("ActGrid");
                    ((Grid)owner.FindName("EditorRoot")).IsEnabled = false;
                    var published = new TaskCompletionSource<IReadOnlyList<KsRowVm>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var current = true;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var paint = owner.OfferActGridAsync(11, sheet, cursor, all.Take(50).ToArray(),
                        () => current, () => current, () => published.Task);
                    if (grid.ItemsSource is not ObservableCollection<KsRowVm> source || !grid.IsEnabled ||
                        !grid.IsReadOnly || grid.CanUserSortColumns || ((Button)owner.FindName("PropsButton")).IsEnabled)
                        throw new Exception("КС: cold table is inaccessible or commands are enabled prematurely.");
                    // The real native formatter is still held; observe Loaded
                    // for the newly realized containers without releasing the tail.
                    int beforeLoaded = source.Count;
                    if (a1252 && accepting)
                    {
                        grid.UpdateLayout();
                        grid.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        grid.UpdateLayout();
                    }
                    var shown = GridViewportOffsets.VisibleItems(grid).Count();
                    if (shown <= 0 || source.Count != shown + 4 || !ReferenceEquals(source[4], all[4]) ||
                        source[4].DisplayAmount != all[4].Amount || source[4].DisplayNow != all[4].Now)
                        throw new Exception("КС: first live viewport differs from native rows.");
                    if (a1252 && accepting)
                    {
                        var bound = OpeningGridRows.RowHeightBound(grid);
                        var budget = OpeningGridRows.MeasuredViewportBudget(grid);
                        var physical = grid.ItemContainerGenerator.ContainerFromItem(source[1]) as DataGridRow;
                        if (!grid.IsVisible || !AdaptiveGridRowHeight.GetEnabled(grid) ||
                            AdaptiveGridRowHeight.GetAutoForWrappedValues(grid) || physical is not { IsLoaded: true } ||
                            !GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, source[1])) ||
                            published.Task.IsCompleted || paint.IsCompleted || source.Count != beforeLoaded ||
                            !ReferenceEquals(grid.ItemsSource, source) ||
                            (fixedHeight ? !double.IsFinite(grid.RowHeight) || grid.RowHeight <= 0 ||
                                Math.Abs(physical!.ActualHeight - bound) > 1 ||
                                source.Count != budget : !double.IsNaN(grid.RowHeight) ||
                                physical!.ActualHeight <= bound + 1 || source.Count >= budget) ||
                            !source.SequenceEqual(all.Take(source.Count), ReferenceEqualityComparer.Instance))
                            throw new Exception($"A1252 KS actual height/prefix fixed={fixedHeight} row={physical?.ActualHeight:F1} bound={bound:F1} budget={budget} shown={shown} prefix={source.Count}; dp={grid.RowHeight} loaded={physical?.IsLoaded} grid_visible={grid.IsVisible} adaptive={AdaptiveGridRowHeight.GetEnabled(grid)} always_auto={AdaptiveGridRowHeight.GetAutoForWrappedValues(grid)} held={!published.Task.IsCompleted} pending={!paint.IsCompleted} before_loaded={beforeLoaded} same={ReferenceEquals(grid.ItemsSource, source)} visible_row={GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, source[1]))} refs={source.SequenceEqual(all.Take(source.Count), ReferenceEqualityComparer.Instance)}.");
                        Console.WriteLine($"A1252_KS_FIRST height={(fixedHeight ? "fixed-policy" : "auto-policy")} row={physical!.ActualHeight:F1} bound={bound:F1} offered={budget} shown={shown} prefix={source.Count} held=true elapsed_ms={clock.ElapsedMilliseconds}");
                    }
                    var cell = new DataGridCellInfo(source[4], A1358FocusWitness.Enabled && mode=="accept" ? grid.Columns.Single(c=>c.SortMemberPath=="Name") : grid.Columns[2]);
                    grid.CurrentCell = cell;
                    if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
                    var strictFocus = mode=="accept" ? A1358FocusWitness.Capture(grid,source[4],cell.Column,"KS") : null;
                    if (strictFocus is null) grid.Focus();
                    var focus = grid.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
                    if (accepting) grid.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount,
                        A1359ViewportWitness.Enabled ? -120 : 0) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
                    // The existing prefix input witness must precede the
                    // actual measured nonzero scroll, not overwrite it later.
                    strictFocus?.ArmA1359("checked-opening-user-prefix",true);
                    var firstCount = source.Count;
                    var fresh = mode == "newSource" ? new ObservableCollection<KsRowVm>(
                        ActsEditorView.PrepareActGridRows(sheet, null, false, default).Take(2)) : new();
                    if (mode is "cancel" or "newSource") source.CollectionChanged += (_, _) =>
                    {
                        current = false;
                        if (mode == "newSource") grid.ItemsSource = fresh;
                    };
                    published.SetResult(all);
                    var frame = new DispatcherFrame();
                    _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                    Dispatcher.PushFrame(frame);
                    var mounted = paint.GetAwaiter().GetResult();
                    var keptLiveView = owner.CompleteOpeningActRows(11, sheet, mode == "cursor" ?
                        new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8) : cursor, mounted);
                    if (keptLiveView != accepting) throw new Exception("КС: stale cached view would override actual prefix input.");
                    if (mode == "newSource" ?
                        mounted is not null || !ReferenceEquals(grid.ItemsSource, fresh) || fresh.Count != 2 || source.Count != firstCount + 1 :
                        accepting ? !ReferenceEquals(grid.ItemsSource, source) || source.Count != 2601 ||
                        !ReferenceEquals(source[^1], all[^1]) || !grid.SelectedCells.Contains(cell) ||
                        !ReferenceEquals(grid.CurrentCell.Item, all[4]) || focus is not null && !ReferenceEquals(focus, Keyboard.FocusedElement) :
                        grid.ItemsSource is not null || mode == "cancel" && (mounted is not null || source.Count != firstCount + 1))
                        throw new Exception("КС: owner, focused cell or collection was not preserved.");
                    strictFocus?.Retained("opening-tail-and-prefix-input");
                    if (a1252 && accepting && !source.SequenceEqual(all, ReferenceEqualityComparer.Instance))
                        throw new Exception("A1252 KS exact canonical tail changed row references.");
                }
                finally { window.Close(); }
            }
            }
            finally
            {
                if (a1252) NameWrapPreference.Current.SetEnabled(oldWrap);
                EstimateUiSettings.CheckProfileDirectory = oldProfile;
                if (heightProfile is not null && System.IO.Directory.Exists(heightProfile))
                    System.IO.Directory.Delete(heightProfile, recursive: true);
            }
            CheckLinkedFooter(sheet, cursor);
            CheckRememberColdActViewport(sheet, cursor, dispatcher);
            CheckFilteredSortedLegacyOpening(sheet, all, dispatcher);
            var outsideSheet=sheet with { Positions=positions.Select((p,i)=>i%2==0 ? p with {LineId=null,LineQty=0m} : p).ToArray() };
            var outsideRows = ActsEditorView.PrepareActGridRows(outsideSheet,null,false,default);
            CheckFilteredSortedLegacyOpening(outsideSheet, outsideRows, dispatcher, outside:true);
            CheckNaturalOpeningBudget(sheet, all);
            CheckFilteredSortedPassBudget(sheet, all);
            // Position 151 is visible outside the act; 152 no longer matches the filter.
            foreach (long anchor in new[] {151L,152L})
                CheckFilteredSortedLegacyOpening(outsideSheet, outsideRows, dispatcher, outside:true, naturalAnchor:anchor);
            CheckOutsideActFilters();
            CheckSameActGroups();
            CheckReadOnlyOpening(all);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("КС-2: checked 2601 canonical rows, first viewport +4, selection, cursor and cancellation (no SQL).");
    }

    private static void CheckActPropertiesModalValidation()
    {
        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in Descendants<T>(child)) yield return nested;
            }
        }

        var day = new DateTime(2026, 1, 7);
        var details = new SqlServerActs.ActDetails(10, 2, "original", day, day.AddDays(-1), day,
            false, false, 17.01m, 2.45m, 3.12m, true, "sum", "DS-1", "07.01.2026", "extra");
        var content = new StackPanel();
        var owner = new Window { Title = "Detached KS properties validation", Width = 320, Height = 220,
            Content = content, ShowInTaskbar = false };
        try
        {
            owner.Show();
            foreach (var (number, expected, adjust) in new (string, string?, bool)[]
                { (new string('x', 33), null, false), (new string('x', 32), new string('x', 32), true), ("  ", details.Number, false) })
            {
                var expectedDates = adjust ? KsDraftDates.Normalize("07.01.2026", "09.01.2026", "10.01.2026") :
                    KsDraftDates.Normalize("07.01.2026", "06.01.2026", "07.01.2026");
                Exception? failure = null;
                bool warned = false, interacted = false;
                string phase = "opening properties";
                Window? modal = null;
                var warningTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
                warningTimer.Tick += (_, _) =>
                {
                    var warning = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.IsVisible &&
                        ReferenceEquals(w.Owner, modal));
                    if (warning is null) return;
                    try
                    {
                        if (warned || warning.Title != modal!.Title ||
                            !Descendants<TextBlock>(warning).Any(t => t.Text.Contains("32", StringComparison.Ordinal)))
                            throw new Exception("Properties validation returned an unexpected owned warning.");
                        warned = true;
                        Descendants<Button>(warning).Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex) { failure = ex; warning.Close(); }
                };
                var drive = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
                drive.Tick += (_, _) =>
                {
                    modal = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.IsVisible &&
                        ReferenceEquals(w.Owner, owner) && w.Title == "Свойства КС-2");
                    if (modal is null) return;
                    drive.Stop();
                    try
                    {
                        modal.UpdateLayout();
                        TextBox Input(string caption) => Descendants<TextBox>(modal).Single(t =>
                            System.Windows.Automation.AutomationProperties.GetName(t) == caption);
                        var input = Input("Номер КС-2");
                        if (input.Text != details.Number) throw new Exception("Initial number was not presented.");
                        input.Text = number;
                        if (adjust)
                        {
                            Input("Период с").Text = "09.01.2026";
                            Input("Период по").Text = "10.01.2026";
                        }
                        if (input.Text != number) throw new Exception("Visible number did not retain the entered value.");
                        phase = "saving properties";
                        interacted = true;
                        warningTimer.Start();
                        try
                        {
                            Descendants<Button>(modal).Single(b => Equals(b.Content, "Сохранить"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        finally { warningTimer.Stop(); }
                        if (failure is not null) throw failure;
                        if (expected is null)
                        {
                            if (!warned || !modal.IsVisible || modal.DialogResult == true || input.Text != number)
                                throw new Exception("Overlength number closed the real properties form or lost user input.");
                            phase = "cancel after warning";
                            var cancel = Descendants<Button>(modal).Single(b => b.IsCancel);
                            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(cancel);
                            var invoke = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                as System.Windows.Automation.Provider.IInvokeProvider;
                            (invoke ?? throw new Exception("Actual properties Cancel cannot be invoked.")).Invoke();
                        }
                        else if (warned || modal.IsVisible || modal.DialogResult != true)
                            throw new Exception("Valid number failed to close the real properties form.");
                    }
                    catch (Exception ex) { failure = ex; if (modal.IsVisible) modal.DialogResult = false; }
                };
                using var watchdog = new System.Threading.Timer(_ =>
                {
                    Console.Error.WriteLine("Detached KS properties modal timed out at " + phase + "; no external prompt touched.");
                    Environment.Exit(1);
                }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
                drive.Start();
                (SqlServerActs.ActDraftEdit Edit, string Message)? result;
                try { result = KsActPropertiesDialog.Show(content, details, false); }
                finally { drive.Stop(); warningTimer.Stop(); }
                if (failure is not null) throw new InvalidOperationException("Actual KS properties modal failed.", failure);
                if (!interacted) throw new Exception("The actual modal was never exercised.");
                if (expected is null)
                {
                    if (result is not null || !warned) throw new Exception("Refused number published a result after Cancel.");
                }
                else
                {
                    var exact = new SqlServerActs.ActDraftEdit(expected, expectedDates.Date, expectedDates.From,
                        expectedDates.To, details.Smr, details.Transport, details.Pnr, details.SmrBySystem,
                        details.DsNo, details.DsDate, details.DsExtra);
                    if (result is not { } accepted || accepted.Edit != exact || accepted.Message != expectedDates.Message)
                        throw new Exception("Accepted properties draft, blank fallback or original date adjustment changed.");
                }
            }
            Console.WriteLine("PASS actual KS-2 properties: 33 refused in modal, Cancel null, 32/blank exact, date adjustment preserved (no SQL).");
        }
        finally { owner.Close(); }
    }

    private static void CheckCloseSectionsModalSelection()
    {
        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in Descendants<T>(child)) yield return nested;
            }
        }

        // Real detached WPF dialog. Its Closing callback deliberately changes
        // the controls after Save has been clicked, not the captured IDs.
        var content = new StackPanel();
        var owner = new Window
        {
            Title = "Detached KS section selection", Width = 320, Height = 220,
            Content = content, ShowInTaskbar = false
        };
        try
        {
            owner.Show();
            foreach (var mode in new[] { "save", "empty", "cancel", "close" })
            {
                Exception? failure = null;
                bool interacted = false, closingChanged = false;
                var drive = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
                drive.Tick += (_, _) =>
                {
                    var modal = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.IsVisible &&
                        ReferenceEquals(w.Owner, owner) && w.Title == "Закрыть разделы");
                    if (modal is null) return;
                    drive.Stop();
                    try
                    {
                        modal.UpdateLayout();
                        CheckBox Section(string label) => Descendants<CheckBox>(modal).Single(c =>
                            c.Content is TextBlock text && text.Text.StartsWith(label + "   ", StringComparison.Ordinal));
                        var a = Section("A");
                        var b = Section("B");
                        var c = Section("C");
                        if (a.IsChecked != true || b.IsChecked != true || c.IsChecked != false)
                            throw new Exception("Initial section selection differs from the native remainder.");
                        a.IsChecked = c.IsChecked = mode != "empty";
                        b.IsChecked = false;
                        modal.Closing += (_, _) =>
                        {
                            a.IsChecked = c.IsChecked = false;
                            b.IsChecked = true;
                            closingChanged = a.IsChecked == false && c.IsChecked == false && b.IsChecked == true;
                        };
                        interacted = true;
                        if (mode == "close") modal.Close();
                        else
                        {
                            var caption = mode == "cancel" ? "Отмена" : "Сохранить";
                            Descendants<Button>(modal).Single(button => Equals(button.Content, caption))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    }
                    catch (Exception ex) { failure = ex; if (modal.IsVisible) modal.DialogResult = false; }
                };
                using var watchdog = new System.Threading.Timer(_ =>
                {
                    Console.Error.WriteLine("Detached KS section selection timed out: " + mode);
                    Environment.Exit(1);
                }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
                drive.Start();
                HashSet<long>? result;
                try
                {
                    result = KsCloseSectionsDialog.Show(content, "7", [(30L, "A", 15m), (10L, "B", 2m), (20L, "C", 0.005m)]);
                }
                finally { drive.Stop(); }
                if (failure is not null) throw new InvalidOperationException("Actual KS section modal failed.", failure);
                if (!interacted || !closingChanged)
                    throw new Exception("The actual section modal/Closing reentry was never exercised: " + mode);
                if (mode == "save" ? result is null || !result.SetEquals([30L, 20L]) || !result.SequenceEqual([30L, 20L]) :
                    mode == "empty" ? result is null || result.Count != 0 : result is not null)
                    throw new Exception("Section modal returned a later selection, lost explicit empty, or returned IDs on cancel: " + mode);
            }
            Console.WriteLine("PASS actual KS close sections: Save exact A/C through Closing -> B; explicit empty; Cancel and window close null (no SQL).");
        }
        finally { owner.Close(); }
    }

    private static void CheckSectionLabelFormatting(SqlServerActs.ActSheetData sheet)
    {
        const decimal work = 17.01m, transport = 2.45m;
        var details = new SqlServerActs.ActDetails(11, 7, "1", default, default, default, false, false,
            work, transport, 0m, true, "sum", SectionAmountsJson: """{"smr":{"1":17.01},"transport":{"1":2.45}}""");
        var expected = new KsActSheetProjection.SectionDisplay(1, sheet.Systems[0].Label, false, 0m, work, transport).Name;
        var charged = sheet with { NativeOwner = (7, 11) };
        // Same displayed strings on all 2600 positions, but the control label is a literal.
        var literal = charged with { Systems = [sheet.Systems[0] with { Label = expected }] };
        var plain = details with { Smr = 0m, Transport = 0m, SectionAmountsJson = "{}" };
        List<KsRowVm> Format(SqlServerActs.ActSheetData src, SqlServerActs.ActDetails header, out long bytes)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            var rows = ActsEditorView.PrepareActGridRows(src, header, false, default);
            bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            return rows;
        }
        // Exclude one-off initialization of either allocator/formatter path.
        var small = sheet.Positions.Take(1).ToArray();
        Format(charged with { Positions = small }, details, out _);
        Format(literal with { Positions = small }, plain, out _);
        var actual = Format(charged, details, out var chargedBytes);
        var control = Format(literal, plain, out var literalBytes);
        if (!actual[0].IsSection || actual[0].Name != expected || control[0].Name != expected ||
            actual[0].Amount != Money.Format(sheet.Positions.Sum(p => p.LineQty * p.LinePrice) + work + transport) ||
            actual.Count != sheet.Positions.Count + 1 || actual.Count != control.Count)
            throw new Exception("KS opening: wrong section header or amount.");
        for (int i = 1; i < actual.Count; i++)
            if (actual[i].NameToolTip != control[i].NameToolTip ||
                actual[i].NameToolTip != sheet.Positions[i - 1].Name + "\nРаздел: " + expected)
                throw new Exception("KS opening: section tooltip does not match canonical allocation at " + i);
        // An allocated section may prepare one JSON map and header, not one money label
        // per position. Thread-local allocated bytes exclude dispatcher and SQL work.
        if (chargedBytes - literalBytes > 64 * 1024)
            throw new Exception($"KS opening: per-position allocation-label formatting ({chargedBytes} vs {literalBytes} bytes).");
        Console.WriteLine($"KS section label: {sheet.Positions.Count} exact tooltips; allocated vs literal delta {chargedBytes - literalBytes} bytes.");
    }

    private static void CheckLinkedFooter(SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor cursor)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var date = new DateTime(2026, 12, 24);
        foreach (var mode in new[] { "sum", "percent", "systems", "pos", "cancel", "foreign" })
        {
            var signed = mode is "sum" or "systems";
            var act = new SqlServerActs.ActInfo(101, "1.1", date, date, date, signed, 2600, 237.11m,
                ContractId: 7, Materials: 212.10m, Smr: 19.01m, Transport: 5m, Pnr: 1m);
            var peer = act with { Id = 102, Signed = !signed, Total = 58.22m, Smr = 3m, Transport = 2m, Pnr = 1m };
            var acts = new List<SqlServerActs.ActInfo> { act, peer };
            var totals = new ContractTotals(7, "dop", "", 0m, 1000m, 200m, 1200m, 1200m, 0m, 2600);
            var details = new SqlServerActs.ActDetails(101, 7, "1.1", date, date, date, signed, false,
                act.Smr, act.Transport, act.Pnr, mode == "systems", mode is "foreign" or "cancel" ? "sum" : mode);
            var exact = sheet with { NativeOwner = (7, 101) };
            var opening = ActsEditorView.ReadOpeningActMember(7, 101, exact, details, acts, true, true);
            if (!opening.CheckedOwner || !ReferenceEquals(opening.Selected, act))
                throw new Exception("Invalid exact linked act fixture: " + mode);
            var rows = ActsEditorView.PrepareActGridRows(exact, details, true, default);
            var footer = ActsEditorView.ActFooter.For(acts, opening.Selected!, totals);
            var owner = new ActsEditorView();
            var host = new Window { Width = 900, Height = 620, Content = owner, ShowInTaskbar = false };
            var type = typeof(ActsEditorView);
            void Set(string field, object value) => type.GetField(field, flags)!.SetValue(owner, value);
            try
            {
                host.Show(); host.UpdateLayout();
                Set("_contractId", 7);
                var grid = (DataGrid)owner.FindName("ActGrid");
                var line = (TextBlock)owner.FindName("TotLine");
                ((Grid)owner.FindName("EditorRoot")).IsEnabled = false;
                var native = new TaskCompletionSource<IReadOnlyList<KsRowVm>>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool sameOwner = true;
                var paint = owner.OfferActGridAsync(11, exact, cursor, rows.Take(60).ToArray(),
                    () => sameOwner, () => sameOwner, () => native.Task, actId: 101,
                    linkedFooter: mode == "foreign" ? footer with { Act = act with { ContractId = 8 } } : footer);
                if (grid.ItemsSource is not ObservableCollection<KsRowVm> staged || paint.IsCompleted ||
                    staged.Count != GridViewportOffsets.VisibleItems(grid).Count() + 4 || !grid.IsReadOnly ||
                    ((Button)owner.FindName("PropsButton")).IsEnabled || !staged.SequenceEqual(rows.Take(staged.Count)))
                    throw new Exception("Checked linked first viewport or read-only gate: " + mode);
                string Rendered() => new System.Windows.Documents.TextRange(line.ContentStart, line.ContentEnd).Text;
                var first = Rendered();
                var strip = (Grid)owner.FindName("ActTotalsStrip");
                if (mode == "foreign" ? line.IsVisible : !line.IsVisible ||
                    !new[] { act.Materials, act.Smr, act.Total, signed ? peer.Total : act.Total, 904.67m }
                        .All(amount => first.Contains(Money.Format(amount))) ||
                    !first.Contains((signed ? "20%" : "5%")))
                    throw new Exception($"Exact signed/draft amount not displayed in first frame: {mode}: {first}; " +
                        $"strip={strip.Visibility}/{strip.IsVisible}; line={line.Visibility}/{line.IsVisible}; " +
                        $"inlines={line.Inlines.Count}; owner={type.GetField("_contractId", flags)!.GetValue(owner)}; " +
                        $"native={exact.NativeOwner}; header={footer.Act.ContractId}/{footer.Act.Id}; totals={footer.Totals.Id}; " +
                        $"partial={cursor.IsPartial}; tile visibility={((FrameworkElement)owner.FindName("TilesPanel")).Visibility}");
                if (mode == "cancel") sameOwner = false;
                native.SetResult(rows);
                Program.PumpUntil(() => paint.IsCompleted, "linked KS-2 footer");
                var mounted = paint.GetAwaiter().GetResult();
                if (mode == "cancel")
                {
                    if (mounted is not null || grid.ItemsSource is not null || line.IsVisible || Rendered().Length != 0)
                        throw new Exception("Cancelled linked owner retained the staged totals.");
                    continue;
                }
                if (!ReferenceEquals(mounted, staged) || !staged.SequenceEqual(rows))
                    throw new Exception("Linked footer handoff replaced native rows.");
                Set("_sheet", exact);
                Set("_actId", 101L); Set("_acts", acts); Set("_totals", totals); Set("_building", true);
                type.GetMethod("FillActFooter", flags)!.Invoke(owner, [footer]);
                owner.CompleteOpeningActRows(11, exact, cursor, staged);
                if (mode != "foreign" && (Rendered() != first ||
                    ((TextBlock)owner.FindName("TotalValue")).Text != Money.Format(act.Total)))
                    throw new Exception("Confirmed and staged amounts differ: " + mode);
            }
            finally { host.Close(); }
        }
        Console.WriteLine("KS-2 linked footer: sum/percent/systems/pos, signed/draft, replacement owner excluded, cancel clears.");
    }

    private static void CheckNaturalOpeningBudget(SqlServerActs.ActSheetData sheet, List<KsRowVm> all)
    {
        const int budget = 30;
        // Count all indexer/enumerator accesses: no tail scan or full WPF
        // reprojection before a saved viewport in an unsorted, unfiltered sheet.
        foreach (var (anchor, first, visits) in new (long? Anchor, int First, int Visits)[]
            { (null, 0, budget), (1, 1, 1 + budget), (211, 211, 211 + budget),
              (999999, 0, all.Count), (2595, 2595, all.Count) })
        {
            var counted = new CountedRows<KsRowVm>(all);
            var view = ActsEditorView.PrepareOpeningActView(counted, sheet, [], false, false, false, [],
                CultureInfo.CurrentCulture, budget, anchor is long id ? new ActsEditorView.RowKey(false, id) : null);
            if (counted.Visits != visits || !view.Ordinals.SequenceEqual(
                Enumerable.Range(first, Math.Min(budget, all.Count - first))))
                throw new Exception($"KS: natural prefix did not respect saved position or visit budget ({anchor}, {counted.Visits}).");
        }
    }

    private static void CheckFilteredSortedPassBudget(SqlServerActs.ActSheetData sheet, List<KsRowVm> all)
    {
        const int budget = 30;
        // A selective match, a broad ancestor match with tied WPF sort values,
        // and a missing saved anchor all use the same canonical membership.
        foreach (var (query, property, anchor) in new (string Query, string Property, long? Anchor)[]
            { ("позиция 2", nameof(KsRowVm.Name), 2297),
              ("Раздел", nameof(KsRowVm.QtyByKp), null),
              ("позиция 2", nameof(KsRowVm.Price), 999999) })
        {
            var words = GridSearchQuery.Words(query);
            var sort = new[] { new SortDescription(property, ListSortDirection.Descending) };
            var culture = new CultureInfo("ru-RU");
            var old = new CountedRows<KsRowVm>(all);
            var filter = ActsEditorView.BuildActRowFilter(old, sheet.Systems, words, true, true, false);
            var hierarchyVisits = old.Visits;
            var matches = old.Where(row => filter(row)).ToList();
            var sorted = new System.Windows.Data.ListCollectionView(matches) { Culture = culture };
            using (sorted.DeferRefresh())
                foreach (var descriptor in sort) sorted.SortDescriptions.Add(descriptor);
            var full = sorted.Cast<KsRowVm>().ToList();
            var first = anchor is long id ? Math.Max(0, full.FindIndex(row => !row.IsSection && row.PositionId == id)) : 0;
            var expected = full.Skip(first).Take(budget).ToArray();
            if (expected.Length == 0) throw new Exception("Invalid KS filtered sort fixture.");
            // Reproduce the former post-sort scan of canonical ordinals.
            var wanted = expected.ToHashSet();
            for (var i = 0; wanted.Count != 0; i++) wanted.Remove(old[i]);

            var counted = new CountedRows<KsRowVm>(all);
            var actual = ActsEditorView.PrepareOpeningActView(counted, sheet, words, true, true, false,
                sort, culture, budget, anchor is long top ? new ActsEditorView.RowKey(false, top) : null);
            if (!ReferenceEquals(actual.Culture, culture) ||
                !actual.Ordinals.Select(i => all[i]).SequenceEqual(expected) ||
                all.Any(row => actual.Filter(row) != filter(row)) ||
                counted.Visits != hierarchyVisits || old.Visits - counted.Visits < all.Count)
                throw new Exception($"KS filtered sort: wrong exact page or repeated canonical visits ({old.Visits} -> {counted.Visits}).");
            Console.WriteLine($"KS filtered sort: {all.Count} rows, {old.Visits} -> {counted.Visits} canonical visits ({property}, anchor {anchor}).");
        }

        using var cancellation = new CancellationTokenSource();
        var cancelling = new CountedRows<KsRowVm>(all)
        {
            OnVisit = visits => { if (visits == 700) cancellation.Cancel(); },
        };
        try
        {
            _ = ActsEditorView.PrepareOpeningActView(cancelling, sheet, GridSearchQuery.Words("Раздел"), true, true, false,
                [new SortDescription(nameof(KsRowVm.Name), ListSortDirection.Descending)],
                CultureInfo.CurrentCulture, budget, null, cancellation.Token);
            throw new Exception("KS opening: cancelled filtered projection completed.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token)
        {
            if (cancelling.Visits != 700) throw new Exception("KS opening: filtered projection ignored cancellation.");
        }
    }

    private static void CheckFilteredSortedLegacyOpening(SqlServerActs.ActSheetData sheet, List<KsRowVm> all,
        Dispatcher dispatcher, bool outside=false, long? naturalAnchor=null)
    {
        var owner = new ActsEditorView();
        var window = new Window { Width = 900, Height = 620, Content = owner, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            var grid = (DataGrid)owner.FindName("ActGrid");
            ((Grid)owner.FindName("EditorRoot")).IsEnabled = false;
            var words=GridSearchQuery.Words(outside ? "Раздел" : "позиция 2");
            var projection = ActsEditorView.PrepareOpeningActView(all, sheet, words, !outside, !outside, outside,
                naturalAnchor is null ? [new SortDescription(nameof(KsRowVm.Name), ListSortDirection.Descending)] : [],
                grid.Items.Culture, 50, naturalAnchor is long id ? new ActsEditorView.RowKey(false,id) : null);
            if (!Equals(projection.Culture, grid.Items.Culture ?? CultureInfo.CurrentCulture))
                throw new Exception("КС: неверная культура первого отображения акта.");
            // Independently enumerate the full synthetic one-section fixture. The production
            // opening projection deliberately contains only the bounded initial page.
            var expected = all.Where(row => row.IsSection || (outside
                // The search matches the parent section and reveals every eligible outside-act child.
                ? !row.InAct && row.RestRaw > 0.000001m
                : row.InAct && row.MatchesSearch(words))).ToList();
            if (naturalAnchor is null)
            {
                var sorted = new System.Windows.Data.ListCollectionView(expected)
                    { Culture = CultureInfo.CurrentCulture };
                sorted.SortDescriptions.Add(new SortDescription(nameof(KsRowVm.Name), ListSortDirection.Descending));
                expected = sorted.Cast<KsRowVm>().ToList();
            }
            var first = naturalAnchor is long anchor ? Math.Max(0, expected.FindIndex(r => !r.IsSection && r.PositionId == anchor)) : 0;
            if (!projection.Ordinals.Select(i => all[i]).SequenceEqual(expected.Skip(first).Take(50)))
                throw new Exception("KS: filtered opening did not retain only the exact sorted/anchored page.");
            if (expected.Count <= 100 || !expected.Any(row => row.IsSection) ||
                expected.Any(row => !row.IsSection && (outside ? row.InAct || row.RestRaw<=0.000001m : !row.MatchesSearch(words))))
                throw new Exception("КС: projected filter must include exact matching leaves and their ancestor section.");
            var paint = owner.OfferActGridAsync(11, sheet, null, all, () => true, () => true,
                () => Task.FromResult<IReadOnlyList<KsRowVm>>(all), "revision-legacy", 10, projection, () => true);
            if (grid.ItemsSource is not ObservableCollection<KsRowVm> source || source.Count == 0 ||
                source.Count >= expected.Count || !grid.Items.Cast<KsRowVm>().SequenceEqual(expected.Skip(first).Take(source.Count)) ||
                naturalAnchor is not null && source.Count != GridViewportOffsets.VisibleItems(grid).Count() + 4 ||
                !grid.IsReadOnly || grid.CanUserSortColumns)
                throw new Exception("КС: first sorted and filtered frame differs from the exact complete view.");
            var selected = grid.Items.Cast<KsRowVm>().First(row => !row.IsSection);
            var cell = new DataGridCellInfo(selected, grid.Columns[2]);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            var frame = new DispatcherFrame();
            _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            var mounted = paint.GetAwaiter().GetResult();
            if (!ReferenceEquals(mounted, source) || !source.SequenceEqual(all) ||
                !grid.Items.Cast<KsRowVm>().SequenceEqual(expected) || !grid.SelectedCells.Contains(cell))
                throw new Exception("КС: projection did not retain the canonical complete source and selected row.");
            owner.CompleteOpeningActRows(11, sheet, null, mounted, "revision-legacy");
            if (!ReferenceEquals(grid.ItemsSource, source)) throw new Exception("КС: fenced legacy handoff replaced its rows.");
        }
        finally { window.Close(); }
    }

    private static void CheckSameActGroups()
    {
        SqlServerActs.ActSheetRow P(long id, long system, string name, string unit, decimal now, decimal price, bool extra=false) =>
            new(id,system,id.ToString(),name,unit,10m,price,0m,extra,"",id,now,"",price,0m,0m,0m,false);
        var sheet=new SqlServerActs.ActSheetData([new(1,"А",false,0),new(2,"Б",false,0)],
            [P(1,1,"Клапан","шт",2m,3m),P(2,2," клапан ","ШТ",-1m,5m),P(3,2,"Клапан","м",1m,4m),P(4,1,"Клапан","шт",1m,10m,true)],
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,"");
        var rows=ActsEditorView.PrepareActGridRows(sheet,null,false,default);
        KsRowVm R(long id)=>rows.Single(row=>!row.IsSection && row.PositionId==id);
        var groups=ActsEditorView.BuildActSameGroups(rows,sheet,null)!;
        var header=groups[R(1)];
        if(groups.Count!=4 || !ReferenceEquals(header,groups[R(2)]) || ReferenceEquals(header,groups[R(3)]) ||
            ReferenceEquals(header,groups[R(4)]) || groups[R(3)].Key is not null || groups[R(4)].Key is not null ||
            header.Key!=MaterialsMerge.IdentityKey("Клапан","шт") ||
            !header.Totals.Contains(Money.Format(1m)))
            throw new Exception("КС: одинаковые позиции должны использовать точный общий ключ, реальные строки и исходные суммы.");
        var original=header.Totals;
        var first=R(1).BeginQuantityPreview("это не число","не денежная строка",(4m,6m,12m));
        header.Refresh(R(1));
        if(!header.Totals.Contains(Money.Format(7m)) || R(1).NowValue!=2m || R(1).AmountRaw!=6m)
            throw new Exception("КС: ожидаемые итоги группы должны брать принятые native числа, не текст, не менять подтверждённые строки.");
        var second=R(1).BeginQuantityPreview("5",null,(5m,5m,15m));
        R(1).CompleteQuantityPreview(first,PendingCellOutcome.Rejected);header.Refresh(R(1));
        if(!header.Totals.Contains(Money.Format(10m)))throw new Exception("КС: поздний отказ снял новый токен.");
        R(1).CompleteQuantityPreview(second,PendingCellOutcome.Confirmed);header.Refresh(R(1));
        if(!header.Totals.Contains(Money.Format(10m)))throw new Exception("КС: подтверждение потеряло числовой прогноз до readback.");
        R(1).WithdrawQuantityPreview();header.Refresh(R(1));
        if(header.Totals!=original)throw new Exception("КС: неизвестный COMMIT не вернул подтверждённый итог группы.");
        var draft=R(1).BeginQuantityPreview("999","999");header.Refresh(R(1));
        if(header.Totals!=original)throw new Exception("КС: неподанный черновик изменил группу.");
        R(1).CompleteQuantityPreview(draft,PendingCellOutcome.Rejected);header.Refresh(R(1));
        R(1).NowValue=4m; R(1).LeftRaw=6m; R(1).AmountRaw=12m;
        header.Refresh(R(1));
        if(header.Totals==original || !header.Totals.Contains(Money.Format(7m)))
            throw new Exception("КС: итоги группы не следуют актуальному объёму и сумме строки.");
        var filtered=ActsEditorView.BuildActSameGroups(rows,sheet,item=>item is KsRowVm row && row.SystemId==1)!;
        if(filtered.Count!=2 || filtered[R(1)].Key is not null || filtered.ContainsKey(R(2)) ||
            ActsEditorView.BuildActSameGroups(rows.Concat([R(1)]).ToArray(),sheet,null) is not null)
            throw new Exception("КС: группировка нарушила точный состав фильтра либо приняла дублированную физическую строку.");
    }

    private static void CheckOutsideActFilters()
    {
        SqlServerActs.ActSheetRow P(long id,long system,string name,decimal rest,long? line=null,decimal now=0m,bool extra=false) =>
            new(id,system,id.ToString(),name,"шт",10m,1m,0m,extra,"",line,now,"",1m,0m,10m-rest,0m,false);
        var sheet=new SqlServerActs.ActSheetData([new(10,"Родитель",false,0),new(11,"Подраздел",true,10),new(12,"Закрытый раздел",false,0)],
            [P(1,11,"Насос первый",10m),P(2,11,"Насос частичный",10m,102,2m),P(3,11,"Насос нулевой",10m,103),
             P(4,11,"Насос корректировка",0m,104,-1m),P(5,12,"Насос закрытый",0m),P(6,12,"Насос превышение",-1m),
             P(7,12,"Насос порог",0.000001m),P(8,11,"Насос малый",0.000002m),P(9,11,"Клапан",4m),P(13,11,"Насос вне сметы",10m,113,1m,true)],
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,"");
        var source=new ObservableCollection<KsRowVm>(ActsEditorView.PrepareActGridRows(sheet,null,false,default));
        void Expect(IEnumerable<KsRowVm> visible,params long[] ids)
        {
            if(!visible.Where(r=>!r.IsSection).Select(r=>r.PositionId).Order().SequenceEqual(ids.Order()))
                throw new Exception("КС: неверный состав видимых позиций вне акта.");
        }
        var Rest=ActsEditorView.BuildActRowFilter(source,sheet.Systems,[],false,true,false);
        Expect(source.Where(r=>Rest(r)),1,2,3,4,8,9,13);
        var outside=ActsEditorView.BuildActRowFilter(source,sheet.Systems,GridSearchQuery.Words("насос"),false,false,true);
        Expect(source.Where(r=>outside(r)),1,8);
        if(!source.Where(r=>r.IsSection && outside(r)).Select(r=>r.SystemId).Order().SequenceEqual(new long[]{10,11}))
            throw new Exception("КС: фильтр вне акта потерял родителей или показал чужой раздел.");
        // Same named system/subsystem subtree as KP; still obey quantity modes.
        Predicate<object> SystemSearch(string query,bool onlyAct,bool rest,bool outside)=>
            ActsEditorView.BuildActRowFilter(source,sheet.Systems,GridSearchQuery.Words(query),onlyAct,rest,outside);
        var system=SystemSearch("подраздел",false,false,false);
        Expect(source.Where(r=>system(r)),1,2,3,4,8,9,13);
        var systemOutside=SystemSearch("родитель",false,false,true);
        Expect(source.Where(r=>systemOutside(r)),1,8,9);
        var systemInAct=SystemSearch("подраздел",true,false,false);
        Expect(source.Where(r=>systemInAct(r)),2,3,4,13);
        var systemRest=SystemSearch("родитель",false,true,false);
        Expect(source.Where(r=>systemRest(r)),1,2,3,4,8,9,13);
        var splitWords=SystemSearch("подраздел насос",false,false,false);
        Expect(source.Where(r=>splitWords(r)));
        var unordered=source.Reverse().ToArray();
        var shuffled=ActsEditorView.BuildActRowFilter(unordered,sheet.Systems,GridSearchQuery.Words("родитель"),false,false,true);
        Expect(unordered.Where(r=>shuffled(r)),1,8,9);
        if(!unordered.Where(r=>r.IsSection && shuffled(r)).Select(r=>r.SystemId).Order().SequenceEqual(new long[]{10,11}))
            throw new Exception("КС: поиск по системе зависит от порядка её строк.");
        var owner=new ActsEditorView();
        var window=new Window {Width=1000,Height=620,Content=owner,ShowInTaskbar=false};
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        void Set(string name,object value)=>typeof(ActsEditorView).GetField(name,flags)!.SetValue(owner,value);
        void Call(string name,params object?[] args)=>typeof(ActsEditorView).GetMethod(name,flags)!.Invoke(owner,args);
        try
        {
            window.Show();
            Set("_sheet",sheet); Set("_rows",source); Set("_connectionString","synthetic"); Set("_contractId",2);
            Set("_actId",10L); Set("_publishedActId",10L); Set("_actLoadGeneration",11L);
            var grid=(DataGrid)owner.FindName("ActGrid");
            var editor=(Grid)owner.FindName("EditorRoot");
            editor.Visibility=Visibility.Visible; editor.IsEnabled=true; grid.ItemsSource=source;
            window.UpdateLayout();
            var inAct=(ToggleButton)owner.FindName("OnlyActToggle");
            var rest=(ToggleButton)owner.FindName("OnlyRestToggle");
            var outOfAct=(ToggleButton)owner.FindName("OnlyRestOutsideToggle");
            var search=(TextBox)owner.FindName("SearchBox");
            inAct.IsChecked=true; rest.IsChecked=true;
            Expect(grid.Items.OfType<KsRowVm>(),2,3,4,13); // preserve old independent toggles
            outOfAct.IsChecked=true;
            if(inAct.IsChecked==true || rest.IsChecked==true) throw new Exception("КС: противоречивые фильтры.");
            Expect(grid.Items.OfType<KsRowVm>(),1,8,9);
            search.Text="родитель";
            // Toggle to the old mode and back, applying the pending text via
            // the normal shared filter path without waiting for a timer.
            rest.IsChecked=true;
            Expect(grid.Items.OfType<KsRowVm>(),1,2,3,4,8,9,13);
            outOfAct.IsChecked=true;
            Expect(grid.Items.OfType<KsRowVm>(),1,8,9);
            search.Text="насос";
            rest.IsChecked=true;
            if(outOfAct.IsChecked==true) throw new Exception("КС: обычные остатки оставили фильтр вне акта.");
            Expect(grid.Items.OfType<KsRowVm>(),1,2,3,4,8,13);
            outOfAct.IsChecked=true;
            Expect(grid.Items.OfType<KsRowVm>(),1,8);
            var all=(Button)owner.FindName("AllPositionsButton");
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(search.Text!="насос" || inAct.IsChecked==true || rest.IsChecked==true || outOfAct.IsChecked==true)
                throw new Exception("КС: Все не сбрасывает три фильтра, сохраняя поиск.");
            Expect(grid.Items.OfType<KsRowVm>(),1,2,3,4,5,6,7,8,13);
            outOfAct.IsChecked=true;
            inAct.IsChecked=true;
            if(outOfAct.IsChecked==true) throw new Exception("КС: В акте оставил фильтр вне акта.");
            outOfAct.IsChecked=true;
            var survivor=source.Single(r=>r.PositionId==8);
            var marked=source.Single(r=>r.PositionId==1);
            var selected=new DataGridCellInfo(survivor,grid.Columns[2]);
            grid.CurrentCell=selected;
            if(!grid.SelectedCells.Contains(selected)) grid.SelectedCells.Add(selected);
            Call("RememberActViewport");
            // Quantity preview can set InAct before the native readback; use the
            // actual post-readback membership refresh, not its old HashSet.
            marked.InAct=true;
            Call("RefreshQuantityFilterIfNeeded");
            Expect(grid.Items.OfType<KsRowVm>(),8);
            if(!ReferenceEquals(grid.ItemsSource,source) || !grid.SelectedCells.Contains(selected) ||
                !ReferenceEquals(grid.CurrentCell.Item,survivor))
                throw new Exception("КС: сверка остатка потеряла выбранную соседнюю строку.");
            rest.IsChecked=true;
            var other=new DataGridCellInfo(marked,grid.Columns[2]);
            grid.CurrentCell=other;
            if(!grid.SelectedCells.Contains(other)) grid.SelectedCells.Add(other);
            Call("RestoreActViewport",11L);
            if(!ReferenceEquals(grid.CurrentCell.Item,marked)) throw new Exception("КС: якорь старого фильтра восстановлен в другом режиме.");
            // All selected during a busy queue is applied at the existing
            // safe readback, not left as the old membership until another edit.
            outOfAct.IsChecked=true; search.Clear();
            Expect(grid.Items.OfType<KsRowVm>(),8,9);
            Set("_inSave",true);
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(grid.Items.OfType<KsRowVm>(),8,9);
            Call("RefreshQuantityFilterIfNeeded");
            Expect(grid.Items.OfType<KsRowVm>(),1,2,3,4,5,6,7,8,9,13);
            Set("_inSave",false);
        }
        finally {window.Close();}
    }

    private static void CheckReadOnlyOpening(List<KsRowVm> all)
    {
        foreach (var replace in new[] { false, true })
        {
            var grid = new DataGrid { RowHeight = 27, IsReadOnly = true, CanUserAddRows = false };
            var window = new Window { Width = 800, Height = 500, Content = grid, ShowInTaskbar = false };
            try
            {
                window.Show(); window.UpdateLayout();
                var paint = OpeningGridRows.BindReadOnly(grid, all, () => true, window.ActualHeight);
                if (grid.ItemsSource is not ObservableCollection<KsRowVm> source || source.Count == 0 || source.Count > 40)
                    throw new Exception("Auxiliary read-only grid did not mount a measured actual viewport.");
                var selected = source[3];
                grid.SelectedItem = selected;
                var replacement = new ObservableCollection<KsRowVm>(all.TakeLast(2));
                if (replace) source.CollectionChanged += (_, _) => grid.ItemsSource = replacement;
                Program.PumpUntil(() => paint.IsCompleted, "auxiliary exact row handoff");
                var result = paint.GetAwaiter().GetResult();
                if (replace ? result is not null || !ReferenceEquals(grid.ItemsSource, replacement) :
                    !ReferenceEquals(result, source) || !source.SequenceEqual(all) || !ReferenceEquals(grid.SelectedItem, selected))
                    throw new Exception("Auxiliary read-only opening replaced selection or an obsolete owner's source.");
            }
            finally { window.Close(); }
        }
    }

    private static void CheckRememberColdActViewport(SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor cursor,
        Dispatcher dispatcher)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var owner = new ActsEditorView();
        var window = new Window { Width = 900, Height = 620, Content = owner, ShowInTaskbar = false };
        FieldInfo Field(string name) => typeof(ActsEditorView).GetField(name, flags)!;
        void Call(string name, params object?[] args) => typeof(ActsEditorView).GetMethod(name, flags)!.Invoke(owner, args);
        try
        {
            window.Show(); window.UpdateLayout();
            Field("_connectionString").SetValue(owner, "synthetic");
            Field("_contractId").SetValue(owner, 2);
            Field("_actLoadGeneration").SetValue(owner, 11L);
            Field("_loadingAct").SetValue(owner, true);
            var grid = (DataGrid)owner.FindName("ActGrid");
            var editor = (Grid)owner.FindName("EditorRoot");
            editor.IsEnabled = false;
            var exact = sheet with { NativeOwner = (2, 10) };
            var all = ActsEditorView.PrepareActGridRows(exact, null, false, default);
            var native = new TaskCompletionSource<IReadOnlyList<KsRowVm>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var current = true;
            var paint = owner.OfferActGridAsync(11, exact, cursor, all.Take(50).ToArray(),
                () => current, () => current, () => native.Task);
            var source = (ObservableCollection<KsRowVm>)grid.ItemsSource;
            var held = source[4];
            var cell = new DataGridCellInfo(held, grid.Columns[2]);
            grid.UnselectAllCells();
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            grid.ScrollIntoView(held);
            window.UpdateLayout();
            var pixel=A1359ViewportWitness.Arm(grid,held,cell.Column,"KS","remembered-cold-return",false);
            Call("RememberActViewport");
            var saved = (IDictionary)Field("_actViewports").GetValue(owner)!;
            var key = saved.Keys.Cast<object>().Single();
            if ((long)key.GetType().GetProperty("Act")!.GetValue(key)! != 10L)
                throw new Exception("КС: the cold prefix was not remembered under its exact native act.");
            Field("_contractId").SetValue(owner, 3);
            Call("RememberActViewport");
            if (saved.Count != 1) throw new Exception("КС: a stale cold prefix was remembered for a foreign document.");
            Field("_contractId").SetValue(owner, 2);
            current = false;
            native.SetResult(all);
            var frame = new DispatcherFrame();
            _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            if (paint.GetAwaiter().GetResult() is not null || grid.ItemsSource is not null)
                throw new Exception("КС: old prefix survived its cancelled visit.");

            // Returning to the same act uses fresh canonical row objects. The
            // remembered composite identity must not select the section with
            // the same numeric ID or a row from the old collection.
            Field("_actLoadGeneration").SetValue(owner, 12L);
            Field("_loadingAct").SetValue(owner, false);
            Field("_actId").SetValue(owner, 10L);
            Field("_publishedActId").SetValue(owner, 10L);
            Field("_sheet").SetValue(owner, exact);
            var fresh = new ObservableCollection<KsRowVm>(ActsEditorView.PrepareActGridRows(exact, null, false, default));
            Field("_rows").SetValue(owner, fresh);
            editor.Visibility = Visibility.Visible;
            editor.IsEnabled = true;
            grid.ItemsSource = fresh;
            window.UpdateLayout();
            var unrelated = new DataGridCellInfo(fresh[9], cell.Column);
            grid.CurrentCell = unrelated;
            if (!grid.SelectedCells.Contains(unrelated)) grid.SelectedCells.Add(unrelated);
            Call("RestoreActViewport", 12L);
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (grid.CurrentCell.Item is not KsRowVm restored || ReferenceEquals(restored, held) ||
                restored.IsSection || restored.PositionId != held.PositionId ||
                grid.SelectedCells.Count != 1 ||
                !grid.SelectedCells.Any(selected => ReferenceEquals(selected.Item, restored) && selected.Column == cell.Column) ||
                !GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, restored)))
                throw new Exception("КС: returning lost the cold prefix's selected cell or row anchor.");
            pixel?.Verify(restored,"remembered-cold-return",sameSource:false,item=>item is KsRowVm row ?
                $"{row.IsSection}:{row.PositionId}" : null);
        }
        finally { window.Close(); }
    }

    private sealed class CountedRows<T>(IReadOnlyList<T> rows) : IReadOnlyList<T>
    {
        internal int Visits;
        internal Action<int>? OnVisit;
        public int Count => rows.Count;
        public T this[int i] { get { Visits++; OnVisit?.Invoke(Visits); return rows[i]; } }
        public IEnumerator<T> GetEnumerator()
        {
            for (var i = 0; i < Count; ++i) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void CheckOpeningOwner(SqlServerActs.ActSheetData sheet)
    {
        var day=new DateTime(2026,12,24);
        var exact=sheet with {NativeOwner=(2,10)};
        foreach(var signed in new[]{false,true})
        {
            var detail=new SqlServerActs.ActDetails(10,2,"1",day,day,day,signed,false,0,0,0,false,"sum");
            var act=new SqlServerActs.ActInfo(10,"1",day,day,day,signed,2600,100m,2);
            bool Offer(SqlServerActs.ActSheetData rows,SqlServerActs.ActDetails? header,params SqlServerActs.ActInfo[] list)=>
                ActsEditorView.ReadOpeningActMember(2,10,rows,header,list,true,false).CheckedOwner;
            if(!Offer(exact,detail,act) || Offer(sheet,detail,act) || Offer(exact,null,act) || Offer(exact,detail) ||
                Offer(exact,detail with {Signed=!signed},act) || Offer(exact,detail with {Id=11},act) ||
                Offer(exact with {NativeOwner=(3,10)},detail,act) || Offer(exact,detail with {ContractId=3},act) ||
                Offer(exact,detail,act with {ContractId=3}) || Offer(exact,detail,act,act))
                throw new Exception("КС: a signed or draft prefix must match the exact current act owner and signature.");
        }
    }

    private static void CheckOpeningMemberPass(SqlServerActs.ActSheetData sheet)
    {
        const int count = 2500, id = 2137, contractId = 7;
        var day = new DateTime(2026, 12, 24);
        var acts = Enumerable.Range(1, count).Select(i => new SqlServerActs.ActInfo(
            i, i.ToString(), day, day, day, i % 2 == 0, 2600, 23.45m, contractId,
            Materials: 19.17m, Smr: 3.28m, Transport: 1m)).ToArray();
        var act = acts[id - 1];
        var details = new SqlServerActs.ActDetails(id, contractId, act.Number, day, day, day, act.Signed,
            false, act.Smr, act.Transport, act.Pnr, false, "sum");
        var exact = sheet with { NativeOwner = (contractId, id) };
        var counted = new CountedRows<SqlServerActs.ActInfo>(acts);
        // Overview's immutable expected record is equal but not the SQL member instance.
        var expected = act with { };
        var old = new CountedRows<SqlServerActs.ActInfo>(acts);
        if (old.SingleOrDefault(a => a.Id == id) != expected ||
            old.Where(a => a.Id == id).Take(2).ToArray().Length != 1)
            throw new Exception("Invalid one-member control fixture.");
        var totals = new ContractTotals(contractId, "dop", "", 0m, 100000m, 10000m, 110000m, 110000m, 0m, 2600);
        var previous = ActsEditorView.ActFooter.For(old, old.First(a => a.Id == id), totals);
        var opening = ActsEditorView.ReadOpeningActMember(contractId, id, exact, details, counted, true, true);
        if (!opening.CheckedOwner || opening.Selected != expected ||
            !ReferenceEquals(opening.Selected, act) || ReferenceEquals(opening.Selected, expected) || counted.Visits != count)
            throw new Exception("KS opening: expected one unique member from the loaded snapshot, in one pass.");
        var footer = ActsEditorView.ActFooter.For(counted, opening.Selected!, totals);
        if (footer != (previous with { Source = counted }) || counted.Visits != count * 2 ||
            old.Visits != count * 3 + id)
            throw new Exception($"KS opening: footer changed or extra member scan ({old.Visits} -> {counted.Visits}).");

        var duplicate = ActsEditorView.ReadOpeningActMember(contractId, id, exact, details,
            acts.Append(act with { ContractId = 8 }).ToArray(), true, true);
        var stale = ActsEditorView.ReadOpeningActMember(contractId, id, exact, details,
            acts.Select(a => a.Id == id ? a with { Total = a.Total + 1m } : a).ToArray(), true, true);
        var wrongOwner = ActsEditorView.ReadOpeningActMember(contractId, id, sheet, details, counted, true, true);
        var fallbackOnly = new CountedRows<SqlServerActs.ActInfo>(acts);
        var fallback = ActsEditorView.ReadOpeningActMember(contractId, id, sheet, details, fallbackOnly, true, false);
        var legacy = ActsEditorView.ReadOpeningActMember(contractId, id, sheet, details, acts, false, false);
        if (duplicate.Selected is not null || duplicate.CheckedOwner || stale.Selected == expected ||
            !stale.CheckedOwner || wrongOwner.CheckedOwner || !ReferenceEquals(wrongOwner.Selected, act) ||
            fallback.Selected is not null || fallback.CheckedOwner || fallbackOnly.Visits != 0 ||
            !legacy.CheckedOwner || !ReferenceEquals(legacy.Selected, act))
            throw new Exception("KS opening: duplicate/stale/foreign member or fallback changed.");

        using var cancellation = new CancellationTokenSource();
        var cancelling = new CountedRows<SqlServerActs.ActInfo>(acts)
        {
            OnVisit = visits => { if (visits == 900) cancellation.Cancel(); },
        };
        try
        {
            _ = ActsEditorView.ReadOpeningActMember(contractId, id, exact, details, cancelling, true, true, cancellation.Token);
            throw new Exception("KS opening: cancelled member lookup completed.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token)
        {
            if (cancelling.Visits != 900) throw new Exception("KS opening: lookup ignored cancellation.");
        }
        Console.WriteLine($"KS opening member and footer: {count} acts, {old.Visits} -> {count * 2} row visits; exact instance, duplicate, stale and cancel checked.");
    }

    private static void CheckScopedExtraDeleteReentry(SqlServerActs.ActSheetData sheet)
    {
        // Real detached WPF command handler. Every callback refuses before the basis read;
        // no connection, modal confirmation or native SQL is involved in this admission test.
        var savedEmpty = sheet.Positions[0] with
        {
            OutOfKp = true, QtyByKp = 0m, ClosedByOthers = 0m, LineQty = 0m,
            NativeLineBits = (0L, BitConverter.DoubleToInt64Bits(12.31), 0L)
        };
        var row = ActsEditorView.PrepareActGridRows(sheet with { Positions = [savedEmpty] }, null, false, default)
            .Single(candidate => !candidate.IsSection && candidate.OutOfKp);
        if (!row.InAct || row.PositionId != savedEmpty.PositionId)
            throw new Exception("KS saved-empty regression fixture lost its exact displayed line.");
        var owner = new ActsEditorView();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var method = typeof(ActsEditorView).GetMethod("DeleteScopedExtraAsync", flags)!;
        var target = Activator.CreateInstance(method.GetParameters()[1].ParameterType,
            flags | BindingFlags.Public, null,
            ["", 7, 11L, "", 0L, 0L, null, null, null, null, default(DateTime)], null)!;
        Task Invoke(Func<bool> current) => (Task)method.Invoke(owner, [row, target, current])!;

        var outer = 0;
        var nested = 0;
        bool innerCompleted = false;
        var first = Invoke(() =>
        {
            ++outer;
            innerCompleted = Invoke(() => { ++nested; return false; }).IsCompletedSuccessfully;
            return false;
        });
        if (!first.IsCompletedSuccessfully || !innerCompleted || outer != 1 || nested != 0)
            throw new Exception($"KS extra delete preparation reentered: outer={outer}, nested={nested}.");

        var fresh = 0;
        var stale = Invoke(() => { ++fresh; return false; });
        var error = Invoke(() => { ++fresh; throw new InvalidOperationException("synthetic refused selection"); });
        var retry = Invoke(() => { ++fresh; return false; });
        if (!stale.IsCompletedSuccessfully || !error.IsCompletedSuccessfully || !retry.IsCompletedSuccessfully || fresh != 3)
            throw new Exception($"KS extra delete preparation did not release after refusal/error: {fresh} of 3 callbacks.");
        Console.WriteLine("KS extra delete preparation: nested callback=0; fresh refusal/error/retry=3/3 (detached WPF, no SQL).");
    }

    private static void CheckExtraPresence(SqlServerActs.ActSheetRow[] positions)
    {
        void Check(IEnumerable<SqlServerActs.ActSheetRow> source, bool manual, bool hasExtra, int expectedVisits)
        {
            var numbered = KsActSheetProjection.NumberLoadedRows([(1L, "Раздел", 0L)], source.ToList(), manual, default);
            var counted = new CountedRows<SqlServerActs.ActSheetRow>(numbered.Rows);
            var sheet = new SqlServerActs.ActSheetData([new(1, "Раздел", false, 0)], counted,
                numbered.RefNumbers, numbered.RefDisplay, manual, "");
            if (ActsEditorView.HasExtraInNumberedSheet(sheet) != hasExtra || counted.Visits != expectedVisits)
                throw new Exception($"КС: неверная проверка дополнительных позиций (пройдено {counted.Visits}).");
        }
        foreach (var manual in new[] { false, true })
        {
            Check(positions, manual, false, 0); // Full native map: no second 2600-row pass.
            Check(positions.Append(positions[0]), manual, false, positions.Length + 1);
            Check(positions.Append(positions[0] with { OutOfKp = true }), manual, true, positions.Length + 1);
        }
    }
}
