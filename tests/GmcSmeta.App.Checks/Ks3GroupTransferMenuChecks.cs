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
