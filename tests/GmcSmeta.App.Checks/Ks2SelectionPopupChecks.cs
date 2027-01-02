using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class Ks2SelectionPopupChecks
{
    private static DataGrid? watch;
    private static ContextMenu? opened;
    static Ks2SelectionPopupChecks() => EventManager.RegisterClassHandler(typeof(ContextMenu),
        ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (watch is not null && sender is ContextMenu menu && ReferenceEquals(menu.PlacementTarget,watch))
                opened = menu;
        }));

    // Real keyboard context-menu invocation on the mounted KS editor. The
    // containing scoped-enter check owns a DB-free fixture and controlled writer.
    internal static void Run(ActsEditorView view, DataGrid grid, KsRowVm row, DataGridColumn column,
        SqlServerActs.ActSheetData sheet, Func<int> passes)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var page = typeof(ActsEditorView);
        var sheetField = page.GetField("_sheet",hidden)!;
        var signedField = page.GetField("_signed",hidden)!;
        var originalSigned = (bool)signedField.GetValue(view)!;
        if (!KsBatchSelection.PrepareSheet(sheet,default)) throw new Exception("KS popup: fixture not indexable.");
        watch=grid;
        opened=null;

        void Close()
        {
            if(opened is not null) opened.IsOpen=false;
            opened=null;
        }
        void Select(KsRowVm target)
        {
            Close();
            grid.ScrollIntoView(target,column);
            grid.UpdateLayout();
            if (!GridSelectionScope.SelectSingleCell(grid,new(target,column)) || !grid.Focus())
                throw new Exception("KS popup: selected context not available.");
        }
        (MenuItem Fill,MenuItem Clear) Open()
        {
            var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),hidden,
                null,[grid,true,-1d,-1d],null)!;
            grid.RaiseEvent(args);
            Program.PumpUntil(()=>opened is {IsOpen:true},"KS-2 keyboard context menu");
            var menu=opened!;
            return (menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Закрыть выделенное")),
                menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Убрать выделенное")));
        }
        void EnsureRefused(MenuItem fill,MenuItem clear)
        {
            var count=passes();
            fill.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (passes()!=count) throw new Exception("KS popup: refused click attempted to resolve selection.");
        }

        void CheckRemovalMenus(MenuItem rowAction, bool enabled)
        {
            void CheckIcon(MenuItem item)
            {
                item.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                item.UpdateLayout();
                if (!item.IsVisible || item.IsEnabled != enabled || !ContextMenuIcons.GetIsDangerAction(item) ||
                    item.ReadLocalValue(Control.ForegroundProperty) != DependencyProperty.UnsetValue ||
                    item.Icon is not Viewbox { Child: Canvas canvas, IsVisible: true } ||
                    canvas.Children[0] is not System.Windows.Shapes.Path path ||
                    !ReferenceEquals(path.Data, item.FindResource("GlyphX")) ||
                    path.Stroke is not SolidColorBrush brush || brush.Color != Color.FromRgb(220, 38, 38) ||
                    item.Template.FindName("ItemChrome", item) is not FrameworkElement chrome ||
                    Math.Abs(chrome.Opacity - (enabled ? 1 : 0.6)) > 0.001)
                    throw new InvalidOperationException($"KS-2 removal style mismatch: {item.Header}, enabled={enabled}");
            }

            CheckIcon(rowAction);
            Close();
            var button = (Button)view.FindName("CloseVolumesButton");
            var menu = button.ContextMenu;
            menu.PlacementTarget = button;
            try
            {
                menu.IsOpen = true;
                CheckIcon(menu.Items.OfType<MenuItem>().Single(i => i.Name == "ClearButton"));
            }
            finally { menu.IsOpen = false; }
            Console.WriteLine($"CTX-038 KS-2: both mounted removal commands, red X, enabled={enabled}");
        }

        try
        {
            Select(row);
            var pre=passes();
            var (fill,clear)=Open();
            if (!fill.IsEnabled || !clear.IsEnabled || passes()!=pre)
                throw new Exception("KS popup: expected native commands disabled or full scan on opening.");
            Console.WriteLine("KS-2 keyboard menu on 2500 rows: no full position pass before popup, fill/clear enabled.");
            CheckRemovalMenus(clear, true);

            // A newly published but unprepared sheet has the same exact native
            // membership, not the identity used to prepare the original index.
            // Test the fallback path too, from a genuine mounted section.
            var fresh=sheet with {Positions=sheet.Positions};
            sheetField.SetValue(view,fresh);
            var section=grid.Items.OfType<KsRowVm>().Single(r=>r.IsSection && r.SystemId==row.SystemId);
            Select(section);
            var selection=new[]{section};
            pre=passes();
            bool Independent(string name)=>(bool)page.GetMethod(name,hidden)!.Invoke(view,[selection,null])!;
            if (!Independent("CanFillScopedSelection") || !Independent("CanClearScopedSelection") || passes()-pre!=2)
                throw new Exception("KS popup: old independent enable checks did not each resolve this section.");
            pre=passes();
            (fill,clear)=Open();
            if (!fill.IsEnabled || !clear.IsEnabled || passes()-pre!=1)
                throw new Exception("KS popup: one opening should resolve the selected section once, with both actions enabled.");
            Console.WriteLine("KS-2 section keyboard menu on 2500 rows: independent enable checks 2 native position passes -> one actual popup pass; both enabled.");

            // The enabled old popup must still consult live signature admission.
            signedField.SetValue(view,true);
            EnsureRefused(fill,clear);
            Select(section);
            pre=passes();
            var signed=Open();
            if(signed.Fill.IsEnabled || signed.Clear.IsEnabled || passes()!=pre)
                throw new Exception("KS popup: signed section enabled an action or unnecessarily resolved positions.");
            EnsureRefused(signed.Fill,signed.Clear);
            CheckRemovalMenus(signed.Clear, false);
            signedField.SetValue(view,originalSigned);

            // An obsolete popup cannot act on a different accepted image.
            Select(section);
            (fill,clear)=Open();
            if (!fill.IsEnabled || !clear.IsEnabled)
                throw new Exception("KS popup: unsigned exact section did not reopen.");
            sheetField.SetValue(view,fresh with {Positions=fresh.Positions});
            EnsureRefused(fill,clear);
            Console.WriteLine("KS-2 section keyboard menu: active signed and stale-image clicks refused, signed opening no native position pass.");
        }
        finally
        {
            Close();
            watch=null;
            signedField.SetValue(view,originalSigned);
            sheetField.SetValue(view,sheet);
        }
    }
}
