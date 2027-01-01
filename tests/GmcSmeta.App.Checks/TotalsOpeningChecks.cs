using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.Core.Demo;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class TotalsOpeningChecks
{
    internal static void Run()
    {
        if(Environment.GetEnvironmentVariable("GMC_A1358_TOTALS_KEYED")=="1")
        {
            if(!A1358FocusWitness.Enabled)
                throw new InvalidOperationException("A1358 keyed route requires strict private focus witness.");
            CheckOpening("keyed-shape","sum",2601);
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
    // DEMO profile and clearing its SQL environment. No native SQL proof.
    internal static void RunBadgeAcceptance()
    {
        if (!DemoMode.Active || Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("A1346 requires a private desktop, isolated DEMO profile and no SQL target.");
        _ = DemoMode.ProfilePath(System.IO.Path.GetTempPath());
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
            if (!DemoMode.Active || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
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
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            Require(!grid.BeginEdit(), "pending native read allowed cell editing");
            var focus = scenario is "confirm" or "keyed-shape" ? A1358FocusWitness.Capture(grid,held,cell.Column,"Totals") : null;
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
            return A1358FocusWitness.Capture(grid,row,column,"Totals")!;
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
        var ambiguous=Rows().First(r=>r.Key=="pnr");
        _=A1358FocusWitness.Capture(grid,ambiguous,column,"Totals-ambiguous-old");
        Publish(Shape(false));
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
    }

}
