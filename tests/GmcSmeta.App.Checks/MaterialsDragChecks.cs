using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class MaterialsDragChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static void Run()
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Separate desktop");
        var cs = Environment.GetEnvironmentVariable("GMC_MATERIAL_DRAG_CONNECTION")!;
        var nonce = Environment.GetEnvironmentVariable("GMC_MATERIAL_DRAG_NONCE")!;
        Require(nonce.Length == 32 && new SqlConnectionStringBuilder(cs).InitialCatalog == "GmcSmetaPilot_F61_" + nonce[..12], "Owned fixture");
        var doc = int.Parse(Environment.GetEnvironmentVariable("GMC_MATERIAL_DRAG_DOCUMENT")!);
        var id = long.Parse(Environment.GetEnvironmentVariable("GMC_MATERIAL_DRAG_POSITION")!);
        using var c = SqlServerDatabase.Open(cs);
        using (var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c))
        {
            guard.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(guard.ExecuteScalar()) == 1, "Nonce/server/catalog");
        }
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var host = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        host.InitializeWorkspaceNavigation();
        var startup = host.InitializeWorkspaceAsync(offerRetry: false);
        Program.PumpUntil(() => startup.IsCompleted, "workspace");
        Require(startup.GetAwaiter().GetResult(), "workspace loaded");
        host.Show();
        typeof(MainWindow).GetMethod("OpenEstimate", Private, null,
            new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!
            .Invoke(host, new object?[] { doc, null, false, false });
        var page = (EstimateView)((ContentControl)host.FindName("PageHost")).Content;
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        void Set(string name, object? value) => typeof(EstimateView).GetField(name, Private)!.SetValue(page, value);
        bool Idle() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! && !(bool)Field("_saveAwaitingReadback")!;
        bool Ready() => Idle() && (bool)typeof(EstimateView).GetProperty("MaterialsSnapshotReady", Private)!.GetValue(page)!;
        long[] Order()
        {
            using var cmd = new SqlCommand("SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY s.[order],s.id,p.[order],p.id", c);
            cmd.Parameters.AddWithValue("@doc", doc);
            using var reader = cmd.ExecuteReader();
            var rows = new List<long>(); while (reader.Read()) rows.Add(reader.GetInt64(0)); return rows.ToArray();
        }
        try
        {
            Program.PumpUntil(() => Field("_estimate") is not null && Idle(), "estimate loaded");
            ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked = true;
            Program.PumpUntil(Ready, "materials loaded");
            var panel = (EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
            var grid = (DataGrid)panel.FindName("MaterialsGrid");
            var before = Order();
            var row = grid.Items.OfType<EstimateView.MaterialsRow>().Single(r => r.PositionId == id && !r.IsSystemHeader);
            grid.SelectedCells.Clear(); grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[0]); grid.SelectedCells.Add(grid.CurrentCell);
            var sourceType = typeof(EstimateView).GetNestedType("MaterialsDrag", BindingFlags.NonPublic)!;
            var source = Activator.CreateInstance(sourceType, Field("_materialsData"), doc, (string)Field("_materialsRevision")!, new long[] { id })!;
            Set("_materialsDrag", source);
            var target = grid.Items.OfType<EstimateView.MaterialsRow>().Single(r => r.PositionId == id + 2 && !r.IsSystemHeader);
            grid.ScrollIntoView(target); grid.UpdateLayout();
            var visual = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(target);
            var point = visual.TranslatePoint(new Point(20, visual.ActualHeight * .75), grid);
            object?[] args = { source, point, 0L, null, null, false };
            Require((bool)typeof(EstimateView).GetMethod("TryMaterialsDrop", Private)!.Invoke(page, args)!, "Visible drop target");
            Require((long?)args[3] == id + 2 && !(bool)args[5]!, "Lower half inserts after target");
            args[1] = visual.TranslatePoint(new Point(20, visual.ActualHeight * .25), grid);
            Require((bool)typeof(EstimateView).GetMethod("TryMaterialsDrop", Private)!.Invoke(page, args)! &&
                (long?)args[3] == id + 1 && (bool)args[5]!, "Upper half inserts before target");
            args[1] = point;
            Require((bool)typeof(EstimateView).GetMethod("TryMaterialsDrop", Private)!.Invoke(page, args)!, "Restore after target");
            Set("_materialsMode", "name");
            Require(!(bool)typeof(EstimateView).GetMethod("MaterialsDragCurrent", Private)!.Invoke(page, new[] { source })!, "Grouped view cannot reorder source");
            Set("_materialsMode", "kp");
            typeof(EstimateView).GetMethod("DrawMaterialsDrop", Private)!.Invoke(page, new[] { source, (object)point });
            Require(Field("_materialsDragMarker") is not null, "Insertion marker has its own layer");
            grid.UpdateLayout();
            page.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)page.ActualWidth, (int)page.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(page);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var file = System.IO.File.Create("outputs/materials-drag-preview.png")) encoder.Save(file);
            var other = int.Parse(Environment.GetEnvironmentVariable("GMC_MATERIAL_DRAG_OTHER")!);
            var otherRow = long.Parse(Environment.GetEnvironmentVariable("GMC_MATERIAL_DRAG_OTHER_ROW")!);
            Require(SqlServerDatabase.SaveCell(cs, otherRow, "note", "Independent colleague", SqlServerDatabase.Revision(c), other).Saved, "Independent colleague write");

            // Hold the real global SQL lock while pumping Dispatcher: no desktop input.
            using var blocker = SqlServerDatabase.Open(cs);
            using var tx = blocker.BeginTransaction();
            using (var hold = new SqlCommand("SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'", blocker, tx)) hold.ExecuteScalar();
            var ticks = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => ticks++;
            timer.Start();
            var release = Task.Run(async () => { await Task.Delay(400); tx.Commit(); });
            var save = (Task)typeof(EstimateView).GetMethod("MoveMaterialsRowsAsync", Private)!.Invoke(page, new object?[] { source, args[2], args[3] })!;
            Program.PumpUntil(() => save.IsCompleted && Ready(), "move receipt and readback");
            save.GetAwaiter().GetResult();
            release.GetAwaiter().GetResult(); timer.Stop(); Set("_materialsDrag", null);
            Require(ticks >= 3, "Dispatcher responsive while SQL is blocked");
            Require(Order().Take(3).SequenceEqual(new[] { id + 1, id + 2, id }), "Shared SQL order changed");
            Require(MainWindow.Undo!.CanUndo(doc), "Own move has Undo");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Ready() && MainWindow.Undo.CanRedo(doc), "Undo movement");
            Require(Order().SequenceEqual(before), "Undo restores exact order");
            ((Button)page.FindName("RedoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Ready() && MainWindow.Undo.CanUndo(doc), "Redo movement");
            Require(Order().Take(3).SequenceEqual(new[] { id + 1, id + 2, id }), "Redo restores move");
            var scrollType = typeof(EstimateView).Assembly.GetType("GmcSmeta.App.RowDragAutoScroll")!;
            using (var scrolling = (IDisposable)Activator.CreateInstance(scrollType, Private, null, new object?[] { grid, null }, null)!)
            {
                var viewer = Find<ScrollViewer>(grid)!;
                var viewport = Find<ScrollContentPresenter>(viewer)!;
                var offset = viewer.VerticalOffset;
                var edge = viewport.TranslatePoint(new Point(20, viewport.ActualHeight - 5), grid);
                scrollType.GetField("_point", Private)!.SetValue(scrolling, (Point?)edge);
                scrollType.GetMethod("Tick", Private)!.Invoke(scrolling, new object?[] { null, EventArgs.Empty });
                grid.UpdateLayout();
                Require(viewer.VerticalOffset > offset, "Edge scroll advances rows");
            }
            Console.WriteLine("PASS materials drop target / independent colleague / SQL order / Dispatcher while blocked / Undo / Redo; ticks=" + ticks);
        }
        finally
        {
            typeof(EstimateView).GetMethod("DetachSaveCloseGuard", Private)!.Invoke(page, new object[] { true });
            host.Close();
        }
    }
    private static void Require(bool ok, string error) { if (!ok) throw new InvalidOperationException(error); }
    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) return found;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}
