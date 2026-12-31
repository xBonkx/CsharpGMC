using System.Collections.Immutable;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls.Primitives;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Windows.Controls;
using GmcSmeta.App;

internal static class RateTransferDialogChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(bool showOnIsolatedDesktop = false)
    {
        if (showOnIsolatedDesktop && Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1")
            throw new Exception("Visible dialog check requires an isolated desktop");
        // An invalid connection-string keyword fails parsing before any connection
        // attempt. Default mode never shows the real compiled dialog; the loaded
        // mode is allowed only on the separate desktop used by the local harness.
        var dialog = new RateTransferDialog("InvalidTestKeyword=NoNetwork", 99, "Synthetic target", "test",
            () => throw new Exception("Unexpected write gate"),
            _ => throw new Exception("Unexpected write"));
        try
        {
            if (showOnIsolatedDesktop)
            {
                dialog.ShowActivated = false;
                dialog.ShowInTaskbar = false;
                dialog.Show();
                Program.PumpUntil(() => dialog.IsLoaded, "rate transfer dialog loaded");
            }
            var combo = (ComboBox)dialog.FindName("SourceCombo");
            var search = (TextBox)dialog.FindName("SourceSearch");
            var all = (CheckBox)dialog.FindName("AllObjects");
            var check = (Button)dialog.FindName("CheckButton");
            var apply = (Button)dialog.FindName("ApplyButton");
            var docs = (List<(int Id, int ObjectId, string Title)>)Field("_docs").GetValue(dialog)!;
            docs.AddRange(new[] { (1, 10, "Alpha first"), (2, 10, "Alpha second"), (3, 20, "Beta other") });
            Field("_targetObject").SetValue(dialog, 10);
            typeof(RateTransferDialog).GetMethod("FillSources", Private)!.Invoke(dialog, null);
            Require(combo.Items.Count == 3 && !check.IsEnabled, "Default filter must show target object only");
            var first = combo.Items[1];
            var second = combo.Items[2];
            var selectionEvents = 0;
            combo.SelectionChanged += (_, _) =>
            {
                if (++selectionEvents > 250) throw new Exception("Recursive selection change");
            };
            for (var i = 0; i < 100; i++)
            {
                Field("_revision").SetValue(dialog, "stale preview");
                var manual = (Dictionary<int, int>)Field("_manual").GetValue(dialog)!;
                manual[1] = 2;
                apply.IsEnabled = true;
                combo.SelectedItem = i % 2 == 0 ? first : second;
                Require(check.IsEnabled && !apply.IsEnabled && manual.Count == 0 &&
                    (string)Field("_revision").GetValue(dialog)! == "", "Selection must invalidate preview and enable check");
                Require(ReferenceEquals(combo.Items[1], first) && ReferenceEquals(combo.Items[2], second),
                    "Selection must not rebuild its own source list");
            }
            Require(selectionEvents == 100, "One routed selection change per selection");
            all.IsChecked = true;
            Require(combo.Items.Count == 4 && SelectedId(combo) == 2, "All objects expands list and preserves source");
            combo.SelectedIndex = 3;
            all.IsChecked = false;
            Require(combo.Items.Count == 3 && SelectedId(combo) is null && !check.IsEnabled,
                "Restricting object filter clears incompatible source");
            search.Text = "second Alpha";
            Require(combo.Items.Count == 2, "Search matches all words regardless of order");
            combo.SelectedIndex = 1;
            Require(SelectedId(combo) == 2 && check.IsEnabled, "Select filtered source");
            search.Clear();
            Require(combo.Items.Count == 3 && SelectedId(combo) == 2, "Clearing search preserves matching source");
            search.Text = "missing";
            Require(combo.Items.Count == 1 && !check.IsEnabled && !apply.IsEnabled, "No matches clears selection and preview");
            search.Clear();
            Require(combo.Items.Count == 3 && !check.IsEnabled, "Clearing empty search restores list without phantom selection");
            CheckSelectedReviewActions(dialog);
            Console.WriteLine($"RATE-CRASH-01: real WPF dialog selection x100, preview invalidation, object filters, search/clear/no-match PASS (no SQL; loaded={dialog.IsLoaded}).");
        }
        finally { dialog.Close(); }
        if (showOnIsolatedDesktop) CheckManualRecipientModalSnapshot();
        CheckOwnedPreviewAndHandoff(showOnIsolatedDesktop);
        CheckOtherSupplierPriceOnly(showOnIsolatedDesktop,false);
        CheckOtherSupplierPriceOnly(showOnIsolatedDesktop,true);
    }

    private static void CheckManualRecipientModalSnapshot()
    {
        // Real owner and real manual recipient child window, with a controlled
        // ordinary customer-price snapshot. No Apply or SQL in this scenario.
        static RateRow Row(int id, string name, decimal? price) => new(id, id, name, "", "шт",
            ["Вентиляция"], "", null, "", null, 1, [null, null, null, price], "");
        var from = new RateDocument(1, "Источник", 1, (false, 0), 0, [Row(11, "Клапан", 150)]);
        var to = new RateDocument(99, "Приёмник", 99, (false, 0), 0,
            [Row(21, "Совместимый A", null), Row(22, "Клапан", null)]);
        var original = new SqlServerRateTransfer.OwnedOriginal("11111111111111111111111111111111",
            Guid.NewGuid(), new(from, to, ImmutableHashSet<int>.Empty), true,
            [new(1, 11, null, null, null, 150, null, null, null, null, null),
             new(99, 21, null, null, null, null, null, null, null, null, null),
             new(99, 22, null, null, null, null, null, null, null, null, null)], 10, 10);
        var captures = 0;
        var dialog = new RateTransferDialog(99, 10, "Приёмник", [(1, 10, "Источник")],
            new(Guid.NewGuid(), () => true, id => id == 1, (id, material, purchase) =>
            {
                Require(id == 1 && material && !purchase, "Expected ordinary customer price snapshot.");
                ++captures;
                return Task.FromResult(original);
            }, _ => throw new Exception("Manual recipient selection must not submit a write.")));
        try
        {
            dialog.ShowActivated = false;
            dialog.ShowInTaskbar = false;
            dialog.Show();
            Program.PumpUntil(() => dialog.IsLoaded, "manual recipient owner loaded");
            dialog.SourceCombo.SelectedIndex = 1;
            dialog.CheckButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            dialog.PreviewGrid.SelectedIndex = 0;
            var choose = (Button)dialog.FindName("ChooseButton");
            var manual = (Dictionary<int, int>)Field("_manual").GetValue(dialog)!;
            int Generation() => (int)Field("_previewGeneration").GetValue(dialog)!;
            int? Target() => (dialog.PreviewGrid.SelectedItem as RatePreviewRow)?.Row.Target?.Id;
            Require(captures == 1 && choose.IsEnabled && Target() == 22 && manual.Count == 0,
                "Manual picker fixture needs an automatic B match and a second compatible A target.");

            foreach (var mode in new[] { "confirm", "cancel", "stale" })
            {
                Exception? failure = null;
                bool interacted = false, closingChanged = false;
                var generation = Generation();
                var drive = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
                    { Interval = TimeSpan.FromMilliseconds(20) };
                drive.Tick += (_, _) =>
                {
                    var child = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.IsVisible &&
                        ReferenceEquals(w.Owner, dialog) && w.Title == "Выбрать позицию в смете");
                    if (child is null) return;
                    drive.Stop();
                    try
                    {
                        child.UpdateLayout();
                        var panel = (StackPanel)child.Content;
                        var choice = panel.Children.OfType<ComboBox>().Single();
                        var actions = panel.Children.OfType<StackPanel>().Single();
                        void Select(int id)
                        {
                            choice.SelectedItem = choice.Items.Cast<object>().Single(item =>
                                item.GetType().GetProperty("Id")?.GetValue(item) as int? == id);
                            Require(SelectedId(choice) == id, "Expected eligible manual recipient.");
                        }
                        var clicked = mode == "confirm" ? 21 : 22;
                        var later = mode == "confirm" ? 22 : 21;
                        Select(clicked);
                        child.Closing += (_, _) =>
                        {
                            Select(later);
                            closingChanged = SelectedId(choice) == later;
                            if (mode == "stale") Field("_previewGeneration").SetValue(dialog, generation + 1);
                        };
                        interacted = true;
                        if (mode == "cancel")
                        {
                            var cancel = actions.Children.OfType<Button>().Single(button => button.IsCancel);
                            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(cancel);
                            var invoke = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                as System.Windows.Automation.Provider.IInvokeProvider;
                            (invoke ?? throw new Exception("Actual manual picker Cancel cannot be invoked.")).Invoke();
                        }
                        else
                        {
                            var accept = actions.Children.OfType<Button>().Single(button => Equals(button.Content, "Выбрать"));
                            Require(accept.IsEnabled, "Compatible recipient did not enable the actual Choose action.");
                            accept.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        }
                    }
                    catch (Exception ex) { failure = ex; if (child.IsVisible) child.DialogResult = false; }
                };
                using var watchdog = new System.Threading.Timer(_ =>
                {
                    Console.Error.WriteLine("Detached manual recipient modal timed out: " + mode);
                    Environment.Exit(1);
                }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
                drive.Start();
                try { choose.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
                finally { drive.Stop(); }
                if (failure is not null) throw new InvalidOperationException("Actual manual recipient modal failed.", failure);
                Require(interacted && closingChanged && manual.Count == 1 && manual.GetValueOrDefault(11) == 21 &&
                    Target() == 21 && Generation() == generation + (mode == "cancel" ? 0 : 1) &&
                    captures == 1 && !dialog.WriteAttempted,
                    "Exact manual pair must survive Closing, Cancel and stale generation: " + mode);
            }
            Console.WriteLine("PASS actual manual recipient picker: confirmed 21 despite Closing -> 22; Cancel and stale generation preserve exact preview; no Apply/SQL.");
        }
        finally { dialog.Close(); }
    }

    private static void CheckOwnedPreviewAndHandoff(bool show)
    {
        static RateRow Row(int id, decimal? price) => new(id, id, "Клапан", "", "шт", ["Вентиляция"],
            "", null, "", null, 1, [null, null, null, price], "");
        var sourceDoc = new RateDocument(1, "Источник", 1, (false, 0), 0, [Row(11, 150),
            Row(12, 80) with { Name = "Б" }, Row(13, 90) with { Name = "В" }]);
        var to = new RateDocument(99, "Приёмник", 99, (false, 0), 0, [Row(21, null),
            Row(22, 0) with { Name = "Б" }, Row(23, 0) with { Name = "В" }]);
        var reviewed = new SqlServerRateTransfer.OwnedOriginal("11111111111111111111111111111111",
            Guid.NewGuid(), new(sourceDoc, to, ImmutableHashSet<int>.Empty), true,
            [new(1, 11, null, null, null, 150, null, null, null, null, null),
             new(99, 21, null, null, null, null, null, null, null, null, null),
             new(1, 12, null, null, null, 80, null, null, null, null, null),
             new(1, 13, null, null, null, 90, null, null, null, null, null),
             new(99, 22, null, null, null, 0, null, null, null, null, null),
             new(99, 23, null, null, null, 0, null, null, null, null, null)], 10, 10);
        var foreign = new SqlServerRateTransfer.OwnedOriginal(reviewed.Nonce, reviewed.Epoch,
            new(sourceDoc with { Id = 2, Root = 2, Title = "КП другого объекта" }, to, ImmutableHashSet<int>.Empty), true,
            reviewed.Rows.Values.Select(r => r.Owner == 1 ? r with { Owner = 2 } : r), 20, 10,
            reviewedObjects: new(20,10));
        var ready = true;
        var foreignCurrent = false;
        var captures = 0;
        var submits = 0;
        var session = Guid.NewGuid();
        var dialog = new RateTransferDialog(99, 10, "Приёмник", [(1, 10, "Источник"),(2, 20, "КП другого объекта")],
            new(session, () => ready, id => ready && (id == 1 || id == 2 && foreignCurrent), (id, material, purchase) =>
            {
                Require(id is (1 or 2) && material && !purchase, "Review must capture the selected source and material customer price");
                captures++;
                return Task.FromResult(id == 1 ? reviewed : foreign);
            },
            command =>
            {
                Require(command.Intent.ClientSessionId == session && command.Intent.Changes is
                    [{ Target: { Id: 21, Field: "price" } }], "One scoped intent includes only the approved customer price");
                submits++;
                return Task.CompletedTask;
            }));
        var combo = (ComboBox)dialog.FindName("SourceCombo");
        var check = (Button)dialog.FindName("CheckButton");
        var apply = (Button)dialog.FindName("ApplyButton");
        try
        {
            combo.SelectedIndex = 1;
            ready = false;
            check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(captures == 0 && !apply.IsEnabled, "Stale owner must not load a scoped preview");
            ready = true;
            check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var grid = (DataGrid)dialog.FindName("PreviewGrid");
            Require(captures == 1 && !apply.IsEnabled, "Preview must wait for one explicit recipient row selection");
            grid.SelectedIndex = 0;
            Require(apply.IsEnabled, "Selected ordinary material price enables Apply without legacy revision");
            var zero = (Button)dialog.FindName("ZeroButton");
            grid.SelectedItems.Add(grid.Items[1]);
            Require(!zero.IsEnabled, "An unrelated nonzero row cannot be silently included");
            grid.UnselectAll();
            grid.SelectedItems.Add(grid.Items[1]);
            grid.SelectedItems.Add(grid.Items[2]);
            Require(zero.IsEnabled && !apply.IsEnabled, "Two zero prices require explicit review");
            zero.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(apply.IsEnabled && grid.SelectedItems.Count == 2 && submits == 0 &&
                ((HashSet<int>)Field("_allowZero").GetValue(dialog)!).SetEquals([12, 13]),
                "Review approves exactly the displayed zero rows; no SQL before Apply");
            combo.SelectedIndex = 0;
            Require(!apply.IsEnabled && submits == 0, "Changing the source invalidates the owned manifest");
            var all = (CheckBox)dialog.FindName("AllObjects");
            Require(all.Visibility == Visibility.Visible && combo.Items.Count == 2, "Owned picker defaults to the current object");
            all.IsChecked = true;
            combo.SelectedIndex = 2;
            Require(SelectedId(combo) == 2, "All objects can select the reviewed foreign donor");
            check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(captures == 1 && !apply.IsEnabled, "An inaccessible foreign owner cannot even start a capture");
            foreignCurrent = true;
            check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            grid.SelectedIndex = 0;
            Require(captures == 2 && apply.IsEnabled && submits == 0, "One selected row can use a matching owner pair");
            all.IsChecked = false;
            Require(SelectedId(combo) is null && !apply.IsEnabled && submits == 0, "Removing foreign source invalidates its preview");
            if (!show) return;
            combo.SelectedIndex = 1;
            dialog.ShowInTaskbar = false;
            dialog.Dispatcher.BeginInvoke(new Action(() =>
            {
                check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                grid.SelectedIndex = 0;
                apply.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }));
            _ = dialog.ShowDialog();
            Require(submits == 1 && captures == 3, "Owned dialog must hand off exactly once");
        }
        finally { dialog.Close(); }
    }

    private static void CheckOtherSupplierPriceOnly(bool show,bool replace)
    {
        var session = Guid.NewGuid();
        static SqlServerRateTransfer.NativeRateRow Native(int owner,int id,long supplier,string label,double? price) =>
            new(owner,id,null,null,price,null,null,id+100,supplier,new DateTime(2026,1,1),"test",id+1000,null,null,true,
                new("Кран",label), PurchaseQuantityNative:SqlWriteValue.From(1d));
        var s=Native(1,11,17,"Завод",10d);
        var t=Native(2,21,18,"Снаб",replace?5d:null);
        static RateDocument Document(SqlServerRateTransfer.NativeRateRow r) => new(r.Owner,"КП",r.Owner,(false,0),0,
            [new RateRow((int)r.Id,(int)r.Id,"Кран","","шт",["ОВ"],"",null,"",null,1,[null,null,(decimal?)r.PurchasePrice,null],"")
                {SupplierId=r.Supplier}]);
        var data=SqlServerRateTransfer.WithNativeSupplierNames(new(Document(s),Document(t),[]),[s,t]);
        var snapshot=new SqlServerRateTransfer.OwnedOriginal("11111111111111111111111111111111",Guid.NewGuid(),data,true,
            [s,t],100,200,targetCompany:7,reviewedObjects:new(100,200),supplierTouchSlot:true);
        var submitted=0;var captures=0;
        var dialog=new RateTransferDialog(2,200,"КП",[(1,100,"Источник")],
            new(session,()=>true,id=>id==1,(id,material,purchase)=>
            {
                Require(id==1&&material&&purchase,"Expected native purchase preview of selected foreign donor");
                captures++;return Task.FromResult(snapshot);
            },command=>
            {
                Require(command.Intent.Changes is [{ Target: { Id:21,Field:"purchase_price" } } change]&&
                    change.Expected.MatchesNative(replace?5d:null)&&change.Desired.MatchesNative(10d),"Only the reviewed recipient's price may change");
                submitted++; return Task.CompletedTask;
            }));
        void Prepare()
        {
            dialog.AllObjects.IsChecked=true; dialog.SourceCombo.SelectedIndex=1; dialog.MaterialsCheck.IsChecked=true;
            dialog.OverwriteCheck.IsChecked=replace;
            if(replace&&!show)dialog.KeepSuppliersCheck.IsChecked=true;
            dialog.CheckButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            dialog.PreviewGrid.SelectedIndex=0;
            if(replace&&show)
            {
                Require(dialog.KeepSuppliersCheck.IsVisible&&dialog.KeepSuppliersCheck.IsChecked!=true&&
                    dialog.PreviewGrid.SelectedItem is RatePreviewRow{Row.SupplierChange:not null},"Combined purchase mode remains the default");
                dialog.KeepSuppliersCheck.IsChecked=true;
                Require(captures==1&&!dialog.ApplyButton.IsEnabled&&dialog.PreviewGrid.SelectedItems.Count==0,
                    "Explicit mode must replace the preview without a second capture or implicit selection");
                dialog.PreviewGrid.SelectedIndex=0;
            }
            Require(dialog.OverwriteCheck.IsChecked==replace && dialog.ApplyButton.IsEnabled && captures==1&&
                dialog.PreviewGrid.SelectedItem is RatePreviewRow { Row.SupplierChange:null,Row.Changes.Length:1 },
                "Existing foreign supplier must not block the reviewed price-only transfer");
        }
        try
        {
            if (!show) { Prepare(); return; }
            dialog.ShowInTaskbar=false;
            Exception? failure=null;
            dialog.Dispatcher.BeginInvoke(new Action(()=>
            {
                try
                {
                    Prepare();
                    foreach (var answer in new[]{false,true})
                    {
                        CostTabToolbarChecks.OpenModal<Window>(()=>CostTabToolbarChecks.Click(dialog.ApplyButton),confirm=>
                        {
                            try
                            {
                                var text=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(confirm).Select(b=>b.Text));
                                Require(confirm.Owner==dialog && text.Contains("Завод") && text.Contains("Поставщик останется: Снаб"),
                                    "Confirmation must identify both suppliers");
                                CostTabToolbarChecks.Click(CostTabToolbarChecks.Walk<Button>(confirm).Single(b=>Equals(b.Content,answer?"Да":"Нет")));
                            }
                            catch(Exception ex){failure=ex;confirm.Close();}
                        });
                        if(failure is not null) throw failure;
                        if(!answer) Require(!dialog.WriteAttempted&&submitted==0,"Cancel must preserve the reviewed selection without writing");
                    }
                    Program.PumpUntil(()=>!dialog.IsVisible || dialog.IsEnabled && !dialog.WriteAttempted,"single price-only handoff");
                    Require(!dialog.IsVisible&&submitted==1,"Exactly one price-only handoff expected");
                }
                catch(Exception ex){failure=ex;if(dialog.IsVisible)dialog.Close();}
            }));
            _=dialog.ShowDialog();
            if(failure is not null) throw failure;
        }
        finally {dialog.Close();}
    }

    private static void CheckSelectedReviewActions(RateTransferDialog dialog)
    {
        static RateRow Row(int id, string name, decimal? price) => new(id, id, name, "", "шт", ["Вентиляция"],
            "", null, "", null, 1, [null, null, null, price], "");
        var from = new RateDocument(1, "Источник", 1, (false, 0), 0, [Row(11, "Б", 150), Row(12, "А", 100)]);
        var to = new RateDocument(2, "Получатель", 2, (false, 0), 0, [Row(21, "Б", null), Row(22, "А", 0)]);
        Field("_data").SetValue(dialog, new TransferData(from, to, ImmutableHashSet<int>.Empty));
        Field("_fields").SetValue(dialog, new[] { RateFields.Price });
        typeof(RateTransferDialog).GetMethod("RefreshRows", Private)!.Invoke(dialog, new object?[] { null });
        var grid = (DataGrid)dialog.FindName("PreviewGrid");
        var choose = (Button)dialog.FindName("ChooseButton");
        var zero = (Button)dialog.FindName("ZeroButton");
        Require(!choose.IsEnabled && !zero.IsEnabled, "No actions without selection");
        grid.Items.SortDescriptions.Add(new SortDescription(nameof(RatePreviewRow.SourceLabel),
            ListSortDirection.Ascending));
        grid.SelectedIndex = 0;
        Require(((RatePreviewRow)grid.SelectedItem).SourceLabel.EndsWith("А", StringComparison.Ordinal)
            && choose.IsEnabled && zero.IsEnabled, "Sorted selection allows the reviewed zero row");
        zero.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(((HashSet<int>)Field("_allowZero").GetValue(dialog)!).SetEquals([12]),
            "Confirm only the selected source row, not the pre-sort index");
        ((CheckBox)dialog.FindName("OnlyReviewCheck")).IsChecked = true;
        Require(grid.Items.Count == 0 && !choose.IsEnabled && !zero.IsEnabled,
            "Filtering the confirmed row clears both actions");
    }

    private static FieldInfo Field(string name) => typeof(RateTransferDialog).GetField(name, Private)
        ?? throw new MissingFieldException(name);
    private static int? SelectedId(ComboBox combo) => combo.SelectedItem?.GetType().GetProperty("Id")?.GetValue(combo.SelectedItem) as int?;
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
