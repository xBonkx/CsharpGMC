using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only actual WPF menu regression on the reviewed own source snapshot.
// This entry opens/cancels dialogs and never submits a write or touches the user DB.
internal static class RuntimeDocumentTreeMenuChecks
{
    const string Database = "GmcSmetaPilot_Test_Dot_SummarySameSrcSnapshot_20261229A";
    const string Server = "WIN-PJILKU9M5U1";
    const string Deployment = "9cd3c95c4cd04c14b5f13bf76c5a60dc";
    static readonly Guid DatabaseGuid = Guid.Parse("5fa4bc35-ec0e-4738-b7ea-2f3315f01185");
    static readonly Guid Epoch = Guid.Parse("360c9671-c169-46f9-9eb4-11e62483bb81");
    static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    static object? Field(object value, string name) => value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(value);
    static MenuItem Item(ContextMenu menu, string caption) => menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == caption);
    static readonly string[] Captions = ["Создать допсоглашение…", "Перенести в другой договор / группу…", "Свойства документа…", "Удалить приложение…"];
    internal static int Run()
    {
        Application? app = null; MainWindow? main = null;
        var oldProfile = EstimateUiSettings.CheckProfileDirectory;
        using var timeout = new System.Threading.Timer(_ => { Console.Error.WriteLine("Tree menu check timeout"); Environment.Exit(1); }, null, TimeSpan.FromSeconds(65), Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.MachineName == Server && Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY") == "YES", "Exact own isolated fixture required");
            const string connection = "Server=localhost;Initial Catalog=" + Database + ";Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=10";
            var target = new SqlRuntimeInstallTarget(connection, Server, Database, DatabaseGuid);
            using (var sql = new SqlConnection(target.ConnectionString)) { sql.Open(); target.RequireIdentity(sql); }
            using var lease = SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(connection, Deployment, Epoch, default).GetAwaiter().GetResult();
            using var guard = SqlStrictMetaRevGuard.BeginOwned(connection, Deployment);
            var open = lease.Documents.Single(d => d.Id == 31);
            var locked = lease.Documents.Single(d => d.Id == 5);
            var eligible = lease.Documents.Single(d => d.Id == 30074);
            Need(open.ObjectId == 6 && open is { Kind: "main", Locked: false, LegalIdentity.ActiveCard: true } && locked.ObjectId == 5 && locked is { Kind: "main", Locked: true, LegalIdentity.ActiveCard: true }, "Native screenshot documents differ");
            long[] Frame()
            {
                using var sql = new SqlConnection(connection); sql.Open();
                using var cmd = new SqlCommand("SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations), (SELECT COUNT_BIG(*) FROM dbo.contracts), (SELECT COUNT_BIG(*) FROM dbo.trash), (SELECT COUNT_BIG(*) FROM dbo.agreements)", sql);
                using var r = cmd.ExecuteReader(); Need(r.Read(), "native counts"); return Enumerable.Range(0,4).Select(r.GetInt64).ToArray();
            }
            var before = Frame();
            var profile = Path.Combine(Path.GetTempPath(), "gmc-doc-tree-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(profile); EstimateUiSettings.CheckProfileDirectory = profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE", "1"); Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART", "0");
            app = Program.CreateApplication(); GridEditInteraction.Install();
            main = new MainWindow(lease) { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false, Width = 1250, Height = 850, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
            RuntimeArchivedAttachmentMenuChecks.Set(main, "_navigationSettings", new WpfSettingsStore(Path.Combine(profile, "settings.json")));
            main.InitializeWorkspaceNavigation(); main.Show();
            var init = main.InitializeWorkspaceAsync(offerRetry: false); Program.PumpUntil(() => init.IsCompleted, "Actual tree workspace"); Need(init.GetAwaiter().GetResult(), "startup");
            ((RadioButton)main.FindName("ContractsMode")).IsChecked = true;
            TreeViewItem Node(int id)
            {
                var nodes = (Dictionary<int,TreeViewItem>)Field(main,"_documentNodes")!;
                if (!nodes.ContainsKey(id))
                {
                    var folder = ((Dictionary<int,TreeViewItem>)Field(main,"_objectNodes")!)[lease.Documents.Single(d=>d.Id==id).ObjectId];
                    folder.IsExpanded = true;
                    typeof(MainWindow).GetMethod("EnsureObjectDocuments",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(main,[folder]);
                }
                return nodes[id];
            }
            ContextMenu Menu(int id)
            {
                var node = Node(id);
                var menu = main.BuildNavigationContextMenu(node);
                menu.PlacementTarget = (TreeView)main.FindName("NavigationTree"); menu.IsOpen = true;
                return menu;
            }
            void State(ContextMenu menu, bool[] expected, string label)
            {
                var actual = Captions.Select(c => Item(menu,c).IsEnabled).ToArray();
                Console.WriteLine(label + "=" + string.Join(',',actual.Select(b => b ? 1 : 0)));
                Need(actual.SequenceEqual(expected), label + " availability mismatch");
                foreach (var item in Captions.Select(c=>Item(menu,c)).Where(i=>!i.IsEnabled))
                    Need(item.ToolTip is string { Length: >0 } && ToolTipService.GetShowOnDisabled(item), "missing refusal reason");
            }
            var signed = Menu(5); State(signed,[false,false,false,false],"SIGNED");
            Need(Captions.All(c => ((string)Item(signed,c).ToolTip).Contains("подписан")), "signed reason"); signed.IsOpen = false;
            var unopened = Menu(31); State(unopened,[true,true,true,false],"UNOPENED");
            Need(((string)Item(unopened,Captions[3]).ToolTip).Contains("не подключён"), "unsupported main trash reason"); unopened.IsOpen = false;
            main.RetentionOpen(31);
            var host = (ContentControl)main.FindName("PageHost");
            var stableNode = Node(31);
            var loading = Menu(31);
            Console.WriteLine("LOADING=" + string.Join(',',Captions.Select(c=>Item(loading,c).IsEnabled?1:0)));
            Program.PumpUntil(() => host.Content is EstimateView p && p.IsLoaded && p.CanTransferDocument && Field(p,"_estimate") is EstimateDocument d && d.ContractId==31, "actual main settled");
            Need(loading.IsOpen && ReferenceEquals(stableNode, Node(31)),"stable-row case must keep its exact popup open");
            Program.PumpUntil(() => Item(loading,Captions[0]).IsEnabled && !Item(loading,Captions[1]).IsEnabled && Item(loading,Captions[2]).IsEnabled, "menu refresh without reopening");
            State(loading,[true,false,true,false],"LIVE_REFRESH"); loading.IsOpen = false;
            var settled = Menu(31); State(settled,[true,false,true,false],"SETTLED"); settled.IsOpen = false;
            void Invoke(ContextMenu menu, int index)
            {
                var item = Item(menu,Captions[index]); Need(item.IsEnabled,"real menu item disabled on click");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
            }
            var protectedMenu = Menu(31);
            CostTabToolbarChecks.OpenModal<Window>(() => Invoke(protectedMenu,2), dialog =>
            {
                Need(dialog is not ContractDialog && ((TextBlock)main.FindName("StatusText")).Text.Contains("мигрированного приложения с подписанными КС"),"expected exact protected migration/signed refusal");
                dialog.Close();
            });
            protectedMenu.IsOpen = false;
            Program.PumpUntil(() => host.Content is EstimateView p && p.CanTransferDocument,"protected properties settled");
            Console.WriteLine("PROTECTED_PROPERTIES_REFUSAL=PASS");
            main.RetentionOpen(eligible.Id);
            Program.PumpUntil(() => host.Content is EstimateView p && p.CanTransferDocument && Field(p,"_estimate") is EstimateDocument d && d.ContractId==eligible.Id,"eligible main settled");
            var propsMenu = Menu(eligible.Id);
            CostTabToolbarChecks.OpenModal<ContractDialog>(() => Invoke(propsMenu,2), dialog =>
            {
                Need(ReferenceEquals(dialog.Owner,main) && dialog.SelectedCompanyId == eligible.CompanyId,"actual properties owner");
                dialog.Close();
            });
            propsMenu.IsOpen = false;
            Program.PumpUntil(() => host.Content is EstimateView p && p.CanTransferDocument,"cancelled properties settled");
            Console.WriteLine("PROPERTIES_DIALOG_CANCEL=PASS");
            var dopMenu = Menu(eligible.Id);
            CostTabToolbarChecks.OpenModal<ContractDialog>(() => Invoke(dopMenu,0), dialog =>
            {
                Need(ReferenceEquals(dialog.Owner,main) && dialog.SelectedCompanyId == eligible.CompanyId && !dialog.KindCombo.IsEnabled,"actual DS owner");
                dialog.Close();
            });
            dopMenu.IsOpen = false;
            Program.PumpUntil(() => host.Content is EstimateView p && p.CanTransferDocument && Field(main,"_emptyDopBusy") is false,"cancelled DS settled");
            Console.WriteLine("DOP_DIALOG_CANCEL=PASS");
            var moveMenu = Menu(eligible.Id);
            Need(!main.CanOfferOwnedLegalTransfer(eligible) && !Item(moveMenu,Captions[1]).IsEnabled &&
                ((string)Item(moveMenu,Captions[1]).ToolTip).Contains("не подключён на этой базе"),"missing transfer capability must be explained, not offered");
            moveMenu.IsOpen = false;
            Console.WriteLine("TRANSFER_NOT_CONNECTED=PASS");
            // A real navigation mode switch removes the old document container and
            // recreates it when returning. A stale popup must never act on the replacement.
            var oldNode = Node(eligible.Id);
            var stalePopup = Menu(eligible.Id); State(stalePopup,[true,false,true,false],"BEFORE_REPLACEMENT");
            ((RadioButton)main.FindName("KpMode")).IsChecked = true;
            ((RadioButton)main.FindName("ContractsMode")).IsChecked = true;
            var replacement = Node(eligible.Id);
            Need(!ReferenceEquals(oldNode,replacement),"mode switch did not replace the exact old node");
            Program.PumpUntil(() => !stalePopup.IsOpen,"stale popup must close");
            var windows = Application.Current.Windows.Cast<Window>().ToHashSet();
            foreach(var index in new[]{0,2})
            {
                var item = Item(stalePopup,Captions[index]);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
            }
            var noActionDeadline = DateTime.UtcNow.AddMilliseconds(350);
            Program.PumpUntil(() => DateTime.UtcNow >= noActionDeadline,"stale commands no modal");
            Need(Application.Current.Windows.Cast<Window>().All(w=>windows.Contains(w)) && Field(main,"_emptyDopBusy") is false,"stale command opened a dialog or started a write");
            var replacementMenu = Menu(eligible.Id);
            Need(Item(replacementMenu,Captions[0]).IsEnabled && Item(replacementMenu,Captions[2]).IsEnabled,"replacement row lacks eligible actions");
            replacementMenu.IsOpen = false;
            Console.WriteLine("STALE_POPUP_CLOSED_REPLACEMENT_UNTOUCHED=PASS");
            // Actual ordinary KP tree menu after the factory extraction. Its
            // editor already exposes these tools; contract-only workspaces
            // and duplicate actions must remain absent, not merely disabled.
            var kp = lease.Documents.Single(d=>d.Id==20066);
            Need(kp is {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false},"exact ordinary KP target");
            ((RadioButton)main.FindName("KpMode")).IsChecked = true;
            var compact = Menu(kp.Id);
            var headers = compact.Items.OfType<MenuItem>().Select(item=>item.Header as string).ToArray();
            foreach(var hidden in new[]{"Закупки (контроль оборудования)…","Выдача на объект…","КС-2 (акты)…",
                "Сравнить с другим документом…","История изменений…","Этапы (разбивка)…","Свойства документа…"})
                Need(!headers.Contains(hidden),"ordinary KP duplicate: "+hidden);
            foreach(var present in new[]{"Перенести КП в архив…","Сохранить в Excel / PDF…","Создать ссылку .gmcs…"})
                Need(headers.Contains(present),"ordinary KP missing: "+present);
            compact.IsOpen = false;
            Console.WriteLine("COMPACT_KP_EXACT_MENU=PASS");
            Need(Frame().SequenceEqual(before), "native journal or membership changed");
            Console.WriteLine("PASS actual WPF tree menu, signed/unopened/loading/settled, journal and membership unchanged"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { main?.Close(); app?.Shutdown(); EstimateUiSettings.CheckProfileDirectory = oldProfile; }
    }
}
