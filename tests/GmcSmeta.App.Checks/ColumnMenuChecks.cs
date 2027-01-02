using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;

/// <summary>Exercises the production layout/menu callbacks without SQL or
/// existing user settings. Does not simulate physical mouse routing.</summary>
internal static class ColumnMenuChecks
{
    internal static void Run()
    {
        // В изолированном профиле сохранения TableColumnMenu уводятся в профиль: каталог фикстуры
        // тоже должен быть внутри профиля, иначе запись молча не выполняется.
        var directory = Path.Combine(GmcSmeta.Core.Isolation.IsolatedProfile.Active
                ? GmcSmeta.Core.Isolation.IsolatedProfile.ProfileRoot : Path.GetTempPath(),
            "temp", "GmcSmeta-column-check-" + Guid.NewGuid().ToString("N"));
        TableColumnMenu.TestProfileDirectory = directory;
        try
        {
            var grid = CreateGrid("first");
            var menu = Menu(grid);
            var name = Item(menu, "Наименование");
            var cost = Item(menu, "Закупка");
            Require(!name.IsEnabled, "Required name must be protected.");
            Require(cost.IsChecked && cost.IsEnabled && cost.StaysOpenOnClick, "Optional column must be checkable.");
            Require(!menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "Режим")), "Mode-only column must be excluded.");
            Click(cost, false);
            Require(grid.Columns[1].Visibility == Visibility.Collapsed, "Hiding did not change visibility.");
            Require(File.Exists(Path.Combine(directory, "first.json")), "Layout was not saved.");

            var reopened = CreateGrid("first");
            Require(reopened.Columns[1].Visibility == Visibility.Collapsed, "Hidden column did not survive reopening.");
            var other = CreateGrid("second");
            Require(other.Columns[1].Visibility == Visibility.Visible, "Different table inherited hidden column.");
            // Reuse the same grid under a different key and restore original defaults.
            TableColumnMenu.RefreshDynamic(reopened, "second", ownHeaderMenu: true);
            Require(reopened.Columns[1].Visibility == Visibility.Visible, "Changing profile retained old hidden columns.");
            TableColumnMenu.RefreshDynamic(reopened, "first", ownHeaderMenu: true);
            Require(reopened.Columns[1].Visibility == Visibility.Collapsed, "Returning to profile lost hidden columns.");
            var restoredMenu = Menu(reopened);
            var restored = Item(restoredMenu, "Закупка");
            Require(!restored.IsChecked, "Hidden column must still appear in menu.");
            Click(restored, true);
            Require(reopened.Columns[1].Visibility == Visibility.Visible, "Showing column did not work.");
            Require(CreateGrid("first").Columns[1].Visibility == Visibility.Visible, "Show state did not persist.");
            // An already opened menu cannot change a disabled table, including
            // when a stale click is raised programmatically.
            var disabledMenu = Menu(reopened);
            var disabledCost = Item(disabledMenu, "Закупка");
            reopened.IsEnabled = false;
            Click(disabledCost, false);
            Require(reopened.Columns[1].Visibility == Visibility.Visible && disabledCost.IsChecked,
                "Disabled grid accepted a stale visibility command.");
            reopened.IsEnabled = true;
            Require(CreateGrid("first").Columns[1].Visibility == Visibility.Visible,
                "Disabled grid changed persisted visibility.");
            // Show-all must not expose the mode-controlled column.
            Click(Item(restoredMenu, "Закупка"), false);
            Item(restoredMenu, "Показать все столбцы").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(reopened.Columns[1].Visibility == Visibility.Visible &&
                reopened.Columns[2].Visibility == Visibility.Collapsed, "Show-all changed a mode-controlled column.");
            var optional = CreateGrid("optional");
            var optionalMenu = Menu(optional);
            var legacy = Item(optionalMenu, "Доп. маржа");
            Require(!legacy.IsChecked && legacy.IsEnabled, "Default-hidden column must be available in menu.");
            Click(legacy, true);
            Require(CreateGrid("optional").Columns[3].Visibility == Visibility.Visible, "Explicit show did not persist.");
            Require(CreateGrid("another").Columns[3].Visibility == Visibility.Collapsed, "Default hidden leaked to another profile.");
            var again = CreateGrid("optional");
            TableColumnMenu.RefreshDynamic(again, "another", ownHeaderMenu: true);
            Require(again.Columns[3].Visibility == Visibility.Collapsed, "Profile switch did not restore hidden default.");
            TableColumnMenu.RefreshDynamic(again, "optional", ownHeaderMenu: true);
            Require(again.Columns[3].Visibility == Visibility.Visible, "Explicit show lost on profile switch.");
            Click(Item(Menu(again), "Доп. маржа"), false);
            Require(CreateGrid("optional").Columns[3].Visibility == Visibility.Collapsed, "Explicit hide did not persist.");
            // Exercise the production reader against an isolated persisted profile,
            // including width and order, not just visibility. Excluded mode slot stays fixed.
            File.WriteAllText(Path.Combine(directory, "width-order.json"),
                """{"Widths":{"cost#0":147,"legacy#0":182},"Order":["name#0","legacy#0","mode#0","cost#0"],"Shown":["legacy#0"]}""");
            var sized = CreateGrid("width-order");
            Require(sized.Columns[1].Width.IsAbsolute && sized.Columns[1].Width.Value == 147, "Saved cost width not restored.");
            Require(sized.Columns[3].Width.IsAbsolute && sized.Columns[3].Width.Value == 182, "Saved legacy width not restored.");
            Require(sized.Columns[3].DisplayIndex == 1 && sized.Columns[2].DisplayIndex == 2 &&
                sized.Columns[1].DisplayIndex == 3, "Saved order or fixed mode slot not restored.");
            TableColumnMenu.RefreshDynamic(sized, "another", ownHeaderMenu: true);
            Require(sized.Columns[3].Visibility == Visibility.Collapsed && sized.Columns[1].DisplayIndex == 1,
                "Width/order profile leaked into another table.");
            TableColumnMenu.RefreshDynamic(sized, "width-order", ownHeaderMenu: true);
            Require(sized.Columns[1].Width.Value == 147 && sized.Columns[1].DisplayIndex == 3,
                "Width/order profile not restored after reuse.");
            var reset = Menu(sized);
            Item(reset, "Вернуть видимость столбцов по умолчанию").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(sized.Columns[3].Visibility == Visibility.Collapsed && sized.Columns[1].Visibility == Visibility.Visible &&
                sized.Columns[2].Visibility == Visibility.Collapsed, "Visibility reset changed mode-controlled or default-hidden columns.");
            Require(sized.Columns[1].Width.Value == 147 && sized.Columns[1].DisplayIndex == 3,
                "Visibility reset unexpectedly changed width/order.");
            var resetReopened = CreateGrid("width-order");
            Require(resetReopened.Columns[3].Visibility == Visibility.Collapsed &&
                resetReopened.Columns[1].Width.Value == 147 && resetReopened.Columns[1].DisplayIndex == 3,
                "Visibility-only reset was not persisted.");
            // A synchronous Width property callback can recreate the layout with
            // the same column instances. Do not reset the rest or save into it.
            File.WriteAllText(Path.Combine(directory, "width-from.json"),
                """{"Widths":{"name#0":180,"cost#0":140}}""");
            File.WriteAllText(Path.Combine(directory, "width-to.json"),
                """{"Widths":{"cost#0":155,"legacy#0":166}}""");
            var reentrant = CreateGrid("width-from");
            var oldReset = Item(Menu(reentrant), "Вернуть ширину столбцов по умолчанию");
            var firstColumn = reentrant.Columns[0];
            var widthObserver = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                DataGridColumn.WidthProperty, firstColumn.GetType());
            Require(widthObserver is not null, "Width observer missing.");
            var rebound = false;
            EventHandler rebindOnWidth = (_, _) =>
            {
                if (rebound) return;
                rebound = true;
                TableColumnMenu.RefreshDynamic(reentrant, "width-to", ownHeaderMenu: true);
            };
            widthObserver!.AddValueChanged(firstColumn, rebindOnWidth);
            try { oldReset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
            finally { widthObserver.RemoveValueChanged(firstColumn, rebindOnWidth); }
            Require(rebound && reentrant.Columns[1].Width.Value == 155 &&
                reentrant.Columns[3].Width.Value == 166, "Old reset touched the replacement profile's widths.");
            Require(CreateGrid("width-to").Columns[1].Width.Value == 155,
                "Old reset overwrote the replacement profile on disk.");

            // Duplicate binding identities can occur in dynamically generated
            // columns. Removing an earlier sibling must not renumber the retained
            // column or cause its saved visibility to be lost.
            var dynamicGrid = CreateGrid("dynamic-duplicate");
            var earlier = new DataGridTextColumn { Header = "Дубль A", SortMemberPath = "duplicate" };
            var later = new DataGridTextColumn { Header = "Дубль B", SortMemberPath = "duplicate" };
            dynamicGrid.Columns.Add(earlier);
            dynamicGrid.Columns.Add(later);
            TableColumnMenu.RefreshDynamic(dynamicGrid, "dynamic-duplicate", ownHeaderMenu: true);
            Click(Item(Menu(dynamicGrid), "Дубль B"), false);
            Require(later.Visibility == Visibility.Collapsed, "Duplicate column did not hide.");
            dynamicGrid.Columns.Remove(earlier);
            TableColumnMenu.RefreshDynamic(dynamicGrid, "dynamic-duplicate", ownHeaderMenu: true);
            Require(!Item(Menu(dynamicGrid), "Дубль B").IsChecked,
                "Retained duplicate lost its profile identity.");
            Require(later.CanUserReorder,
                "A user-hidden retained column must not become a fixed-order mode column on rebuild.");
            var staleMenu = Menu(dynamicGrid);
            var replacement = new DataGridTextColumn { Header = "Дубль C", SortMemberPath = "duplicate" };
            dynamicGrid.Columns.Add(replacement);
            TableColumnMenu.RefreshDynamic(dynamicGrid, "dynamic-duplicate", ownHeaderMenu: true);
            Require(replacement.Visibility == Visibility.Visible && later.Visibility == Visibility.Collapsed,
                "New duplicate inherited the retained sibling's hidden state.");
            Click(Item(staleMenu, "Дубль B"), true);
            Require(later.Visibility == Visibility.Collapsed,
                "A menu from the previous column generation must not mutate the rebuilt grid.");
            Require(later.CanUserReorder && replacement.CanUserReorder,
                "Rebuilding must preserve independently reorderable user columns.");
            Click(Item(Menu(dynamicGrid), "Дубль C"), false);
            Click(Item(Menu(dynamicGrid), "Дубль B"), true);
            Require(replacement.Visibility == Visibility.Collapsed && later.Visibility == Visibility.Visible,
                "Duplicate column profiles are not independent.");

            // A compact/detailed view may change both its key and its dynamic
            // column set in one publication. Retained static columns must not
            // become excluded, or inherit the old profile's width or order.
            var mixed = CreateGrid("mixed-compact");
            var mixedCost = mixed.Columns[1];
            var mixedDefaultWidth = mixedCost.Width;
            Click(Item(Menu(mixed), "Закупка"), false);
            mixedCost.Width = new DataGridLength(147);
            mixed.Columns.Add(new DataGridTextColumn { Header = "Новый акт", SortMemberPath = "act" });
            TableColumnMenu.RefreshDynamic(mixed, "mixed-detailed", ownHeaderMenu: true);
            var detailed = Menu(mixed);
            Require(Item(detailed, "Закупка").IsEnabled && Item(detailed, "Закупка").IsChecked,
                "Retained user-hidden column became excluded in new dynamic profile.");
            Require(Item(detailed, "Новый акт").IsChecked, "New dynamic column missing from menu.");
            Require(mixedCost.Width.UnitType == mixedDefaultWidth.UnitType &&
                mixedCost.Width.Value == mixedDefaultWidth.Value,
                "New dynamic profile inherited previous manual width.");
            mixed.Columns.RemoveAt(mixed.Columns.Count - 1);
            TableColumnMenu.RefreshDynamic(mixed, "mixed-compact", ownHeaderMenu: true);
            Require(!Item(Menu(mixed), "Закупка").IsChecked, "Original profile lost hidden column after structural change.");

            // The estimate adapter uses exactly the same presentation/click
            // helper, but delegates its own storage and mode rules.
            var adapterMenu = new ContextMenu();
            TableColumnMenu.AddVisibilityHeading(adapterMenu);
            var batchColumn = new DataGridTextColumn { Header = "Batch" };
            var batchItem = new MenuItem { IsCheckable = true, IsChecked = false };
            TableColumnMenu.ApplyVisibilityChanges(new[] { (batchItem, (DataGridColumn)batchColumn) },
                _ => false, _ => throw new InvalidOperationException("Rejected batch was applied."));
            Require(batchItem.IsChecked, "Rejected batch must synchronize actual column state.");
            TableColumnMenu.ApplyVisibilityChanges(new[] { (batchItem, (DataGridColumn)batchColumn) },
                _ => true, column => column.Visibility = Visibility.Collapsed);
            Require(!batchItem.IsChecked, "Accepted batch must reflect actual column state.");
            var secondBatchColumn = new DataGridTextColumn { Visibility = Visibility.Collapsed };
            var secondBatchItem = new MenuItem { IsCheckable = true };
            bool currentBatch = true;
            var completed = TableColumnMenu.ApplyVisibilityChanges(
                new[] { (batchItem, (DataGridColumn)batchColumn), (secondBatchItem, (DataGridColumn)secondBatchColumn) },
                _ => true, column =>
                {
                    column.Visibility = Visibility.Visible;
                    currentBatch = false; // synchronous change of profile during the first setter
                }, () => currentBatch);
            Require(!completed && !batchItem.IsChecked &&
                secondBatchColumn.Visibility == Visibility.Collapsed && !secondBatchItem.IsChecked,
                "Invalidated batch applied a later column or updated the stale menu.");

            var adapterColumn = new DataGridTextColumn { Header = "Поле" };
            var allowed = true;
            var applied = 0;
            var adapterToggle = TableColumnMenu.AddVisibilityToggle(adapterMenu, adapterColumn, "Поле", false,
                _ => allowed, visible =>
                {
                    applied++;
                    adapterColumn.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                });
            Require(adapterToggle.StaysOpenOnClick && adapterToggle.IsChecked, "Common toggle presentation diverged.");
            Click(adapterToggle, false);
            Require(applied == 1 && adapterColumn.Visibility == Visibility.Collapsed, "Adapter did not receive toggle.");
            allowed = false;
            Click(adapterToggle, true);
            Require(applied == 1 && !adapterToggle.IsChecked, "Rejected adapter toggle did not restore actual state.");
            var requiredToggle = TableColumnMenu.AddVisibilityToggle(adapterMenu, adapterColumn, "Обязательное", true,
                _ => true, _ => applied++);
            Click(requiredToggle, true);
            Require(!requiredToggle.IsEnabled && applied == 1, "Protected adapter column accepted a mutation.");
            TableColumnMenu.AddLayoutCommand(adapterMenu, TableColumnMenu.LayoutCommand.ResetWidths, () => allowed, () => applied++);
            Item(adapterMenu, "Вернуть ширину столбцов по умолчанию").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(applied == 1, "Stale reset command was executed.");
            allowed = true;
            Item(adapterMenu, "Вернуть ширину столбцов по умолчанию").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(applied == 2, "Current reset command was not executed.");

            CheckPendingResizeReset(directory);
            CheckOrderResetAndCachedReload(directory);
            CheckProgressPriceProfileMigration(directory);
            Console.WriteLine("Column menu profile/visibility/width/order checks passed (no SQL).");
        }
        finally
        {
            TableColumnMenu.TestProfileDirectory = null;
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static void CheckPendingResizeReset(string directory)
    {
        const string key="pending-width-reset";
        var path=Path.Combine(directory,key+".json");
        string[] order=["name#0","note#0","cost#0"];
        File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(new
            {Widths=new Dictionary<string,double>{["cost#0"]=160},Order=order,Hidden=new[]{"note#0"}}));
        var grid=new DataGrid {AutoGenerateColumns=false,CanUserAddRows=false,CanUserResizeColumns=true,
            ItemsSource=new[]{new { Name="A", Cost="10", Note="B" }}};
        var name=new DataGridTextColumn {Header="Name",SortMemberPath="name",Width=130,Binding=new System.Windows.Data.Binding("Name")};
        var cost=new DataGridTextColumn {Header="Cost",SortMemberPath="cost",Width=100,Binding=new System.Windows.Data.Binding("Cost")};
        var note=new DataGridTextColumn {Header="Note",SortMemberPath="note",Width=100,Binding=new System.Windows.Data.Binding("Note")};
        grid.Columns.Add(name);grid.Columns.Add(cost);grid.Columns.Add(note);
        TableColumnMenu.RefreshDynamic(grid,key,ownHeaderMenu:true);
        var host=new Window {Content=grid,Width=480,Height=240,ShowInTaskbar=false,ShowActivated=false};
        void Drain()
        {
            host.UpdateLayout();
            grid.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
        }
        IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T match)yield return match;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        (Dictionary<string,double> Widths,string[] Order,string[] Hidden) Read()
        {
            using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root=json.RootElement;
            return (root.GetProperty("Widths").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetDouble()),
                root.GetProperty("Order").EnumerateArray().Select(p=>p.GetString()!).ToArray(),
                root.GetProperty("Hidden").EnumerateArray().Select(p=>p.GetString()!).ToArray());
        }
        void AssertIndependentFields()
        {
            var saved=Read();
            Require(saved.Order.SequenceEqual(order)&&saved.Hidden.SequenceEqual(new[]{"note#0"})&&
                note.Visibility==Visibility.Collapsed&&cost.DisplayIndex==2,
                "Width reset or resize unexpectedly changed the independent order/visibility profile.");
        }
        double CompleteDragWithoutDraining(double delta)
        {
            var header=Descendants<DataGridColumnHeader>(grid).Single(h=>ReferenceEquals(h.Column,cost));
            header.ApplyTemplate();
            var thumb=Descendants<Thumb>(header).Single(t=>t.Name=="PART_RightHeaderGripper");
            var before=cost.ActualWidth;
            thumb.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
            thumb.RaiseEvent(new DragDeltaEventArgs(delta,0){RoutedEvent=Thumb.DragDeltaEvent});
            host.UpdateLayout();
            var gripped=cost.ActualWidth;
            Require(gripped>before+2,"Real Cost header drag did not change width before reset.");
            thumb.RaiseEvent(new DragCompletedEventArgs(delta,0,false){RoutedEvent=Thumb.DragCompletedEvent});
            return gripped;
        }
        try
        {
            host.Show();Drain();
            Require(cost.Width.Value==160&&Read().Widths["cost#0"]==160,"Prior manual width was not restored.");
            CompleteDragWithoutDraining(30);
            Require(Read().Widths["cost#0"]==160,"Delayed resize saved before its dispatcher layout callback.");
            var reset=Menu(grid).Items.OfType<MenuItem>().Single(i=>i.Header?.ToString()=="Вернуть ширину столбцов по умолчанию");
            reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(Read().Widths.Count==0,"Reset did not clear the manual profile before queued resize.");
            Drain();
            Require(Read().Widths.Count==0,"Pre-reset queued resize re-pinned a cleared manual width.");
            AssertIndependentFields();
            var current=CompleteDragWithoutDraining(35);
            Drain();
            var widths=Read().Widths;
            Require(widths.Count==1&&widths.TryGetValue("cost#0",out var saved)&&Math.Abs(saved-current)<=1,
                "A fresh resize after reset did not persist its exact gripper width.");
            AssertIndependentFields();
            Console.WriteLine("PASS routed real column resize/reset: old queued save suppressed, fresh resize persists, order/visibility intact (no SQL).");
        }
        finally { host.Close(); }
    }

    private static void CheckOrderResetAndCachedReload(string directory)
    {
        const string key = "cached-order-reset";
        var path = Path.Combine(directory, key + ".json");
        File.WriteAllText(path,
            """{"Widths":{"cost#0":147,"legacy#0":182},"Order":["name#0","legacy#0","mode#0","cost#0"],"Shown":["legacy#0"]}""");
        var cached = CreateGrid(key);
        var peer = CreateGrid(key);
        var loaded = 0;
        var unloaded = 0;
        cached.Loaded += (_, _) => loaded++;
        cached.Unloaded += (_, _) => unloaded++;
        var host = new Window { Content = cached, Width = 480, Height = 240, ShowInTaskbar = false, ShowActivated = false };

        void Drain()
        {
            host.UpdateLayout();
            host.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
        }
        void Independent(DataGrid grid, bool hiddenCost)
        {
            Require(grid.Columns[1].Width.IsAbsolute && grid.Columns[1].Width.Value == 147 &&
                grid.Columns[3].Width.IsAbsolute && grid.Columns[3].Width.Value == 182 &&
                grid.Columns[3].Visibility == Visibility.Visible &&
                grid.Columns[2].Visibility == Visibility.Collapsed &&
                grid.Columns[1].Visibility == (hiddenCost ? Visibility.Collapsed : Visibility.Visible),
                "Order-only reset or cached reload changed independent width/visibility fields.");
        }
        void DefaultOrder(DataGrid grid) =>
            Require(grid.Columns.Select(c => c.DisplayIndex).SequenceEqual(new[] { 0, 1, 2, 3 }),
                "Order-only reset did not reapply the declared default with the fixed mode slot.");

        try
        {
            host.Show();
            Drain();
            Require(cached.IsLoaded && loaded > 0 && cached.Columns[1].DisplayIndex == 3 &&
                cached.Columns[3].DisplayIndex == 1, "The cached grid did not load the saved custom order.");
            Independent(cached, hiddenCost: false);
            var stale = Menu(cached);
            var staleWidth = Item(stale, "Вернуть ширину столбцов по умолчанию");
            var staleCost = Item(stale, "Закупка");

            host.Content = peer;
            Drain();
            Require(!cached.IsLoaded && unloaded > 0 && peer.IsLoaded &&
                peer.Columns[1].DisplayIndex == 3, "The same-key peer did not load after actual cached detach.");
            var peerReset = Item(Menu(peer), "Вернуть порядок столбцов");
            Require(peerReset.IsEnabled, "The ordinary loaded grid could not reset its order.");
            peerReset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drain();
            DefaultOrder(peer);
            Independent(peer, hiddenCost: false);
            Click(Item(Menu(peer), "Закупка"), false);
            Drain();
            DefaultOrder(peer);
            Independent(peer, hiddenCost: true);
            using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
            {
                var root = json.RootElement;
                Require(root.GetProperty("Order").GetArrayLength() == 0 &&
                    root.GetProperty("Widths").GetProperty("cost#0").GetDouble() == 147 &&
                    root.GetProperty("Widths").GetProperty("legacy#0").GetDouble() == 182 &&
                    root.GetProperty("Shown").EnumerateArray().Any(v => v.GetString() == "legacy#0") &&
                    root.GetProperty("Hidden").EnumerateArray().Any(v => v.GetString() == "cost#0"),
                    "Order reset or peer visibility change did not persist independent settings exactly.");
            }
            var saved = File.ReadAllBytes(path);
            host.Content = cached;
            Drain();
            Require(ReferenceEquals(host.Content, cached) && cached.IsLoaded && loaded >= 2 && !peer.IsLoaded,
                "The old cached instance did not actually reload.");
            DefaultOrder(cached);
            Independent(cached, hiddenCost: true);
            Require(File.ReadAllBytes(path).SequenceEqual(saved), "Cached reload overwrote the newer profile.");
            // A stale menu from before the detach may not undo the newer same-key settings.
            staleWidth.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Click(staleCost, true);
            Drain();
            DefaultOrder(cached);
            Independent(cached, hiddenCost: true);
            Require(File.ReadAllBytes(path).SequenceEqual(saved), "A stale cached menu overwrote newer peer settings.");
            Console.WriteLine("PASS actual order-only reset and same-key cached unload/reload: saved width/visibility retained, stale menu no write (no SQL).");
        }
        finally { host.Close(); }
    }

    private static void CheckProgressPriceProfileMigration(string directory)
    {
        string[] old=["Num#0","Name#0","Left#0","LeftSum#0","Issued#0"];
        foreach(var key in new[]{"contract-acts-summary","contract-acts-summary-compact"})
        {
            var path=Path.Combine(directory,key+".json");
            void SaveOrder(string[] order)=>File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(new
                {Order=order,Widths=new Dictionary<string,double>{["LeftSum#0"]=137},Hidden=new[]{"Issued#0"}}));
            DataGrid Reopen()
            {
                var grid=new DataGrid {AutoGenerateColumns=false,CanUserAddRows=false};
                foreach(var id in new[]{"Num","Name","Left","Price","LeftSum","Issued"})
                {
                    var column=new DataGridTextColumn{Header=id,SortMemberPath=id=="LeftSum"?"LeftSumRaw":id,Width=100};
                    TableColumnMenu.SetStableId(column,id);grid.Columns.Add(column);
                }
                TableColumnMenu.RefreshDynamic(grid,key,ownHeaderMenu:true);return grid;
            }
            SaveOrder(old);
            var migrated=Reopen();
            Require(migrated.Columns[3].DisplayIndex+1==migrated.Columns[4].DisplayIndex &&
                migrated.Columns[4].Width.Value==137 && migrated.Columns[5].Visibility==Visibility.Collapsed,
                "Old progress profile must insert unit price before remainder and preserve widths/hidden state.");
            SaveOrder([..old,"Price#0"]);
            var custom=Reopen();
            Require(custom.Columns[3].DisplayIndex==custom.Columns.Count-1 && custom.Columns[4].Width.Value==137 &&
                custom.Columns[5].Visibility==Visibility.Collapsed,"Explicitly saved unit-price order must be respected.");
        }
    }

    private static DataGrid CreateGrid(string key)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false };
        grid.Columns.Add(new DataGridTextColumn { Header = "Наименование", SortMemberPath = "name" });
        grid.Columns.Add(new DataGridTextColumn { Header = "Закупка", SortMemberPath = "cost" });
        grid.Columns.Add(new DataGridTextColumn { Header = "Режим", SortMemberPath = "mode", Visibility = Visibility.Collapsed });
        var legacy = new DataGridTextColumn { Header = "Доп. маржа", SortMemberPath = "legacy", Visibility = Visibility.Collapsed };
        TableColumnMenu.SetDefaultHidden(legacy, true);
        grid.Columns.Add(legacy);
        TableColumnMenu.RefreshDynamic(grid, key, ownHeaderMenu: true);
        return grid;
    }

    private static MenuItem Menu(DataGrid grid)
    {
        var root = new ContextMenu();
        TableColumnMenu.AppendDynamicMenu(grid, root);
        return Item(root, "Столбцы");
    }

    private static MenuItem Item(ItemsControl menu, string header) =>
        menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, header));

    private static void Click(MenuItem item, bool show)
    {
        item.IsChecked = show;
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
