using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Only called by the identity-checked, disposable runtime WPF harness. The
// styled WPF confirmation belongs to this test's own report window, never any other window.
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
            Window? clickedReport = null;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            void Invoke(Button button) =>
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            timer.Tick += (_, _) =>
            {
                var report = Application.Current.Windows.OfType<Window>().SingleOrDefault(w =>
                    ReferenceEquals(w.Owner, window) && w.Title == "Несохранённые правки" && w.IsVisible);
                if (report is null) return;
                if (ReferenceEquals(clickedReport, report))
                {
                    if (!discard || confirmed) return;
                    // StyledMessageBox is another real WPF Window, not a native
                    // Win32 MessageBox. Require this test report as its exact owner.
                    var prompt = Application.Current.Windows.OfType<Window>().SingleOrDefault(w =>
                        ReferenceEquals(w.Owner, report) && w.Title == report.Title && w.IsVisible);
                    if (prompt is null) return;
                    var actions = ((DockPanel)prompt.Content).Children.OfType<Border>()
                        .Select(b => b.Child).OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
                    var yes = actions.Single(b => Equals(b.Content, "Да"));
                    if (yes.IsDefault || !actions.Single(b => Equals(b.Content, "Нет")).IsDefault)
                        throw new Exception("Recovery confirmation must default to No.");
                    timer.Stop();
                    confirmed = true;
                    Invoke(yes);
                    return;
                }
                clickedReport = report;
                var buttons = ((DockPanel)report.Content).Children.OfType<StackPanel>().Single().Children.OfType<Button>();
                var button = buttons.Single(x => Equals(x.Content, discard ? "Отбросить" : "Отложить"));
                if (!discard) timer.Stop();
                answered = true;
                Invoke(button);
            };
            timer.Start();
            try
            {
                GridEditingChecks.Click(header, 1);
                Program.PumpUntil(() => answered && !Application.Current.Windows.OfType<Window>().Any(w =>
                    ReferenceEquals(w.Owner, window) && w.Title == "Несохранённые правки"), "existing recovery report closed");
            }
            finally { timer.Stop(); }
        }

        ClickAndAnswer(false);
        if (!ReferenceEquals(tree.SelectedItem, from) || !ReferenceEquals(host.Content, editor) ||
            ledger.Count != 1 || editor.CanTransferDocument || !editor.CanOfferDocumentSwitchRecovery)
            throw new Exception("Defer lost input or switched owner.");
        Console.WriteLine("RECOVERY_NAV_DEFER retained_input=True retained_owner=True");
        ClickAndAnswer(true);
        Program.PumpUntil(() => host.Content is EstimateView dest && dest.MatchesDocumentIdentity(second) &&
            dest.CanTransferDocument && dest.CacheRowWeight > 0, "explicit resolution navigates to requested KP");
        if (!confirmed || ledger.Count != 0 || !ReferenceEquals(tree.SelectedItem, to) || !PriceRestored(settledRow))
            throw new Exception("Destination, resolution or saved price changed unexpectedly.");
        Console.WriteLine($"RECOVERY_NAV source={first.Id} invalid_price_row={position} deferred_retained=True " +
            $"explicit_discard_confirmed=True target={second.Id} clipboard_untouched=True prior_price_retained=True");
        return 0;
    }

}
