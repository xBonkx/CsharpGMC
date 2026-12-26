using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// The grid is mounted in a separate host without loading its AttachmentWindow,
// so the actual keyboard popup and toolbar are exercised without the SQL reader.
internal static class AttachmentRoleMenuChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private static DataGrid? watch;
    private static ContextMenu? opened;
    static AttachmentRoleMenuChecks() => EventManager.RegisterClassHandler(typeof(ContextMenu),
        ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (watch is not null && sender is ContextMenu menu && ReferenceEquals(menu.PlacementTarget, watch))
                opened = menu;
        }));

    private static void Need(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException("ATTACHMENT_ROLE_MENU: " + why);
    }

    private static void Set(AttachmentWindow window, string name, object? value) =>
        typeof(AttachmentWindow).GetField(name, Members)!.SetValue(window, value);
    private static object? Get(AttachmentWindow window, string name) =>
        typeof(AttachmentWindow).GetField(name, Members)!.GetValue(window);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Descendants<T>(child)) yield return nested;
    }

    internal static void Run()
    {
        string[] labels = ["Отметить как подписанный PDF", "Сделать основным PDF", "Снять отметку"];
        var nonce = Guid.NewGuid().ToString("N");
        string connection = $@"Server=(localdb)\GmcSqlConcur_{Guid.NewGuid().ToString("N")[..8]};Database=GmcSmetaPilot_SqlConcur_{nonce[..12]};Integrated Security=True";
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
        var entries = new[] {
            new SqlServerAttachments.Entry(41,"ordinary.pdf",@"X:\not-present-qa\ordinary.pdf",12,"Synthetic",DateTime.UnixEpoch,"","",false),
            new SqlServerAttachments.Entry(42,"primary.pdf",@"X:\not-present-qa\primary.pdf",12,"Synthetic",DateTime.UnixEpoch,"","signed_contract",true),
            new SqlServerAttachments.Entry(43,"ordinary.txt",@"X:\not-present-qa\ordinary.txt",12,"Synthetic",DateTime.UnixEpoch,"","",false),
            new SqlServerAttachments.Entry(44,"signed.pdf",@"X:\not-present-qa\signed.pdf",12,"Synthetic",DateTime.UnixEpoch,"","signed_contract",false),
            new SqlServerAttachments.Entry(45,"historic.docx",@"X:\not-present-qa\historic.docx",12,"Synthetic",DateTime.UnixEpoch,"","signed_contract",false)
        };
        bool[][] expected = [[true,true,false],[false,false,true],[false,false,false],[false,true,true],[false,false,true]];
        var rows = entries.Select(e => new AttachmentRow { Id=e.Id,Name=e.Name,Path=e.Path,Role=e.Role,IsPrimary=e.IsPrimary }).ToArray();
        var basis = new SqlServerAttachments.ScopedSnapshot(11,7,@"X:\not-present-qa",false,entries,cursor);
        var window = new AttachmentWindow(connection,11,"Synthetic",false,nonce,7,cursor,readAdmission:()=>true);
        Set(window,"_scopedBasis",basis);
        Set(window,"_archived",false);
        Set(window,"_revision","detached");
        Set(window,"_rows",rows);
        var grid = (DataGrid)Get(window,"_grid")!;
        grid.ItemsSource = rows;
        var content = (UIElement)window.Content;
        window.Content = null;
        var host = new Window { Content=content,Width=1000,Height=600,ShowInTaskbar=false };
        var buttons = labels.Select(label => Descendants<Button>(content).Single(b=>Equals(b.Content,label))).ToArray();
        watch=grid;
        void CloseMenu()
        {
            if (opened is not null) opened.IsOpen=false;
            opened=null;
        }
        void Select(AttachmentRow row)
        {
            CloseMenu();
            grid.ScrollIntoView(row);
            grid.CurrentCell = new DataGridCellInfo(row,grid.Columns[0]);
            Need(GridSelectionScope.SelectSingleRow(grid,row), "actual selected row unavailable");
            host.Activate();
            Need(grid.Focus() && grid.IsKeyboardFocusWithin, "actual grid focus unavailable");
        }
        MenuItem[] Open()
        {
            var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,
                null,[grid,true,-1d,-1d],null)!;
            grid.RaiseEvent(args);
            Program.PumpUntil(()=>opened is {IsOpen:true},"attachment actual keyboard role menu");
            Need(args.Handled && ReferenceEquals(opened!.PlacementTarget,grid),"wrong actual menu target");
            return labels.Select(label=>opened!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,label))).ToArray();
        }
        void NoDispatch(string why)
        {
            Need(!(bool)Get(window,"_loading")! && Get(window,"_pendingWrite") is null, why);
        }
        try
        {
            host.Show();
            Program.PumpUntil(()=>grid.IsLoaded && grid.IsVisible,"attachment role grid mounted");
            int disabledEvents=0;
            for (int i=0;i<rows.Length;i++)
            {
                Select(rows[i]);
                var menuItems=Open();
                for(int j=0;j<labels.Length;j++)
                {
                    Need(buttons[j].IsEnabled==expected[i][j] && menuItems[j].IsEnabled==expected[i][j],
                        "toolbar/popup role eligibility differs for "+rows[i].Name+" "+labels[j]);
                    if(expected[i][j]) continue;
                    menuItems[j].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    NoDispatch("disabled menu action started mutation");
                    buttons[j].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    NoDispatch("disabled toolbar action started mutation");
                    disabledEvents+=2;
                }
                Console.WriteLine("PASS ATTACHMENT_ROLE_MENU exact toolbar/menu roles "+rows[i].Name);
            }
            Select(rows[0]);
            var stale=Open();
            Need(stale[0].IsEnabled && stale[1].IsEnabled,"stale control was not initially valid");
            Select(rows[1]);
            Select(rows[0]); // A -> B -> A cannot authorize the old popup.
            stale[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            stale[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            NoDispatch("stale enabled popup action started mutation");
            Console.WriteLine($"ATTACHMENT_ROLE_MENU_RESULT 5/5 actual row toolbars/popups; {disabledEvents} disabled +2 stale forced events refused; no SQL/files");
        }
        finally
        {
            CloseMenu();
            watch=null;
            host.Close();
            window.Close();
        }
    }
}
