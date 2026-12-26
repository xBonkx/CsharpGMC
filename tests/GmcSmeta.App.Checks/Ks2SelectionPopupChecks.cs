using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
        var sheetField = typeof(ActsEditorView).GetField("_sheet",hidden)!;
        if (!KsBatchSelection.PrepareSheet(sheet,default)) throw new Exception("KS popup: fixture not indexable.");
        var pre = passes();
        watch=grid;
        opened=null;
        try
        {
            grid.ScrollIntoView(row,column);
            grid.UpdateLayout();
            if (!GridSelectionScope.SelectSingleCell(grid,new(row,column)) || !grid.Focus())
                throw new Exception("KS popup: selected context not available.");
            var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),hidden,
                null,[grid,true,-1d,-1d],null)!;
            grid.RaiseEvent(args);
            Program.PumpUntil(()=>opened is {IsOpen:true},"KS-2 keyboard context menu");
            var menu=opened!;
            var fill=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Закрыть выделенное"));
            var clear=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Убрать выделенное"));
            if (!fill.IsEnabled || !clear.IsEnabled || passes()!=pre)
                throw new Exception("KS popup: expected native commands disabled or full scan on opening.");
            // An obsolete popup cannot act on a different accepted image.
            sheetField.SetValue(view,sheet with {Positions=sheet.Positions.ToArray()});
            var count=passes();
            fill.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (passes()!=count) throw new Exception("KS popup: stale click attempted to resolve old selection.");
            Console.WriteLine("KS-2 keyboard menu on 2500 rows: no full position pass before popup, fill/clear enabled, stale image refused.");
        }
        finally
        {
            if(opened is not null)opened.IsOpen=false;
            opened=null;
            watch=null;
            sheetField.SetValue(view,sheet);
        }
    }
}
