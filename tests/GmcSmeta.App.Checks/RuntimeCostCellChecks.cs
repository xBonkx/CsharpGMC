using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Explicit test-database runtime check. Runs on a separate desktop under the
// configured restricted Windows identity; never opens a legacy connection.
internal static class RuntimeCostCellChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static int Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1") return 2;
        var cs = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")!;
        var target = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(cs);
        if (!target.InitialCatalog.StartsWith("GmcSmetaPilot_Test_", StringComparison.Ordinal)) return 2;
        try
        {
            using var lease = SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,
                Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,
                Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!), default).GetAwaiter().GetResult();
            var app = Program.CreateApplication();
            var window = new MainWindow(lease) { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
            window.InitializeWorkspaceNavigation();
            window.Show();
            var startup = window.InitializeWorkspaceAsync(offerRetry: false);
            Program.PumpUntil(() => startup.IsCompleted, "runtime workspace");
            if (!startup.GetAwaiter().GetResult()) throw new Exception("Workspace failed");
            var doc = int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT") ?? "5");
            window.RetentionOpen(doc);
            var host = (ContentControl)window.FindName("PageHost");
            Program.PumpUntil(() => host.Content is EstimateView p && p.IsLoaded && !p.CacheReadOrWriteInProgress &&
                p.CacheRowWeight > 0, "runtime estimate");
            var page = (EstimateView)host.Content;
            object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
            foreach (var tab in new[] { "Materials", "Summary" })
            {
                ((RadioButton)page.FindName(tab + "ModeTab")).IsChecked = true;
                Program.PumpUntil(() => Field(tab == "Materials" ? "_materialsLoading" : "_summaryLoading") is false &&
                    Field(tab == "Materials" ? "_materialsData" : "_costSummaryData") is not null, tab);
                page.UpdateLayout();
                if (tab == "Materials")
                {
                    var reload = (Task)typeof(EstimateView).GetMethod("LoadMaterialsAsync", Private)!.Invoke(page, [true, null])!;
                    Program.PumpUntil(() => reload.IsCompleted, "equal Materials reread");
                    reload.GetAwaiter().GetResult();
                }
                var panel = (Border)page.FindName(tab + "Panel");
                var grid = (DataGrid)((FrameworkElement)panel.Child).FindName(tab == "Materials" ? "MaterialsGrid" : "SummaryGrid");
                var row = grid.Items.Cast<object>().First(r => tab == "Materials"
                    ? r is EstimateView.MaterialsRow { IsSystemHeader: false, IsGroup: false, IsSub: false }
                    : r is EstimateView.SummaryRow { Kind: "pos", HasKids: false });
                if (tab == "Materials")
                {
                    var canonical = (Dictionary<long, CostMaterialsPosition>)Field("_materialsById")!;
                    if (grid.Items.OfType<EstimateView.MaterialsRow>().Any(r => r.Source is not null &&
                        !ReferenceEquals(r.Source, canonical[r.PositionId])))
                        throw new Exception("Materials retained the source of a previous Snapshot");
                }
                Console.WriteLine(tab + " mode=" + Field(tab == "Materials" ? "_materialsMode" : "_summaryMode"));
                foreach (var column in grid.Columns.Where(c => c.Visibility == Visibility.Visible && !c.IsReadOnly))
                {
                    var args = new DataGridBeginningEditEventArgs(column, new DataGridRow { Item = row }, null);
                    typeof(EstimateView).GetMethod(tab == "Materials" ? "MaterialsGrid_BeginningEdit" : "SummaryGrid_BeginningEdit", Private)!
                        .Invoke(page, [grid, args]);
                    Console.WriteLine(tab + " " + column.Header + " path=" + column.SortMemberPath + " allowed=" + !args.Cancel);
                    if (!args.Cancel)
                    {
                        grid.ScrollIntoView(row, column);
                        grid.UpdateLayout();
                        grid.CurrentCell = new DataGridCellInfo(row, column);
                        grid.Focus();
                        Console.WriteLine("REAL BeginEdit=" + grid.BeginEdit());
                        grid.CancelEdit(DataGridEditingUnit.Cell);
                        grid.CancelEdit(DataGridEditingUnit.Row);
                    }
                }
                Console.WriteLine("snapshot=" + (Field(tab == "Materials" ? "_scopedMaterialsCursor" : "_scopedSummaryCursor") is not null) +
                    "; financial=" + (Field(tab == "Materials" ? "_scopedMaterialsFinancial" : "_scopedSummaryFinancial") is not null));
                if (tab == "Materials" && Environment.GetEnvironmentVariable("GMC_COST_WRITE_CHECK") == "1")
                {
                    var material = (EstimateView.MaterialsRow)row;
                    var column = grid.Columns.Single(c => c.Header?.ToString() == "Цена клиенту");
                    grid.ScrollIntoView(row, column); grid.UpdateLayout();
                    grid.CurrentCell = new DataGridCellInfo(row, column); grid.Focus();
                    if (!grid.BeginEdit()) throw new Exception("Price editor did not open");
                    grid.UpdateLayout();
                    var editor = GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))!;
                    editor.Text = (material.Price + 0.01m).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (!grid.CommitEdit(DataGridEditingUnit.Cell, true)) throw new Exception("Price commit rejected");
                    grid.CommitEdit(DataGridEditingUnit.Row, true);
                    Program.PumpUntil(() => !page.CacheReadOrWriteInProgress && Field("_materialsLoading") is false &&
                        Field("_materialsBusy") is false && Field("_scopedWritePending") is false, "price readback");
                    Console.WriteLine("AFTER PRICE pending=" + Field("_pendingWrites") + "; waiting=" + Field("_saveAwaitingReadback") +
                        "; error=" + Field("_saveError") + "; materials=" + Field("_materialsRevision") + "; server=" + Field("_serverRevision"));
                    var next = grid.Items.OfType<EstimateView.MaterialsRow>().First(r => r.PositionId == material.PositionId);
                    var args = new DataGridBeginningEditEventArgs(column, new DataGridRow { Item = next }, null);
                    typeof(EstimateView).GetMethod("MaterialsGrid_BeginningEdit", Private)!.Invoke(page, [grid, args]);
                    Console.WriteLine("AFTER PRICE allowed=" + !args.Cancel);
                    ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Program.PumpUntil(() => !page.CacheReadOrWriteInProgress && Field("_materialsLoading") is false &&
                        Field("_scopedWritePending") is false, "price undo");
                }
                if (tab == "Summary" && Environment.GetEnvironmentVariable("GMC_COST_WRITE_CHECK") == "1")
                {
                    foreach (var (key, field) in new[] { ("w_ucost", "work_cost"), ("w_usell", "work_sell") })
                    {
                        var selected = grid.Items.OfType<EstimateView.SummaryRow>().First(r => r.Kind == "pos" && !r.HasKids);
                        object Read()
                        {
                            using var connection = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, lease.Nonce);
                            using var command = new SqlCommand("SELECT [" + field + "] FROM dbo.positions WHERE id=@id", connection);
                            command.Parameters.AddWithValue("@id", selected.PositionId);
                            return command.ExecuteScalar()!;
                        }
                        var before = Read();
                        var value = before is DBNull ? 17.25d : Convert.ToDouble(before) + 0.25d;
                        var column = grid.Columns.Single(c => c.SortMemberPath == key);
                        grid.ScrollIntoView(selected, column); grid.UpdateLayout();
                        grid.CurrentCell = new DataGridCellInfo(selected, column); grid.Focus();
                        if (!grid.BeginEdit()) throw new Exception("SMR editor did not open: " + field);
                        grid.UpdateLayout();
                        GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))!.Text =
                            value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        if (!grid.CommitEdit(DataGridEditingUnit.Cell, true)) throw new Exception("SMR commit rejected: " + field);
                        grid.CommitEdit(DataGridEditingUnit.Row, true);
                        bool Idle() => !page.CacheReadOrWriteInProgress && Field("_summaryLoading") is false &&
                            Field("_scopedWritePending") is false;
                        Program.PumpUntil(() => Idle() && Equals(Read(), value), "SMR SQL readback " + field);
                        ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Program.PumpUntil(() => Idle() && Equals(Read(), before), "SMR own Undo " + field);
                        Console.WriteLine("PASS native editor -> SQL -> readback -> own Undo: " + field);
                    }
                }
            }
            window.Close();
            app.Shutdown();
            Console.WriteLine("PASS runtime cost cell checks");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
