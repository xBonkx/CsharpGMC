using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native read-only fixture from the explicit archived attachment Pilot mode.
// MainWindow starts offline; only exact fixture metadata is bound to the real
// navigation controls. The actual modal AttachmentWindow performs its own SQL
// read. No file is launched and no native operation is dispatched here.
internal static class RuntimeArchivedAttachmentMenuChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Result = "s1_schema32_attachment_archived_kp_readable_exact_pdf_selection_mutations_refused";
    private static FrameworkElement? _watch;
    private static ContextMenu? _opened;
    private static int _openedCount;
    static RuntimeArchivedAttachmentMenuChecks() => EventManager.RegisterClassHandler(typeof(ContextMenu),
        ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (_watch is not null && sender is ContextMenu menu)
            {
                _opened=menu;
                _openedCount++;
            }
        }), true);

    private sealed record Fixture(string Connection,string Nonce,ObjectRow Object,DocRow Archive,DocRow Active,
        SqlServerAttachments.ScopedSnapshot ArchiveFiles,SqlWriteFeedCursor Cursor);

    private static void Need(bool condition,string why)
    {
        if (!condition) throw new InvalidOperationException("ARCHIVE_MENU: "+why);
    }

    private static string Env(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException("Missing "+name);

    private static T Await<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private static T Field<T>(object target,string name) =>
        (T)target.GetType().GetField(name,Members)!.GetValue(target)!;

    private static void Set(object target,string name,object? value) =>
        target.GetType().GetField(name,Members)!.SetValue(target,value);

    private static long Journal(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        var count=SqlInteger.RequireInt64(cmd.ExecuteScalar()??throw new InvalidOperationException("Missing journal."));
        tx.Commit();
        return count;
    }

    private static Fixture ReadFixture()
    {
        var instance=Env("GMC_ARCHIVED_ATTACHMENT_INSTANCE");
        var evidence=Path.GetFullPath(Env("GMC_ARCHIVED_ATTACHMENT_EVIDENCE"));
        Need(Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z",RegexOptions.CultureInvariant) &&
             Path.GetFileName(evidence)=="baseline.json" &&
             Path.GetFileName(Path.GetDirectoryName(evidence))=="dot-agr-archive-readonly-"+instance[^8..],
             "expected fresh dedicated archived attachment evidence");
        using var json=JsonDocument.Parse(File.ReadAllText(evidence));
        var report=json.RootElement;
        var nonce=report.GetProperty("Nonce").GetString()!;
        var catalog=report.GetProperty("Database").GetString()!;
        Need(Guid.TryParseExact(nonce,"N",out var token) && token!=Guid.Empty &&
             catalog=="GmcSmetaPilot_SqlConcur_"+nonce[..12] &&
             report.GetProperty("Status").GetString()=="PASS" && report.GetProperty("ArchivedAttachmentReadOnly").GetBoolean() &&
             report.GetProperty("DatabaseCreated").GetBoolean() && report.GetProperty("DatabaseRetained").GetBoolean() &&
             !report.GetProperty("HostsTouched").GetBoolean() &&
             report.GetProperty("ProtocolResults").EnumerateArray().Select(v=>v.GetString()).SequenceEqual([Result]),
             "dedicated archive-only native proof missing");
        var cs=new SqlConnectionStringBuilder
        {
            DataSource=@"(localdb)\"+instance,InitialCatalog=catalog,IntegratedSecurity=true,
            Encrypt=false,Pooling=false,Enlist=false,ConnectRetryCount=0
        }.ConnectionString;
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var ids=new Dictionary<string,(int Contract,int Object)>(StringComparer.Ordinal);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cmd=new SqlCommand("""
                SELECT c.name,c.id,c.object_id
                FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                WHERE o.name=N'Synthetic attachment metadata' AND o.archived=0 AND c.kind=N'kp'
                    AND c.name IN (N'S1 attachment archive',N'S1 attachment active control');
                """,conn,tx);
            using(var rows=cmd.ExecuteReader())
                while(rows.Read())
                    ids.Add(rows.GetString(0),(checked((int)SqlInteger.ReadInt64(rows,1)),checked((int)SqlInteger.ReadInt64(rows,2))));
            tx.Commit();
        }
        Need(ids.Count==2 && Journal(cs,nonce)==0,"fresh archive fixture/journal mismatch");
        var a=ids["S1 attachment archive"];
        var b=ids["S1 attachment active control"];
        Need(a.Object==b.Object && a.Contract!=b.Contract,"unexpected comparison owner");
        var archive=Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs,nonce,a.Contract));
        var active=Await(SqlServerAttachments.CaptureOwnedSchema32Async(cs,nonce,b.Contract,displayed:archive.Cursor));
        Need(archive.Archived && !active.Archived && archive.ObjectId==a.Object && active.ObjectId==a.Object &&
            archive.Entries.Single().Name=="archive.pdf" && active.Entries.Single().Name=="archive.pdf" &&
            archive.Entries.Single().Role=="signed_contract","native archived vs active attachment state mismatch");
        var am=Await(Workspace.ReadOwnedDocumentLinkMetadataAsync(cs,nonce,a.Object,a.Contract,active.Cursor));
        var bm=Await(Workspace.ReadOwnedDocumentLinkMetadataAsync(cs,nonce,b.Object,b.Contract,am.Cursor));
        Need(am.Object is { Archived:false } && Equals(am.Object,bm.Object) &&
             am.Document is { IsKpArchived:true, Kind:"kp" } && bm.Document is { IsKpArchived:false, Kind:"kp" } &&
             am.Document.Id==a.Contract && bm.Document.Id==b.Contract,"native navigation metadata mismatch");
        return new(cs,nonce,am.Object!,am.Document!,bm.Document!,archive,bm.Cursor);
    }

    private static IEnumerable<TreeViewItem> Expand(ItemCollection items)
    {
        foreach(var node in items.OfType<TreeViewItem>().ToArray())
        {
            node.IsExpanded=true; node.UpdateLayout(); yield return node;
            foreach(var child in Expand(node.Items)) yield return child;
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T found) yield return found;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var nested in Descendants<T>(child)) yield return nested;
    }

    private static void NoWrites(AttachmentWindow dialog)
    {
        var buttons=Descendants<Button>(dialog).ToArray();
        foreach(var caption in new[] {"Добавить файл…","Убрать из списка","Отметить как подписанный PDF",
            "Сделать основным PDF","Снять отметку"})
            Need(!buttons.Single(b=>Equals(b.Content,caption)).IsEnabled,"archive writer enabled: "+caption);
        Need(buttons.Single(b=>Equals(b.Content,"Открыть")).IsEnabled,"read action disabled");
    }

    private static MenuItem OpenMenu(MainWindow shell,TreeView tree,TreeViewItem node)
    {
        var expected=node.Tag as DocRow ?? throw new InvalidOperationException("Archive navigation document missing.");
        node.IsSelected=true; node.BringIntoView(); tree.UpdateLayout();
        // Expansion realizes an item before WPF dispatches its Loaded event.
        // Wait for that actual event, not an arbitrary time or a bypass of the menu guard.
        Program.PumpUntil(()=>tree.IsLoaded && node.IsLoaded,"archive navigation row Loaded");
        Need(Equals(node.Tag,expected) && Field<Dictionary<int,TreeViewItem>>(shell,"_documentNodes")
            .TryGetValue(expected.Id,out var current) && ReferenceEquals(current,node),
            "archive navigation owner changed while loading");
        shell.Activate();
        Need(node.Focus() && ReferenceEquals(Keyboard.FocusedElement,node),"archive node not focused");
        var actual=typeof(MainWindow).GetMethod("FocusedNavigationNode",Members)!.Invoke(shell,null);
        var selected=ReferenceEquals(tree.SelectedItem,node) || ReferenceEquals(tree.SelectedItem,node.Header);
        Console.WriteLine($"ARCHIVE_MENU_FOCUS within={tree.IsKeyboardFocusWithin} selected={selected} " +
            $"loaded={node.IsLoaded} enabled={node.IsEnabled} visible={node.IsVisible} exact_node={ReferenceEquals(actual,node)}");
        Need(ReferenceEquals(actual,node) && selected && node.IsLoaded,"archive keyboard route rejected the exact focused node");
        _watch=node; _opened=null; _openedCount=0;
        // A keyboard invocation originates at the focused item, not the
        // containing tree; allow its real routed event to bubble to the shell.
        var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,
            null,[node,true,-1d,-1d],null)!;
        Need(ContextMenuTarget.IsKeyboardInvocation(args),"expected keyboard context event");
        node.RaiseEvent(args);
        Console.WriteLine($"ARCHIVE_MENU_ROUTED source_is_node={ReferenceEquals(args.Source,node)} handled={args.Handled} opened={_openedCount}");
        Need(args.Handled,"archive context event did not reach the shell handler");
        Program.PumpUntil(()=>_opened is not null,"archived КП keyboard menu Opened");
        Console.WriteLine($"ARCHIVE_MENU_OPENED count={_openedCount} exact_placement={ReferenceEquals(_opened!.PlacementTarget,node)} open={_opened.IsOpen}");
        Need(_openedCount==1 && ReferenceEquals(_opened.PlacementTarget,node),
            "wrong actual archived keyboard popup placement");
        var item=_opened.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Файлы документа…"));
        Need(item.IsEnabled,"archived attachment menu unavailable");
        _opened.IsOpen=false;
        _watch=null;
        return item;
    }

    private static void ReadViaMenu(MainWindow shell,MenuItem item,Fixture fixture)
    {
        Exception? failure=null;
        bool seen=false;
        var stop=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            var dialog=Application.Current.Windows.OfType<AttachmentWindow>().SingleOrDefault(w=>w.Owner==shell);
            if(dialog is null || !dialog.IsLoaded) return;
            try
            {
                var basis=Field<SqlServerAttachments.ScopedSnapshot?>(dialog,"_scopedBasis");
                if(Field<bool>(dialog,"_loading") || basis is null)
                {
                    if(stop.Elapsed>TimeSpan.FromSeconds(15)) throw new TimeoutException("native attachment read");
                    return;
                }
                timer.Stop();
                var expected=fixture.ArchiveFiles.Entries.Single();
                var rows=Field<IReadOnlyList<AttachmentRow>>(dialog,"_rows");
                Need(Field<bool>(dialog,"_pinnedReadOnly") && basis.Archived &&
                     basis.ContractId==fixture.Archive.Id && basis.ObjectId==fixture.Object.Id &&
                     basis.Cursor.IsCompletedContinuationOf(fixture.Cursor) &&
                     basis.Entries.SequenceEqual(fixture.ArchiveFiles.Entries) &&
                     rows.Count==1 && rows[0].Id==expected.Id && rows[0].Name==expected.Name,
                     "wrong modal owner, file or floor");
                var grid=Field<DataGrid>(dialog,"_grid");
                grid.SelectedItem=rows[0];
                NoWrites(dialog);
                // Only presentation state is changed: model an accepted same-owner
                // active snapshot after another client's restore, without DML.
                Set(dialog,"_archived",false);
                Set(dialog,"_scopedBasis",basis with {Archived=false});
                typeof(AttachmentWindow).GetMethod("UpdateCommands",Members)!.Invoke(dialog,null);
                NoWrites(dialog);
                seen=true;
                Descendants<Button>(dialog).Single(b=>Equals(b.Content,"Закрыть"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch(Exception ex) { failure=ex; timer.Stop(); dialog.Close(); }
        };
        timer.Start();
        try { item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
        finally { timer.Stop(); }
        if(failure is not null) throw failure;
        Need(seen,"archive file menu never opened the native read-only list");
    }

    private static MainWindow OfflineShell()
    {
        var previous=Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        try
        {
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",null);
            return new MainWindow();
        }
        finally { Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",previous); }
    }

    private static (TreeView Tree,TreeViewItem Node,List<DocRow> Documents) BindShell(
        MainWindow shell,SqlConnection transport,string connection,string nonce,
        ObjectRow owner,DocRow archived,DocRow active,SqlWriteFeedCursor cursor)
    {
        shell.ShowInTaskbar=false; shell.WindowState=WindowState.Normal; shell.Width=1050; shell.Height=850;
        ((FrameworkElement)shell.FindName("RootLayout")).IsEnabled=true;
        shell.Show();
        Program.PumpUntil(()=>shell.IsLoaded,"archive isolated shell");
        Set(shell,"_ready",false); // Navigation must not auto-open an estimate.
        Set(shell,"_serverConn",transport);
        Set(shell,"_sqlConnectionString",connection);
        Set(shell,"_ownedShellNonce",nonce);
        Set(shell,"_ownedShellCursor",cursor);
        var objects=Field<List<ObjectRow>>(shell,"_objects");
        var docs=Field<List<DocRow>>(shell,"_docs");
        objects.Clear(); objects.Add(owner);
        docs.Clear(); docs.AddRange([archived,active]);
        ((RadioButton)shell.FindName("ArchiveMode")).IsChecked=true;
        ((FrameworkElement)shell.FindName("Sidebar")).Visibility=Visibility.Visible;
        ((ColumnDefinition)shell.FindName("SidebarColumn")).Width=new GridLength(340);
        var tree=(TreeView)shell.FindName("NavigationTree");
        tree.IsEnabled=true;
        typeof(MainWindow).GetMethod("RefreshNavigation",Members)!.Invoke(shell,null);
        return (tree,Expand(tree.Items).Single(n=>Equals(n.Tag,archived)),docs);
    }

    private static void CloseShell(MainWindow shell)
    {
        if(_opened is not null)_opened.IsOpen=false;
        _watch=null; _opened=null;
        Set(shell,"_ready",false);
        shell.Close();
    }

    // A separate no-SQL probe of only the routed menu mechanics. The transport
    // stays unopened and the real file command is deliberately not clicked.
    private static void OfflineProbe()
    {
        var nonce=Guid.NewGuid().ToString("N");
        var instance=Guid.NewGuid().ToString("N")[..8];
        var cs=$@"Server=(localdb)\GmcSqlConcur_{instance};Database=GmcSmetaPilot_SqlConcur_{nonce[..12]};Integrated Security=True";
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),10,2,1);
        var owner=new ObjectRow(7,"Synthetic menu owner","","",false,"");
        var archive=new DocRow(11,7,"kp","КП","Archive probe","Archive probe","11","13.12.2026",false,0,0,0,0)
            { KpArchivedOn="2026-12-27" };
        var active=new DocRow(12,7,"kp","КП","Active probe","Active probe","12","13.12.2026",false,0,0,0,0);
        using var unopened=new SqlConnection(cs);
        var shell=OfflineShell();
        try
        {
            var (tree,node,_)=BindShell(shell,unopened,cs,nonce,owner,archive,active,cursor);
            _=OpenMenu(shell,tree,node);
            Need(unopened.State==ConnectionState.Closed,"offline menu attempted SQL");
            Console.WriteLine("ARCHIVE_MENU_OFFLINE_PROBE actual_focused_tree_menu=true SQL=0 command_not_clicked=true");
        }
        finally { CloseShell(shell); }
    }

    internal static void Run()
    {
        if(Environment.GetEnvironmentVariable("GMC_ARCHIVED_ATTACHMENT_MENU_PROBE_ONLY")=="YES")
        {
            OfflineProbe();
            return;
        }
        var fixture=ReadFixture();
        var shell=OfflineShell();
        using var owned=SqlWriteClientAdmission.OpenOwnedFixtureTransport(fixture.Connection,fixture.Nonce);
        try
        {
            var (tree,node,docs)=BindShell(shell,owned,fixture.Connection,fixture.Nonce,
                fixture.Object,fixture.Archive,fixture.Active,fixture.Cursor);
            ReadViaMenu(shell,OpenMenu(shell,tree,node),fixture);

            var stale=OpenMenu(shell,tree,node);
            docs[docs.IndexOf(fixture.Archive)]=fixture.Archive with { KpArchivedOn="" };
            var count=Application.Current.Windows.Count;
            stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Need(Application.Current.Windows.Count==count,"stale archival menu opened another window");
            Need(Journal(fixture.Connection,fixture.Nonce)==0,"archive read-only UI changed native journal");
            var after=Await(SqlServerAttachments.CaptureOwnedSchema32Async(fixture.Connection,fixture.Nonce,
                fixture.Archive.Id,displayed:fixture.Cursor));
            Need(after.Archived && after.Entries.SequenceEqual(fixture.ArchiveFiles.Entries),"archive list changed");
            Console.WriteLine($"ARCHIVE_MENU_RESULT native_owner={fixture.Archive.Id} exact_file={after.Entries.Single().Id} " +
                "actual_keyboard_menu=true native_modal_read=true all_writes_disabled=true pinned_after_simulated_restore=true stale_refused=true journal=0->0");
        }
        finally { CloseShell(shell); }
    }
}
