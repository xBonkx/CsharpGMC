using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
        }
        finally
        {
            window.Content = null; window.Close();
            EstimateUiSettings.CheckProfileDirectory = previous;
            Directory.Delete(profile, true);
        }
    }
}
