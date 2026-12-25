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
        foreach (var scenario in new[] { "confirm", "protected", "failure", "replace", "foreign" })
            CheckOpening(scenario);
    }

    private static void CheckOpening(string scenario)
    {
        const int id = 27, obj = 14;
        const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
        var locked = scenario == "protected";
        var header = new ContractTotals(id, "kp", "kp", 0, 100, 10, 117, 117, 0, 1, 4, 3);
        var position = new EstimateRow(RowKind.Position, 1, 1, 31, false, "1", "Материал", "шт", 1, 100, 100, 50, false, "") { SystemId = 8 };
        var doc = new EstimateDocument(id, "Fixture", "КП", "", "", "kp", 0, false, locked, "", 1, 1, [position], [position], header)
            { SmrMode = "sum", RoundRows = true, Statistics = new(100, 10, 0) };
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
                SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var data = SqlServerCostTotals.ProjectTotals(new(50, 0, 5, 0, 0, 0, 100, 10), header, 0, true, locked, !locked,
            0, 3, 0, 4, 0, 0, 0);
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
            Call("PublishScopedTotals", financial, h.Cursor, h.Get("_serverRevision"), null, (Func<bool>)(() =>
                ReferenceEquals(grid.ItemsSource, source)));
            Require(ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(held, source[0]) &&
                grid.SelectedCells.Contains(cell) && ReferenceEquals(grid.CurrentCell.Item, held) &&
                ReferenceEquals(h.Get("_totalsPublishedRead"), financial) &&
                (locked || source.Any(row => row.SellEditable)),
                "confirmed writer or selection did not join the actual rows");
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
