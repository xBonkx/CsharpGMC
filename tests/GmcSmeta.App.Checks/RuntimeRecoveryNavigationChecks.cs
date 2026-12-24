using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Only called by the identity-checked, disposable runtime WPF harness. The
// native confirmation belongs to this test's own report window, never any other window.
internal static class RuntimeRecoveryNavigationChecks
{
    internal static int Run(MainWindow window, DocRow first, DocRow second, long position)
    {
        if (first.Id == second.Id || new[] { first, second }.Any(x =>
            x.Kind != "kp" || x.IsStage || x.StageRest || x.IsKpArchived))
            throw new InvalidOperationException("Two distinct ordinary KPs required.");
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var tree = (TreeView)window.FindName("NavigationTree");
        var host = (ContentControl)window.FindName("PageHost");
        ((RadioButton)window.FindName("KpMode")).IsChecked = true;
        var objects = (Dictionary<int, TreeViewItem>)typeof(MainWindow).GetField("_objectNodes", fields)!.GetValue(window)!;
        var docs = (Dictionary<int, TreeViewItem>)typeof(MainWindow).GetField("_documentNodes", fields)!.GetValue(window)!;
        foreach (var doc in new[] { first, second })
            for (TreeViewItem? item = objects[doc.ObjectId]; item != null;
                item = ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem)
                item.IsExpanded = true;
        Program.PumpUntil(() => docs.ContainsKey(first.Id) && docs.ContainsKey(second.Id), "both sidebar documents");
        var from = docs[first.Id]; var to = docs[second.Id]; from.IsSelected = true;
        Program.PumpUntil(() => host.Content is EstimateView e && e.IsLoaded && e.MatchesDocumentIdentity(first) &&
            e.CanTransferDocument && e.CacheRowWeight > 0, "source KP ready");
        var editor = (EstimateView)host.Content;
        var ledger = (CellEditRecoveryLedger)typeof(EstimateView).GetField("_cellRecovery", fields)!.GetValue(editor)!;
        var grid = (DataGrid)editor.FindName("EstimateGrid");
        var row = grid.Items.OfType<EditableEstimateRow>().Single(r => r.Id == position && !r.IsSystem);
        var col = grid.Columns.Single(c => c.SortMemberPath == "price");
        grid.ScrollIntoView(row, col); grid.UpdateLayout();
        var cell = ScopedEnterHarness.VisibleCell(grid, row, col) ?? throw new Exception("Price cell not visible.");
        var price = row.PriceText;
        var displayPrice = row.PreviewPriceText;
        var nativePrice = row.Source.Price;
        var displayAmount = row.DisplayAmountText;
        GridEditingChecks.Click(cell, 1);
        if (!GridEditingChecks.TypeAtCell(cell, "x").Handled ||
            GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is not { Text: "x" })
            throw new Exception("Physical invalid symbol not entered.");
        ScopedEnterHarness.Enter(grid);
        Program.PumpUntil(() => editor.CanOfferDocumentSwitchRecovery, "definite rejected price settled");
        // The next actual user gesture enters at Input priority. DataBinding
        // work already queued by Enter must be complete before that boundary.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Input);
        if (!editor.CanOfferDocumentSwitchRecovery) throw new Exception("Recovery not settled at next Input.");
        var failure = ledger.Snapshot().Single();
        var settledRow = grid.Items.OfType<EditableEstimateRow>().Single(r => r.Id == position && !r.IsSystem);
        bool PriceRestored(EditableEstimateRow current) =>
            current.PriceText == price && current.PreviewPriceText == displayPrice &&
            current.Source.Price == nativePrice && current.DisplayAmountText == displayAmount;
        bool singlePosition = failure.Edit.PositionIds.SequenceEqual(new[]{ position });
        Console.WriteLine($"RECOVERY_REJECT unknown={failure.UnknownCommit} field={failure.Edit.Field} " +
            $"exact_position={singlePosition} positions={string.Join(",",failure.Edit.PositionIds)} exact_input={failure.Edit.Input == "x"} " +
            $"same_row={ReferenceEquals(row,settledRow)} group={settledRow.IsGroup} raw_ok={settledRow.PriceText == price} " +
            $"display_ok={settledRow.PreviewPriceText == displayPrice} native_ok={settledRow.Source.Price == nativePrice} " +
            $"amount_ok={settledRow.DisplayAmountText == displayAmount} transfer={editor.CanTransferDocument}");
        if (failure.UnknownCommit || failure.Edit.Field != "price" || !singlePosition ||
            failure.Edit.Input != "x" || !PriceRestored(settledRow) || editor.CanTransferDocument)
            throw new Exception("Rejected price, prior value or owner protection lost; see RECOVERY_REJECT flags.");
        to.BringIntoView(); window.UpdateLayout(); to.ApplyTemplate();
        var header = (FrameworkElement)to.Template.FindName("HeaderBorder", to);
        if (header is null || !header.IsVisible) throw new Exception("Target sidebar header not visible.");

        bool confirmed = false;
        void ClickAndAnswer(bool discard)
        {
            bool answered = false;
            Task<bool>? confirm = null;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) =>
            {
                var report = Application.Current.Windows.OfType<Window>().SingleOrDefault(w =>
                    ReferenceEquals(w.Owner, window) && w.Title == "Несохранённые правки" && w.IsVisible);
                if (report is null) return;
                timer.Stop();
                var buttons = ((DockPanel)report.Content).Children.OfType<StackPanel>().Single().Children.OfType<Button>();
                var button = buttons.Single(x => Equals(x.Content, discard ? "Отбросить" : "Отложить"));
                if (discard)
                {
                    var hwnd = new WindowInteropHelper(report).Handle;
                    confirm = Task.Run(() => ConfirmTestDiscard(hwnd));
                }
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
                answered = true;
            };
            timer.Start();
            try
            {
                GridEditingChecks.Click(header, 1);
                Program.PumpUntil(() => answered && !Application.Current.Windows.OfType<Window>().Any(w =>
                    ReferenceEquals(w.Owner, window) && w.Title == "Несохранённые правки"), "existing recovery report closed");
                if (confirm != null) confirmed = confirm.GetAwaiter().GetResult();
            }
            finally { timer.Stop(); }
        }

        ClickAndAnswer(false);
        if (!ReferenceEquals(tree.SelectedItem, from) || !ReferenceEquals(host.Content, editor) ||
            ledger.Count != 1 || editor.CanTransferDocument || !editor.CanOfferDocumentSwitchRecovery)
            throw new Exception("Defer lost input or switched owner.");
        ClickAndAnswer(true);
        Program.PumpUntil(() => host.Content is EstimateView dest && dest.MatchesDocumentIdentity(second) &&
            dest.CanTransferDocument && dest.CacheRowWeight > 0, "explicit resolution navigates to requested KP");
        if (!confirmed || ledger.Count != 0 || !ReferenceEquals(tree.SelectedItem, to) || !PriceRestored(settledRow))
            throw new Exception("Destination, resolution or saved price changed unexpectedly.");
        Console.WriteLine($"RECOVERY_NAV source={first.Id} invalid_price_row={position} deferred_retained=True " +
            $"explicit_discard_confirmed=True target={second.Id} clipboard_untouched=True prior_price_retained=True");
        return 0;
    }

    private delegate bool EnumWindows(nint h, nint state);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint id, EnumWindows callback, nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint h, uint which);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint h, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint h, int id);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint h, uint msg, nint wp, nint lp);

    // Answer the existing discard confirmation rather than exercising Copy on the user's clipboard.
    private static bool ConfirmTestDiscard(nint report)
    {
        uint thread = GetWindowThreadProcessId(report, out uint pid);
        if (thread == 0 || pid != Environment.ProcessId) return false;
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (started.Elapsed < TimeSpan.FromSeconds(10))
        {
            bool sent = false;
            EnumThreadWindows(thread, (h, _) => {
                if (GetWindow(h, 4) != report || !IsWindowVisible(h)) return true;
                var text = new StringBuilder(128);
                GetClassName(h, text, text.Capacity); if (text.ToString() != "#32770") return true;
                GetWindowText(h, text, text.Capacity); if (text.ToString() != "Несохранённые правки") return true;
                var yes = GetDlgItem(h, 6);
                if (yes != 0 && GetDlgItem(h, 7) != 0) sent = PostMessage(yes, 0x00F5, 0, 0);
                return !sent;
            }, 0);
            if (sent) return true;
            Thread.Sleep(20); // Only the isolated fixture polls for its own native MessageBox.
        }
        return false;
    }
}
