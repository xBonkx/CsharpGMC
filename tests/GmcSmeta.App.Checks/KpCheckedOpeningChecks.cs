using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class KpCheckedOpeningChecks
{

    // This opt-in uses the already mounted, private linked-KP test window.
    // The held native-shaped read has no SQL connection or writer authority.
    // Keep the older detached matrix unchanged for its original consumers.
    internal static void RunMounted(EstimateView owner)
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("A1318 requires private desktop and no SQL target.");

        var grid = (DataGrid)owner.FindName("EstimateGrid");
        var search = (TextBox)owner.FindName("EstimateSearch");
        var window = System.Windows.Window.GetWindow(grid);
        const System.Reflection.BindingFlags members = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        object? State(string field) => typeof(EstimateView).GetField(field, members)!.GetValue(owner);
        void Need(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("A1318 " + reason);
        }
        void Pump(Task task, string phase)
        {
            Program.PumpUntil(() => task.IsCompleted, "A1318 " + phase);
            task.GetAwaiter().GetResult();
        }
        void Layout()
        {
            window!.UpdateLayout();
            grid.UpdateLayout();
            owner.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            window.UpdateLayout();
        }
        Need(window is { IsVisible: true } && grid.IsLoaded && grid.IsVisible && search.IsLoaded &&
            ReferenceEquals(System.Windows.Window.GetWindow(search), window), "actual mounted KP window required");

        Program.PumpUntil(() => State("_refreshing") is false && State("_reloadCancellation") is null,
            "A1318 closed offline opener");
        var queue = State("_scopedQueue");
        var readCursor = State("_scopedCursor");
        var history = State("_scopedUndo") as System.Collections.IList;
        int originalHistory = history?.Count ?? 0;
        void NoWrite()
        {
            Need(!owner.HasUnsettledCacheWrites && State("_estimate") is null &&
                State("_rows") is IReadOnlyCollection<EditableEstimateRow> rows && rows.Count == 0 &&
                ReferenceEquals(State("_scopedQueue"), queue) && ReferenceEquals(State("_scopedCursor"), readCursor) &&
                ReferenceEquals(State("_scopedUndo"), history) && (history?.Count ?? 0) == originalHistory,
                "read-only fixture changed document, accepted queue, cursor or history");
        }
        var originalReadOnly = grid.IsReadOnly;
        var originalSort = grid.CanUserSortColumns;
        bool a1252 = Environment.GetEnvironmentVariable("GMC_A1252_VIEWPORT_MATRIX") == "1";
        bool originalWrap = NameWrapPreference.Current.IsEnabled;
        if (a1252) Need(EstimateUiSettings.CheckProfileDirectory is not null, "A1252 private preferences required");
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
        try
        {
            foreach (var mode in a1252 ?
                new[] { "height-auto", "height-fixed", "latest-filter", "latest-clear", "source-callback-clear", "retired-owner", "replacement", "navigation" } :
                new[] { "latest-filter", "latest-clear", "source-callback-clear", "retired-owner", "replacement", "navigation" })
            {
                search.Clear();
                bool heightTail = mode is "height-auto" or "height-fixed";
                bool fixedHeight = a1252 && mode is ("latest-clear" or "height-fixed");
                if (a1252) NameWrapPreference.Current.SetEnabled(!fixedHeight);
                Layout();
                Need(grid.ItemsSource is null && State("_initialEstimateOpening") is null && grid.IsVisible &&
                    Equals(State("_visibleEstimateMode"), "estimate"), mode + " previous opening was not retired");
                var raw = Enumerable.Range(1, 2601).Select(i =>
                    new EstimateRow(RowKind.Position, 1, i - 1, i, false, i.ToString(),
                        a1252 && i == 1 ? $"P{i}\nA long wrapped position name for the actual opening row" : $"P{i}", "u",
                        2m, 12.31m, 24.62m, null, false, "") { SystemId = 1 }).ToArray();
                var doc = new EstimateDocument(1, "KP", "", "", "", "", 22m, false, false, "", 1,
                    raw.Length, raw, raw, new ContractTotals(1, "kp", "", 22m, 0m, 0m, 0m, 0m, 0m, 0));
                var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
                var budget = OpeningGridRows.MeasuredViewportBudget(grid);
                Need(budget > 4 && budget < 80, mode + " measured initial viewport unavailable");
                var offered = new EstimateRowViewIndex.OpeningPrefix(raw,
                    EstimateRowViewIndex.PrepareInitialViewport(raw, new HashSet<int>(), new HashSet<int>(), true, budget, default), true);
                var read = new TaskCompletionSource<IReadOnlyList<EditableEstimateRow>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                bool current = true;
                int completeCalls = 0, mountCallbacks = 0;
                EstimateGridRowUpdates.BatchRows<EditableEstimateRow>? callbackSource = null;
                EditableEstimateRow[] callbackRows = [];
                int callbackChanges = 0;
                System.Collections.Specialized.NotifyCollectionChangedEventHandler callbackChange = (_, _) => callbackChanges++;
                var textEvents = new List<string>();
                TextChangedEventHandler changed = (_, _) => textEvents.Add(search.Text);
                var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                    ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
                EventHandler mounted = (_, _) =>
                {
                    if (mode != "source-callback-clear" || grid.ItemsSource is not
                        EstimateGridRowUpdates.BatchRows<EditableEstimateRow> actual || mountCallbacks != 0) return;
                    mountCallbacks++;
                    callbackSource = actual;
                    Need(!read.Task.IsCompleted && completeCalls == 0 &&
                        grid.IsReadOnly && !grid.CanUserSortColumns && actual.Count == budget &&
                        actual.SequenceEqual(offered.Rows.Take(actual.Count), ReferenceEqualityComparer.Instance),
                        mode + " source notification was not the actual measured-bound read-only prefix");
                    callbackRows = actual.ToArray();
                    actual.CollectionChanged += callbackChange;
                    // Synchronous ItemsSource listeners may change the query
                    // before the opening worker is even awaited. No fake view
                    // flag or detached source is substituted for TextChanged.
                    search.Text = "P1";
                    search.Text = "P5";
                    search.Clear();
                    Need(ReferenceEquals(grid.ItemsSource, actual) && callbackChanges == 0 &&
                        actual.SequenceEqual(callbackRows, ReferenceEqualityComparer.Instance),
                        mode + " query callbacks changed/replaced the actual mounted prefix");
                };
                search.TextChanged += changed;
                descriptor.AddValueChanged(grid, mounted);
                Task paint;
                var openingClock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    paint = owner.ShowInitialEstimateViewportAsync(7, doc, cursor, offered.Rows,
                        () => current && search.Text.Length == 0,
                        () => current && search.Text.Length == 0,
                        () => { completeCalls++; return read.Task; },
                        () => current, measuredPrefix: budget);
                }
                finally
                {
                    descriptor.RemoveValueChanged(grid, mounted);
                }
                try
                {
                    Layout();
                    Need(grid.ItemsSource is EstimateGridRowUpdates.BatchRows<EditableEstimateRow> &&
                        grid.IsReadOnly && !grid.CanUserSortColumns, mode + " first mounted guarded source missing");
                    var source = (EstimateGridRowUpdates.BatchRows<EditableEstimateRow>)grid.ItemsSource;
                    var visible = GridViewportOffsets.VisibleItems(grid).OfType<EditableEstimateRow>().Count();
                    // Normal openings must exercise the actual post-layout trim.
                    // A synchronous ItemsSource query changes ownership before
                    // Complete can trim: preserve the exact already mounted
                    // measured-bound references rather than ending that view.
                    bool beforeTrim = mode == "source-callback-clear";
                    Need(visible > 0 && source.Count >= visible && source.Count <= budget &&
                        source.SequenceEqual(offered.Rows.Take(source.Count), ReferenceEqualityComparer.Instance) &&
                        (beforeTrim ? source.Count == budget && mountCallbacks == 1 && completeCalls == 0 &&
                            ReferenceEquals(source, callbackSource) && callbackChanges == 0 &&
                            source.SequenceEqual(callbackRows, ReferenceEqualityComparer.Instance) :
                            source.Count <= visible + 4),
                        mode + $" viewport witness failed: visible={visible} prefix={source.Count} budget={budget} before_trim={beforeTrim}");
                    Need(!read.Task.IsCompleted && (mode == "source-callback-clear" ?
                        mountCallbacks == 1 && completeCalls == 0 && ReferenceEquals(callbackSource, source) :
                        mountCallbacks == 0 && completeCalls == 1), mode + " held read or mount callback not exercised");
                    if (a1252 && (heightTail || mode is ("latest-filter" or "latest-clear")))
                    {
                        var bound = OpeningGridRows.RowHeightBound(grid);
                        var longRow = source.Single(row => row.Id == 1);
                        var physical = grid.ItemContainerGenerator.ContainerFromItem(longRow) as DataGridRow;
                        Need(grid.IsVisible && AdaptiveGridRowHeight.GetEnabled(grid) &&
                            !AdaptiveGridRowHeight.GetAutoForWrappedValues(grid) && physical is { IsLoaded: true } &&
                            GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, longRow)) &&
                            (fixedHeight ? double.IsFinite(grid.RowHeight) && grid.RowHeight > 0 &&
                                Math.Abs(physical!.ActualHeight - bound) <= 1 && source.Count == budget :
                                double.IsNaN(grid.RowHeight) && physical!.ActualHeight > bound + 1 &&
                                source.Count < budget && source.Count == visible + 4),
                            $"A1252 actual KP height/prefix mode={mode} row={physical?.ActualHeight:F1} bound={bound:F1} budget={budget} shown={visible} prefix={source.Count}");
                        Console.WriteLine($"A1252_KP_FIRST height={(fixedHeight ? "fixed-policy" : "auto-policy")} row={physical!.ActualHeight:F1} bound={bound:F1} offered={budget} shown={visible} prefix={source.Count} held={!read.Task.IsCompleted} elapsed_ms={openingClock.ElapsedMilliseconds}");
                    }
                    var selected = source.Single(row => row.Id == 5);
                    var column = grid.Columns.Single(c => c.SortMemberPath == "name");
                    grid.SelectedItem = selected;
                    grid.CurrentCell = new DataGridCellInfo(selected, column);
                    Layout();
                    bool ExactCell() => ReferenceEquals(grid.CurrentCell.Item, selected) &&
                        ReferenceEquals(grid.CurrentCell.Column, column) &&
                        ReferenceEquals(grid.SelectedItem, selected) && grid.SelectedItems.Count == 1 &&
                        GridSelectionScope.IsCurrentVisibleCell(grid, grid.CurrentCell);
                    Need(ExactCell() && !grid.BeginEdit(), mode + " actual read-only selected cell unavailable");
                    var oldPrefix = source.ToArray();
                    if (heightTail)
                    {
                        // A1252 positive same-owner tail: no search or manual
                        // PublishFull substitute. Release the real held formatter
                        // into ShowInitialEstimateViewportAsync's background Add.
                        var openingScroll = GridViewportOffsets.FindScrollViewer(grid)!;
                        var vertical = openingScroll.VerticalOffset;
                        var topRow = GridViewportOffsets.VisibleItems(grid).FirstOrDefault();
                        var heightWorker = Task.Run(() =>
                        {
                            var allRows = EstimateRowViewIndex.PrepareUnpublished(raw, true, default, offered);
                            return EstimateRowViewIndex.PrepareInitialProjection(allRows, raw, [], [], true, default, offered);
                        });
                        Pump(heightWorker, mode + " canonical worker");
                        var heightPlan = heightWorker.GetAwaiter().GetResult();
                        Need(!read.Task.IsCompleted && !paint.IsCompleted && textEvents.Count == 0 &&
                            search.Text.Length == 0 && topRow is not null && ExactCell() && grid.IsReadOnly &&
                            ReferenceEquals(grid.ItemsSource, source) &&
                            heightPlan.Visible.Take(oldPrefix.Length).SequenceEqual(oldPrefix, ReferenceEqualityComparer.Instance),
                            mode + " held same-owner source or canonical prefix lost");
                        int adds = 0, otherChanges = 0;
                        System.Collections.Specialized.NotifyCollectionChangedEventHandler added = (_, changeArgs) =>
                        {
                            if (changeArgs.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                                adds += changeArgs.NewItems!.Count;
                            else otherChanges++;
                        };
                        source.CollectionChanged += added;
                        try
                        {
                            read.SetResult(heightPlan.Visible);
                            Need(!paint.IsCompleted, mode + " tail unexpectedly completed synchronously");
                            Pump(paint, mode + " actual background append");
                            Layout();
                            Need(source.Count == raw.Length && adds == raw.Length - oldPrefix.Length && otherChanges == 0 &&
                                ReferenceEquals(grid.ItemsSource, source) &&
                                source.SequenceEqual(heightPlan.Visible, ReferenceEqualityComparer.Instance) &&
                                source.Take(oldPrefix.Length).SequenceEqual(oldPrefix, ReferenceEqualityComparer.Instance) &&
                                ExactCell() && grid.IsReadOnly && !grid.BeginEdit() && textEvents.Count == 0 &&
                                ReferenceEquals(GridViewportOffsets.FindScrollViewer(grid), openingScroll) &&
                                Math.Abs(openingScroll.VerticalOffset - vertical) < 1 &&
                                ReferenceEquals(GridViewportOffsets.VisibleItems(grid).FirstOrDefault(), topRow),
                                $"{mode} exact background tail/selection viewport failed rows={source.Count} adds={adds} other={otherChanges}");
                            owner.CompleteInitialEstimateViewport(7, doc, cursor);
                            Layout();
                            Need(State("_initialEstimateOpening") is null && ReferenceEquals(grid.ItemsSource, source) &&
                                ExactCell() && grid.IsReadOnly == originalReadOnly && grid.CanUserSortColumns == originalSort &&
                                source.Count == raw.Length && source.SequenceEqual(heightPlan.Visible, ReferenceEqualityComparer.Instance),
                                mode + " exact completed same-owner handoff changed controls or refs");
                            NoWrite();
                            Console.WriteLine($"A1252_KP_TAIL height={(fixedHeight ? "fixed-policy" : "auto-policy")} prefix={oldPrefix.Length} adds={adds} full={source.Count} exact=true selected=true top=true editor_guard=true same_owner=true no_sql=true");
                        }
                        finally { source.CollectionChanged -= added; }
                        grid.ItemsSource = null;
                        continue;
                    }
                    int obsoleteChanges = 0;
                    System.Collections.Specialized.NotifyCollectionChangedEventHandler change = (_, _) => obsoleteChanges++;
                    source.CollectionChanged += change;
                    try
                    {
                        if (mode != "source-callback-clear")
                        {
                            search.Text = "P1";
                            Need(ReferenceEquals(grid.ItemsSource, source) && ExactCell() && !read.Task.IsCompleted,
                                mode + " query A lost the live prefix");
                            search.Text = "P5";
                            Need(ReferenceEquals(grid.ItemsSource, source) && ExactCell() && !read.Task.IsCompleted,
                                mode + " query B lost the live prefix");
                            if (mode == "latest-clear")
                            {
                                search.Clear();
                                Need(ReferenceEquals(grid.ItemsSource, source) && ExactCell() && !read.Task.IsCompleted,
                                    mode + " clearing query lost the selected live prefix");
                            }
                        }
                        Need(textEvents.SequenceEqual(mode is "latest-clear" or "source-callback-clear" ?
                            new[] { "P1", "P5", "" } : new[] { "P1", "P5" }),
                            mode + " real TextChanged order not observed");
                        Layout();
                        Need(ReferenceEquals(grid.ItemsSource, source) && ExactCell() && grid.IsReadOnly &&
                            source.SequenceEqual(oldPrefix, ReferenceEqualityComparer.Instance) && obsoleteChanges == 0,
                            mode + " latest search changed the unfinished source before confirmation");
                        Console.WriteLine($"A1318_MOUNT mode={mode} visible={visible} prefix={oldPrefix.Length} budget={budget} trim={(beforeTrim ? "not_started" : "actual_plus4")} held=true events={textEvents.Count} synchronous_mount={mountCallbacks} source=true selected=true current=true editor_refused=true callback_changes={callbackChanges}");

                        var worker = Task.Run(() =>
                        {
                            var all = EstimateRowViewIndex.PrepareUnpublished(raw, true, default, offered);
                            return EstimateRowViewIndex.PrepareInitialProjection(all, raw, [], [], true, default, offered);
                        });
                        Pump(worker, mode + " canonical worker");
                        var plan = worker.GetAwaiter().GetResult();

                        System.Collections.ObjectModel.ObservableCollection<EditableEstimateRow>? replacement = null;
                        EditableEstimateRow? newSelected = null;
                        var cacheBeforeRetire = State("_estimateSearchIndex");
                        if (mode == "retired-owner") current = false;
                        if (mode == "replacement")
                        {
                            current = false;
                            newSelected = new EditableEstimateRow(raw[^1]);
                            replacement = EstimateGridRowUpdates.CreateSource(new[] { newSelected! });
                            grid.ItemsSource = replacement;
                            grid.SelectedItem = newSelected;
                            grid.CurrentCell = new DataGridCellInfo(newSelected, column);
                        }
                        if (mode == "navigation")
                        {
                            var summary = (RadioButton)owner.FindName("SummaryModeTab");
                            Need(summary.IsEnabled && summary.IsVisible && summary.IsChecked != true,
                                "real Summary navigation command unavailable");
                            summary.IsChecked = true;
                            Layout();
                            Need(summary.IsChecked == true && !grid.IsVisible &&
                                Equals(State("_visibleEstimateMode"), "summary") &&
                                State("_initialEstimateOpening") is null && grid.ItemsSource is null,
                                "actual Summary Checked did not retire the cold KP source");
                        }

                        read.SetResult(plan.Visible);
                        Pump(paint, mode + " old native-shaped tail");
                        Layout();
                        Need(obsoleteChanges == 0 && source.SequenceEqual(oldPrefix, ReferenceEqualityComparer.Instance) &&
                            (!beforeTrim || (callbackChanges == 0 &&
                                source.SequenceEqual(callbackRows, ReferenceEqualityComparer.Instance))),
                            mode + " obsolete unfiltered tail changed its previous collection");
                        if (callbackSource is not null) callbackSource.CollectionChanged -= callbackChange;
                        if (mode is "latest-filter" or "latest-clear" or "source-callback-clear")
                        {
                            Need(ReferenceEquals(grid.ItemsSource, source) && ExactCell() && grid.IsReadOnly,
                                mode + " same-owner confirmation lost the still read-only prefix");
                            foreach (var mismatch in new[]
                            {
                                (Request:8L, Document:doc, Cursor:cursor),
                                (Request:7L, Document:doc with {}, Cursor:cursor),
                                (Request:7L, Document:doc, Cursor:new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8))
                            })
                            {
                                var refused = owner.PrepareLatestOpeningEstimateSearchAsync(mismatch.Request,
                                    mismatch.Document, mismatch.Cursor, default);
                                Pump(refused, mode + " foreign request/document/cursor");
                                Need(!refused.Result && ReferenceEquals(grid.ItemsSource, source) && ExactCell(),
                                    mode + " foreign cache owner/result accepted");
                            }
                            var match = owner.PrepareLatestOpeningEstimateSearchAsync(7, doc, cursor, default);
                            Pump(match, mode + " latest raw search worker");
                            var index = State("_estimateSearchIndex") as EstimateSearchIndex;
                            var finalQuery = mode == "latest-filter" ? "P5" : "";
                            Need(match.Result && index is not null && ReferenceEquals(index.Rows, raw) &&
                                search.Text == finalQuery && index.HasCachedMatch(finalQuery) &&
                                !index.HasCachedMatch("P1") &&
                                (mode == "latest-filter" || !index.HasCachedMatch("P5")) &&
                                grid.IsReadOnly && ReferenceEquals(grid.ItemsSource, source) && ExactCell() &&
                                obsoleteChanges == 0, mode + " latest owner/cache did not preserve the held prefix");
                            // Reuse the final raw matching/folding + common
                            // selection publication used by the existing KP
                            // opening fixture. The explicit membership oracle
                            // is independent of the cached product match.
                            var projected = EstimateViewProjection.Apply(raw, finalQuery, searchIndex: index);
                            var expectedIds = raw.Where(row => finalQuery.Length == 0 ||
                                row.Name.Contains(finalQuery, StringComparison.OrdinalIgnoreCase)).Select(row => row.Id).ToArray();
                            Need(projected.Where(row => row.Id > 0).Select(row => row.Id).SequenceEqual(expectedIds),
                                mode + " raw search matched an obsolete or incomplete set");
                            var filtered = plan.Index.BuildVisibleDocumentRows(projected, raw, _ => false,
                                new HashSet<int>(), true, honorFolds: true, flat: false, showPositionNumbers: false);
                            source.CollectionChanged -= change;
                            Need(EstimateGridRowUpdates.PublishFull(grid, filtered, reuseSource: true, preserveViewport: true,
                                preserveReferenceAnchor: true), mode + " shared final projection refused current owner");
                            Layout();
                            Need(ReferenceEquals(grid.ItemsSource, source) && ExactCell() &&
                                source.SequenceEqual(filtered, ReferenceEqualityComparer.Instance) &&
                                source.Where(row => row.Id > 0).Select(row => row.Id).SequenceEqual(expectedIds),
                                mode + " final fold lost selected source/current or exact row identities");
                            owner.CompleteInitialEstimateViewport(7, doc, cursor);
                            Layout();
                            Need(State("_initialEstimateOpening") is null && ReferenceEquals(grid.ItemsSource, source) &&
                                ExactCell() && grid.IsReadOnly == originalReadOnly && grid.CanUserSortColumns == originalSort,
                                mode + " completion lost the current cell or left the incomplete input gate");
                            Console.WriteLine($"A1318_FILTER_PASS mode={mode} rows={source.Count} expected={expectedIds.Length} foreign_request_document_cursor=3 obsolete_changes={obsoleteChanges} exact_source=true selected=true current=true no_sql=true");
                            grid.ItemsSource = null;
                        }
                        else
                        {
                            var stale = owner.PrepareLatestOpeningEstimateSearchAsync(7, doc, cursor, default);
                            Pump(stale, mode + " retired search owner");
                            Need(!stale.Result && State("_initialEstimateOpening") is null &&
                                ReferenceEquals(State("_estimateSearchIndex"), cacheBeforeRetire),
                                mode + " retired owner prepared cache");
                            if (replacement is not null)
                            {
                                Need(ReferenceEquals(grid.ItemsSource, replacement) &&
                                    ReferenceEquals(grid.CurrentCell.Item, newSelected) &&
                                    ReferenceEquals(grid.CurrentCell.Column, column) &&
                                    ReferenceEquals(grid.SelectedItem, newSelected) &&
                                    replacement.Count == 1, mode + " old completion changed newer source or selection");
                                grid.ItemsSource = null;
                            }
                            else Need(grid.ItemsSource is null, mode + " retired prefix still bound");
                            Console.WriteLine($"A1318_RETIRE_PASS mode={mode} obsolete_changes={obsoleteChanges} stale_cache_refused=true replacement_preserved={mode == "replacement"} actual_navigation={mode == "navigation"} no_sql=true");
                        }
                        NoWrite();
                    }
                    finally { source.CollectionChanged -= change; }
                }
                finally
                {
                    search.TextChanged -= changed;
                    if (callbackSource is not null) callbackSource.CollectionChanged -= callbackChange;
                }
            }
            Console.WriteLine("A1318_MOUNTED_SEARCH_PASS latest=A-to-B selected_clear=A-to-B-to-clear synchronous_mount_clear=true retired_owner=true replacement=true navigation=true writes=0 no_sql=true");
        }
        finally
        {
            if (a1252) NameWrapPreference.Current.SetEnabled(originalWrap);
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    internal static void Run(EstimateView owner)
    {
        var grid = (DataGrid)owner.FindName("EstimateGrid");
        var search = (TextBox)owner.FindName("EstimateSearch");
        void Pump(Task task)
        {
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => owner.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
        }
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
        try
        {
            var raw = Enumerable.Range(1, 2601).Select(i =>
                new EstimateRow(RowKind.Position, 1, i - 1, i, false, i.ToString(), $"P{i}", "шт", 2m, 12.31m, 24.62m, null, false, "")
                { SystemId = 1 }).ToArray();
            var doc = new EstimateDocument(1, "КП", "", "", "", "", 22m, false, false, "", 1, raw.Length, raw, raw,
                new ContractTotals(1, "kp", "", 22m, 0m, 0m, 0m, 0m, 0m, 0));
            var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
            var originalReadOnly = grid.IsReadOnly;
            foreach (var mode in new[] { "complete", "legacy", "initialQuery", "obsolete", "newCursor", "search", "obsoleteSearch", "searchWrongCursor", "newSource" })
            {
                var query = mode == "initialQuery" ? "P2" : "";
                search.Text = query;
                var leaseCursor = mode == "legacy" ? null : cursor;
                var initialIndex = query.Length == 0 ? null : new EstimateSearchIndex(raw);
                var matched = initialIndex?.Match(query);
                var entries = matched is null
                    ? EstimateRowViewIndex.PrepareInitialViewport(raw, new HashSet<int>(), new HashSet<int>(), true, 24, default)
                    : EstimateRowViewIndex.PrepareSearchOpeningViewport(raw, matched, new HashSet<int>(), new HashSet<int>(), true, 24, default);
                var offered = new EstimateRowViewIndex.OpeningPrefix(raw, entries, true);
                var read = new TaskCompletionSource<IReadOnlyList<EditableEstimateRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool current = true;
                bool filtering = mode is "search" or "obsoleteSearch" or "searchWrongCursor";
                var paint = owner.ShowInitialEstimateViewportAsync(7, doc, leaseCursor, offered.Rows,
                    () => current && search.Text == query, () => current && search.Text == query, () => read.Task, () => current);
                if (grid.ItemsSource is not EstimateGridRowUpdates.BatchRows<EditableEstimateRow> source || source.Count != 24 ||
                    !ReferenceEquals(source[4], offered.Rows[4]) || !grid.IsReadOnly || grid.CanUserSortColumns)
                    throw new Exception("The first КП frame is not the guarded real table.");
                grid.SelectedItem = source[4];
                grid.CurrentCell = new DataGridCellInfo(source[4], grid.Columns[1]);
                var all = EstimateRowViewIndex.PrepareUnpublished(raw, true, default, offered);
                var plan = EstimateRowViewIndex.PrepareInitialProjection(all, raw, [], [], true, default, offered, matched, query, initialIndex);
                var selected = source[4];
                if (filtering)
                {
                    search.Text = "P1";
                    search.Text = "P5";
                    if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != 24 ||
                        !grid.IsReadOnly || !ReferenceEquals(grid.CurrentCell.Item, selected))
                        throw new Exception("Changing КП search discarded the exact still read-only viewport.");
                }
                if (mode is "obsolete" or "obsoleteSearch" or "newSource") current = false;
                var replacement = EstimateGridRowUpdates.CreateSource(new[] { new EditableEstimateRow(raw[^1]) });
                if (mode == "newSource") grid.ItemsSource = replacement;
                read.SetResult(plan.Visible);
                Pump(paint);
                if (filtering && current)
                {
                    if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != 24)
                        throw new Exception("An obsolete unfiltered tail continued after changing КП search.");
                    var rejectedCursor = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8);
                    var mismatch = owner.PrepareLatestOpeningEstimateSearchAsync(7, doc, rejectedCursor, default);
                    Pump(mismatch);
                    if (mismatch.Result) throw new Exception("A foreign cursor supplied the КП search cache.");
                    if (mode == "search")
                    {
                        var match = owner.PrepareLatestOpeningEstimateSearchAsync(7, doc, cursor, default);
                        Pump(match);
                        var index = (EstimateSearchIndex?)typeof(EstimateView)
                            .GetField("_estimateSearchIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                            .GetValue(owner);
                        if (!match.Result || index is null || !ReferenceEquals(index.Rows, raw) ||
                            !index.HasCachedMatch("P5") || index.HasCachedMatch("P1") || !grid.IsReadOnly)
                            throw new Exception("КП native read did not prepare the latest search with the common raw cache.");
                        var projected = EstimateViewProjection.Apply(raw, search.Text, searchIndex: index);
                        var filtered = plan.Index.BuildVisibleDocumentRows(projected, raw, _ => false,
                            new HashSet<int>(), true, honorFolds: true, flat: false, showPositionNumbers: false);
                        if (!EstimateGridRowUpdates.PublishFull(grid, filtered, reuseSource: true, preserveViewport: true,
                            preserveReferenceAnchor: true) || !ReferenceEquals(grid.ItemsSource, source) ||
                            !ReferenceEquals(grid.CurrentCell.Item, selected) || !ReferenceEquals(grid.SelectedItem, selected) ||
                            !source.SequenceEqual(filtered, ReferenceEqualityComparer.Instance) || source.Count >= raw.Length)
                            throw new Exception("КП search did not preserve the current selected native row in the same grid.");
                    }
                }
                owner.CompleteInitialEstimateViewport(7, doc, mode is "newCursor" or "searchWrongCursor" ?
                    new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8) : leaseCursor);
                if (grid.IsReadOnly != originalReadOnly || (mode == "newSource" ?
                    !ReferenceEquals(grid.ItemsSource, replacement) || source.Count != 24 || replacement.Count != 1 :
                    mode is not ("complete" or "legacy" or "initialQuery" or "search") ? grid.ItemsSource is not null :
                    !ReferenceEquals(source, grid.ItemsSource) ||
                    mode is ("complete" or "legacy" or "initialQuery") && (source.Count != plan.Visible.Count || !ReferenceEquals(source[^1], plan.Visible[^1])) ||
                    !ReferenceEquals(grid.SelectedItem, selected) || !ReferenceEquals(grid.CurrentCell.Item, selected)))
                    throw new Exception("КП opening lost its exact source, selection or native cursor guard.");
                grid.ItemsSource = null;
                search.Clear();
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }
}
