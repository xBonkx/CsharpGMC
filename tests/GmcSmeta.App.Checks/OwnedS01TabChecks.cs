using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;

namespace GmcSmeta.App.Checks;

/// <summary>Actual owned WPF shell/tab events; no simulated input or business writes.</summary>
internal static class OwnedS01TabChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static int Run(Action<EstimateView>? afterTab = null,int? sectionRows=null)
    {
        var cs = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION") ?? "";
        var nonce = Environment.GetEnvironmentVariable("GMC_S01_TAB_NONCE") ?? "";
        var epoch = Guid.ParseExact(Environment.GetEnvironmentVariable("GMC_S01_TAB_EPOCH") ?? "", "N");
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GMC_S01_TAB_OUTPUT")
            ?? throw new InvalidOperationException("Explicit tab evidence directory required"));
        var selectedTab = Environment.GetEnvironmentVariable("GMC_S01_TAB_ONLY");
        var selectedDocument = Environment.GetEnvironmentVariable("GMC_S01_TAB_DOCUMENT_INDEX");
        var contractCase = selectedDocument == "contract";
        var tabs = new[] { "Estimate", "Materials", "Summary", "Totals", "Materials", "Summary", "Estimate" };
        if (selectedTab is not null || selectedDocument is not null)
        {
            if (contractCase
                ? selectedTab is not ("ContractEstimate" or "ContractMaterials" or "ContractSummary" or "ContractTotals"
                    or "ContractProcurement" or "ContractShipments" or "ContractActs" or "ContractKsProgress")
                : selectedTab is not ("Estimate" or "Materials" or "Summary" or "Totals") ||
                    selectedDocument is not ("0" or "1"))
                throw new InvalidOperationException("Explicit known tab and document index required");
            tabs = [selectedTab];
        }
        Directory.CreateDirectory(output);
        var steps = new List<object>();
        var failure = "";
        var unavailable = false;
        Application? app = null;
        MainWindow? window = null;
        using var guard = SqlStrictMetaRevGuard.BeginOwned(cs, nonce);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease = SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(cs, nonce, epoch, timeout.Token)
                .GetAwaiter().GetResult();
            IsolatedProfile.ConfigureOwnedProcess(lease);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app = Program.CreateApplication();
            Exception? uiError = null;
            app.DispatcherUnhandledException += (_, e) => { uiError = e.Exception; e.Handled = true; };
            window = new MainWindow(lease) { WindowState = WindowState.Normal, ShowActivated = contractCase,
                ShowInTaskbar = false, Width = 1280, Height = 820 };
            window.InitializeWorkspaceNavigation();
            window.Show();
            var init = window.InitializeWorkspaceAsync(offerRetry: false);
            Program.PumpUntil(() => init.IsCompleted || uiError is not null, "owned tab workspace");
            if (uiError is not null) throw new InvalidOperationException("Unhandled UI startup exception", uiError);
            if (!init.GetAwaiter().GetResult()) throw new InvalidOperationException("Owned workspace failed");
            var documents = contractCase
                ? lease.Documents.Where(d => d.Kind == "main" && !d.IsStage && !d.StageRest &&
                    d.Number == "S01-DIAG-1").Select(d => d.Id).ToArray()
                : selectedDocument is null ? window.RetentionDocumentIds() :
                    lease.Documents.Where(d => d.Kind == "kp" && !d.IsStage && !d.StageRest &&
                        d.Number is "R66 isolated draft 0" or "R66 isolated draft 1")
                        .OrderBy(d => d.Number, StringComparer.Ordinal).Select(d => d.Id).ToArray();
            if (documents.Length != (contractCase ? 1 : 2))
                throw new InvalidOperationException("Expected exact diagnostic document selection");
            var host = (ContentControl)window.FindName("PageHost");
            foreach (var document in contractCase || selectedDocument is null ? documents : new[] { documents[int.Parse(selectedDocument)] })
            {
                window.RetentionOpen(document);
                Console.WriteLine("OPEN owned WPF document " + document);
                window.UpdateLayout();
                host.ApplyTemplate();
                host.UpdateLayout();
                Program.PumpUntil(() => uiError is not null || host.Content is EstimateView view &&
                    view.IsLoaded && view.IsEnabled && !view.CacheReadOrWriteInProgress && view.CacheRowWeight > 0,
                    "owned estimate loaded");
                if (uiError is not null) throw new InvalidOperationException("Unhandled UI open exception", uiError);
                if (host.Content is not EstimateView page) throw new InvalidOperationException("No estimate page");
                object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
                foreach (var tab in tabs)
                {
                    if (contractCase)
                    {
                        CheckContractTab(window, page, tab, () => uiError, () => unavailable = true);
                        ShipmentLiveSupport.Render((FrameworkElement)window.Content, Path.Combine(output, tab + ".png"));
                        steps.Add(new { Document = document, Tab = tab, Result = "PASS" });
                        Console.WriteLine("PASS owned WPF contract tab " + tab);
                        continue;
                    }
                    var button = (RadioButton)page.FindName(tab + "ModeTab");
                    if (button.Visibility != Visibility.Visible || !button.IsEnabled)
                    {
                        unavailable = true;
                        throw new InvalidOperationException("Tab unavailable: " + tab);
                    }
                    button.IsChecked = true; // Same Checked handler used by a pointer click.
                    window.UpdateLayout();
                    bool Ready() => uiError is not null || tab switch
                    {
                        "Estimate" => !page.CacheReadOrWriteInProgress && ((DataGrid)page.FindName("EstimateGrid")).Items.Count >= (sectionRows??2500),
                        "Materials" => Field("_materialsLoading") is false && Field("_materialsData") is not null,
                        "Summary" => Field("_summaryLoading") is false && Field("_costSummaryData") is not null,
                        "Totals" => Field("_totalsLoading") is false && Field("_costTotalsData") is not null,
                        _ => false
                    };
                    Program.PumpUntil(Ready, "owned WPF " + tab);
                    if (uiError is not null) throw new InvalidOperationException("Unhandled UI tab exception", uiError);
                    var panel = (FrameworkElement)page.FindName(tab == "Estimate" ? "EstimateTablePanel" : tab + "Panel");
                    if (panel.Visibility != Visibility.Visible) throw new InvalidOperationException("Wrong visible tab: " + tab);
                    page.UpdateLayout();
                    if (selectedDocument is not null || documents[0] == document)
                        ShipmentLiveSupport.Render((FrameworkElement)window.Content, Path.Combine(output, tab + ".png"));
                    afterTab?.Invoke(page);
                    steps.Add(new { Document = document, Tab = tab, Result = "PASS" });
                    Console.WriteLine("PASS owned WPF tab " + tab);
                }
            }
            if (File.Exists(guard.ReportPath)) throw new InvalidOperationException("Strict SQL barrier recorded an error: " + guard.ReportPath);
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
            Console.Error.WriteLine(failure);
            if (window is not null)
            {
                var content = ((ContentControl)window.FindName("PageHost")).Content;
                var status = ((TextBlock)window.FindName("StatusText")).Text;
                Console.Error.WriteLine("STATE content=" + content?.GetType().Name + "; status=" + status);
                Console.Error.WriteLine("STATE windowLoaded=" + window.IsLoaded + "; windowVisible=" + window.IsVisible +
                    "; hostLoaded=" + ((ContentControl)window.FindName("PageHost")).IsLoaded);
                if (content is EstimateView page)
                    Console.Error.WriteLine("STATE loaded=" + page.IsLoaded + "; enabled=" + page.IsEnabled +
                        "; busy=" + page.CacheReadOrWriteInProgress + "; weight=" + page.CacheRowWeight +
                        "; revision=" + !string.IsNullOrEmpty(page.ServerRevision));
                ShipmentLiveSupport.Render((FrameworkElement)window.Content, Path.Combine(output, "Failure.png"));
            }
        }
        finally
        {
            try { window?.Close(); app?.Shutdown(); }
            catch (Exception ex) { if (failure.Length == 0) failure = ex.GetType().Name + ": " + ex.Message; }
            var blocked = File.Exists(guard.ReportPath) ? File.ReadLines(guard.ReportPath).Count() : 0;
            if (blocked != 0 && failure.Length == 0) failure = "Strict SQL barrier recorded an error: " + guard.ReportPath;
            File.WriteAllText(Path.Combine(output, "tab-check.json"), JsonSerializer.Serialize(new
            {
                Status = blocked > 0 ? "META_REV_BLOCKED" : failure.Length == 0 ? "PASS" :
                    unavailable ? "FUNCTION_UNAVAILABLE" : "OTHER_FAILURE", Failure = failure, Steps = steps,
                Blocked = blocked, StrictReportPath = guard.ReportPath,
                Scope = sectionRows.HasValue ? "PERF-068.01 synthetic LocalDB WPF section history" : afterTab is null
                    ? "Real WPF RadioButton.Checked navigation, read-only synthetic owned fixture, hidden desktop; not physical pointer/DPI or writer acceptance"
                    : "Private LocalDB WPF mixed PNR/quantity with actual writer, receipts and own inverse; not physical pointer/DPI or throughput acceptance"
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        return failure.Length == 0 ? 0 : 1;
    }
    // Use real tab Checked handlers and wait for accepted scoped projections.
    // Visibility alone is not sufficient evidence that the workspace loaded.
    private static void CheckContractTab(MainWindow window, EstimateView page, string tab,
        Func<Exception?> getError, Action markUnavailable)
    {
        object? Field(object owner, string name) =>
            (owner.GetType().GetField(name, Private) ?? throw new InvalidOperationException("Missing diagnostic field: " + name))
                .GetValue(owner);
        bool Rows(object? value, int minimum) => value is System.Collections.ICollection rows && rows.Count >= minimum;
        void Wait(Func<bool> ready, string step)
        {
            Program.PumpUntil(() => getError() is not null || ready(), "owned WPF contract " + step);
            if (getError() is { } error) throw new InvalidOperationException("Unhandled WPF contract error", error);
        }
        void Select(FrameworkElement owner, string control)
        {
            if (owner.FindName(control) is not RadioButton button || !button.IsVisible || !button.IsEnabled)
            {
                markUnavailable();
                throw new InvalidOperationException("Contract tab unavailable: " + control);
            }
            button.IsChecked = true;
            window.UpdateLayout();
        }
        bool Visible(string name) => page.FindName(name) is FrameworkElement element && element.IsVisible;
        switch (tab)
        {
            case "ContractEstimate":
                Select(page, "ContractEstimateTab");
                Wait(() => Visible("EstimateTablePanel") && !page.CacheReadOrWriteInProgress &&
                    page.FindName("EstimateGrid") is DataGrid grid && grid.Items.Count >= 3, tab);
                break;
            case "ContractMaterials":
            case "ContractSummary":
            case "ContractTotals":
                Select(page, "ContractCostsTab");
                var mode = tab["Contract".Length..];
                Select(page, "Contract" + mode + "ModeTab");
                Wait(() => Visible(mode + "Panel") && (mode switch
                {
                    "Materials" => Field(page, "_materialsLoading") is false && Field(page, "_materialsData") is not null,
                    "Summary" => Field(page, "_summaryLoading") is false && Field(page, "_costSummaryData") is not null,
                    "Totals" => Field(page, "_totalsLoading") is false && Field(page, "_costTotalsData") is not null,
                    _ => false
                }), tab);
                break;
            case "ContractProcurement":
                Select(page, "ContractProcurementTab");
                Wait(() => Visible("ContractProcurementPanel") &&
                    Field(page, "_contractProcurementPane") is ProcurementPane pane &&
                    pane.IsLoaded && !pane.HasCacheActivity &&
                    Field(pane, "_scopedBuyFullCursor") is SqlWriteFeedCursor { IsPartial: false } &&
                    Rows(Field(pane, "_allRows"), 3), tab);
                break;
            case "ContractShipments":
                Select(page, "ContractShipmentsTab");
                Wait(() => Visible("ContractShipmentsPanel") &&
                    Field(page, "_contractShipmentsPane") is ShipmentsPane pane &&
                    pane.IsLoaded && !pane.HasCacheActivity && Field(pane, "_objectSnapshot") is not null &&
                    Field(pane, "_scopedShipmentCursor") is SqlWriteFeedCursor { IsPartial: false } &&
                    Rows(Field(pane, "_rows"), 3), tab);
                var shipments = (ShipmentsPane)Field(page, "_contractShipmentsPane")!;
                var list = (RadioButton)shipments.FindName("RowFilterList");
                if (!list.IsEnabled || ((Button)shipments.FindName("AddRowsButton")).IsEnabled)
                    throw new InvalidOperationException("Draft shipment must permit browsing without issuing.");
                list.IsChecked = true;
                list.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var lines = ((DataGrid)shipments.FindName("LinesGrid")).Items.OfType<ShipmentPreviewRow>().ToArray();
                if (Field(shipments, "_requestedRowFilter") is not 2 || lines.Length != 3 ||
                    lines.Any(row => !row.InShipment || row.CanChange))
                    throw new InvalidOperationException("Expected the three recorded rows of the read-only fixture draft.");
                break;
            case "ContractActs":
            case "ContractKsProgress":
                Select(page, "ContractActsTab");
                ContractActsWorkspace? acts = null;
                Wait(() => Visible("ContractActsPanel") &&
                    page.FindName("ContractActsPanel") is Border { Child: ContractActsWorkspace workspace } &&
                    (acts = workspace) is not null &&
                    Field(workspace, "_allActs") is AllContractActsWindow overview &&
                    !overview.IsBusy && Field(overview, "_scope") is SqlServerKsContractScope.Scope scope &&
                    scope.Acts.Count == 2, tab);
                if (tab == "ContractKsProgress")
                {
                    window.Activate();
                    Wait(() => window.IsActive && acts!.FindName("EmbeddedEditor") is ActsEditorView editor &&
                        editor.CanNavigateWorkspace && editor.ScopedReadCursor is { IsPartial: false }, tab + " editor ready");
                    Select(acts!, "ProgressMode");
                    Wait(() => acts!.FindName("SummaryPage") is FrameworkElement { IsVisible: true } &&
                        Field(acts, "_ownedProgressCursor") is SqlWriteFeedCursor { IsPartial: false } &&
                        Field(acts, "_summary") is SqlServerActs.SummaryData summary &&
                        summary.Acts.Count == 2 && summary.Positions.Count == 3, tab);
                }
                break;
            default:
                throw new InvalidOperationException("Unknown contract tab: " + tab);
        }
    }

}
