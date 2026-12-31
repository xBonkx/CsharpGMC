using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class Ks3GroupTransferMenuChecks
{
    private static FrameworkElement? _watch;
    private static ContextMenu? _opened;

    static Ks3GroupTransferMenuChecks() => EventManager.RegisterClassHandler(typeof(ContextMenu),
        ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (_watch is not null && sender is ContextMenu menu && ReferenceEquals(menu.PlacementTarget, _watch))
                _opened = menu;
        }));

    private static void CheckMergeNumberDialog(Window owner, SqlServerKsContractScope.Scope scope)
    {
        // Real merge dialog for exactly two existing draft rows in the in-memory
        // legal scope. No merge command, write gate or SQL is invoked here.
        var selected = scope.Acts.Where(a => !a.Signed).Take(2).Select(a => new Ks2RowVm(a)).ToArray();
        if (selected.Length != 2 || owner is null) throw new Exception("KS merge fixture lacks two drafts or owner.");
        static void Check(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("KS merge number: " + detail);
        }
        foreach (var mode in new[] { "later-valid", "later-invalid", "retry", "dotted-cancel", "overlength-cancel" })
        {
            var dialog = new KsSelectedGroupDialog(selected) { Owner = owner, ShowInTaskbar = false };
            var panel = (StackPanel)dialog.Content;
            var input = panel.Children.OfType<TextBox>().Single();
            var actions = panel.Children.OfType<StackPanel>().Single();
            var save = actions.Children.OfType<Button>().Single(b => Equals(b.Content, "Сохранить КС-3"));
            var cancel = actions.Children.OfType<Button>().Single(b => b.IsCancel);
            Exception? failure = null;
            bool interacted = false, closingChanged = false;
            int closeCount = 0;
            var valid = mode is "later-valid" or "later-invalid" or "retry";
            string? expected = mode == "retry" ? "88" : valid ? "77" : null;
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                {
                    try
                    {
                        Check(!save.IsDefault && cancel.IsCancel, "confirmation must be explicit.");
                        input.Text = mode == "dotted-cancel" ? "1.2" :
                            mode == "overlength-cancel" ? new string('X', 41) : " 77 ";
                        Check(dialog.GroupNumber == input.Text.Trim() && save.IsEnabled == valid,
                            "Current input and validation state differ: " + mode);
                        interacted = true;
                        if (!valid)
                        {
                            // Even the routed event of a disabled button cannot bypass the guard.
                            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(dialog.IsVisible && dialog.DialogResult != true,
                                "Invalid explicit Save closed the merge dialog: " + mode);
                            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(cancel);
                            var invoke = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                as System.Windows.Automation.Provider.IInvokeProvider;
                            Check(invoke is not null, "actual Cancel lacks invoke provider.");
                            invoke!.Invoke();
                            return;
                        }
                        dialog.Closing += (_, e) =>
                        {
                            ++closeCount;
                            if (mode == "retry" && closeCount == 1)
                            {
                                e.Cancel = true;
                                input.Text = " 88 ";
                                return;
                            }
                            var later = mode == "later-invalid" ? "1.2" : "99";
                            input.Text = later;
                            closingChanged = input.Text == later;
                        };
                        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (mode == "retry")
                        {
                            Check(dialog.IsVisible && save.IsEnabled && input.Text.Trim() == "88",
                                "Interrupted close did not leave fresh valid input.");
                            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    }
                    catch (Exception ex) { failure = ex; if (dialog.IsVisible) dialog.DialogResult = false; }
                }));
            using var watchdog = new System.Threading.Timer(_ =>
            {
                Console.Error.WriteLine("Detached KS merge number modal timed out: " + mode);
                Environment.Exit(1);
            }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
            var result = dialog.ShowDialog();
            if (failure is not null) throw new InvalidOperationException("Actual KS merge number dialog failed: " + mode, failure);
            Check(interacted && (valid ? result == true && closingChanged &&
                closeCount == (mode == "retry" ? 2 : 1) && dialog.GroupNumber == expected :
                result != true && !closingChanged && closeCount == 0),
                "Exact confirmed number lost or invalid Cancel accepted: " + mode);
        }
        Console.WriteLine("KS-3 merge number: exact trimmed 77 despite valid/invalid Closing changes, retry 88, dotted and overlength refused/Cancel (actual WPF, no SQL).");
    }

    // Exercise the same routed ContextMenuOpening as a right click on a realized
    // group node, not a direct call to the submenu factory. Uses only synthetic
    // in-memory rows (no SQL), within the existing isolated WPF tree fixture.
    internal static void Run(AllContractActsWindow view, TreeView tree, SqlServerKsContractScope.Scope scope)
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var scopeField = typeof(AllContractActsWindow).GetField("_scope", hidden)!;
        var shown = scope with { ExplicitGroups = new KsExplicitGroups(1, [
            new KsExplicitGroup("2", [new KsExplicitGroupMember(2, 1)]) { Deductions = new(1m, 0m) }
        ]) };
        scopeField.SetValue(view, shown);
        static void Check(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("KS group menu: " + detail);
        }
        static bool Placeholder(MenuItem parent) => parent.Items.Count == 1 &&
            parent.Items[0] is MenuItem { IsEnabled: false };
        static void OpenSubmenu(MenuItem item)
        {
            item.IsSubmenuOpen = true;
            item.UpdateLayout();
        }
        TreeViewItem GroupNode(string key)
        {
            var model = tree.Items.OfType<Ks3GroupVm>().Single(g => g.Info.Key == key);
            return (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(model) ??
                throw new Exception("KS tree node not realized: " + key);
        }
        ContextMenu OpenNode(TreeViewItem node)
        {
            _opened = null;
            _watch = node;
            var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), hidden,
                null, [node, true, 1d, 1d], null)!;
            node.RaiseEvent(args);
            Program.PumpUntil(() => _opened is { IsOpen: true }, "KS tree right click");
            return _opened!;
        }
        ContextMenu OpenGroup(string key) => OpenNode(GroupNode(key));
        ContextMenu OpenAct(string key)
        {
            var group = GroupNode(key);
            group.IsExpanded = true;
            tree.UpdateLayout();
            return OpenNode((TreeViewItem)group.ItemContainerGenerator.ContainerFromIndex(0));
        }
        static MenuItem Item(ContextMenu menu, string title) => menu.Items.OfType<MenuItem>()
            .Single(i => Equals(i.Header, title));
        const string addLabel = "Добавить существующую КС-2", editLabel = "Перенести КС-2 из этой КС-3";
        try
        {
            var menu = OpenGroup("1");
            var add = Item(menu, addLabel);
            var edit = Item(menu, editLabel);
            Check(add.IsEnabled && edit.IsEnabled && Placeholder(add) && Placeholder(edit),
                "top-level opening constructed nested choices or disabled legal transfers");
            OpenSubmenu(add);
            Check(add.Items.Count == scope.Acts.Count - 3, "incoming menu includes a signed, withheld or same-group act");
            add.IsSubmenuOpen = false;
            OpenSubmenu(edit);
            var one = edit.Items.OfType<MenuItem>().Single();
            Check(one.IsEnabled && Placeholder(one), "first submenu already expanded every destination");
            OpenSubmenu(one);
            var labels = one.Items.OfType<MenuItem>().Select(i => (string)i.Header).ToArray();
            Check(labels.Length == scope.Acts.Count - 2 && labels.Contains("В новую КС-3…") &&
                !labels.Contains("КС-3 № 25") && !labels.Contains("КС-3 № 2") && !labels.Contains("КС-3 № 1"),
                "existing destinations / new-group option changed");
            one.IsSubmenuOpen = false;
            scopeField.SetValue(view, shown with { Revision = "stale" });
            OpenSubmenu(one);
            Check(!one.IsEnabled && one.Items.Count == 0, "stale menu kept executable choices");
            menu.IsOpen = false;
            scopeField.SetValue(view, shown);
            foreach (var key in new[] { "2", "25" })
            {
                menu = OpenGroup(key);
                Check(!Item(menu, addLabel).IsEnabled && !Item(menu, editLabel).IsEnabled,
                    "withheld/signed group offered an operation");
                menu.IsOpen = false;
            }
            Console.WriteLine("KS-3 tree right click: deferred 2 levels, signed/withheld/stale exclusions, new group PASS (no SQL).");
            CheckMergeNumberDialog(Window.GetWindow(view)!, scope);
            // Exercise the real rename menu and its modal. Even an unintended
            // attempt cannot reach SQL because the parent mutation gate always refuses.
            scopeField.SetValue(view, scope);
            var priorCanMutate = view.CanMutate;
            try
            {
                const string renameLabel = "Изменить номер и дату КС-3…";
                const string dialogTitle = "Изменить номер и дату КС-3";
                const string alternative = "99";
                var group = ((Ks3GroupVm)GroupNode("1").DataContext).Info;
                _ = scope.ExplicitGroups.Reassign(scope, group.Key, alternative,
                    group.Acts.Select(a => a.Id).ToArray(), true, group.Date.Date);
                var owner = Window.GetWindow(view);
                Check(owner is not null, "detached actual group owner missing");
                foreach (var (accepted, afterClosing, cancel, expectedAttempts) in
                    new[] { (group.Key, alternative, false, 0), (alternative, group.Key, false, 1),
                        (alternative, group.Key, true, 0) })
                {
                    int attempts = 0;
                    view.CanMutate = () => { attempts++; return false; };
                    menu = OpenGroup(group.Key);
                    var rename = Item(menu, renameLabel);
                    Check(rename.IsEnabled, "actual rename menu not offered");
                    menu.IsOpen = false;
                    bool observed = false, closingChanged = false;
                    Exception? failure = null;
                    var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle)
                    { Interval = TimeSpan.FromMilliseconds(20) };
                    timer.Tick += (_, _) =>
                    {
                        var dialog = Application.Current.Windows.OfType<Window>().SingleOrDefault(w =>
                            w.IsVisible && ReferenceEquals(w.Owner, owner) && w.Title == dialogTitle);
                        if (dialog is null) return;
                        timer.Stop();
                        observed = true;
                        try
                        {
                            var panel = (StackPanel)dialog.Content;
                            var number = panel.Children.OfType<TextBox>().Single();
                            var date = panel.Children.OfType<DatePicker>().Single();
                            var buttons = panel.Children.OfType<WrapPanel>().Single();
                            Check(number.Text == group.Key && date.SelectedDate == group.Date.Date,
                                "rename dialog initial number/date differ from exact group");
                            number.Text = accepted;
                            date.Text = group.Date.ToString("d", date.Language.GetSpecificCulture());
                            Check(KsCreateActDialog.TryParseVisibleDate(date, out var savedDate) && savedDate.Date == group.Date.Date,
                                "rename test date must validate exactly before actual Save");
                            dialog.Closing += (_, _) => { number.Text = afterClosing; closingChanged = true; };
                            if (cancel)
                            {
                                var cancelButton = buttons.Children.OfType<Button>().Single(b => b.IsCancel);
                                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(cancelButton);
                                var invoke = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                    as System.Windows.Automation.Provider.IInvokeProvider;
                                Check(invoke is not null, "actual modal Cancel lacks invoke provider");
                                invoke!.Invoke();
                            }
                            else
                            {
                                var save = buttons.Children.OfType<Button>().Single(b => Equals(b.Content, "Сохранить"));
                                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                        }
                        catch (Exception ex) { failure = ex; if (dialog.IsVisible) dialog.DialogResult = false; }
                    };
                    timer.Start();
                    try { rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
                    finally { timer.Stop(); }
                    if (failure is not null) throw failure;
                    Check(observed && closingChanged && attempts == expectedAttempts && !view.IsMutating,
                        $"rename accepted={accepted}, closing={afterClosing}, cancel={cancel}: expected {expectedAttempts} blocked mutation attempts, got {attempts}");
                }
                Console.WriteLine("KS-3 group rename modal: 3/3 accepted exact number/date, Closing edits cannot create/suppress rename, Cancel no attempt, mutation gate denied (no SQL).");
            }
            finally
            {
                view.CanMutate = priorCanMutate;
                scopeField.SetValue(view, shown);
            }
            // Same actual tree with the owned scope/cursor that the scoped
            // route demands. No external SQL: every operation stays disabled
            // while tests only inspect composition and stale read admission.
            var type=typeof(AllContractActsWindow);
            void Set(string name, object? value) => type.GetField(name,hidden)!.SetValue(view,value);
            var cursor = new SqlWriteFeedCursor(Guid.NewGuid(),19,1,7);
            try
            {
                Set("_scopedNonce",Guid.NewGuid().ToString("N"));
                Set("_scopedCursor",cursor);
                Set("_scopedOverviewFeedCursor",cursor);
                Set("_scopedBasis",new SqlKsGroupCommand.Original(cursor.ProtocolEpoch,7,"synthetic",shown,null,null,null,"test"));
                Set("_scopedGroupEnabled",true);
                view.OwnedLaunchCursor=()=>cursor;
                const string transferLabel="Перенести КС-2…";
                menu=OpenAct("1");
                var transfer=Item(menu,transferLabel);
                Check(transfer.IsEnabled && Placeholder(transfer), "owned act popup eagerly created destinations");
                OpenSubmenu(transfer);
                var destinations=transfer.Items.OfType<MenuItem>().Select(i=>(string)i.Header).ToArray();
                Check(destinations.Length==scope.Acts.Count-2 && destinations.Contains("В новую КС-3…") &&
                    !destinations.Contains("КС-3 № 2") && !destinations.Contains("КС-3 № 25") && !destinations.Contains("КС-3 № 1"),
                    "owned act destinations changed");
                menu.IsOpen=false;
                foreach(var key in new[]{"2","25"})
                {
                    menu=OpenAct(key);
                    Check(!Item(menu,transferLabel).IsEnabled, "owned withheld/signed act offered transfer");
                    menu.IsOpen=false;
                }
                menu=OpenAct("1");
                transfer=Item(menu,transferLabel);
                Set("_scopedCursor",new SqlWriteFeedCursor(cursor.ProtocolEpoch,19,1,8));
                OpenSubmenu(transfer);
                Check(!transfer.IsEnabled && transfer.Items.Count==0,"obsolete owned cursor exposed destinations");
                menu.IsOpen=false;
                Console.WriteLine("Owned KS-2 act right click: 23 choices deferred, signed/withheld/stale exclusions PASS (no SQL).");
            }
            finally
            {
                if(_opened is not null)_opened.IsOpen=false;
                Set("_scopedNonce",null);
                Set("_scopedCursor",null);
                Set("_scopedOverviewFeedCursor",null);
                Set("_scopedBasis",null);
                Set("_scopedGroupEnabled",false);
                view.OwnedLaunchCursor=null;
            }
        }
        finally
        {
            if (_opened is not null) _opened.IsOpen = false;
            _watch = null;
            _opened = null;
            scopeField.SetValue(view, scope);
        }
    }
}
