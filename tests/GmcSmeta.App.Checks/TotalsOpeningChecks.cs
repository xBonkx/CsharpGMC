using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Isolation;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class TotalsOpeningChecks
{
    internal static void Run()
    {
        var diagnostic = Environment.GetEnvironmentVariable("GMC_A1358_TOTALS_DIAGNOSTIC");
        if (!string.IsNullOrEmpty(diagnostic))
        {
            A1358FocusWitness.VerifyAdmission();
            if (!A1358FocusWitness.Enabled || diagnostic is not ("small-tail" or "ambiguous") ||
                Environment.GetEnvironmentVariable("GMC_A1358_TOTALS_KEYED")=="1" ||
                Environment.GetEnvironmentVariable("GMC_R5926_OWNERSHIP")=="1")
                throw new InvalidOperationException("A1358 Totals diagnostic requires one private strict diagnostic selector.");
            CheckOpening(diagnostic=="small-tail" ? "strict-small-tail" : "keyed-shape", "sum", 2601);
            return;
        }
        if(Environment.GetEnvironmentVariable("GMC_A1358_TOTALS_KEYED")=="1")
        {
            if(!A1358FocusWitness.Enabled)
                throw new InvalidOperationException("A1358 keyed route requires strict private focus witness.");
            CheckOpening("keyed-shape","sum",2601);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_R5926_OWNERSHIP")=="1")
        {
            if (!A1358FocusWitness.Enabled || Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) ||
                string.IsNullOrEmpty(EstimateUiSettings.CheckProfileDirectory) ||
                string.IsNullOrEmpty(TableColumnMenu.TestProfileDirectory))
                throw new InvalidOperationException("R59.26 requires isolated desktop, existing private settings profile and no SQL target.");
            A1358FocusWitness.VerifyAdmission();
            CheckOpening("r5926-ownership","sum",1);
            return;
        }
        foreach (var mode in new[] { "sum", "pos", "percent", "systems" })
            CheckOpening("confirm", mode, 2601);
        foreach (var scenario in new[] { "protected", "failure", "replace", "foreign", "changed-tile" })
            CheckOpening(scenario, "sum", 1);
    }

    // Dedicated presentation acceptance. The ordinary --totals-rows-check
    // also runs a legacy constructor with a local SQL address; a private
    // launcher may call just this entry point after setting the isolated
    // isolated profile and clearing its SQL environment. No native SQL proof.
    internal static void RunBadgeAcceptance()
    {
        if (!IsolatedProfile.Active || Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("A1346 requires a private desktop, isolated profile and no SQL target.");
        _ = IsolatedProfile.ProfilePath(System.IO.Path.GetTempPath());
        GridEditInteraction.Install();
        foreach (var mode in new[] { "sum", "pos", "percent", "systems" })
            CheckOpening("confirm", mode, 2601, badgeAcceptance:true);
        foreach (var scenario in new[] { "protected", "failure", "replace", "foreign", "changed-tile", "publication-fault" })
            CheckOpening(scenario, "sum", 1, badgeAcceptance:true);
        Console.WriteLine("A1346_RESULT 10/10 mounted Totals visits; generated read-only inputs, injected faults, no native SQL acceptance.");
    }

    private const string PublicationFault = "A1346 injected publication fault";
    private sealed class FaultLines(IReadOnlyList<CostTotalsLine> rows) : IReadOnlyList<CostTotalsLine>
    {
        public int Count => rows.Count;
        public CostTotalsLine this[int index] => throw new InvalidOperationException(PublicationFault);
        public IEnumerator<CostTotalsLine> GetEnumerator() => throw new InvalidOperationException(PublicationFault);
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Only the dedicated private-profile visit needs the actual shell status
    // destination. Mount the existing page before starting its Totals visit;
    // no shell navigation, workspace startup, or document selection is faked.
    private sealed class MountedStatusShell : IDisposable
    {
        private readonly MainWindow shell;
        private readonly ContentControl host;
        internal TextBlock Status => (TextBlock)shell.FindName("StatusText");
        internal MountedStatusShell(ScopedEnterHarness h)
        {
            if (!IsolatedProfile.Active || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
                throw new InvalidOperationException("A1346 shell must have no SQL target and an isolated profile.");
            shell = new MainWindow { WindowState=WindowState.Normal, ShowActivated=true, ShowInTaskbar=false,
                Width=1250, Height=820, Left=20, Top=20, WindowStartupLocation=WindowStartupLocation.Manual };
            host = (ContentControl)shell.FindName("PageHost");
            try
            {
                h.Window.Content = null;
                ((FrameworkElement)shell.FindName("RootLayout")).IsEnabled = true;
                ((FrameworkElement)shell.FindName("EmptyPage")).Visibility = Visibility.Collapsed;
                host.IsEnabled = true;
                host.Content = h.Page;
                shell.Show();
                ScopedEnterHarness.Wait(() => h.Page.IsLoaded && h.Page.IsVisible && h.Page.IsEnabled &&
                    ReferenceEquals(Window.GetWindow(h.Page),shell) && h.Get("_refreshing") is false &&
                    h.Get("_reloadCancellation") is null, "A1346 actual status shell mount");
            }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            host.Content=null;
            shell.Close();
        }
    }

    internal sealed class CountedLines(IReadOnlyList<CostTotalsLine> rows) : IReadOnlyList<CostTotalsLine>
    {
        internal int Traversals;
        public int Count => rows.Count;
        public CostTotalsLine this[int index] => rows[index];
        public IEnumerator<CostTotalsLine> GetEnumerator() { Traversals++; return rows.GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void CheckOpening(string scenario, string mode, int count, bool badgeAcceptance=false)
    {
        const int id = 27, obj = 14;
        const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
        var locked = scenario == "protected";
        var positions = Enumerable.Range(0,count).Select(i => new EstimateRow(RowKind.Position, 1, i, 31+i, false,
            (i+1).ToString(), "Material", "m", 1, 100, 100, 50, false, "") { SystemId = 8, WorkPrice = 10m }).ToArray();
        var header = Totals.CalculateOne(new TagRules(), new(id, "kp", "kp", 0, mode, 10, 10, 4, 3, 0),
            [new(8,10)], positions.Select(p => new TotalsPosition(8,p.Qty,p.Price,10m,false,false)).ToArray(),count);
        var doc = new EstimateDocument(id, "Fixture", "KP", "", "", "kp", 0, false, locked, "", 1, count, positions, positions, header)
            { SmrMode = mode, RoundRows = true, Statistics = new(header.Materials, header.Smr, 0) };
        using var h = new ScopedEnterHarness(doc);
        var page = h.Page;
        using var statusShell = badgeAcceptance && scenario=="publication-fault" ? new MountedStatusShell(h) : null;
        if (badgeAcceptance) Require(ReferenceEquals(h.Get("_estimate"),doc), "mount changed the generated document");
        object? Call(string method, params object?[] args) => typeof(EstimateView).GetMethod(method, priv)!.Invoke(page, args);
        void Require(bool good, string description)
        {
            if (!good) throw new InvalidOperationException($"Totals {scenario}: {description}");
        }
        h.Set("_visibleEstimateMode", "totals");
        h.Set("_totalsLoading", true);
        ((FrameworkElement)page.FindName("EstimateTablePanel")).Visibility = Visibility.Collapsed;
        ((FrameworkElement)page.FindName("TotalsPanel")).Visibility = Visibility.Visible;
        var view = (EstimateTotalsPanel)Call("EnsureTotalsView")!;
        var grid = view.TotalsGrid;
        (Window.GetWindow(page)??h.Window).UpdateLayout();
        if(A1358FocusWitness.Enabled)
            ScopedEnterHarness.Wait(()=>view.IsLoaded && view.IsVisible && grid.IsLoaded && grid.IsVisible &&
                ReferenceEquals(Window.GetWindow(grid),Window.GetWindow(page)), "A1358 actual Totals mounted host");
        void Paint(string phase, bool ready, bool masked)
        {
            if (!badgeAcceptance) return;
            ScopedEnterHarness.Wait(()=>view.IsLoaded && view.IsVisible && grid.IsLoaded && grid.IsVisible,
                "A1346 actual Totals view "+phase);
            Call("SyncTotalsEditAvailability");
            view.UpdateLayout();
            Require(view.IsLoaded && view.IsVisible && grid.IsLoaded && grid.IsVisible &&
                ReferenceEquals(Window.GetWindow(grid),Window.GetWindow(page)), phase+" actual WPF view is not mounted");
            bool actualReady = (bool)typeof(EstimateView).GetProperty("TotalsSnapshotReady",priv)!.GetValue(page)!;
            Require(actualReady==ready && grid.Tag is bool tag && tag==ready &&
                view.TotalsBindingMask.Visibility==(masked ? Visibility.Visible : Visibility.Collapsed),
                phase+" readiness, edit Tag or incomplete binding mask changed");
            // Exactly two displayed sections. A blank extra row/hidden badge
            // would fail both the structure and the measured inter-section gap.
            Require(view.RowDefinitions.Count==0 && view.Children.Count==2 &&
                ReferenceEquals(view.Children[0],view.TotalsScroll) && ReferenceEquals(view.Children[1],view.TotalsBindingMask) &&
                view.TotalsScroll.Content is StackPanel { Children.Count:2 }, phase+" extra badge/layout row reserved");
            var stack = (StackPanel)view.TotalsScroll.Content;
            Require(stack.Children[0] is Grid && ReferenceEquals(stack.Children[1],view.TotalsFrame),
                phase+" unexpected tile/table layout children");
            var tileGrid = (Grid)stack.Children[0];
            var gap = view.TotalsFrame.TranslatePoint(new Point(),stack).Y -
                tileGrid.TranslatePoint(new Point(0,tileGrid.ActualHeight),stack).Y;
            var expectedGap = ((Thickness)view.FindResource("LayoutTotalsTileSectionGap")).Bottom;
            Require(tileGrid.ActualHeight>0 && view.TotalsFrame.ActualHeight>0 &&
                expectedGap==12 && Math.Abs(gap-expectedGap)<=1, phase+$" actual blank space {gap:F2} != 12 DIP");
            static IEnumerable<DependencyObject> Visuals(DependencyObject root)
            {
                yield return root;
                for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                    foreach (var descendant in Visuals(VisualTreeHelper.GetChild(root,i))) yield return descendant;
            }
            Require(!Visuals(view).OfType<TextBlock>().Any(t =>
                t.Text.Contains("Итоги не подтверждены",StringComparison.OrdinalIgnoreCase)),
                phase+" old badge still mounted");
            if (masked)
            {
                var mask = view.TotalsBindingMask;
                Require(mask.IsVisible && mask.Background is SolidColorBrush { Color.A:255, Opacity:1 } &&
                    Math.Abs(mask.ActualWidth-view.ActualWidth)<=1 && Math.Abs(mask.ActualHeight-view.ActualHeight)<=1 &&
                    ReferenceEquals(view.InputHitTest(new Point(view.ActualWidth/2,view.ActualHeight/2)),mask),
                    phase+" incomplete binding does not actually cover the prior figures");
            }
            Require(h.Submitted.Length==0, phase+" unexpectedly submitted an edit");
            Console.WriteLine($"A1346_LAYOUT mode={mode} scenario={scenario} phase={phase} gap_dip={gap:F2} ready={ready} mask={masked}");
        }
        void Editor(string phase, string side, bool admitted, bool editableColor)
        {
            if (!badgeAcceptance) return;
            var row = grid.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key=="pnr");
            var column = grid.Columns.Single(c=>c.SortMemberPath==side);
            grid.SelectedCells.Clear();
            grid.ScrollIntoView(row,column);
            grid.UpdateLayout();
            DependencyObject? target=column.GetCellContent(row);
            while (target is not null && target is not DataGridCell) target=VisualTreeHelper.GetParent(target);
            Require(target is DataGridCell { IsSelected:false, IsEditing:false },phase+" actual unselected PNR cell not realized");
            var cell = (DataGridCell)target!;
            var cream = cell.Background is SolidColorBrush brush && brush.Color==Color.FromRgb(0xFF,0xF7,0xE6);
            Require(cream==editableColor, phase+" cell advertises wrong editing availability");
            var editor = ScopedEnterHarness.Begin(grid,row,column);
            Require((editor is not null)==admitted && (GridEditInteraction.EditingCellContent(grid) is not null)==admitted,
                phase+" real BeginEdit differs from protected availability");
            if (admitted)
            {
                grid.CancelEdit(DataGridEditingUnit.Cell);
                grid.CancelEdit(DataGridEditingUnit.Row);
                Require(GridEditInteraction.EditingCellContent(grid) is null,phase+" unchanged editor did not cancel");
            }
            Require(h.Submitted.Length==0, phase+" editor admission submitted a write");
            Console.WriteLine($"A1346_EDITOR mode={mode} scenario={scenario} phase={phase} side={side} admitted={admitted} cream={cream}");
        }
        Paint("empty",ready:false,masked:false);
        var version = (int)h.Get("_totalsLoadVersion")!;
        var cursor = scenario == "foreign" ? new SqlWriteFeedCursor(Guid.NewGuid(), 19, 1, 7) : h.Cursor;
        var kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        h.Set("_scopedFeedKinds", kinds);
        var values = SqlTotalsArticlePolicy.Articles.Select(a => SqlWriteValue.From((double)(a switch {
            SqlTotalsArticle.TransportAmount => 4, SqlTotalsArticle.PnrAmount => 3, SqlTotalsArticle.SmrAmount => 10, _ => 0
        }))).ToArray();
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(priv).Single().Invoke(
            [(long)id, (long)obj, h.Cursor.ProtocolEpoch, SqlWriteValue.From("kp"), values, SqlWriteValue.From(locked),
                SqlWriteValue.From(mode), true, null, null, false, false, false, false]);
        var data = SqlServerCostTotals.ProjectTotals(new(50m*count, 0, 5m*count, 0, 0, 0, header.Materials, header.Smr), header, 0, true, locked, !locked && mode=="sum",
            0, 3, 0, 4, 0, 0, 0);
        var counted = new CountedLines(data.Lines);
        data = data with { Lines = counted };
        var financial = new SqlServerCostTotals.OwnedTotals(data, original, h.Cursor, kinds, false) { Document = header };
        var offer = new TaskCompletionSource<(CostTotalsData, SqlWriteFeedCursor)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new TaskCompletionSource<SqlServerCostTotals.OwnedTotals>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tiles = view.TotalsTileCostValue.Text;
        var active = true;
        using var small = scenario=="strict-small-tail" ? new SmallTotalsTailWitness(h,view,
            data.Lines.Count+(data.VatTop ? 3 : 1),read.Task) : null;
        offer.SetResult((data, cursor)); // SQL has prepared the amounts; hold the writer proof and COMMIT.
        var openingTask = (Task<SqlServerCostTotals.OwnedTotals>)Call("ReadTotalsWithOpeningAsync", read.Task, offer.Task,
            view, (Func<bool>)(() => active), h.Cursor, version, CancellationToken.None)!;
        try
        {
            if (scenario == "foreign")
            {
                Require(grid.ItemsSource is null && !openingTask.IsCompleted, "foreign cursor published before the native read");
                read.SetResult(financial);
                ScopedEnterHarness.Wait(() => openingTask.IsCompleted, "foreign Totals read");
                Require(grid.ItemsSource is null, "foreign cursor published a prefix");
                Paint("foreign-refused",ready:false,masked:false);
                return;
            }
            ScopedEnterHarness.Wait(() => grid.ItemsSource is ObservableCollection<EstimateView.TotalsRow>, "read-only Totals prefix");
            var source = (ObservableCollection<EstimateView.TotalsRow>)grid.ItemsSource;
            Require(source.Count is > 0 and <= 10 && !openingTask.IsCompleted && !read.Task.IsCompleted &&
                source.All(row => !row.CostEditable && !row.SellEditable) && source[0].Key == "mat" &&
                source[0].CostText == GmcSmeta.Core.Domain.TotalsDisplayPolicy.MoneyText(data.Lines[0].Cost) &&
                h.Get("_costTotalsData") is null && h.Get("_totalsPublishedRead") is null,
                "prefix waited for writer evidence or admitted an editable original");
            if (badgeAcceptance)
            {
                // Let the actual background tail finish while the authoritative
                // writer proof is still held. PNR is then a real would-be editor,
                // not an already non-editable material row.
                ScopedEnterHarness.Wait(()=>source.Count==data.Lines.Count+(data.VatTop ? 3 : 1),
                    "A1346 pending actual Totals tail");
                Require(!read.Task.IsCompleted && !openingTask.IsCompleted, "pending control lost the held authority");
                Paint("pending",ready:false,masked:false);
                Editor("pending","cost",admitted:false,editableColor:false);
                Editor("pending","sell",admitted:false,editableColor:false);
                grid.SelectedCells.Clear();
            }
            var held = source[0];
            var cell = new DataGridCellInfo(held, grid.Columns[1]);
            A1358FocusWitness? focus;
            if (small is not null) focus = small.ObserveTail(source);
            else
            {
                grid.CurrentCell = cell;
                if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
                Require(!grid.BeginEdit(), "pending native read allowed cell editing");
                focus = scenario is "confirm" or "keyed-shape" ? A1358FocusWitness.Capture(grid,held,cell.Column,"Totals") : null;
            }
            var replacement = new ObservableCollection<EstimateView.TotalsRow>([new() { Key = "new" }]);
            if (scenario == "replace") { active = false; grid.ItemsSource = replacement; }
            if (scenario == "failure") read.SetException(new InvalidOperationException("Held SQL failure"));
            else read.SetResult(financial);
            ScopedEnterHarness.Wait(() => openingTask.IsCompleted, "complete Totals read");
            if (scenario == "failure")
            {
                Require(openingTask.Exception?.GetBaseException().Message == "Held SQL failure", "read failure disappeared");
                Call("ClearTotalsOpening", version);
                Require(grid.ItemsSource is null && view.TotalsTileCostValue.Text == tiles && h.Get("_totalsPublishedRead") is null,
                    "failure retained unconfirmed figures or evidence");
                Paint("read-failure-retired",ready:false,masked:false);
                return;
            }
            Require(ReferenceEquals(openingTask.GetAwaiter().GetResult(), financial), "wrong confirmed read");
            if (scenario == "replace")
            {
                Call("ClearTotalsOpening", version);
                Require(ReferenceEquals(grid.ItemsSource, replacement) && replacement.Count == 1, "stale binding removed the new source");
                Paint("stale-replacement",ready:false,masked:false);
                return;
            }
            Require(ReferenceEquals(grid.ItemsSource, source) && source.Count == data.Lines.Count + (data.VatTop ? 3 : 1),
                "authoritative tail did not finish in the real mounted collection");
            var readsAtConfirmation = counted.Traversals;
            var expectedTile = view.TotalsTileSellValue.Text;
            if (scenario=="changed-tile") view.TotalsTileSellValue.Text="unrelated";
            Call("PublishScopedTotals", financial, h.Cursor, h.Get("_serverRevision"), null, (Func<bool>)(() =>
                ReferenceEquals(grid.ItemsSource, source)));
            Require(ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(held, source[0]) &&
                grid.SelectedCells.Contains(cell) && ReferenceEquals(grid.CurrentCell.Item, held) &&
                ReferenceEquals(h.Get("_totalsPublishedRead"), financial) &&
                (locked || source.Any(row => row.SellEditable)),
                "confirmed writer or selection did not join the actual rows");
            focus?.Retained(scenario=="keyed-shape"?"confirmation-small-panel":"opening-tail-and-confirmation");
            small?.ReportAfterConfirmation();
            int passes = counted.Traversals - readsAtConfirmation;
            Require(scenario=="changed-tile" ? passes>=2 : passes==0,
                $"confirmation traversals {passes}; changed figures must rebind, exact figures must not");
            Require(view.TotalsTileSellValue.Text==expectedTile,"incorrect final tile");
            var (cost,sell) = data.ArticleSubtotals();
            var canonical = (IReadOnlyList<EstimateView.TotalsRow>)Call("BuildTotalsRows", data, cost, sell, null, null)!;
            foreach (var (mounted,expected) in source.Zip(canonical))
                Require(mounted.Key==expected.Key && mounted.CostDisplay==expected.CostDisplay &&
                    mounted.SellDisplay==expected.SellDisplay && mounted.Margin==expected.Margin &&
                    mounted.CostEditable==expected.CostEditable && mounted.SellEditable==expected.SellEditable &&
                    mounted.CostRaw==expected.CostRaw && mounted.SellRaw==expected.SellRaw,
                    "opening differed from canonical money or native inputs");
            Console.WriteLine($"TOTALS_COLD_CONFIRM mode={mode} scenario={scenario} positions={count} extra_article_passes={passes}");
            var lease = h.Get("_totalsOpening")!;
            lease.GetType().GetField("Retain", priv)!.SetValue(lease, true);
            Call("ClearTotalsOpening", version);
            Require(ReferenceEquals(grid.ItemsSource, source) && source[0].CostText == held.CostText,
                "completed opening discarded its real grid");
            if(scenario=="keyed-shape")
                CheckActualKeyedTotals(h,view,financial,header,count,locked,mode);
            if(scenario=="r5926-ownership")
                CheckPublicationOwnership(h,view,doc,financial);
            if (badgeAcceptance)
            {
                // Match LoadCostTotalsAsync's normal finally handoff; do not
                // manufacture a read owner or change row-level permissions.
                h.Set("_totalsLoading",false);
                Paint("confirmed",ready:true,masked:false);
                Editor("confirmed","cost",admitted:true,editableColor:true);
                Editor("confirmed","sell",admitted:!locked,editableColor:!locked);
                if (scenario=="publication-fault")
                {
                    Require(statusShell is not null, "actual status shell missing");
                    var verifiedTile = view.TotalsTileSellValue.Text;
                    var verifiedRows = source.Select(r=>(r.Key,r.CostDisplay,r.SellDisplay)).ToArray();
                    var fault = financial with { Totals = data with { Lines = new FaultLines(data.Lines) } };
                    try
                    {
                        Call("PublishScopedTotals",fault,h.Cursor,h.Get("_serverRevision"),null,
                            (Func<bool>)(()=>ReferenceEquals(grid.ItemsSource,source)));
                        throw new InvalidOperationException("Expected injected publication fault to escape.");
                    }
                    catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException error &&
                        error.Message==PublicationFault) { }
                    Require(h.Get("_totalsBindingIncomplete") is true && h.Get("_scopedTotalsGridOriginal") is null &&
                        string.IsNullOrEmpty((string?)h.Get("_totalsRevision")) &&
                        ReferenceEquals(grid.ItemsSource,source) && view.TotalsTileSellValue.Text==verifiedTile &&
                        source.Select(r=>(r.Key,r.CostDisplay,r.SellDisplay)).SequenceEqual(verifiedRows),
                        "publication fault exposed or admitted stale/mixed amounts");
                    Require(statusShell!.Status.Text.Contains(PublicationFault,StringComparison.Ordinal) &&
                        statusShell.Status.Foreground is SolidColorBrush errorBrush && errorBrush.Color==Color.FromRgb(0xC5,0x30,0x30),
                        "actual shell fault status was lost");
                    Console.WriteLine("A1346_STATUS actual_shell_fault=True error_foreground=True");
                    Paint("publication-fault",ready:false,masked:true);
                    Editor("publication-fault","cost",admitted:false,editableColor:false);
                    Editor("publication-fault","sell",admitted:false,editableColor:false);
                    Call("PublishScopedTotals",financial,h.Cursor,h.Get("_serverRevision"),null,
                        (Func<bool>)(()=>ReferenceEquals(grid.ItemsSource,source)));
                    Require(ReferenceEquals(h.Get("_totalsPublishedRead"),financial) &&
                        ReferenceEquals(grid.ItemsSource,source) && view.TotalsTileSellValue.Text==verifiedTile &&
                        source.Select(r=>(r.Key,r.CostDisplay,r.SellDisplay)).SequenceEqual(verifiedRows),
                        "recovery did not restore the same exact generated figures");
                    Paint("recovered",ready:true,masked:false);
                    Editor("recovered","cost",admitted:true,editableColor:true);
                    Editor("recovered","sell",admitted:true,editableColor:true);
                }
            }
        }
        finally
        {
            active = false;
            read.TrySetResult(financial);
            offer.TrySetResult((data, cursor));
            ScopedEnterHarness.Wait(() => openingTask.IsCompleted, "offline Totals cleanup");
            Call("ClearTotalsOpening", version);
        }
    }

    // R59.26 is a presentation-only admission. The production WPF callbacks
    // are synchronous; use two real mounted EstimateViews (different document
    // identities), synthetic read-only figures, and the same publication route
    // as a normal scoped reload. No database or writer execution is involved.
    private static void CheckPublicationOwnership(ScopedEnterHarness a, EstimateTotalsPanel aView,
        EstimateDocument doc, SqlServerCostTotals.OwnedTotals initial)
    {
        const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
        var peerDoc = doc with { ContractId = doc.ContractId + 1, Title = "R59.26 B",
            Totals = doc.Totals with { Id = doc.ContractId + 1 } };
        using var b = new ScopedEnterHarness(peerDoc);
        object? Call(ScopedEnterHarness h, string name, params object?[] args) =>
            typeof(EstimateView).GetMethod(name, priv)!.Invoke(h.Page, args);
        void Need(bool condition, string why)
        {
            if (!condition) throw new InvalidOperationException("R59.26 #523: " + why);
        }
        FrameworkElement Panel(ScopedEnterHarness h) => (FrameworkElement)h.Page.FindName("TotalsPanel");
        int Visit(ScopedEnterHarness h) => (int)h.Get("_totalsFeedVisit")!;
        int Load(ScopedEnterHarness h) => (int)h.Get("_totalsLoadVersion")!;
        // ScopedEnterHarness installs its nonce after the constructor, so the
        // normal early InitializeScopedEstimateFeed returned without wiring
        // visibility. Initialize that existing production subscription once;
        // never enable the poll itself on these read-only supplied snapshots.
        void StopPoll(ScopedEnterHarness h) =>
            ((System.Windows.Threading.DispatcherTimer)h.Get("_scopedEstimatePollTimer")!).Stop();
        void ArmVisibilityVisits(ScopedEnterHarness h)
        {
            if (h.Get("_scopedEstimatePollTimer") is null) Call(h,"InitializeScopedEstimateFeed");
            Need(h.Get("_scopedEstimatePollTimer") is System.Windows.Threading.DispatcherTimer,
                "real visibility/feed subscription was not initialized");
            StopPoll(h);
        }
        // Deliberately keep pages mounted so that the original A panel is
        // reused on return. Real IsVisibleChanged retires the feed visit; the
        // existing supersede method retires its outstanding load generation.
        void Show(ScopedEnterHarness h, bool totals)
        {
            var visit = Visit(h);
            var load = Load(h);
            var panel = Panel(h);
            Need(panel.IsVisible!=totals, "owner switch must begin in the opposite actual visibility");
            try
            {
                h.Set("_visibleEstimateMode", totals ? "totals" : "estimate");
                panel.Visibility = totals ? Visibility.Visible : Visibility.Collapsed;
                ((FrameworkElement)h.Page.FindName("EstimateTablePanel")).Visibility =
                    totals ? Visibility.Collapsed : Visibility.Visible;
                Call(h, "SupersedeTotalsRead");
            }
            finally { StopPoll(h); }
            Need(panel.IsVisible==totals && Visit(h)>visit && Load(h)>load,
                $"visibility did not retire the actual visit/load: owner={h.Get("_contractId")} totals={totals} visible={panel.IsVisible} visits={visit}->{Visit(h)} loads={load}->{Load(h)}");
        }

        // The two visible owners use their own exact Document, nonce and
        // cursor. Keep B initially hidden but resident in its own real window.
        b.Set("_visibleEstimateMode", "estimate");
        Panel(b).Visibility = Visibility.Collapsed;
        var bView = (EstimateTotalsPanel)Call(b, "EnsureTotalsView")!;
        a.Set("_totalsLoading", false);
        a.Window.UpdateLayout();
        b.Window.UpdateLayout();
        ArmVisibilityVisits(a); ArmVisibilityVisits(b);
        bool PeerMounted() => bView.TotalsGrid.IsLoaded && bView.TotalsGrid.IsVisible &&
            ReferenceEquals(Window.GetWindow(bView.TotalsGrid),b.Window);
        // Ensure the lazy peer grid really completed its first Loaded/layout
        // before any outer synchronous ItemsSource/property notification.
        // Collapsing a mounted, retained WPF view does not detach its tree.
        Show(b,true);
        try
        {
            b.Window.UpdateLayout();
            ScopedEnterHarness.Wait(() => { StopPoll(b); return PeerMounted(); },
                "R59.26 actual peer Totals first mount");
        }
        finally { StopPoll(b); }
        Show(b,false);
        Need(bView.TotalsGrid.IsLoaded && !bView.TotalsGrid.IsVisible &&
            ReferenceEquals(Window.GetWindow(bView.TotalsGrid),b.Window),
            "peer Totals did not retain its actual mounted tree");
        Need(aView.TotalsGrid.IsLoaded && aView.TotalsGrid.IsVisible &&
            ReferenceEquals(Window.GetWindow(aView.TotalsGrid), a.Window) &&
            a.Get("_contractId") is int ai && b.Get("_contractId") is int bi && ai != bi &&
            ReferenceEquals(b.Get("_estimate"), peerDoc), "independent mounted WPF owner setup");
        var kinds = initial.EnabledKinds;
        var values = SqlTotalsArticlePolicy.Articles.Select(article => SqlWriteValue.From((double)(article switch
        {
            SqlTotalsArticle.TransportAmount => 4, SqlTotalsArticle.PnrAmount => 3,
            SqlTotalsArticle.SmrAmount => 10, _ => 0
        }))).ToArray();
        var peerOriginal = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(priv).Single().Invoke(
            [(long)peerDoc.ContractId, 14L, b.Cursor.ProtocolEpoch, SqlWriteValue.From("kp"), values,
                SqlWriteValue.From(false), SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var peerRead = new SqlServerCostTotals.OwnedTotals(initial.Totals, peerOriginal, b.Cursor, kinds, false)
            { Document = peerDoc.Totals };
        ScopedEnterHarness active = a;
        bool Active(ScopedEnterHarness h) => ReferenceEquals(active, h);
        void Publish(ScopedEnterHarness h, SqlServerCostTotals.OwnedTotals read) =>
            Call(h, "PublishScopedTotals", read, h.Cursor, h.Get("_serverRevision"), null,
                (Func<bool>)(() => Active(h)));
        ObservableCollection<EstimateView.TotalsRow> Rows(EstimateTotalsPanel view) =>
            (ObservableCollection<EstimateView.TotalsRow>)view.TotalsGrid.ItemsSource;
        // Every stale/current frame has different amounts. Varying VAT changes
        // the canonical role list and sell caption. Opposite margin signs
        // force the real final tile Foreground setter as well as Text.
        int seed = 10;
        CostTotalsData Shape(bool vatTop, bool negative)
        {
            var n = ++seed;
            var lines = initial.Totals.Lines.Select((line, i) => line with
            {
                Cost = line.Cost.HasValue ? (decimal?)(n+i+1)*(negative ? 9 : 1) : null,
                Sell = line.Sell.HasValue ? (decimal?)(n+i+1)*(negative ? 1 : 9) : null
            }).ToArray();
            var figure = initial.Totals with { Lines = lines, VatTop = vatTop, VatRate = vatTop ? 20m : 0m };
            var (_, sell) = figure.ArticleSubtotals();
            return figure with { Vat = vatTop ? sell/5m : 0m, Total = vatTop ? sell*1.2m : sell };
        }
        static object RowValue(EstimateView.TotalsRow row) =>
            (row.Key, row.Kind, row.Name, row.NameTip, row.CostText, row.CostDisplay, row.CostRaw,
                row.SellText, row.SellDisplay, row.SellRaw, row.Margin, row.MarginText, row.PctText,
                row.MarginNeg, row.CostEditable, row.SellEditable, row.SellTip);
        void Exact(ScopedEnterHarness h, EstimateTotalsPanel view, SqlServerCostTotals.OwnedTotals read,
            string phase)
        {
            var rows = Rows(view);
            var figure = read.Totals;
            var (cost, sell) = figure.ArticleSubtotals();
            var canonical = (IReadOnlyList<EstimateView.TotalsRow>)Call(h, "BuildTotalsRows", figure, cost, sell, null, null)!;
            Need(rows.Select(RowValue).SequenceEqual(canonical.Select(RowValue)), phase + " stale or mixed rows");
            var margin = sell-cost;
            var pct = TotalsDisplayPolicy.PercentText(cost,sell);
            var marginText = pct.Length>0 ? $"{Money.Format(margin)}  ·  {pct}" : sell!=0 ? Money.Format(margin) : "—";
            Need(view.TotalsTileCostValue.Text==Money.Format(cost) &&
                view.TotalsTileSellCaption.Text==(figure.VatTop ? "Розница — всего с НДС" : "Розница — всего") &&
                view.TotalsTileSellValue.Text==Money.Format(figure.VatTop ? figure.Total : sell) &&
                view.TotalsTileMarginValue.Text==marginText &&
                ReferenceEquals(view.TotalsTileMarginValue.Foreground, margin<0 ? CellRenderBrushes.Danger : CellRenderBrushes.Text),
                phase + " stale or mixed tiles");
            Need(ReferenceEquals(h.Get("_costTotalsData"),figure) &&
                ReferenceEquals(h.Get("_totalsShownData"),figure) &&
                Equals(h.Get("_totalsShownSubtotals"),(cost,sell)) &&
                ReferenceEquals(h.Get("_totalsPublishedRead"),read) &&
                ReferenceEquals(h.Get("_totalsPublishedCursor"),read.Cursor) &&
                ReferenceEquals(h.Get("_totalsFeedOwner"),h.Cursor) &&
                ReferenceEquals(h.Get("_totalsFeedObserved"),read.Cursor) &&
                ReferenceEquals(h.Get("_scopedTotalsGridOriginal"),read.Original) &&
                Equals(h.Get("_totalsRevision"),h.Get("_serverRevision")) &&
                h.Get("_totalsBindingIncomplete") is false && h.Submitted.Length==0,
                phase + " stale publication authority/revision or unexpected submission");
        }
        Action Witness(ScopedEnterHarness h, EstimateTotalsPanel view, SqlServerCostTotals.OwnedTotals read, string phase)
        {
            Exact(h,view,read,phase);
            var grid = view.TotalsGrid;
            var rows = Rows(view);
            var instances = rows.ToArray();
            var cell = new DataGridCellInfo(rows.Single(row=>row.Key=="reserve"),
                grid.Columns.Single(column=>column.SortMemberPath=="sell"));
            grid.SelectedCells.Clear();
            grid.CurrentCell=cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            Need(grid.CurrentCell.Equals(cell) && grid.SelectedCells.Contains(cell), phase+" actual selected/current cell");
            return () =>
            {
                Exact(h,view,read,phase+" after retired callback");
                Need(ReferenceEquals(grid.ItemsSource,rows) && rows.SequenceEqual(instances) &&
                    grid.CurrentCell.Equals(cell) && grid.SelectedCells.Count==1 && grid.SelectedCells.Contains(cell),
                    phase+" stale source/row/current/selected identity");
            };
        }
        // Positive controls: same-key update preserves canonical row objects;
        // an actual change in roles rebuilds the list in both directions.
        var normal = initial with { Totals = Shape(true,false) };
        Publish(a,normal); Exact(a,aView,normal,"ordinary 10 roles");
        var originalRows = Rows(aView); var originals = originalRows.ToArray();
        var sameKeys = initial with { Totals = Shape(true,false) };
        Publish(a,sameKeys); Exact(a,aView,sameKeys,"ordinary same-key update");
        Need(ReferenceEquals(Rows(aView),originalRows) && originalRows.SequenceEqual(originals),
            "ordinary update replaced retained row instances");
        var fewer = initial with { Totals=Shape(false,false) };
        Publish(a,fewer); Exact(a,aView,fewer,"ordinary role change 10->8");
        Need(!ReferenceEquals(Rows(aView),originalRows) && Rows(aView).Count==8 && originalRows.Count==10,
            "ordinary role replacement did not rebuild the canonical keys");
        var eight = Rows(aView);
        var more = initial with { Totals=Shape(true,false) };
        Publish(a,more); Exact(a,aView,more,"ordinary role change 8->10");
        Need(!ReferenceEquals(Rows(aView),eight) && Rows(aView).Count==10, "ordinary roles did not recover");
        Console.WriteLine("R5926_ORDINARY_PASS same_instances=true roles=10-8-10 no_sql=true");

        foreach (var phase in new[] {"items-source","row-notification","tile-cost","tile-caption",
            "tile-sell","tile-margin","tile-brush"})
        {
            var baseline = initial with { Totals=Shape(true,false) };
            Publish(a,baseline); Exact(a,aView,baseline,phase+" before");
            var oldRows = Rows(aView);
            var stale = initial with { Totals=Shape(phase is not ("items-source" or "tile-caption"),true) };
            var currentB = peerRead with { Totals=Shape(false,true) };
            var currentA = initial with { Totals=Shape(true,false) };
            var oldVisit = Visit(a); var oldLoad = Load(a);
            int callbacks = 0;
            Exception? callbackFailure = null;
            Action? checkB = null, checkA = null;
            void Switch()
            {
                if (callbacks++!=0) return;
                try
                {
                    Need(Active(a), phase+" did not enter the actual A publication");
                    // During this callback the old parent predicate is false
                    // for B, then becomes true again for A. Only a genuinely
                    // retired visit/load and exact publication can reject A0.
                    active=b;
                    Show(a,false); Show(b,true);
                    Need(PeerMounted(),
                        $"{phase} B is not mounted: loaded={bView.TotalsGrid.IsLoaded} visible={bView.TotalsGrid.IsVisible} owner={ReferenceEquals(Window.GetWindow(bView.TotalsGrid),b.Window)}");
                    Publish(b,currentB);
                    checkB=Witness(b,bView,currentB,phase+" B");
                    checkB();
                    active=a;
                    Show(b,false); Show(a,true);
                    Publish(a,currentA);
                    checkA=Witness(a,aView,currentA,phase+" newest A");
                    checkA();
                }
                catch(Exception error) { callbackFailure=error; throw; }
            }

            var grid = aView.TotalsGrid;
            var first = oldRows[0];
            System.ComponentModel.DependencyPropertyDescriptor? descriptor = null;
            DependencyObject? target = null;
            EventHandler dpChanged = (_,_)=>Switch();
            System.ComponentModel.PropertyChangedEventHandler rowChanged = (_,_)=>Switch();
            if (phase=="row-notification") first.PropertyChanged+=rowChanged;
            else
            {
                (DependencyObject Target, System.ComponentModel.DependencyPropertyDescriptor Descriptor) binding = phase switch
                {
                    "items-source" => (grid,System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(DataGrid))),
                    "tile-cost" => (aView.TotalsTileCostValue,System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))),
                    "tile-caption" => (aView.TotalsTileSellCaption,System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))),
                    "tile-sell" => (aView.TotalsTileSellValue,System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))),
                    "tile-margin" => (aView.TotalsTileMarginValue,System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))),
                    _ => (aView.TotalsTileMarginValue,System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.ForegroundProperty,typeof(TextBlock)))
                };
                (target,descriptor) = binding;
                descriptor!.AddValueChanged(target,dpChanged);
            }
            try { Publish(a,stale); }
            finally
            {
                if (phase=="row-notification") first.PropertyChanged-=rowChanged;
                else descriptor!.RemoveValueChanged(target,dpChanged);
            }
            if (callbackFailure is not null) throw new InvalidOperationException(phase+" synchronous callback failed",callbackFailure);
            Need(callbacks>0 && checkA is not null && checkB is not null && Active(a) &&
                Visit(a)>oldVisit && Load(a)>oldLoad, phase+" lacked real A->B->A callback/retirement");
            checkB!(); checkA!();
            Console.WriteLine($"R5926_CALLBACK_PASS phase={phase} callbacks={callbacks} visits={oldVisit}->{Visit(a)} loads={oldLoad}->{Load(a)} B_exact=true newest_A_exact=true row_tile_cursor_selection_exact=true no_sql=true");
        }
        Need(a.Submitted.Length==0 && b.Submitted.Length==0, "test attempted a submission");
        Console.WriteLine("R5926_RESULT callbacks=7/7 ordinary=PASS native_sql=false submissions=0");
    }


    // Observe the actual clipped Totals panel, not a fabricated large grid.
    // The production producer and Background append remain unmodified.
    private sealed class SmallTotalsTailWitness : IDisposable
    {
        private readonly ScopedEnterHarness h;
        private readonly EstimateTotalsPanel view;
        private readonly DataGrid grid;
        private readonly int total;
        private readonly Task heldRead;
        private readonly System.ComponentModel.DependencyPropertyDescriptor descriptor;
        private ObservableCollection<EstimateView.TotalsRow>? source;
        private EstimateView.TotalsRow[]? firstRows;
        private EstimateView.TotalsRow? focusedRow;
        private A1358FocusWitness? focus;
        private System.Windows.Threading.DispatcherOperation? capture;
        private Exception? failure;
        private bool captured, disposed;
        private int beforeFirstAdd = -1, added;
        private double startY, startOffset;

        internal int Budget { get; }

        private static void Need(bool condition, string why)
        {
            if (!condition) throw new InvalidOperationException("A1358 small Totals: " + why);
        }

        internal SmallTotalsTailWitness(ScopedEnterHarness h, EstimateTotalsPanel view, int total, Task heldRead)
        {
            this.h = h;
            this.view = view;
            this.grid = view.TotalsGrid;
            this.total = total;
            this.heldRead = heldRead;
            A1358FocusWitness.VerifyAdmission();
            Need(A1358FocusWitness.Enabled && grid.ItemsSource is null, "strict private empty mount required");
            var budget = typeof(EstimateView).GetMethod("TotalsOpeningBudget",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            int chosen = 0;
            // Keep the real scroll layout and row sizes. Only resize the private
            // host until the product's own clipped viewport budget is smaller
            // than its actual, bounded canonical set of article rows.
            foreach (double height in new[] { 640d, 560d, 480d, 420d, 360d, 320d })
            {
                h.Window.Height = height;
                Layout();
                var outer = GridViewportOffsets.FindViewport(view.TotalsScroll);
                var inner = GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid));
                int measured = (int)budget.Invoke(null, [view])!;
                if (measured >= 4 && measured < total && outer is { ActualHeight: > 0 } &&
                    inner is not null && outer.IsAncestorOf(inner) &&
                    inner.TranslatePoint(new Point(), outer).Y < outer.ActualHeight)
                {
                    chosen = measured;
                    break;
                }
            }
            Need(chosen > 0, "NOT_EXERCISED: real host never exposed a smaller nonzero clipped viewport");
            Budget = chosen;
            descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
            descriptor.AddValueChanged(grid, Mounted);
        }

        private void Layout()
        {
            h.Window.UpdateLayout();
            grid.UpdateLayout();
            grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
            h.Window.UpdateLayout();
        }

        private void Mounted(object? sender, EventArgs e)
        {
            if (disposed || source is not null ||
                grid.ItemsSource is not ObservableCollection<EstimateView.TotalsRow> mounted) return;
            source = mounted;
            firstRows = mounted.ToArray();
            mounted.CollectionChanged += RowsChanged;
            // Loaded is above the producer's Background append. No hold or
            // pause is inserted into the product; a raced tail is a failed
            // witness, not something to manufacture by trimming/rebinding.
            capture = grid.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(CaptureBeforeTail));
        }

        private void RowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add) return;
            int count = e.NewItems?.Count ?? 0;
            if (beforeFirstAdd < 0) beforeFirstAdd = source!.Count - count;
            added += count;
        }

        private void CaptureBeforeTail()
        {
            try
            {
                Need(!disposed && !heldRead.IsCompleted && source is not null && firstRows is not null &&
                    ReferenceEquals(grid.ItemsSource, source) && firstRows.Length == Budget &&
                    firstRows.Length < total && source.Count == firstRows.Length && beforeFirstAdd < 0,
                    "NOT_EXERCISED: no exact real prefix before first append");
                var row = firstRows![0];
                var column = grid.Columns[1];
                var cell = new DataGridCellInfo(row, column);
                grid.CurrentCell = cell;
                if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
                Need(!grid.BeginEdit(), "pending native read allowed cell editing");
                focus = A1358FocusWitness.Capture(grid, row, column, "Totals");
                focus?.ArmA1359("tiny-clipped-opening",true,view.TotalsScroll);
                Need(focus is not null && source!.Count == firstRows.Length && beforeFirstAdd < 0,
                    "NOT_EXERCISED: tail ran before genuine focus");
                focusedRow = row;
                var outer = GridViewportOffsets.FindViewport(view.TotalsScroll)!;
                int visible = GridViewportOffsets.RealizedRows(grid)
                    .Count(r => GridViewportOffsets.RowY(r, outer, requireIntersection: true) is not null);
                Need(visible > 0 && visible <= firstRows.Length && firstRows.Length <= visible + 4,
                    $"real clipped viewport+4 mismatch {visible}/{firstRows.Length}");
                startY = MeasureAnchor();
                startOffset = view.TotalsScroll.VerticalOffset;
                Console.WriteLine($"A1358_TOTALS_TINY_MOUNT prefix={firstRows.Length} budget={Budget} visible={visible} full={total} focus=OBSERVED read_pending=true");
            }
            catch (Exception ex) { failure = ex; }
            finally { captured = true; }
        }

        private double MeasureAnchor()
        {
            var outer = GridViewportOffsets.FindViewport(view.TotalsScroll);
            var row = focusedRow is null ? null : grid.ItemContainerGenerator.ContainerFromItem(focusedRow) as DataGridRow;
            if (outer is null || row is null || !ReferenceEquals(row.Item, focusedRow) ||
                GridViewportOffsets.RowY(row, outer, requireIntersection: true) is not double y)
                throw new InvalidOperationException("actual focused Totals row no longer intersects the outer viewport");
            return y;
        }

        internal A1358FocusWitness ObserveTail(ObservableCollection<EstimateView.TotalsRow> mounted)
        {
            ScopedEnterHarness.Wait(() => captured, "A1358 actual tiny viewport focus");
            if (failure is not null) throw new InvalidOperationException("A1358 tiny viewport focus failed", failure);
            Need(ReferenceEquals(mounted, source) && focus is not null && firstRows is not null && !heldRead.IsCompleted,
                "focus witness lost its held native read/source");
            ScopedEnterHarness.Wait(() => !ReferenceEquals(grid.ItemsSource, mounted) ||
                mounted.Count >= total, "A1358 actual tiny viewport tail");
            Need(ReferenceEquals(grid.ItemsSource, mounted) && mounted.Count == total &&
                beforeFirstAdd == firstRows!.Length && added == total - firstRows.Length &&
                firstRows.SequenceEqual(mounted.Take(firstRows.Length), ReferenceEqualityComparer.Instance) &&
                !heldRead.IsCompleted && h.Submitted.Length == 0,
                "tail did not append every remaining row to the genuine focused prefix");
            focus!.Retained("opening-tail-before-confirmation");
            Layout();
            focus.Retained("opening-tail-before-confirmation-layout");
            Console.WriteLine($"A1358_TOTALS_TAIL_PASS prefix={firstRows.Length} full={mounted.Count} added={added} focus=OBSERVED read_pending=true no_sql=true");
            ReportPixel("after-tail");
            return focus;
        }

        internal void ReportAfterConfirmation()
        {
            Layout();
            Need(h.Submitted.Length==0 && focus is not null, "confirmation attempted a write or lost its focus witness");
            focus!.Retained("opening-tail-and-confirmation-layout");
            ReportPixel("after-confirmation");
        }

        private void ReportPixel(string phase)
        {
            // A1359 is independent of the focus criterion. This narrow
            // Totals-only measurement must not falsely close its five grids.
            try
            {
                double y = MeasureAnchor(), offset = view.TotalsScroll.VerticalOffset;
                bool pass = ReferenceEquals(grid.ItemsSource, source) && Math.Abs(y - startY) <= 1d;
                Console.WriteLine(FormattableString.Invariant(
                    $"A1359_TOTALS_PIXEL_{(pass ? "PASS" : "FAIL")} phase={phase} key={focusedRow!.Key} y_dip={startY:F2}->{y:F2} outer_offset={startOffset:F2}->{offset:F2} same_source={ReferenceEquals(grid.ItemsSource, source)}"));
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine($"A1359_TOTALS_PIXEL_NOT_EXERCISED phase={phase} why={ex.Message}");
            }
        }

        public void Dispose()
        {
            disposed = true;
            if (capture?.Status == System.Windows.Threading.DispatcherOperationStatus.Pending) capture.Abort();
            descriptor.RemoveValueChanged(grid, Mounted);
            if (source is not null) source.CollectionChanged -= RowsChanged;
        }
    }


    // Negative controls for the same shared key adapter. A mounted synthetic
    // table is sufficient here; the preceding real Totals publication proves
    // the actual WPF stale-nonmember failure and repair.
    private sealed class RejectedAnchorProbe(string key, string name)
    {
        public string Key { get; } = key;
        public string Name { get; set; } = name;
    }

    private static void CheckRejectedCurrentGuards()
    {
        using var host = new ViewportColumnFitChecks.Host();
        var grid = new DataGrid { AutoGenerateColumns=false, CanUserAddRows=false, SelectionUnit=DataGridSelectionUnit.Cell };
        var column = new DataGridTextColumn
        {
            Header="Name",
            Binding=new System.Windows.Data.Binding(nameof(RejectedAnchorProbe.Name))
        };
        grid.Columns.Add(column);
        string? Key(object item)=>(item as RejectedAnchorProbe)?.Key;
        void Need(bool condition,string phase)
        {
            if (!condition) throw new InvalidOperationException("A1358 rejected-anchor guard: "+phase);
        }
        void Select(RejectedAnchorProbe row)
        {
            grid.CurrentCell=new DataGridCellInfo(row,column);
            grid.SelectedCells.Clear();
            grid.SelectedCells.Add(grid.CurrentCell);
            host.Layout(grid);
            Need(GridSelectionScope.IsCurrentVisibleCell(grid,grid.CurrentCell) &&
                ReferenceEquals(grid.CurrentCell.Item,row) && grid.SelectedCells.Contains(grid.CurrentCell),"real target not selected");
        }
        GridViewportOffsets.KeyedView Capture(out RejectedAnchorProbe old)
        {
            old=new RejectedAnchorProbe("duplicate","old");
            var dup=new RejectedAnchorProbe("duplicate","second");
            grid.ItemsSource=new ObservableCollection<RejectedAnchorProbe>([old,dup]);
            host.Layout(grid);
            Select(old);
            var view=GridViewportOffsets.KeyedView.Capture(grid,Key);
            Need(view.CurrentKey is null && view.Cells.Length==0 && view.RejectedCurrent is { } rejected &&
                ReferenceEquals(rejected.Item,old) && ReferenceEquals(rejected.Column,column),"exact rejected old identity missing");
            return view;
        }
        void Unchanged(ObservableCollection<RejectedAnchorProbe> current,RejectedAnchorProbe target,string phase)
        {
            Need(ReferenceEquals(grid.ItemsSource,current) && grid.CurrentCell.IsValid &&
                ReferenceEquals(grid.CurrentCell.Item,target) && ReferenceEquals(grid.CurrentCell.Column,column) &&
                grid.SelectedCells.Contains(grid.CurrentCell),phase);
        }

        // Even the same rejected object can still be a legitimate member of
        // the new view (for example after a filter). Do not clear it.
        var view=Capture(out var retained);
        var next=new ObservableCollection<RejectedAnchorProbe>([retained,new("new","other")]);
        grid.ItemsSource=next; host.Layout(grid); Select(retained);
        Need(!view.Restore(grid,Key,()=>ReferenceEquals(grid.ItemsSource,next)),"retained member must retire stale restore");
        Unchanged(next,retained,"retained current/selection changed");

        // The rejected old key cannot displace a different valid cell chosen
        // after mounting its replacement.
        view=Capture(out _);
        var newer=new RejectedAnchorProbe("new","new valid selection");
        next=new ObservableCollection<RejectedAnchorProbe>([new("duplicate","new canonical"),newer]);
        grid.ItemsSource=next; host.Layout(grid); Select(newer);
        Need(!view.Restore(grid,Key,()=>ReferenceEquals(grid.ItemsSource,next)),"newer current must retire stale restore");
        Unchanged(next,newer,"new valid current/selection changed");
        Need(!view.Restore(grid,Key,()=>false),"retired owner accepted");
        Unchanged(next,newer,"retired owner changed current");

        // An open real editor is a layout fence, not authority to clear the
        // rejected anchor. Leave its draft unsubmitted and cancel locally.
        var editor=ScopedEnterHarness.Begin(grid,newer,column);
        Need(editor is not null && GridEditInteraction.HasLayoutBlockingEdit(grid),"real active editor not exercised");
        try
        {
            editor!.Text="private test draft";
            Need(!view.Restore(grid,Key,()=>ReferenceEquals(grid.ItemsSource,next)) &&
                ReferenceEquals(grid.ItemsSource,next) && ReferenceEquals(grid.CurrentCell.Item,newer) &&
                GridEditInteraction.HasLayoutBlockingEdit(grid) &&
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),editor) &&
                editor.Text=="private test draft","active editor or its draft was disturbed");
        }
        finally
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
        }

        // WPF's SelectedCellsChanged is synchronous even on the same source.
        // Start with two real selected cells and no current, so the rejected
        // old view may start removing them. The first removal installs the
        // surviving new current; the second removal must never take place.
        var callbackView=Capture(out _);
        var a=new RejectedAnchorProbe("a","first new cell");
        var b=new RejectedAnchorProbe("b","second new cell");
        var callbackSource=new ObservableCollection<RejectedAnchorProbe>([a,b]);
        grid.ItemsSource=callbackSource; host.Layout(grid);
        var aCell=new DataGridCellInfo(a,column);
        var bCell=new DataGridCellInfo(b,column);
        grid.SelectedCells.Clear();
        grid.CurrentCell=default;
        grid.SelectedCells.Add(aCell);
        grid.SelectedCells.Add(bCell);
        grid.CurrentCell=default;
        Need(!grid.CurrentCell.IsValid && grid.SelectedCells.Count==2 &&
            grid.SelectedCells.Contains(aCell) && grid.SelectedCells.Contains(bCell),
            "same-source callback NOT_EXERCISED: two selected cells and invalid current required");
        DataGridCellInfo? survivor=null;
        int callbacks=0, laterMutations=0;
        bool installing=false;
        SelectedCellsChangedEventHandler change=(_,args)=>
        {
            if (installing) return;
            if (callbacks!=0) { laterMutations++; return; }
            if (args.RemovedCells.Count==0) return;
            callbacks++;
            if (grid.SelectedCells.Count!=1) return;
            var remaining=grid.SelectedCells[0];
            survivor=remaining;
            installing=true;
            try
            {
                grid.CurrentCell=remaining;
                if (!grid.SelectedCells.Contains(remaining)) grid.SelectedCells.Add(remaining);
            }
            finally { installing=false; }
        };
        bool restored;
        grid.SelectedCellsChanged+=change;
        try { restored=callbackView.Restore(grid,Key,()=>ReferenceEquals(grid.ItemsSource,callbackSource)); }
        finally { grid.SelectedCellsChanged-=change; }
        Need(!restored && callbacks==1 && laterMutations==0 && survivor is { } kept &&
            ReferenceEquals(grid.ItemsSource,callbackSource) && GridSelectionScope.IsCurrentVisibleCell(grid,grid.CurrentCell) &&
            ReferenceEquals(grid.CurrentCell.Item,kept.Item) && ReferenceEquals(grid.CurrentCell.Column,kept.Column) &&
            grid.SelectedCells.Count==1 && ReferenceEquals(grid.SelectedCells[0].Item,kept.Item) &&
            ReferenceEquals(grid.SelectedCells[0].Column,kept.Column),
            $"same-source callback displaced new current/selection: callbacks={callbacks} later_mutations={laterMutations}");
        Console.WriteLine("A1358_REJECTED_CURRENT_SAME_SOURCE_PASS callback=1 later_mutations=0 survivor_current=true survivor_selected=true no_sql=true");

        // A reentrant owner may replace both source and current while the
        // authorization callback is evaluated. Never apply the old selection.
        var fresh=new RejectedAnchorProbe("fresh","new source");
        var replacement=new ObservableCollection<RejectedAnchorProbe>([fresh]);
        Need(!view.Restore(grid,Key,()=>
        {
            grid.ItemsSource=replacement;
            host.Layout(grid);
            Select(fresh);
            return false;
        }),"reentrant owner unexpectedly accepted");
        Unchanged(replacement,fresh,"reentrant replacement lost its current/selection");
        Console.WriteLine("A1358_REJECTED_CURRENT_GUARDS_PASS retained_member=true independent_current=true retired_owner=true real_editor=true reentrant_source=true no_sql=true");
    }

    private static void CheckActualKeyedTotals(ScopedEnterHarness h, EstimateTotalsPanel view,
        SqlServerCostTotals.OwnedTotals initial, ContractTotals header, int count, bool locked, string mode)
    {
        var grid=view.TotalsGrid;
        var page=h.Page;
        const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
        var publish=typeof(EstimateView).GetMethod("PublishScopedTotals",priv)!;
        var build=typeof(EstimateView).GetMethod("BuildTotalsRows",priv)!;
        var names=new[]{"mat","smr","pnr","trans","consumables","other","reserve","total","vat","grand"};
        long Key(object item)=>Array.IndexOf(names,((EstimateView.TotalsRow)item).Key);
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("A1358 Totals keyed "+why);}
        void Layout(){h.Window.UpdateLayout();grid.UpdateLayout();grid.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Loaded);h.Window.UpdateLayout();}
        CostTotalsData Shape(bool vatTop)=>SqlServerCostTotals.ProjectTotals(
            new(50m*count,0,5m*count,0,0,0,header.Materials,header.Smr),header,0,vatTop,locked,!locked&&mode=="sum",
            0,3,0,4,0,0,0);
        SqlServerCostTotals.OwnedTotals Publish(CostTotalsData figure,Func<bool>? live=null)
        {
            var read=initial with{Totals=figure};
            publish.Invoke(page,[read,h.Cursor,h.Get("_serverRevision"),null,live]);
            Layout();return read;
        }
        ObservableCollection<EstimateView.TotalsRow> Rows()=> (ObservableCollection<EstimateView.TotalsRow>)grid.ItemsSource;
        var column=grid.Columns.Single(c=>c.SortMemberPath=="sell");
        A1358FocusWitness FocusKey(string key)
        {
            var row=Rows().Single(r=>r.Key==key);
            var witness=A1358FocusWitness.Capture(grid,row,column,"Totals")!;
            witness.ArmA1359("canonical-shape",false,view.TotalsScroll);
            return witness;
        }
        void ExactCanonical(CostTotalsData figure)
        {
            var (cost,sell)=figure.ArticleSubtotals();
            var expected=(IReadOnlyList<EstimateView.TotalsRow>)build.Invoke(page,[figure,cost,sell,null,null])!;
            Need(Rows().Select(row=>(row.Key,row.CostDisplay,row.SellDisplay,row.Margin))
                .SequenceEqual(expected.Select(row=>(row.Key,row.CostDisplay,row.SellDisplay,row.Margin))),"non-canonical rebound rows");
            Need(h.Submitted.Length==0,"read-only selection test unexpectedly submitted write");
        }
        // Genuine same-owner 10->8 and 8->10 changed physical Key list.
        if (A1359ViewportWitness.Enabled)
        {
            // A smaller real host creates outer scrolling without altering
            // the Totals grid/template or manufacturing article rows.
            h.Window.Height=420;
            Layout();
        }
        var old=Rows(); var prior=old.Single(r=>r.Key=="pnr"); var witness=FocusKey("pnr");
        var nextFigure=Shape(false); var read1=Publish(nextFigure);
        Need(!ReferenceEquals(Rows(),old)&&Rows().Count==8&&
            Rows().Count(r=>r.Key=="pnr")==1&&!ReferenceEquals(Rows().Single(r=>r.Key=="pnr"),prior)&&
            ReferenceEquals(h.Get("_totalsPublishedRead"),read1),"actual 10->8 replacement missing");
        witness.Rebuilt(Key,"actual-canonical-shape-10-to-8"); ExactCanonical(nextFigure);
        old=Rows(); prior=old.Single(r=>r.Key=="pnr"); witness=FocusKey("pnr");
        var backFigure=Shape(true); var read2=Publish(backFigure);
        Need(!ReferenceEquals(Rows(),old)&&Rows().Count==10&&!ReferenceEquals(Rows().Single(r=>r.Key=="pnr"),prior)&&
             ReferenceEquals(h.Get("_totalsPublishedRead"),read2),"actual 8->10 replacement missing");
        witness.Rebuilt(Key,"actual-canonical-shape-8-to-10"); ExactCanonical(backFigure);
        // Controlled malformed old visual cache: do not promote the duplicate old anchor.
        var dup=new EstimateView.TotalsRow{Key="pnr",Kind="line",Name="deliberate ambiguous visual row"};
        Rows().Add(dup); Layout();
        var ambiguousSource=Rows();
        var ambiguous=ambiguousSource.First(r=>r.Key=="pnr");
        _=A1358FocusWitness.Capture(grid,ambiguous,column,"Totals-ambiguous-old");
        bool diagnostic = Environment.GetEnvironmentVariable("GMC_A1358_TOTALS_DIAGNOSTIC")=="ambiguous";
        if (!diagnostic) Publish(Shape(false));
        else
        {
            Need(ambiguousSource.Count(r=>r.Key=="pnr")==2 && !ReferenceEquals(ambiguous,dup),
                "diagnostic old duplicate fixture is not exact");
            var saved = GridViewportOffsets.KeyedView.Capture(grid,item=>(item as EstimateView.TotalsRow)?.Key);
            Need(saved.CurrentKey!="pnr" && saved.Cells.All(c=>c.Key!="pnr") &&
                saved.CurrentAnchor?.Key!="pnr" && saved.TopAnchor?.Key!="pnr",
                "diagnostic capture itself accepted ambiguous old key");
            Console.WriteLine("A1358_TOTALS_AMBIGUITY_CAPTURE old_count=2 current_rejected=true selected_rejected=true anchor_rejected=true");
            string Describe(object? item)
            {
                if (item is not EstimateView.TotalsRow row) return "none";
                var live = (grid.ItemsSource as ObservableCollection<EstimateView.TotalsRow>)?.Any(r=>ReferenceEquals(r,row))==true;
                string relation = ReferenceEquals(row,ambiguous) ? "old-pnr" : ReferenceEquals(row,dup) ? "old-duplicate" :
                    live ? "live-other-instance" : "other-nonmember";
                return $"{row.Key}:{relation}:member={live}";
            }
            void Trace(string phase)
            {
                var cell = grid.CurrentCell;
                string selected = string.Join(",",grid.SelectedCells.Select(c=>Describe(c.Item)));
                Console.WriteLine($"A1358_TOTALS_AMBIGUITY_TRACE phase={phase} source={(ReferenceEquals(grid.ItemsSource,ambiguousSource)?"old":"new")} rows={grid.Items.Count} current_valid={cell.IsValid} current={Describe(cell.Item)} current_live={GridSelectionScope.IsCurrentVisibleCell(grid,cell)} selected=[{selected}]");
            }
            var dp=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(DataGrid))!;
            EventHandler sourceChanged=(_,_)=>Trace("actual-source-change");
            EventHandler<EventArgs> currentChanged=(_,_)=>Trace("actual-current-change");
            SelectedCellsChangedEventHandler selectionChanged=(_,_)=>Trace("actual-selection-change");
            SqlServerCostTotals.OwnedTotals? read3=null;
            var ambiguousFigure=Shape(false);
            dp.AddValueChanged(grid,sourceChanged);
            grid.CurrentCellChanged+=currentChanged;
            grid.SelectedCellsChanged+=selectionChanged;
            try
            {
                Trace("before");
                read3=Publish(ambiguousFigure);
                Trace("after-layout");
            }
            finally
            {
                dp.RemoveValueChanged(grid,sourceChanged);
                grid.CurrentCellChanged-=currentChanged;
                grid.SelectedCellsChanged-=selectionChanged;
            }
            Need(read3 is not null && !ReferenceEquals(Rows(),ambiguousSource) && Rows().Count==8 &&
                Rows().Count(r=>r.Key=="pnr")==1 && ReferenceEquals(h.Get("_totalsPublishedRead"),read3),
                "actual ambiguous-shape publication missing (not evidence of promoted current)");
            ExactCanonical(ambiguousFigure);
            var newPnr=Rows().Single(r=>r.Key=="pnr");
            var current=grid.CurrentCell;
            bool liveNew=ReferenceEquals(current.Item,newPnr) && GridSelectionScope.IsCurrentVisibleCell(grid,current);
            bool staleOld=ReferenceEquals(current.Item,ambiguous)||ReferenceEquals(current.Item,dup);
            bool selectedNew=grid.SelectedCells.Any(c=>ReferenceEquals(c.Item,newPnr));
            string result=liveNew?"CURRENT_LIVE_NEW_PNR":staleOld?"CURRENT_STALE_OLD_NONMEMBER":
                selectedNew?"SELECTED_LIVE_PNR":current.Item is EstimateView.TotalsRow {Key:"pnr"}?"CURRENT_OTHER_PNR":"CLEAN";
            Console.WriteLine($"A1358_TOTALS_AMBIGUITY_DIAG result={result} current_valid={current.IsValid} live_new={liveNew} stale_old={staleOld} selected_new={selectedNew} rows={Rows().Count} no_sql=true");
        }
        Need(Rows().Count(r=>r.Key=="pnr")==1 && !grid.SelectedCells.Any(c=>c.Item is EstimateView.TotalsRow {Key:"pnr"}) &&
            grid.CurrentCell.Item is not EstimateView.TotalsRow {Key:"pnr"},"ambiguous old key promoted");
        Console.WriteLine("A1358_TOTALS_AMBIGUOUS_OLD_PASS");
        // Controlled reentrant mount: retire old publication and install independently derived current test owner's actual rows.
        var oldSource=Rows(); var oldRead=h.Get("_totalsPublishedRead");
        var freshFigure=Shape(false);
        var (cc,ss)=freshFigure.ArticleSubtotals();
        var fresh=new ObservableCollection<EstimateView.TotalsRow>(
            (IReadOnlyList<EstimateView.TotalsRow>)build.Invoke(page,[freshFigure,cc,ss,null,null])!);
        var chosen=fresh.Single(r=>r.Key=="reserve"); var active=true; var mounted=false;
        var descriptor=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(DataGrid));
        EventHandler switched=(_,_)=>{
            if(mounted||ReferenceEquals(grid.ItemsSource,oldSource))return;
            mounted=true; active=false; grid.ItemsSource=fresh;
            grid.CurrentCell=new DataGridCellInfo(chosen,column);
            if(!grid.SelectedCells.Contains(grid.CurrentCell))grid.SelectedCells.Add(grid.CurrentCell);
        };
        descriptor.AddValueChanged(grid,switched);
        try{Publish(Shape(true),()=>active);}finally{descriptor.RemoveValueChanged(grid,switched);}
        Need(mounted&&!active&&ReferenceEquals(grid.ItemsSource,fresh)&&ReferenceEquals(grid.CurrentCell.Item,chosen)&&
            grid.SelectedCells.Any(c=>ReferenceEquals(c.Item,chosen)&&ReferenceEquals(c.Column,column))&&
            ReferenceEquals(h.Get("_totalsPublishedRead"),oldRead)&&h.Submitted.Length==0,"retired mount overwrote new source/selection");
        Console.WriteLine("A1358_TOTALS_REENTRANT_MOUNT_PASS exact_new_source=true current=true selection=true no_sql=true");
        if (diagnostic) CheckRejectedCurrentGuards();
    }

}
