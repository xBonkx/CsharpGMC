using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class TotalsOpeningChecks
{
    internal static void Run()
    {
        foreach (var mode in new[] { "sum", "pos", "percent", "systems" })
            CheckOpening("confirm", mode, 2601);
        foreach (var scenario in new[] { "protected", "failure", "replace", "foreign", "changed-tile" })
            CheckOpening(scenario, "sum", 1);
    }

    internal sealed class CountedLines(IReadOnlyList<CostTotalsLine> rows) : IReadOnlyList<CostTotalsLine>
    {
        internal int Traversals;
        public int Count => rows.Count;
        public CostTotalsLine this[int index] => rows[index];
        public IEnumerator<CostTotalsLine> GetEnumerator() { Traversals++; return rows.GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void CheckOpening(string scenario, string mode, int count)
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
        h.Window.UpdateLayout();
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
                return;
            }
            ScopedEnterHarness.Wait(() => grid.ItemsSource is ObservableCollection<EstimateView.TotalsRow>, "read-only Totals prefix");
            var source = (ObservableCollection<EstimateView.TotalsRow>)grid.ItemsSource;
            Require(source.Count is > 0 and <= 10 && !openingTask.IsCompleted && !read.Task.IsCompleted &&
                source.All(row => !row.CostEditable && !row.SellEditable) && source[0].Key == "mat" &&
                source[0].CostText == GmcSmeta.Core.Domain.TotalsDisplayPolicy.MoneyText(data.Lines[0].Cost) &&
                h.Get("_costTotalsData") is null && h.Get("_totalsPublishedRead") is null,
                "prefix waited for writer evidence or admitted an editable original");
            var held = source[0];
            var cell = new DataGridCellInfo(held, grid.Columns[1]);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            Require(!grid.BeginEdit(), "pending native read allowed cell editing");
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
                return;
            }
            Require(ReferenceEquals(openingTask.GetAwaiter().GetResult(), financial), "wrong confirmed read");
            if (scenario == "replace")
            {
                Call("ClearTotalsOpening", version);
                Require(ReferenceEquals(grid.ItemsSource, replacement) && replacement.Count == 1, "stale binding removed the new source");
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
}
