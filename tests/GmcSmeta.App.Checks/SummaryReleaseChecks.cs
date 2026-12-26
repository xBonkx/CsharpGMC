using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Actual percentage editor -> SQL -> confirmed transfer -> visible Totals, on an owned fixture.</summary>
internal static class SummaryReleaseChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(EstimateView page, SqlConnection sql, int document, int position)
    {
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        bool Ready(string property) => (int)Field("_pendingWrites")! == 0 &&
            (bool)typeof(EstimateView).GetProperty(property, Private)!.GetValue(page)!;
        void Wait(string property) => Program.PumpUntil(() => Ready(property), property);
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Tab(string name) => ((RadioButton)page.FindName(name + "ModeTab")).IsChecked = true;
        using (var seed = new SqlCommand("UPDATE dbo.positions SET work_cost=100,work_sell=150 WHERE id=@id; " +
            "UPDATE dbo.meta SET [value]=CONVERT(nvarchar(36),NEWID()) WHERE [key]=N'rev'", sql))
        { seed.Parameters.AddWithValue("@id", position); seed.ExecuteNonQuery(); }
        var refresh = (Task)typeof(EstimateView).GetMethod("ReloadDocumentAsync", Private)!
            .Invoke(page, new object?[] { false, false, null, System.Threading.CancellationToken.None, null })!;
        Program.PumpUntil(() => refresh.IsCompleted && !(bool)Field("_refreshing")!, "refresh release fixture");
        refresh.GetAwaiter().GetResult();
        Tab("Summary"); Wait("SummarySnapshotReady");
        var summary = (EstimateSummaryPanel)((Border)page.FindName("SummaryPanel")).Child;
        var grid = (DataGrid)summary.FindName("SummaryGrid");
        var row = grid.Items.OfType<EstimateView.SummaryRow>().Single(row => row.Kind == "pos" && row.PositionId == position);
        var column = grid.Columns.Single(column => column.SortMemberPath == "markup");
        column.Visibility = Visibility.Visible;
        grid.SelectedCells.Clear(); grid.SelectedCells.Add(new DataGridCellInfo(row, column));
        MaterialUndoAcceptanceChecks.EditCell(grid, row, col => col.SortMemberPath == "markup", "35,5 %");
        Wait("SummarySnapshotReady");
        using (var price = new SqlCommand("SELECT work_sell FROM dbo.positions WHERE id=@id", sql))
        {
            price.Parameters.AddWithValue("@id", position);
            Require(Convert.ToDecimal(price.ExecuteScalar()) == 135.5m, "Direct cell persisted exactly 35.5 percent");
        }
        var data = (CostSummaryData)Field("_costSummaryData")!;
        var expected = data.Rows.Where(row => row.Id == position).Sum(row => row.WSell);
        Require(expected == 3794m, "28 x 135.50 work total");
        Require(MainWindow.Undo.CanUndo(document), "Direct markup has an Undo checkpoint");
        var transfer = (Button)summary.FindName("SummaryTransferSmrButton");
        Require(transfer.IsEnabled, "Confirmed summary enables transfer");
        CostTabToolbarChecks.OpenModal<SummaryTransferConfirmDialog>(() => Click(transfer), dialog =>
            Click(Walk<Button>(dialog).Single(button => Equals(button.Content, "Продолжить"))));
        Wait("SummarySnapshotReady");
        using (var mode = new SqlCommand("SELECT smr_mode FROM dbo.contracts WHERE id=@id", sql))
        {
            mode.Parameters.AddWithValue("@id", document);
            Require(Convert.ToString(mode.ExecuteScalar()) == "systems", "Confirmed transfer changes estimate mode");
        }
        Tab("Totals"); Wait("TotalsSnapshotReady");
        var totals = (CostTotalsData)Field("_costTotalsData")!;
        Require(totals.Lines.Single(row => row.Key == "smr").Sell == expected,
            "Visible Totals includes confirmed SMR immediately after transfer");
        var view = (EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
        var visible = ((DataGrid)view.FindName("TotalsGrid")).Items.OfType<EstimateView.TotalsRow>()
            .Single(row => row.Key == "smr");
        Require(!string.IsNullOrWhiteSpace(visible.SellText) && visible.SellText != "0,00",
            "SMR is rendered in Totals, not only in the SQL model");
        Console.WriteLine("PASS a: direct markup cell -> SQL 135.50 -> confirmed SMR 3794 -> visible Totals, with Undo checkpoint.");
    }

    private static IEnumerable<T> Walk<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T value) yield return value;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Walk<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
