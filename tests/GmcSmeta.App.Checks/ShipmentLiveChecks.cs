using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// PERF-027/028 live acceptance: the production ShipmentsPane in a real WPF
/// window against a disposable SQL Server pilot database. The
/// GmcSmeta.Pilot.E2E "shipment-live" scenario seeds the data through the
/// product APIs and starts this check on an isolated desktop.
/// </summary>
internal static class ShipmentLiveChecks
{
    private const string ConnectionVariable = "GMC_SHIPMENT_LIVE_CONNECTION";
    private const string ObjectVariable = "GMC_SHIPMENT_LIVE_OBJECT";
    private const string LargeObjectVariable = "GMC_SHIPMENT_LIVE_LARGE_OBJECT";
    private const string DraftStatus = "Заполните количества; «Ведомость выдана» проведёт движения по каждой строке.";
    private const string FixedStatus = "Ведомость выдана. Нажмите «Изменить» для правок или снимите отметку для отмены выдачи.";

    internal static void Run(string outputDirectory)
    {
        var output = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(output);
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable)
            ?? throw new InvalidOperationException("Set " + ConnectionVariable + " to the disposable pilot database.");
        var catalog = new SqlConnectionStringBuilder(connection).InitialCatalog;
        Require(catalog.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase),
            "Live shipment acceptance requires an isolated GmcSmetaPilot_* database.");
        // The cancel check counts the shipment phase marks of this process.
        Require(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR") is { Length: > 0 },
            "Set GMC_SMETA_STARTUP_TRACE_DIR before the process starts.");
        var uiThread = Environment.CurrentManagedThreadId;
        // An exception that escapes a UI callback must fail the check with its message, not crash the process.
        var crashed = false;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            crashed = true;
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
        };
        using var sql = new ShipmentLiveSqlCounter(catalog);
        using var heartbeat = new ShipmentLiveSupport.Heartbeat();
        var report = new ShipmentLiveSupport.Report();
        var objectId = Id(ObjectVariable);
        SemanticObject(connection, objectId, sql, heartbeat, uiThread, report, output);
        LargeObject(connection, Id(LargeObjectVariable), sql, heartbeat, uiThread, report, output);
        ConnectionFailure(connection, objectId, sql, heartbeat, uiThread, report, output);
        Require(!crashed, "An exception escaped a UI callback.");
        report.Save(Path.Combine(output, "shipment-live.csv"));
        File.WriteAllLines(Path.Combine(output, "shipment-live-sql.csv"), new[] { "step,read,startedTicks,ms,failed,thread" }.Concat(
            sql.Taken.Select(s => string.Join(",", s.Phase, s.Read, s.Started.ToString(CultureInfo.InvariantCulture),
                s.Ms.ToString("F3", CultureInfo.InvariantCulture), s.Failed, s.Thread))));
        Console.WriteLine("PASS PERF-027: ShipmentsPane opened live; SQL off the UI thread, status, cancel and error shown");
        Console.WriteLine("PASS PERF-028: switching shipments re-reads only their lines; snapshot reuse follows the revision");
        Console.WriteLine("PERF-027/028 evidence: " + output);
    }

    // Numbers are assigned in creation order by PilotShipmentLiveAcceptance.
    private static void SemanticObject(string connection, long objectId, ShipmentLiveSqlCounter sql,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, ShipmentLiveSupport.Report report, string output)
    {
        using var host = new ShipmentLiveSupport.PaneHost(connection, objectId, "PERF-027/028 · выдача");
        var pane = host.Pane;
        var grid = ShipmentLiveSupport.Named<DataGrid>(pane, "LinesGrid");
        var footer = ShipmentLiveSupport.Named<TextBlock>(pane, "FooterText");
        var combo = ShipmentLiveSupport.Named<ListBox>(pane, "ShipmentCombo");
        var number = ShipmentLiveSupport.Named<TextBox>(pane, "NumberBox");
        using var publishes = new ShipmentLiveSupport.PublishCounter(grid);

        // 1. First open while SQL is held on the server: the status is shown and the UI thread stays free.
        var open = OpenDelayed(host, sql, heartbeat, uiThread, "open", output, out var held, out var waitingStall);
        ExpectReads(open, objectReads: 1, linesOf: 1);
        Record(report, open);
        report.Add("open", "sql-held-ms", held);
        report.Add("open", "ui-stall-while-sql-waits-ms", waitingStall);
        host.Flush();
        Require(pane.IsEnabled && combo.Items.Count == 3 && number.Text == "3",
            "PERF-027: the latest shipment must be selected by its actual ID, shown is '" + number.Text + "'.");
        OverDraftShipment(pane);
        ShipmentLiveSupport.Render(pane, Path.Combine(output, "shipment-live-02-over-draft.png"));

        // 2. Switching shipments reads only the lines of the chosen one and keeps the lists of the object.
        var snapshot = ShipmentLiveSupport.ObjectSnapshot(pane);
        Switch(0, "switch-fixed", FixedShipment);
        ShipmentLiveSupport.Render(pane, Path.Combine(output, "shipment-live-03-fixed-history.png"));
        Switch(1, "switch-draft", pane => DraftShipment(pane));
        Switch(2, "switch-over", OverDraftShipment);

        // 3. Returning to the tab with an unchanged revision keeps the displayed rows.
        var view = grid.ItemsSource;
        var bound = publishes.Count;
        var hit = Load(pane, sql, "tab-return", heartbeat, uiThread, pane.RefreshOnTabReturn);
        ExpectReads(hit, objectReads: 0, linesOf: 0);
        Record(report, hit);
        host.Flush();
        Require(ReferenceEquals(view, grid.ItemsSource) && publishes.Count == bound,
            "PERF-028: an unchanged revision must keep the displayed rows without rebinding.");

        // 4. Another client writes; the pane keeps its lists until it reads the new revision.
        var written = SecondClientWrite(connection, objectId);
        Program.PumpUntil(() => written.IsCompleted, "second client write");
        written.GetAwaiter().GetResult();
        Require(combo.Items.Count == 3, "PERF-028: the pane must not refresh by itself.");
        var refreshed = Load(pane, sql, "second-client", heartbeat, uiThread, pane.RefreshOnTabReturn);
        ExpectReads(refreshed, objectReads: 1, linesOf: 1);
        Record(report, refreshed);
        host.Flush();
        Require(combo.Items.Count == 4 && !ReferenceEquals(snapshot, ShipmentLiveSupport.ObjectSnapshot(pane)),
            "PERF-028: a changed revision must invalidate the cached lists of the object.");
        snapshot = ShipmentLiveSupport.ObjectSnapshot(pane);
        Switch(3, "switch-second-client", SecondClientShipment);
        Switch(1, "switch-draft-receipt", pane => DraftShipment(pane, stockV: 4m));

        // 5. Leaving the pane cancels a read that waits on the server; only the resumed read may publish.
        bound = publishes.Count;
        var selected = combo.SelectedIndex;
        var selectedNumber = number.Text;
        var marks = ShipmentLiveSupport.ShipmentMarks();
        ShipmentLiveSupport.Step cancel;
        using (var delay = new ShipmentLiveSupport.SqlDelay(connection))
        {
            delay.WaitAcquired();
            sql.Phase = "cancel";
            heartbeat.Reset();
            var started = Stopwatch.GetTimestamp();
            pane.RefreshFromSqlServer();
            Require(ShipmentLiveSupport.Building(pane) && !pane.IsEnabled,
                "PERF-027: an explicit refresh must run as a background read.");
            Program.PumpUntil(() => sql.Pending("cancel", "ShipmentsOf") == 1, "the first read reaching the server");
            pane.Visibility = Visibility.Collapsed;
            Program.PumpUntil(() => !ShipmentLiveSupport.Building(pane) && pane.IsEnabled,
                "cancelling the shipment read");
            pane.Visibility = Visibility.Visible;
            Require(ShipmentLiveSupport.Building(pane) && !pane.IsEnabled && footer.Text == ShipmentLiveSupport.LoadingStatus,
                "PERF-027: returning to the pane must resume the read of the requested shipment.");
            delay.Release();
            Program.PumpUntil(() => !ShipmentLiveSupport.Building(pane), "resumed shipment read");
            Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the resumed read");
            cancel = sql.Measure("cancel", started, heartbeat, uiThread);
        }
        Record(report, cancel);
        host.Flush();
        Require(publishes.Count == bound + 1, "PERF-027: only the resumed read may publish; the cancelled one bound " +
            (publishes.Count - bound - 1) + " stale snapshot(s).");
        var after = ShipmentLiveSupport.ShipmentMarks();
        Require(ShipmentLiveSupport.Delta(marks, after, "shipment_load_begin") == 2 &&
            ShipmentLiveSupport.Delta(marks, after, "shipment_load_end") == 1 &&
            ShipmentLiveSupport.Delta(marks, after, "shipment_load_failed") == 0,
            "PERF-027: two reads must start and exactly one must complete after a cancel.");
        Require(combo.SelectedIndex == selected && number.Text == selectedNumber,
            "PERF-027: the resumed read must show the shipment that was requested, shown is '" + number.Text +
            "' instead of '" + selectedNumber + "'.");
        DraftShipment(pane, stockV: 4m);

        void Switch(int index, string phase, Action<ShipmentsPane> expect)
        {
            var step = Load(pane, sql, phase, heartbeat, uiThread, () => combo.SelectedIndex = index);
            ExpectReads(step, objectReads: 0, linesOf: 1);
            Record(report, step);
            Require(ReferenceEquals(snapshot, ShipmentLiveSupport.ObjectSnapshot(pane)),
                phase + ": unchanged data must reuse the lists of the object instead of reading them again.");
            host.Flush();
            expect(pane);
        }
    }

    private static void LargeObject(string connection, long objectId, ShipmentLiveSqlCounter sql,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, ShipmentLiveSupport.Report report, string output)
    {
        using var host = new ShipmentLiveSupport.PaneHost(connection, objectId, "PERF-027/028 · 2500+ строк");
        var pane = host.Pane;
        var combo = ShipmentLiveSupport.Named<ListBox>(pane, "ShipmentCombo");
        var grid = ShipmentLiveSupport.Named<DataGrid>(pane, "LinesGrid");
        var open = OpenDelayed(host, sql, heartbeat, uiThread, "large-open", output, out var held, out var waitingStall);
        ExpectReads(open, objectReads: 1, linesOf: 1);
        Record(report, open);
        report.Add("large-open", "sql-held-ms", held);
        report.Add("large-open", "ui-stall-while-sql-waits-ms", waitingStall);
        host.Flush();
        var rows = ShipmentLiveSupport.Rows(pane).Length;
        Require(rows >= 2500, "PERF-027: the large fixture must show at least 2500 rows, shown " + rows + ".");
        report.Add("large-open", "rows", rows.ToString(CultureInfo.InvariantCulture));
        report.Add("large-open", "realized-rows", ShipmentLiveSupport.RealizedRows(grid).ToString(CultureInfo.InvariantCulture));
        report.Add("large-open", "visual-elements", ShipmentLiveSupport.VisualElements(pane).ToString(CultureInfo.InvariantCulture));
        ShipmentLiveSupport.Render(pane, Path.Combine(output, "shipment-live-05-large-2500.png"));

        // 33 switches: 30+ samples are the minimum for p50/p95 of the performance method.
        var walls = new List<double>();
        var stalls = new List<double>();
        var slowestSql = 0;
        var commands = 0;
        for (var i = 0; i < 33; i++)
        {
            var index = i % combo.Items.Count;
            var step = Load(pane, sql, "large-switch", heartbeat, uiThread, () => combo.SelectedIndex = index);
            ExpectReads(step, objectReads: 0, linesOf: 1);
            walls.Add(step.WallMs);
            stalls.Add(step.UiStallMs);
            slowestSql = Math.Max(slowestSql, step.SlowestCommandMs);
            commands = step.Commands;
        }
        Latencies(report, "large-switch", walls, stalls);
        report.Add("large-switch", "max-slowest-command-ms", slowestSql);
        report.Add("large-switch", "commands-per-switch", commands.ToString(CultureInfo.InvariantCulture));

        var view = grid.ItemsSource;
        var returns = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var step = Load(pane, sql, "large-tab-return", heartbeat, uiThread, pane.RefreshOnTabReturn);
            ExpectReads(step, objectReads: 0, linesOf: 0);
            returns.Add(step.UiStallMs);
            commands = step.Commands;
        }
        host.Flush();
        Require(ReferenceEquals(view, grid.ItemsSource),
            "PERF-028: an unchanged revision must keep the large rows without rebinding.");
        // Five samples are enough for p50 only; the maximum is reported beside it.
        report.Add("large-tab-return", "ui-stall-p50-ms", ShipmentLiveSupport.Percentiles(returns).P50);
        report.Add("large-tab-return", "ui-stall-max-ms", returns.Max());
        report.Add("large-tab-return", "commands", commands.ToString(CultureInfo.InvariantCulture));
    }

    // SQL cannot be reached: the status names the next step and nothing stale stays on screen.
    private static void ConnectionFailure(string connection, long objectId, ShipmentLiveSqlCounter sql,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, ShipmentLiveSupport.Report report, string output)
    {
        var refused = new SqlConnectionStringBuilder(connection) { DataSource = "tcp:127.0.0.1,1" }.ConnectionString;
        using var host = new ShipmentLiveSupport.PaneHost(refused, objectId, "PERF-027 · SQL недоступен");
        var pane = host.Pane;
        sql.Phase = "error";
        heartbeat.Reset();
        var started = Stopwatch.GetTimestamp();
        host.Window.Show();
        Program.PumpUntil(() => pane.IsLoaded, "failed shipment pane Loaded");
        Require(host.LoadingProblem is null, host.LoadingProblem ?? "");
        Program.PumpUntil(() => !ShipmentLiveSupport.Building(pane), "failed shipment load");
        Record(report, sql.Measure("error", started, heartbeat, uiThread));
        host.Flush();
        var footer = ShipmentLiveSupport.Named<TextBlock>(pane, "FooterText").Text;
        Require(footer.StartsWith("Не удалось загрузить выдачу: ", StringComparison.Ordinal) &&
            footer.EndsWith(" · Нажмите «Обновить».", StringComparison.Ordinal),
            "PERF-027: a failed load must explain the error and the next step: '" + footer + "'.");
        Require(pane.IsEnabled && ShipmentLiveSupport.Named<DataGrid>(pane, "LinesGrid").ItemsSource is null &&
            ShipmentLiveSupport.Named<TextBox>(pane, "NumberBox").Text == "" &&
            ShipmentLiveSupport.Named<ListBox>(pane, "ShipmentCombo").Items.Count == 0 &&
            !ShipmentLiveSupport.Named<Button>(pane, "NewShipmentButton").IsEnabled,
            "PERF-027: a failed load must not leave rows or an enabled write on screen.");
        ShipmentLiveSupport.Render(pane, Path.Combine(output, "shipment-live-06-error.png"));
    }

    /// <summary>
    /// Shows the pane while SQL is held on the server, proves the UI thread stays free
    /// and returns once the snapshot is published. Outputs the time SQL was held and
    /// the longest UI stall while it was held.
    /// </summary>
    private static ShipmentLiveSupport.Step OpenDelayed(ShipmentLiveSupport.PaneHost host, ShipmentLiveSqlCounter sql,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, string phase, string output,
        out double heldMs, out double waitingStallMs)
    {
        var pane = host.Pane;
        using var delay = new ShipmentLiveSupport.SqlDelay(host.Connection);
        delay.WaitAcquired();
        sql.Phase = phase;
        heartbeat.Reset();
        var started = Stopwatch.GetTimestamp();
        host.Window.Show();
        Program.PumpUntil(() => pane.IsLoaded, phase + " pane Loaded");
        Require(host.LoadingProblem is null, host.LoadingProblem ?? "");
        Require(ShipmentLiveSupport.Named<DataGrid>(pane, "LinesGrid").ItemsSource is null &&
            !ShipmentLiveSupport.Named<Button>(pane, "ExportExcelButton").IsEnabled,
            "PERF-027: no rows may be bound and export must stay disabled until SQL answers.");
        // The read stays on the server for 40 input-priority timer ticks. A read on the
        // UI thread would appear as one stall as long as the whole wait.
        heartbeat.Reset();
        var waiting = Stopwatch.GetTimestamp();
        Program.PumpUntil(() => heartbeat.Ticks >= 40, "UI heartbeat during the delayed SQL read");
        waitingStallMs = heartbeat.MaxStallMs;
        host.Flush();
        ShipmentLiveSupport.Render(pane, Path.Combine(output, phase == "open"
            ? "shipment-live-01-loading.png" : "shipment-live-04-large-loading.png"));
        heldMs = Stopwatch.GetElapsedTime(waiting).TotalMilliseconds;
        heartbeat.Reset();
        delay.Release();
        Program.PumpUntil(() => !ShipmentLiveSupport.Building(pane), phase);
        Require(waitingStallMs < 300, phase + ": the UI thread stalled " + waitingStallMs.ToString("F0") +
            " ms while SQL was held for " + heldMs.ToString("F0") + " ms.");
        return sql.Measure(phase, started, heartbeat, uiThread);
    }

    /// <summary>Runs one UI step: triggers the read, waits until the pane is idle and measures it.</summary>
    private static ShipmentLiveSupport.Step Load(ShipmentsPane pane, ShipmentLiveSqlCounter sql, string phase,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, Action trigger)
    {
        sql.Phase = phase;
        heartbeat.Reset();
        var started = Stopwatch.GetTimestamp();
        trigger();
        Require(ShipmentLiveSupport.Building(pane), phase + ": the read did not start.");
        Program.PumpUntil(() => !ShipmentLiveSupport.Building(pane), phase);
        return sql.Measure(phase, started, heartbeat, uiThread);
    }

    /// <summary>Wall time and UI stall of a repeated UI step: p50/p95/p99.</summary>
    private static void Latencies(ShipmentLiveSupport.Report report, string step, List<double> walls, List<double> stalls)
    {
        var (wall50, wall95, wall99) = ShipmentLiveSupport.Percentiles(walls);
        var (stall50, stall95, stall99) = ShipmentLiveSupport.Percentiles(stalls);
        report.Add(step, "samples", walls.Count.ToString(CultureInfo.InvariantCulture));
        report.Add(step, "wall-p50-ms", wall50);
        report.Add(step, "wall-p95-ms", wall95);
        report.Add(step, "wall-p99-ms", wall99);
        report.Add(step, "ui-stall-p50-ms", stall50);
        report.Add(step, "ui-stall-p95-ms", stall95);
        report.Add(step, "ui-stall-p99-ms", stall99);
    }

    /// <summary>Another client writes through the product APIs on its own connections; the pane is not told.</summary>
    private static Task SecondClientWrite(string connection, long objectId) => Task.Run(() =>
    {
        long Position(string name) => Issuable(connection, objectId).Single(r => r.Name == name).PositionId;
        var contract = checked((int)SqlServerShipments.DocumentsOf(Open(connection), objectId).First().Id);
        var shipment = SqlServerShipments.Create(connection, objectId, Revision(connection));
        Saved(SqlServerShipments.AddRowsBatch(connection, shipment, [(Position("Материал А"), 2m)],
            Revision(connection), expectedObjectId: objectId));
        Saved(SqlServerProcurement.AddMovements(connection, contract, [new(Position("Материал В"), 4m)], "in",
            DateTime.Today, "PERF-028 второй клиент", "", Revision(connection)));
    });

    // №1, issued: row 2 became a work after the issue and must stay as a historical line.
    private static void FixedShipment(ShipmentsPane pane)
    {
        ExpectState(pane, fixedList: true, FixedStatus);
        Require(ShipmentLiveSupport.Named<Button>(pane, "EditFixedButton").Visibility == Visibility.Visible,
            "PERF-028: an issued shipment keeps the edit entry point.");
        ExpectRow(pane, "Материал А", "6", "", "3", "5", inShipment: true, canChange: false);
        ExpectRow(pane, "Материал Б", "", "", "6", "20", inShipment: false, canChange: false);
        var history = ShipmentLiveSupport.Rows(pane)[^1];
        Require(history.Name == "Монтаж Г" && history.SystemLabel == "Прочие строки ведомости" &&
            history.InShipment && !history.CanChange && ShipmentLiveSupport.Number(history.Qty) == 2m &&
            ShipmentLiveSupport.Number(history.ByEstimate) == 4m,
            "PERF-028: an issued shipment must keep its historical lines.");
        Require(ShipmentLiveSupport.Named<TextBlock>(pane, "LinesTile").Text == ShipmentCardText.PositionCount(2),
            "PERF-028: the historical line counts as a line of the shipment.");
    }

    // №2, draft: issued 6 minus the return 1, stock 10 minus the supplier return 4.
    private static void DraftShipment(ShipmentsPane pane, decimal stockV = 0m)
    {
        ExpectState(pane, fixedList: false, DraftStatus);
        var recipient = ShipmentLiveSupport.Named<TextBox>(pane, "RecipientBox");
        Require(recipient.Text == "Прораб Пётр" && recipient.IsEnabled,
            "PERF-028: the saved recipient must be shown and stay editable in a draft.");
        ExpectRow(pane, "Материал А", "3", "5", "3", "2", inShipment: true, canChange: true);
        ExpectRow(pane, "Материал Б", "2", "", "6", "18", inShipment: true, canChange: true);
        ExpectRow(pane, "Материал В", "", "", Stock(stockV), "7", inShipment: false, canChange: true);
        Require(ShipmentLiveSupport.Named<TextBlock>(pane, "StockWarningText").Visibility == Visibility.Collapsed,
            "PERF-028: a draft within stock shows no stock warning.");
    }

    // №3, draft: 15 requested against 6 on stock.
    private static void OverDraftShipment(ShipmentsPane pane)
    {
        ExpectState(pane, fixedList: false, DraftStatus);
        var row = Row(pane, "Материал Б");
        Require(row.StockOverrun && ShipmentLiveSupport.Number(row.Qty) == 15m && row.Stock == 6m,
            "PERF-028: a line above the stock must be marked as over-issue.");
        Require(row.QtyHint == "Выдаём больше, чем есть на складе (на складе 6)",
            "PERF-028: the over-issue hint must name the stock on hand: '" + row.QtyHint + "'.");
        var warning = ShipmentLiveSupport.Named<TextBlock>(pane, "StockWarningText");
        Require(warning.Visibility == Visibility.Visible &&
            warning.Text == "⚠ " + ShipmentCardText.PositionCount(1) + ": выдаём больше, чем есть на складе",
            "PERF-028: the stock warning must be shown: '" + warning.Text + "'.");
        Require(ShipmentLiveSupport.Named<TextBlock>(pane, "OverTile").Text == ShipmentCardText.PositionCount(1),
            "PERF-028: the summary must count the line above stock.");
    }

    // №4, created by the second client: its line and its receipt are visible after the revision changed.
    private static void SecondClientShipment(ShipmentsPane pane)
    {
        ExpectState(pane, fixedList: false, DraftStatus);
        ExpectRow(pane, "Материал А", "2", "5", "3", "3", inShipment: true, canChange: true);
        ExpectRow(pane, "Материал Б", "", "", "6", "20", inShipment: false, canChange: true);
        ExpectRow(pane, "Материал В", "", "", "4", "7", inShipment: false, canChange: true);
    }

    // Stock is shown only when there is any.
    private static string Stock(decimal value) =>
        value == 0m ? "" : value.ToString("0.######", CultureInfo.CurrentCulture);

    private static void ExpectState(ShipmentsPane pane, bool fixedList, string status)
    {
        Require(ShipmentLiveSupport.Named<CheckBox>(pane, "FixedCheck").IsChecked == fixedList,
            "The issued flag must follow the selected shipment.");
        Require(ShipmentLiveSupport.Named<DataGridColumn>(pane, "QtyColumn").IsReadOnly == fixedList &&
            ShipmentLiveSupport.Named<Button>(pane, "AddRowsButton").IsEnabled != fixedList,
            "Only a draft of a writable object may be edited.");
        Require(ShipmentLiveSupport.Named<TextBlock>(pane, "FooterText").Text == status,
            "The status must describe the selected shipment: '" + ShipmentLiveSupport.Named<TextBlock>(pane, "FooterText").Text + "'.");
    }

    private static void ExpectRow(ShipmentsPane pane, string name, string qty, string issued, string stock, string left,
        bool inShipment, bool canChange)
    {
        var row = Row(pane, name);
        var number = ShipmentLiveSupport.Number;
        var leftValue = row.LeftText == "всё" ? 0m : number(row.LeftText);
        Require(number(row.Qty) == number(qty) && row.InShipment == inShipment && row.CanChange == canChange,
            name + ": the line of the shipment must be '" + qty + "', shown is '" + row.Qty + "'.");
        Require(number(row.IssuedTotal) == number(issued) && number(row.StockText) == number(stock) && leftValue == number(left),
            name + ": issued/stock/left must be '" + issued + "/" + stock + "/" + left + "', shown is '" +
            row.IssuedTotal + "/" + row.StockText + "/" + row.LeftText + "'.");
    }

    private static ShipmentPreviewRow Row(ShipmentsPane pane, string name) =>
        ShipmentLiveSupport.Rows(pane).SingleOrDefault(r => r.Name == name)
        ?? throw new InvalidOperationException("Row is not displayed: " + name);

    private static void ExpectReads(ShipmentLiveSupport.Step step, int objectReads, int linesOf)
    {
        var reads = step.Reads;
        Require(step.UiThreadCommands == 0,
            step.Name + ": " + step.UiThreadCommands + " SQL command(s) ran on the UI thread.");
        Require(reads.GetValueOrDefault("other") == 0 && reads.GetValueOrDefault("unknown") == 0,
            step.Name + ": an unexpected SQL command appeared.");
        Require(reads.GetValueOrDefault("OpenValidate") == 1 && reads.GetValueOrDefault("Revision") == 2 &&
            reads.GetValueOrDefault("CanWriteObject") == 1,
            step.Name + ": one guarded open, two revisions and one write check expected, got " + Describe(reads) + ".");
        foreach (var read in new[] { "ShipmentsOf", "DocumentsOf", "IssuableRows" })
            Require(reads.GetValueOrDefault(read) == objectReads,
                step.Name + ": " + read + " ran " + reads.GetValueOrDefault(read) + " time(s), expected " + objectReads + ".");
        Require(reads.GetValueOrDefault("LinesOf") == linesOf,
            step.Name + ": LinesOf ran " + reads.GetValueOrDefault("LinesOf") + " time(s), expected " + linesOf + ".");
    }

    private static void Record(ShipmentLiveSupport.Report report, ShipmentLiveSupport.Step step)
    {
        report.Add(step.Name, "wall-ms", step.WallMs);
        report.Add(step.Name, "ui-stall-ms", step.UiStallMs);
        report.Add(step.Name, "ui-heartbeats", step.Heartbeats.ToString(CultureInfo.InvariantCulture));
        report.Add(step.Name, "sql-commands", step.Commands.ToString(CultureInfo.InvariantCulture));
        report.Add(step.Name, "sql-ms", step.SqlMs);
        report.Add(step.Name, "sql-slowest-command-ms", step.SlowestCommandMs);
        report.Add(step.Name, "sql-commands-on-ui-thread", step.UiThreadCommands.ToString(CultureInfo.InvariantCulture));
        report.Add(step.Name, "sql-commands-failed", step.FailedCommands.ToString(CultureInfo.InvariantCulture));
        foreach (var read in step.Reads)
            report.Add(step.Name, "read." + read.Key, read.Value + "x " + step.ReadMs[read.Key].ToString("F1", CultureInfo.InvariantCulture) + "ms");
    }

    private static string Describe(IReadOnlyDictionary<string, int> reads) =>
        string.Join(" ", reads.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Key + "=" + r.Value));

    private static SqlConnection Open(string connection) => SqlServerDatabase.Open(connection);

    private static string Revision(string connection)
    {
        using var conn = Open(connection);
        return SqlServerDatabase.Revision(conn);
    }

    private static List<SqlServerShipments.IssuableRow> Issuable(string connection, long objectId)
    {
        using var conn = Open(connection);
        return SqlServerShipments.IssuableRows(conn, objectId);
    }

    private static void Saved(SqlServerDatabase.SaveResult result) =>
        Require(result.Saved, result.Error ?? "Missing SQL receipt.");

    private static long Id(string variable)
    {
        var value = long.Parse(Environment.GetEnvironmentVariable(variable)
            ?? throw new InvalidOperationException("Set " + variable + "."), CultureInfo.InvariantCulture);
        Require(value > 0, variable + " must be a stored object ID.");
        return value;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
