using System.Reflection;
using System.IO;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using System.Windows.Media;
using GmcSmeta.Core.Domain;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class MaterialUndoAcceptanceChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(bool toolbarOnly = false, bool estimateOnly = false, bool summarySortOnly = false)
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Separate desktop required");
        var cs = Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_NONCE") ?? "";
        var b = new SqlConnectionStringBuilder(cs);
        Require(nonce.Length == 32 && b.InitialCatalog == "GmcSmetaPilot_E2E_" + nonce[..12], "Owned database name");
        var doc = int.Parse(Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_DOCUMENT")!);
        var position = int.Parse(Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_POSITION")!);
        using var c = SqlServerDatabase.Open(cs);
        using (var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c))
        {
            guard.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(guard.ExecuteScalar()) == 1, "Nonce/server/catalog provenance");
        }
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        if (toolbarOnly || estimateOnly || summarySortOnly)
            TableColumnMenu.TestProfileDirectory = Path.Combine(Path.GetTempPath(), "GmcCostTabChecks-" + nonce);
        var host = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        host.InitializeWorkspaceNavigation();
        var startup = host.InitializeWorkspaceAsync(offerRetry: false);
        Program.PumpUntil(() => startup.IsCompleted, "initialize stage workspace");
        Require(startup.GetAwaiter().GetResult(), "Workspace initialization");
        host.Show();
        typeof(MainWindow).GetMethod("OpenEstimate", Private, null,
            new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!
            .Invoke(host, new object?[] { doc, null, false, false });
        var page = (EstimateView)((ContentControl)host.FindName("PageHost")).Content;
        var undo = MainWindow.Undo;
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        bool Idle() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! && !(bool)Field("_saveAwaitingReadback")!;
        UndoSnapshot Snapshot() => SqlServerUndo.Snapshot(c, null, doc)!;
        var undoButton = (Button)page.FindName("UndoButton");
        var redoButton = (Button)page.FindName("RedoButton");
        try
        {
            Program.PumpUntil(() => page.IsLoaded && Field("_estimate") is not null && Idle(), "load live estimate");
            if (estimateOnly)
            {
                EstimateToolbarChecks.Run(page, c, doc, position);
                return;
            }
            if (toolbarOnly || summarySortOnly)
            {
                CostTabToolbarChecks.Run(page, c, doc, position, summarySortOnly);
                return;
            }
            ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked = true;
            bool MaterialsReady() => Idle() && !(bool)Field("_materialsLoading")! && !(bool)Field("_materialsBusy")! &&
                (bool)typeof(EstimateView).GetProperty("MaterialsSnapshotReady", Private)!.GetValue(page)!;
            Program.PumpUntil(MaterialsReady, "load materials");
            var panel = (EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
            var grid = (DataGrid)panel.FindName("MaterialsGrid");
            foreach (var (column, text) in new[] { ("Поставщик", "123 Поставка"), ("Закуп за ед.", "300"),
                ("Цена клиенту", "750"), ("Наценка, %", "100"), ("Пометки", "Проверка отмены") })
            {
                Program.PumpUntil(MaterialsReady, "material writer ready");
                var before = Snapshot();
                var row = grid.Items.OfType<EstimateView.MaterialsRow>().Single(r => r.PositionId == position && !r.IsSystemHeader);
                var save = (Task)typeof(EstimateView).GetMethod("MaterialsCommitAsync", Private)!.Invoke(page,
                    new object[] { column, row, new List<long> { position }, text })!;
                Program.PumpUntil(() => save.IsCompleted && MaterialsReady(), "save material " + column);
                save.GetAwaiter().GetResult();
                Require(undo!.CanUndo(doc) && undoButton.IsEnabled, "Material exposes Undo: " + column);
                var after = Snapshot();
                Require(!after.Equals(before), "Material write actually changed SQL: " + column);
                undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(() => MaterialsReady() && undo.CanRedo(doc), "Undo material " + column);
                Require(Snapshot().Equals(before) && redoButton.IsEnabled, "Exact Undo: " + column);
                redoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(() => MaterialsReady() && undo.CanUndo(doc), "Redo material " + column);
                Require(Snapshot().Equals(after), "Exact Redo: " + column);
            }
            // Bulk prompt uses the same writer and must also produce a real undo step.
            var bulkBefore = Snapshot();
            var selected = grid.Items.OfType<EstimateView.MaterialsRow>().Single(r => r.PositionId == position && !r.IsSystemHeader);
            var supplierColumn = grid.Columns.Single(col => col.Header?.ToString() == "Поставщик");
            grid.SelectedCells.Clear(); grid.CurrentCell = new DataGridCellInfo(selected, supplierColumn); grid.SelectedCells.Add(grid.CurrentCell);
            page.Dispatcher.BeginInvoke(new Action(() =>
            {
                var prompt = Application.Current.Windows.OfType<PromptDialog>().Single();
                ((TextBox)typeof(PromptDialog).GetField("Box", Private)!.GetValue(prompt)!).Text = "Массовый поставщик";
                prompt.DialogResult = true;
            }));
            Console.WriteLine("Bulk before: ids=" + string.Join(",", (List<long>)typeof(EstimateView).GetMethod("MaterialsSelectedIds", Private)!.Invoke(page, null)!) + "; revision=" + Field("_materialsRevision"));
            typeof(EstimateView).GetMethod("MaterialsSupplier_Click", Private)!.Invoke(page, new object[] { page, new RoutedEventArgs() });
            Console.WriteLine("Bulk returned: " + ((TextBlock)host.FindName("StatusText")).Text + "; busy=" + Field("_materialsBusy"));
            Program.PumpUntil(() => MaterialsReady() && !Snapshot().Equals(bulkBefore), "bulk supplier committed");
            undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => MaterialsReady() && undo!.CanRedo(doc), "bulk supplier Undo");
            Require(Snapshot().Equals(bulkBefore), "Bulk supplier has exact Undo");

            var gate = Field("_writeLock")!;
            var gateType = gate.GetType();
            void HoldWriter() => ((Task)gateType.GetMethod("WaitWithoutBaselineAsync")!.Invoke(gate, null)!)
                .GetAwaiter().GetResult();
            void ReleaseWriter() => gateType.GetMethod("Release")!.Invoke(gate, null);
            var materialSource = grid.ItemsSource;
            var materialRow = grid.Items.OfType<EstimateView.MaterialsRow>().Single(r => r.PositionId == position);
            var materialBefore = Snapshot();
            HoldWriter();
            try
            {
                EditCell(grid, materialRow, col => Equals(col.Header, "Закуп за ед."), "460");
                EditCell(grid, materialRow, col => Equals(col.Header, "Цена клиенту"), "930");
                Program.PumpUntil(() => materialRow.Plan == 460m && materialRow.Price == 930m, "material grid preview while gate held");
                Require(ReferenceEquals(materialSource, grid.ItemsSource) && Snapshot().Equals(materialBefore),
                    "Materials update bound rows before SQL, without replacing the table");
            }
            finally { ReleaseWriter(); }
            Program.PumpUntil(MaterialsReady, "finish material background queue");
            var materialSql = SqlServerCostSummary.MaterialsData(c, doc).Positions.Single(r => r.Id == position);
            Require(materialSql is { Plan: 460m, Price: 930m } && ReferenceEquals(materialSource, grid.ItemsSource),
                "Both queued material edits are confirmed in the same grid");

            ((RadioButton)page.FindName("TotalsModeTab")).IsChecked = true;
            bool TotalsReady() => Idle() &&
                (bool)typeof(EstimateView).GetProperty("TotalsSnapshotReady", Private)!.GetValue(page)!;
            Program.PumpUntil(TotalsReady, "load totals");
            var totalsPanel = (EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
            var totalsGrid = (DataGrid)totalsPanel.FindName("TotalsGrid");
            var totalsSource = totalsGrid.ItemsSource;
            var transport = totalsGrid.Items.OfType<EstimateView.TotalsRow>().Single(r => r.Key == "trans");
            var totalsBefore = Snapshot();
            HoldWriter();
            try
            {
                EditCell(totalsGrid, transport, col => col.SortMemberPath == "cost", "150");
                EditCell(totalsGrid, transport, col => col.SortMemberPath == "sell", "350");
                Program.PumpUntil(() => transport.CostRaw == "150" && transport.SellRaw == "350", "totals grid preview while gate held");
                var totals = (CostTotalsData)Field("_costTotalsData")!;
                Require(totals.Lines.Single(r => r.Key == "trans") is { Cost: 150m, Sell: 350m } &&
                    ((TextBlock)totalsPanel.FindName("TotalsTileCostValue")).Text ==
                        GmcSmeta.Core.Money.Format(totals.Lines.Sum(r => r.Cost ?? 0m)),
                    "Totals preview updates the article and cost card together");
                Require(ReferenceEquals(totalsSource, totalsGrid.ItemsSource) && Snapshot().Equals(totalsBefore),
                    "Totals update bound rows before SQL, without replacing the table");
            }
            finally { ReleaseWriter(); }
            Program.PumpUntil(TotalsReady, "finish totals background queue");
            var totalsSql = SqlServerCostTotals.SummaryAndTotals(c, doc).Totals;
            Require(totalsSql.Lines.SequenceEqual(((CostTotalsData)Field("_costTotalsData")!).Lines) &&
                ReferenceEquals(totalsSource, totalsGrid.ItemsSource) && undo!.CanUndo(doc),
                "Totals reconcile with SQL and expose Undo without replacing the table");
            Console.WriteLine("PASS: real Materials and Totals editors accept consecutive edits while SQL gate is held, preserve rows and reconcile with SQL.");

            var totalsConfirmed = Snapshot();
            using (var fault = new SqlCommand("CREATE TRIGGER dbo.cost_tab_fault ON dbo.meta AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') THROW 51037,'Synthetic cost tab rollback',1; END", c))
                fault.ExecuteNonQuery();
            try
            {
                HoldWriter();
                try
                {
                    EditCell(totalsGrid, transport, col => col.SortMemberPath == "cost", "151,25");
                    EditCell(totalsGrid, transport, col => col.SortMemberPath == "sell", "351,25");
                }
                finally { ReleaseWriter(); }
                var ledger = (CellEditRecoveryLedger)Field("_cellRecovery")!;
                Program.PumpUntil(() => ledger.Count == 2, "recover both rejected and unsent totals");
                var entries = ledger.Snapshot();
                Require(entries[0].Edit.Input == "151,25" && entries[0].UnknownCommit &&
                    entries[1].Edit.Input == "351,25" && !entries[1].UnknownCommit,
                    "Recovery distinguishes uncertain SQL receipt from unsent input and preserves exact text");
                ledger.AcknowledgeThrough(ledger.LatestSequence);
                Require(Snapshot().Equals(totalsConfirmed), "SQL trigger rolls back both totals");
            }
            finally { using var drop = new SqlCommand("DROP TRIGGER dbo.cost_tab_fault", c); drop.ExecuteNonQuery(); }
            Program.PumpUntil(TotalsReady, "reload after rejected totals");
            Require(undo!.CanUndo(doc) &&
                ((CostTotalsData)Field("_costTotalsData")!).Lines.Single(r => r.Key == "trans") is { Cost: 150m, Sell: 350m },
                "Failed queue restores verified totals and preserves prior Undo");

            transport = totalsGrid.Items.OfType<EstimateView.TotalsRow>().Single(r => r.Key == "trans");
            HoldWriter();
            try
            {
                EditCell(totalsGrid, transport, col => col.SortMemberPath == "cost", "170");
                var external = SqlServerCostTotals.SaveTotalsField(cs, doc, "transport_cost", 160m,
                    SqlServerDatabase.Revision(c));
                Require(external.Saved, "Independent connection advances the totals revision");
            }
            finally { ReleaseWriter(); }
            var conflictLedger = (CellEditRecoveryLedger)Field("_cellRecovery")!;
            Program.PumpUntil(() => conflictLedger.Count == 1, "preserve rejected input after another client writes");
            Require(conflictLedger.Snapshot().Single() is { UnknownCommit: false, Edit.Input: "170" },
                "Stale edit is preserved but never sent to SQL");
            conflictLedger.AcknowledgeThrough(conflictLedger.LatestSequence);
            Program.PumpUntil(TotalsReady, "reload after totals revision conflict");
            Require(((CostTotalsData)Field("_costTotalsData")!).Lines.Single(r => r.Key == "trans").Cost == 160m,
                "Revision conflict reconciles to the other client's confirmed value");
            Console.WriteLine("PASS: cost tab rollback, exact recovery of queued input, prior Undo and revision conflict with a second SQL client.");

            // Ordinary estimate writes still work after material history.
            ((RadioButton)page.FindName("EstimateModeTab")).IsChecked = true;
            Program.PumpUntil(() => Idle() && Field("_publishedEstimateRevision") as string == page.ServerRevision,
                "refresh estimate after queued totals");
            var normalBefore = Snapshot();
            var normalSave = (Task<bool>)typeof(EstimateView).GetMethod("QueueSaveAsync", Private)!
                .Invoke(page, new object?[] { position, "note", "Обычная смета", null })!;
            Program.PumpUntil(() => normalSave.IsCompleted && Idle() && undo!.CanUndo(doc), "ordinary estimate save");
            Require(normalSave.GetAwaiter().GetResult() && undoButton.IsEnabled, "Ordinary estimate exposes Undo");
            undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle() && undo!.CanRedo(doc), "ordinary estimate Undo");
            Require(Snapshot().Equals(normalBefore), "Ordinary estimate exact Undo");
            Console.WriteLine("PASS: material supplier/purchase/sell/markup/note, bulk supplier and ordinary estimate Undo/Redo through actual buttons.");
            ((RadioButton)page.FindName("SummaryModeTab")).IsChecked = true;
            bool SummaryReady() => Idle() && !(bool)Field("_summaryCellWorkerActive")! &&
                (bool)typeof(EstimateView).GetProperty("SummarySnapshotReady", Private)!.GetValue(page)!;
            Program.PumpUntil(SummaryReady, "summary ready");
            var summaryPanel = (EstimateSummaryPanel)((Border)page.FindName("SummaryPanel")).Child;
            var summaryGrid = (DataGrid)summaryPanel.FindName("SummaryGrid");
            var source = summaryGrid.ItemsSource;
            summaryGrid.UpdateLayout();
            var scroll = FindScroll(summaryGrid);
            scroll?.ScrollToVerticalOffset(300);
            summaryGrid.UpdateLayout();
            var oldOffset = scroll?.VerticalOffset ?? 0;
            var resets = 0;
            ((ObservableCollection<EstimateView.SummaryRow>)source).CollectionChanged += (_, e) =>
            { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };
            Task Queue(string column, string text) => (Task)typeof(EstimateView).GetMethod("SummaryCommitAsync", Private)!.Invoke(page,
                new object[] { column, new List<long> { position }, text, (string)Field("_summaryRevision")! })!;
            var first = Queue("m_ucost", "410");
            var second = Queue("m_uprice", "900");
            var third = Queue("qty", "3");
            var immediate = ((CostSummaryData)Field("_costSummaryData")!).Rows.Single(r => r.Id == position);
            Require(immediate.Plan == 410 && immediate.UPrice == 900 && immediate.Qty == 3, "Summary pending values appear before SQL completes");
            Program.PumpUntil(() => first.IsCompleted && second.IsCompleted && third.IsCompleted && SummaryReady(), "summary queue/readback");
            Require(ReferenceEquals(source, summaryGrid.ItemsSource) && resets == 0, "Summary does not reset table during saves");
            Require(Math.Abs((scroll?.VerticalOffset ?? 0) - oldOffset) < 0.1, "Summary preserves viewport offset during background writes");
            Require(((CostSummaryData)Field("_costSummaryData")!).Rows.Single(r => r.Id == position) ==
                SqlServerCostSummary.Summary(c, doc).Rows.Single(r => r.Id == position), "Preview reconciles exactly with SQL");
            var summaryAfter = Snapshot();
            undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle() && undo!.CanRedo(doc), "summary queue Undo");
            Require(!Snapshot().Equals(summaryAfter), "Summary queue creates Undo history");
            redoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle() && undo!.CanUndo(doc), "summary queue Redo");
            Require(Snapshot().Equals(summaryAfter), "Summary queue exact Redo");
            Console.WriteLine("PASS: summary immediate overlay, ordered background writes, no table Reset, exact readback and Undo/Redo.");

            // A late SQL failure rolls back the preview and retains exact rejected input.
            Program.PumpUntil(SummaryReady, "ready for rejected summary write");
            var beforeFailure = Snapshot();
            using (var fault = new SqlCommand("CREATE TRIGGER dbo.material_summary_fault ON dbo.meta AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') THROW 51037,'Synthetic summary rollback',1; END", c)) fault.ExecuteNonQuery();
            try
            {
                var rejected = Queue("m_uprice", "777,25");
                Program.PumpUntil(() => rejected.IsCompleted, "rejected summary receipt");
                var ledger = (CellEditRecoveryLedger)Field("_cellRecovery")!;
                Require(ledger.Snapshot().Any(entry => entry.Edit.Input == "777,25" && entry.Edit.Field == "m_uprice"), "Exact failed summary input retained for recovery");
                ledger.AcknowledgeThrough(ledger.LatestSequence); // synthetic input only; prevent a modal report in this unattended check
                Require(Snapshot().Equals(beforeFailure), "Late failure changes no SQL values");
            }
            finally { using var drop = new SqlCommand("DROP TRIGGER dbo.material_summary_fault", c); drop.ExecuteNonQuery(); }
            Program.PumpUntil(SummaryReady, "rejected summary readback");
            Require(undo!.CanUndo(doc), "Rejected write retains already confirmed Undo history");
            Console.WriteLine("PASS: SQL failure rollback, exact recovery input, prior Undo retained.");

            // Reproduce cached navigation while a nested read is still in flight.
            var oldPage = page;
            var otherDoc = int.Parse(Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_OTHER_DOCUMENT")!);
            var open = typeof(MainWindow).GetMethod("OpenEstimate", Private, null,
                new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!;
            open.Invoke(host, new object?[] { otherDoc, null, false, false });
            var pageHost = (ContentControl)host.FindName("PageHost");
            Program.PumpUntil(() => pageHost.Content is EstimateView p && !ReferenceEquals(p, oldPage) &&
                typeof(EstimateView).GetField("_estimate", Private)!.GetValue(p) is not null &&
                !(bool)typeof(EstimateView).GetField("_refreshing", Private)!.GetValue(p)!, "open second estimate");
            var foreignSave = SqlServerDatabase.SaveCell(cs, position, "note", "Другой клиент", SqlServerDatabase.RevisionAsync(c, default).GetAwaiter().GetResult());
            Require(foreignSave.Saved, "Independent SQL client advances revision");
            typeof(EstimateView).GetField("_summaryLoading", Private)!.SetValue(oldPage, true);
            var releaseRead = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            releaseRead.Tick += (_, _) => { releaseRead.Stop(); typeof(EstimateView).GetField("_summaryLoading", Private)!.SetValue(oldPage, false); };
            releaseRead.Start();
            open.Invoke(host, new object?[] { doc, null, false, false });
            Program.PumpUntil(() => pageHost.Content is EstimateView replacement && replacement.ServerRevision == foreignSave.Revision &&
                typeof(EstimateView).GetField("_estimate", Private)!.GetValue(replacement) is not null &&
                !(bool)typeof(EstimateView).GetField("_refreshing", Private)!.GetValue(replacement)!, "revalidate stale cache after nested read");
            Require(pageHost.Content is EstimateView, "No unfinished-operations error panel on nested read race");
            Console.WriteLine("PASS: cached stale estimate waits for nested read and safely opens fresh data.");

        }
        catch
        {
            Console.WriteLine("Material diagnostic: " + string.Join("; ", new[] { "_pendingWrites", "_refreshing", "_serverConflict", "_saveError", "_materialsRevision", "_materialsBusy" }
                .Select(name => name + "=" + Field(name))));
            Console.WriteLine("Status: " + ((TextBlock)host.FindName("StatusText")).Text);
            throw;
        }
        finally
        {
            typeof(EstimateView).GetMethod("DetachSaveCloseGuard", Private)!.Invoke(page, new object[] { true });
            host.Close();
        }
    }

    private static ScrollViewer? FindScroll(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroll(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    internal static void EditCell(DataGrid grid, object item, Func<DataGridColumn, bool> match, string text)
    {
        var column = grid.Columns.Single(match);
        grid.ScrollIntoView(item, column);
        grid.UpdateLayout();
        grid.CurrentCell = new DataGridCellInfo(item, column);
        Require(grid.BeginEdit(), $"Open {column.Header} editor");
        var element = column.GetCellContent(item);
        var editor = element as TextBox ?? (element is null ? null : GridEditInteraction.FindTextEditor(element));
        Require(editor is not null, $"Find {column.Header} editor");
        editor!.Text = text;
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true),
            $"Commit {column.Header} editor");
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
    }
}
