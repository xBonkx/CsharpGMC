using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App.Checks;

// The production cold Materials projection and the mounted WPF grid.
// Only immutable source data and the delayed native-read task are synthetic.
internal static class MaterialsColdFilterAcceptanceChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("A1301 requires private desktop and no SQL target");
        var oldProfile = TableColumnMenu.TestProfileDirectory;
        string profile = Path.Combine(Path.GetTempPath(), "gmc-a1301-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        TableColumnMenu.TestProfileDirectory = profile;
        try
        {
            foreach (var scenario in new[] { "sync-clear", "surviving-current", "removed-current", "navigation", "failure" })
                Scenario(scenario);
            Console.WriteLine("A1301_COLD_FILTER_PASS cases=5 mounted=true synchronous=true index_reused=true selection=true pixel=true fallback=true cancelled=true sql=NONE");
        }
        finally
        {
            TableColumnMenu.TestProfileDirectory = oldProfile;
            // Delete only the generated private test profile.
            if (Directory.Exists(profile) && Path.GetFileName(profile).StartsWith("gmc-a1301-", StringComparison.Ordinal))
                Directory.Delete(profile, true);
        }
    }

    private static void Scenario(string scenario)
    {
        const int contract = 41, system = 7, count = 2601;
        var roots = Enumerable.Range(1, count).Select(i =>
            new EstimateRow(RowKind.Position, 1, i, i, false, i.ToString(),
                $"{(i % 4 == 0 ? "Drop" : "Keep")} {i:D4}", "u", 2m, 10m, 20m, 3m, false, "")
                { SystemId = system }).ToArray();
        var doc = new EstimateDocument(contract, "KP", "KP", "", "", "kp", 0m, false, false, "", 1,
            count, roots, roots, new(contract, "kp", "kp", 0m, 20m * count, 0m, 20m * count, 20m * count, 0m, count))
            { RoundRows = true, SmrMode = "sum", Statistics = new(20m * count, 0m, 0m) };
        var originalRows = roots.Select(r => new CostMaterialsPosition(r.Id, system, null, r.Name, r.Unit,
            r.Qty, r.Price, r.PurchasePrice, null, "", "", "", false)).ToArray();
        var data = new CostMaterialsData([(system, "Section", false, null)], originalRows, 0m, null, false);
        using var h = new ScopedEnterHarness(doc);
        void Need(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException($"A1301 {scenario}: {detail}");
        }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object?[] args) =>
            typeof(EstimateView).GetMethod(name, flags)!.Invoke(h.Page, args);
        object? Result(Task task) => task.GetType().GetProperty("Result")!.GetValue(task);
        object? Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
        void Wait(Func<bool> done, string detail) => ScopedEnterHarness.Wait(done, $"A1301 {scenario} {detail}");
        var history = h.Get("_scopedUndo") as System.Collections.IList;
        void NoWrite() => Need(h.Submitted.Length == 0 && ReferenceEquals(h.Get("_scopedUndo"), history) &&
            history is { Count: 0 } && h.Get("_materialsData") is null &&
            ReferenceEquals(data.Positions, originalRows), "unconfirmed display gained writable original or writer");

        Call("EnsureMaterialsView");
        h.Set("_estimate", null);
        h.Page.RetentionCostMode("materials");
        var panel = (Border)h.Page.FindName("MaterialsPanel");
        var view = (EstimateMaterialsPanel)panel.Child;
        var grid = view.MaterialsGrid;
        h.WaitMountedCostGrid(grid);
        h.Page.RetentionCostMode("estimate");
        h.Window.UpdateLayout();
        var generation = (int)h.Get("_materialsLoadVersion")!;
        h.Set("_materialsMode", "kp");
        h.Set("_materialsSort", "kp");
        h.Set("_materialsSearchDirty", false);
        view.MaterialsSearch.Clear();
        grid.ItemsSource = null;
        // Fixed row-height fixture makes the actual feasible pixel anchor
        // unambiguous. No global DPI/user settings are changed.
        grid.SetCurrentValue(DataGrid.RowHeightProperty, Math.Max(30d, grid.MinRowHeight));
        var native = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
        EstimateGridRowUpdates.BatchRows<Row>? source = null;
        Row[]? prefix = null;
        bool synchronous = false;
        int syncEvents = 0;
        void TextChanged(object? sender, TextChangedEventArgs args) { if (source is not null) syncEvents++; }
        void Published(object? sender, EventArgs args)
        {
            if (source is not null || grid.ItemsSource is not EstimateGridRowUpdates.BatchRows<Row> mounted) return;
            source = mounted;
            prefix = mounted.ToArray();
            // Cause this reentrancy from the actual synchronous ItemsSource
            // notification, before its BindOpeningRows producer can append.
            view.MaterialsSearch.Text = "Drop";
            view.MaterialsSearch.Text = "Keep";
            view.MaterialsSearch.Clear();
            synchronous = syncEvents == 3 && ReferenceEquals(grid.ItemsSource, mounted) &&
                mounted.SequenceEqual(prefix, ReferenceEqualityComparer.Instance) && !native.Task.IsCompleted;
        }
        descriptor.AddValueChanged(grid, Published);
        view.MaterialsSearch.TextChanged += TextChanged;
        Task? projection = null;
        h.Set("_materialsLoading", true);
        try
        {
            projection = (Task)Call("PrepareCheckedMaterialsGridAsync", data,
                Call("CaptureMaterialsProjectionOptions"), Call("CaptureMaterialsFilter"), generation,
                (Func<bool>)(() => !native.Task.IsFaulted), stop.Token, true, native.Task)!;
            Wait(() => h.Get("_prewarmedMaterialsOpening") is not null || projection.IsCompleted, "hidden offer");
            Need(!projection.IsCompleted && grid.ItemsSource is null, "hidden offer mounted or lost pending reader");
            h.Page.RetentionCostMode("materials");
            h.Window.UpdateLayout();
            Call("ShowPrewarmedMaterialsOpening");
            Wait(() => source is not null || projection.IsCompleted, "actual mounted cold grid");
            Need(grid.IsVisible && source is not null && prefix is not null && synchronous &&
                prefix.Length > 8 && prefix.Length < count && !projection.IsCompleted &&
                ReferenceEquals(grid.ItemsSource, source) && source.SequenceEqual(prefix, ReferenceEqualityComparer.Instance),
                "HOLD: synchronous A/B/clear did not retain the real read-only prefix");
            NoWrite();
            var opening = h.Get("_checkedMaterialsOpening");
            Need(opening is not null && opening.GetType().GetField("ViewChanged", flags)!.GetValue(opening) is true,
                "synchronous TextChanged did not retire the old tail");

            if (scenario == "navigation" || scenario == "failure")
            {
                if (scenario == "navigation")
                {
                    h.Page.RetentionCostMode("estimate");
                    h.Window.UpdateLayout();
                    Need(!panel.IsVisible && h.Get("_checkedMaterialsOpening") is null &&
                        h.Get("_prewarmedMaterialsOpening") is null &&
                        grid.ItemsSource is null && (int)h.Get("_materialsLoadVersion")! != generation,
                        "actual owner departure did not cancel its cold lease");
                    // Complete the retired synthetic native request once. Do
                    // not publish anything from its obsolete result.
                    native.SetResult(true);
                }
                else native.SetException(new InvalidOperationException("A1301 synthetic native read failure"));
                Wait(() => projection.IsCompleted, "retired read terminal");
                Need((scenario != "failure" ||
                    projection.Exception?.GetBaseException().Message == "A1301 synthetic native read failure") &&
                    grid.ItemsSource is null && h.Get("_checkedMaterialsOpening") is null &&
                    h.Get("_prewarmedMaterialsOpening") is null &&
                    source!.SequenceEqual(prefix!, ReferenceEqualityComparer.Instance), "retired read remounted or appended its stale source");
                NoWrite();
                Console.WriteLine($"A1301_CASE_PASS case={scenario} sync_events=3 cancelled=true stale_tail=0 sql=NONE");
                return;
            }

            var column = grid.Columns.Single(c => c.ClipboardContentBinding is Binding { Path: { Path: "Name" } });
            grid.UpdateLayout();
            var viewer = GridViewportOffsets.FindScrollViewer(grid);
            Need(viewer is not null && viewer.ScrollableHeight >= 45d, "HOLD: first prefix has no positive physical scroll range");
            viewer!.ScrollToVerticalOffset(45d);
            grid.UpdateLayout();
            h.Window.UpdateLayout();
            Wait(() => viewer.VerticalOffset > 20d, "positive initial pixel scroll");
            var viewport = GridViewportOffsets.FindViewport(viewer);
            Need(viewport is not null, "physical scroll viewport missing");

            bool IsKeep(Row r) => r.PositionId == 0 || r.Name.StartsWith("Keep", StringComparison.Ordinal);
            var expectedToSurvive = scenario != "removed-current";
            var selected = GridViewportOffsets.RealizedRows(grid)
                .Select(container => (Item: container.Item as Row, Y: GridViewportOffsets.RowY(container, viewport!, true)))
                .Where(x => x.Item is { PositionId: > 0 } row && x.Y is double y && y >= 0d &&
                    y < viewport!.ActualHeight / 2 && IsKeep(row) == expectedToSurvive)
                .OrderBy(x => x.Y).Select(x => x.Item).FirstOrDefault();
            Need(selected is not null, "HOLD: no suitable actually realized row for the requested anchor");
            var cell = new DataGridCellInfo(selected!, column);
            grid.CurrentCell = cell;
            grid.SelectedCells.Clear();
            grid.SelectedCells.Add(cell);
            grid.UpdateLayout();
            Need(!grid.BeginEdit(), "unconfirmed visible prefix admitted an edit");
            var anchors = GridViewportOffsets.CaptureReferenceAnchors(grid, selected);
            Need(anchors?.Current is { } current && ReferenceEquals(current.Item, selected) && anchors.Top is not null,
                "HOLD: current/top reference pixel anchors were not actually realized");
            var desired = expectedToSurvive ? anchors!.Current!.Value : anchors!.Top!.Value;
            Need(expectedToSurvive || desired.Item is Row top && IsKeep(top) && !ReferenceEquals(top, selected),
                "HOLD: removed-current case lacks an independent surviving top anchor");

            if (scenario != "sync-clear")
            {
                view.MaterialsSearch.Text = "Drop";
                view.MaterialsSearch.Text = "Keep";
            }
            // The current selection and initial source stay exact throughout
            // the pending read regardless of the latest filter membership.
            Need(ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.CurrentCell.Item, selected) &&
                ReferenceEquals(grid.CurrentCell.Column, column) &&
                grid.SelectedCells.Any(c => ReferenceEquals(c.Item, selected) && ReferenceEquals(c.Column, column)) &&
                source!.SequenceEqual(prefix!, ReferenceEqualityComparer.Instance),
                "changed cold filter lost current selection or let obsolete tail append");
            NoWrite();
            native.SetResult(true);
            Wait(() => projection.IsCompleted, "full local projection");
            projection.GetAwaiter().GetResult();
            var prepared = Result(projection)!;
            var originalIndex = (MaterialsVisibleRows)Property(prepared, "InitialVisibility")!;
            var originalProjectionRows = Property(prepared, "Rows");
            Need(source.SequenceEqual(prefix!, ReferenceEqualityComparer.Instance),
                "obsolete tail continued after terminal native witness");
            var latest = (Task)Call("LatestMaterialsOpeningAsync", prepared,
                (Func<bool>)(() => h.Get("_visibleEstimateMode") is "materials" &&
                    ReferenceEquals(grid.ItemsSource, source)), stop.Token)!;
            Wait(() => latest.IsCompleted, "latest filter from existing immutable index");
            latest.GetAwaiter().GetResult();
            var accepted = Result(latest);
            Need(ReferenceEquals(accepted, prepared) && ReferenceEquals(Property(accepted!, "InitialVisibility"), originalIndex) &&
                ReferenceEquals(Property(accepted!, "Rows"), originalProjectionRows), "latest filter rebuilt or replaced the owned native index");
            var wanted = originalRows.Where(p => scenario == "sync-clear" || p.Name.StartsWith("Keep", StringComparison.Ordinal))
                .Select(p => p.Id).ToArray();
            var finalRows = originalIndex.PreparedVisibleRows.ToArray();
            Need(finalRows.Where(r => r.PositionId > 0).Select(r => r.PositionId).SequenceEqual(wanted) &&
                finalRows.Count(r => r.IsSystemHeader) == 1 && finalRows.Any(r => ReferenceEquals(r, desired.Item)),
                "latest immutable raw filter membership or anchor eligibility differs");
            // Publish the exact completed index with the same production
            // final filter adapter as the existing cold-opening WPF checks.
            h.Set("_materialsVisibleRows", originalIndex);
            Call("PublishMaterialsFilter", originalIndex, finalRows.ToList(), true);
            h.Window.UpdateLayout();
            double? ActualY()
            {
                return grid.ItemContainerGenerator.ContainerFromItem(desired.Item) is DataGridRow container &&
                    ReferenceEquals(container.Item, desired.Item) && GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid)) is { } clip
                    ? GridViewportOffsets.RowY(container, clip, true) : null;
            }
            Wait(() => ActualY() is double y && Math.Abs(y - desired.Y) <= 1d, "real pixel anchor after filter");
            var finalViewer = GridViewportOffsets.FindScrollViewer(grid)!;
            var finalY = ActualY()!.Value;
            var policyOffset = SummaryViewportAnchor.Offset(finalViewer.VerticalOffset, finalY, desired.Y, finalViewer.ScrollableHeight);
            Need(ReferenceEquals(grid.ItemsSource, source) && source.SequenceEqual(finalRows, ReferenceEqualityComparer.Instance) &&
                Math.Abs(finalViewer.VerticalOffset - policyOffset) <= 1d &&
                (expectedToSurvive
                    ? ReferenceEquals(grid.CurrentCell.Item, selected) && ReferenceEquals(grid.CurrentCell.Column, column) &&
                        grid.SelectedCells.Any(c => ReferenceEquals(c.Item, selected) && ReferenceEquals(c.Column, column))
                    : !ReferenceEquals(grid.CurrentCell.Item, selected) && !grid.SelectedCells.Any(c => ReferenceEquals(c.Item, selected)) &&
                        !source.Contains(selected!)), "final selection, exact collection or fallback pixel offset changed");
            // The final UI filter in this fixture still owns no editable
            // native original. Test the actual editor fence and keep the
            // restored selection (or the removed-current fallback) exact.
            var finalCurrent = grid.CurrentCell;
            var finalSelection = grid.SelectedCells.Select(c => (c.Item, c.Column)).ToArray();
            if (grid.BeginEdit())
            {
                grid.CancelEdit();
                throw new InvalidOperationException($"A1301 {scenario}: final unconfirmed display admitted an edit");
            }
            Need(ReferenceEquals(grid.CurrentCell.Item, finalCurrent.Item) &&
                ReferenceEquals(grid.CurrentCell.Column, finalCurrent.Column) &&
                grid.SelectedCells.Count == finalSelection.Length && finalSelection.All(before =>
                    grid.SelectedCells.Any(c => ReferenceEquals(c.Item, before.Item) && ReferenceEquals(c.Column, before.Column))),
                "editor fence changed confirmed selection/fallback");
            NoWrite();
            Console.WriteLine($"A1301_CASE_PASS case={scenario} sync_events=3 prefix={prefix!.Length} final={source.Count} selected_survives={expectedToSurvive} anchor_before={desired.Y:F2} anchor_after={finalY:F2} retained_index=true sql=NONE");
        }
        finally
        {
            stop.Cancel();
            native.TrySetCanceled();
            descriptor.RemoveValueChanged(grid, Published);
            view.MaterialsSearch.TextChanged -= TextChanged;
            Call("HideMaterialsOpeningViewport", generation);
            if (projection is not null && !projection.IsCompleted)
                Wait(() => projection.IsCompleted, "fixture read cleanup");
            h.Set("_materialsLoading", false);
            grid.ItemsSource = null;
        }
    }
}
