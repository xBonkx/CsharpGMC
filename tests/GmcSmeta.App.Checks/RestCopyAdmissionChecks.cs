using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// #874 is admission only, not a proof of actually copying a computed remainder.
// Real controls and handlers; the detached synthetic binding cannot open SQL.
internal static class RestCopyAdmissionChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Caption = "Создать КП из остатка…";
    private const string Denied = "На этом подключении S-01 копирование КП не разрешено.";
    private const string Unproved = "Допуск копирования ещё не подтверждён для открытого КП. Обновите КП (F5).";

    private static void Need(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException("REST_COPY_ADMISSION: " + why);
    }

    private static object? Get(object target, string name) =>
        target.GetType().GetField(name, Members)!.GetValue(target);
    private static void Set(object target, string name, object? value) =>
        target.GetType().GetField(name, Members)!.SetValue(target, value);
    private static object? Call(object target, string name, params object?[] arguments) =>
        target.GetType().GetMethod(name, Members)!.Invoke(target, arguments);
    private static T Named<T>(FrameworkElement root, string name) where T: FrameworkElement =>
        (T)root.FindName(name);

    internal static void Run()
    {
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1",
            "isolated desktop required");
        string? oldConnection = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        string? oldProfile = EstimateUiSettings.CheckProfileDirectory;
        string profile = Path.Combine(Path.GetTempPath(), "gmc-874-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory = profile;
        MainWindow? shell = null;
        EstimateView? page = null;
        ContextMenu? editorMenu = null;
        ContextMenu? treeMenu = null;
        var nonce = Guid.NewGuid().ToString("N");
        string cs = @"Data Source=np:\\.\pipe\gmc-no-db-" + nonce +
            ";Initial Catalog=master;Integrated Security=true;Connect Timeout=1;ConnectRetryCount=0";
        using var transport = new SqlConnection(cs);
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),19,1,7);
        var owner=new ObjectRow(14,"Synthetic owner","","",false,"");
        var full=new DocRow(40,14,"kp","КП","Полное КП","Полное КП","","",false,0,0,0,0)
            {LegalIdentity=new(null,false,"","",null,"")};
        var rest=new DocRow(41,14,"kp","КП","Расчётный остаток","Расчётный остаток","","",true,0,0,0,0)
            {StageOf=40, StageNo=1, StageRest=true, LegalIdentity=new(null,false,"","",null,"")};
        var estimate=new EstimateDocument(rest.Id,rest.Title,"КП",owner.Name,"","",0,false,true,"",0,0,[],[],
            new(rest.Id,"kp","",0,0,0,0,0,0,0));
        Need(SqlKpCopyCommand.IsRemainderSource(rest), "wrong remainder shape");
        int connectionOpened=0;
        transport.StateChange += (_,e) => {if(e.CurrentState!=ConnectionState.Closed)++connectionOpened;};
        try
        {
            // No startup target, and retire startup before installing synthetic view state.
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", null);
            shell=new MainWindow {WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Width=1250,Height=820,Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual};
            Call(shell,"RetireEarlyStartupRead");
            Program.PumpUntil(()=>Get(shell,"_startupReadRetirement") is null ||
                Get(shell,"_startupReadRetirement") is Task {IsCompleted:true},"retire shell startup without a target");
            Set(shell,"_ready",false);
            Named<FrameworkElement>(shell,"RootLayout").IsEnabled=true;
            Named<RadioButton>(shell,"KpMode").IsChecked=true;
            Named<FrameworkElement>(shell,"DocumentsWorkspaceSurface").Visibility=Visibility.Visible;
            shell.Show();
            Program.PumpUntil(()=>shell.IsLoaded,"mounted offline shell");

            // The constructor's initial read rejects master before opening a SQL connection.
            page=new EstimateView(transport,rest,cs);
            Program.PumpUntil(()=>Get(page,"_refreshing") is false && Get(page,"_reloadCancellation") is null,
                "initial master guard refused");
            Need(Get(page,"_estimate") is null,"initial read published a document");
            Set(page,"_serverConflict",false);
            Set(page,"_saveError",null);
            Set(page,"_estimate",estimate);
            Set(page,"_rows",new List<EditableEstimateRow>());
            Set(page,"_serverRevision","rest-copy-test");
            Set(page,"_publishedEstimateRevision","rest-copy-test");
            Set(page,"_scopedReadNonce",nonce);
            Set(page,"_scopedCursor",cursor);
            Set(page,"_scopedFeedCursor",cursor);
            Set(page,"_scopedFeedKinds",new HashSet<string>());
            Set(shell,"_serverConn",transport);
            Set(shell,"_sqlConnectionString",cs);
            Set(shell,"_ownedShellNonce",nonce);
            Set(shell,"_ownedShellCursor",cursor);
            ((List<ObjectRow>)Get(shell,"_objects")!).Add(owner);
            ((List<DocRow>)Get(shell,"_docs")!).AddRange([full,rest]);
            Set(shell,"_openDocumentId",(int?)rest.Id);
            Call(shell,"ShowPage",page);
            shell.UpdateLayout();
            Program.PumpUntil(()=>page.IsLoaded && page.IsVisible && page.CanTransferDocument,
                "settled remainder mounted in actual main window");
            Need(ReferenceEquals(Window.GetWindow(page),shell) &&
                shell.IsCurrentEstimatePage(rest.Id,owner.Id,page) &&
                page.CanOpenOwnedFiles(cs,nonce),"wrong owner, page or cursor");
            Need(ReferenceEquals(Get(page,"_estimate"),estimate) &&
                ReferenceEquals(Get(page,"_doc"),rest),"synthetic source changed");
            var more=Named<Button>(page,"MoreActionsButton");
            var status=Named<TextBlock>(shell,"StatusText");
            int originalWindows=Application.Current.Windows.Count;

            void NoCopy(string label)
            {
                Need(Get(shell,"_kpCopyCloseGuard") is false && Get(shell,"_kpCopyBusy") is false &&
                    Get(shell,"_kpCopyPending") is null && Get(shell,"_kpCopyUndo") is null,
                    label+": owned copy ran or left state");
                Need(connectionOpened==0 && transport.State==ConnectionState.Closed &&
                    Application.Current.Windows.Count==originalWindows &&
                    ((List<DocRow>)Get(shell,"_docs")!).SequenceEqual([full,rest]) &&
                    ReferenceEquals(Get(page,"_estimate"),estimate) &&
                    shell.IsCurrentEstimatePage(rest.Id,owner.Id,page),
                    label+": transport/modal/owner/document changed");
            }

            void EditorDenied(string reason, string label)
            {
                Need(page.CanTransferDocument && more.IsLoaded && more.IsVisible && more.IsEnabled,
                    label+": document action unavailable for unrelated reason");
                Need(!shell.CanOfferOwnedKpCopy(rest) && shell.OwnedKpCopyUnavailableReason(rest)==reason,
                    label+": inconsistent shared admission reason");
                more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editorMenu=(ContextMenu?)Get(page,"_documentActionsMenu");
                Need(editorMenu is {IsOpen:true} && ReferenceEquals(editorMenu.PlacementTarget,more),
                    label+": actual Actions menu did not open");
                var item=editorMenu!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,Caption));
                Need(!item.IsEnabled && Equals(item.ToolTip,reason) && ToolTipService.GetShowOnDisabled(item),
                    label+": actual remainder menu is enabled or lacks correct explanation");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                NoCopy(label+" routed disabled item");
                editorMenu.IsOpen=false;

                // Exercise the underlying real handler independently of the disabled popup,
                // to detect a direct-call bypass of the shared admission predicate.
                Call(page,"CopyContract_Click",more,new RoutedEventArgs(Button.ClickEvent));
                Need(status.Text==reason,label+": direct handler did not publish the same refusal");
                NoCopy(label+" real handler");
                Console.WriteLine("874_EDITOR_PASS "+label+" actual_menu=true disabled=true reason="+reason+
                    " routed_refused=true handler_refused=true copy=false sql=NONE");
            }

            EditorDenied(Denied,"adapter_absent");

            // A present cursor alone is not evidence that the enabled-kind set is known.
            Set(page,"_scopedFeedKinds",null);
            EditorDenied(Unproved,"admission_unknown");
            Set(page,"_scopedFeedKinds",new HashSet<string>());

            // Open the actual navigation tree menu of the same, already mounted remainder;
            // it must not start a tree preparation SQL probe for a current document.
            Call(shell,"RefreshNavigation");
            var objectNodes=(Dictionary<int,TreeViewItem>)Get(shell,"_objectNodes")!;
            Call(shell,"EnsureObjectDocuments",objectNodes[owner.Id]);
            var nodes=(Dictionary<int,TreeViewItem>)Get(shell,"_documentNodes")!;
            Need(nodes.TryGetValue(rest.Id,out var node) && ReferenceEquals(node.Tag,rest),
                "real navigation remainder node is absent");
            node!.IsSelected=true;
            shell.UpdateLayout();
            treeMenu=shell.BuildNavigationContextMenu(node);
            treeMenu.PlacementTarget=node;
            treeMenu.IsOpen=true;
            var treeCopy=treeMenu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,Caption));
            Need(treeMenu.IsOpen && !treeCopy.IsEnabled && Equals(treeCopy.ToolTip,Denied) &&
                ToolTipService.GetShowOnDisabled(treeCopy),"actual tree menu not consistently denied");
            treeCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            NoCopy("tree routed disabled item");
            treeMenu.IsOpen=false;
            Console.WriteLine("874_TREE_PASS actual_navigation_menu=true disabled=true exact_reason=true handler_refused=true copy=false sql=NONE");
            Console.WriteLine("874_RESULT PASS admission_only=true actual_wpf=true editor_cases=2 tree_cases=1 no_copy=true sql=NONE");
        }
        finally
        {
            if(treeMenu is not null)treeMenu.IsOpen=false;
            if(editorMenu is not null)editorMenu.IsOpen=false;
            if(shell is not null)
            {
                Set(shell,"_ready",false);
                shell.Close();
            }
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",oldConnection);
            EstimateUiSettings.CheckProfileDirectory=oldProfile;
            // Only our uniquely named temporary QA profile, never a user's settings.
            if (Directory.Exists(profile) && Path.GetFullPath(profile).StartsWith(
                Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar+"gmc-874-",
                StringComparison.OrdinalIgnoreCase))
                Directory.Delete(profile,true);
        }
    }
}
