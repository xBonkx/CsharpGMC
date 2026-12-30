using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Transfer=GmcSmeta.Core.Db.SqlServerWorkspace.SqlOwnedLegalTransfer;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaOwnedLegalTransferChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const string Caption="Перенос приложения",MenuCaption="Перенести в другой договор / группу…",CheckCaption="Проверить";
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Actual control missing "+name);
    private static void Click(MenuItem item)
    {Need(item.IsEnabled&&item.IsVisible,"actual transfer menu disabled");item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));}
    private static void Click(Button button)
    {Need(button.IsEnabled&&button.IsVisible,"actual picker action disabled");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
    private static void Stop(string reason)
    {
        Console.Error.WriteLine("LEGAL_TRANSFER_WPF_STOP "+reason+"; no further action, inspect native receipt; never replay");
        Console.Error.Flush();Console.Out.Flush();Environment.Exit(3);
    }

    private static SetupProof LoadSetup(Pin pin)
    {
        Need(File.Exists(SetupAttempt)&&File.Exists(SetupProofPath)&&!File.Exists(WpfAttempt),"exact completed setup required; no WPF replay");
        var proof=JsonSerializer.Deserialize<SetupProof>(File.ReadAllText(SetupProofPath))??throw new InvalidDataException("Setup proof absent");
        Need(proof.DatabaseGuid==DatabaseId&&proof.Deployment==pin.Deployment&&proof.Epoch==pin.Epoch&&proof.ContractVersion==pin.ContractVersion&&
            proof.Legal>0&&proof.Main>0&&proof.Dop>0&&proof.Main!=proof.Dop&&proof.Prior.Length==4&&proof.TablesAtJ4.Count==39&&proof.Foreign.Count==39,
            "wrong exact setup proof");
        using var attempt=ReadJson(SetupAttempt);var marker=attempt.RootElement;
        var owner=Guid.Parse(Text(marker,"Session"));
        Need(Text(marker,"Database")==Database&&Guid.Parse(Text(marker,"DatabaseId"))==DatabaseId&&Text(marker,"Deployment")==pin.Deployment&&
            Guid.Parse(Text(marker,"Epoch"))==pin.Epoch&&marker.GetProperty("Source").GetInt32()==Source&&marker.GetProperty("Destination").GetInt32()==Destination&&owner!=Guid.Empty,
            "wrong setup attempt marker");
        var steps=new (string Kind,long? Identity)[]{(SqlOwnedEmptyAgreementCreate.FixtureKind,proof.Legal),
            (SqlEmptyKpCreateCommand.FixtureKind,proof.Main),(SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind,null),
            (SqlEmptyDopCreateCommand.FixtureKind,proof.Dop)};
        for(int step=0;step<steps.Length;step++)
        {
            using var f=ReadJson(Path.Combine(Root,$"typed-legal-transfer-step-{step+1}.json"));var m=f.RootElement;
            var operation=Guid.Parse(Text(m,"Operation"));var saved=proof.Prior.Single(x=>x.Operation==operation);
            Need(Text(m,"Database")==Database&&Guid.Parse(Text(m,"DatabaseId"))==DatabaseId&&Text(m,"Deployment")==pin.Deployment&&
                Guid.Parse(Text(m,"Epoch"))==pin.Epoch&&Guid.Parse(Text(m,"Session"))==owner&&saved.Session==owner&&
                m.GetProperty("Step").GetInt32()==step+1&&Text(m,"Kind")==steps[step].Kind&&saved.Version==SqlWriteReceiptCodec.Version&&saved.Outcome==1&&
                Text(m,"Fingerprint")==Convert.ToHexString(saved.Fingerprint),"setup operation marker/receipt differs");
            if(steps[step].Identity is long id)
            {
                var identity=new SqlWriteGeneratedIds.RequestIdentity(operation,owner,pin.Epoch,Convert.ToHexString(saved.Fingerprint));
                Need(saved.Generated is not null&&SqlWriteGeneratedIds.Decode(saved.Generated,identity,pin.Deployment,1).Single()==id,
                    "setup generated receipt physical ID differs");
            }
            else Need(saved.Generated is null,"conversion should not allocate an identity");
        }
        return proof;
    }

    internal static int Run(string manifest)
    {
        Application? app=null;MainWindow? shell=null;string phase="preflight";var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        using var timeout=new System.Threading.Timer(_=>Stop("timeout phase="+phase),null,TimeSpan.FromSeconds(245),Timeout.InfiniteTimeSpan);
        try
        {
            var pin=ReadPin(manifest);var proof=LoadSetup(pin);
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                pin.Connection,pin.Deployment,pin.Epoch,default,pin.ContractVersion));
            using var rev=SqlStrictMetaRevGuard.BeginOwned(pin.Connection,pin.Deployment);
            var baseline=ReadGraph(pin);RequireGraph(proof.TablesAtJ4,baseline.Tables);RequireJournal(proof.Prior,baseline.Journal,0);
            Need(baseline.AuditMax==proof.AuditMaxAtJ4,"J4 audit boundary changed");
            RequireEndpoints(pin,proof.Legal,proof.Main,proof.Dop);
            RequireFields(proof.MainFields,ReadFields(pin,"contracts",proof.Main));
            RequireFields(proof.DopFields,ReadFields(pin,"contracts",proof.Dop));
            RequireFields(proof.LegalFields,ReadFields(pin,"agreements",proof.Legal));
            var source=lease.Objects.Single(x=>x.Id==Source);var destination=lease.Objects.Single(x=>x.Id==Destination);
            Need(lease.Documents.Where(x=>x.ObjectId==Source).Select(x=>x.Id).Order().SequenceEqual(new[]{proof.Main,proof.Dop}.Order())&&
                !lease.Documents.Any(d=>d.ObjectId==Destination),"actual startup owners differ");
            var directory=Path.Combine(Root,"profile-legal-transfer-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);EstimateUiSettings.CheckProfileDirectory=directory;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            Mark(WpfAttempt,new{Database,DatabaseId,pin.Deployment,pin.Epoch,proof.Legal,proof.Main,proof.Dop,Source,Destination,
                StartedUtc=DateTime.UtcNow});
            app=Program.CreateApplication();GridEditInteraction.Install();
            var main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};shell=main;
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(directory,"settings.json")));
            TreeViewItem? watched=null;ContextMenu? menu=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                new RoutedEventHandler((sender,_)=>{if(watched is not null&&sender is ContextMenu cm&&ReferenceEquals(cm.PlacementTarget,watched))menu=cm;}),true);
            main.InitializeWorkspaceNavigation();main.Show();var initialization=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>initialization.IsCompleted,"legal transfer real workspace");Need(initialization.GetAwaiter().GetResult(),"workspace startup refused");
            main.Activate();Named<RadioButton>(main,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(main,"NavigationTree");var host=Named<ContentControl>(main,"PageHost");
            bool Idle()=>F(main,"_legalTransferBusy") is false&&F(main,"_legalTransferPending") is null&&
                F(main,"_objectCardTransitionPending") is false&&F(main,"_startupClosed") is false;
            TreeViewItem? DocumentNode(int id)=>((Dictionary<int,TreeViewItem>)F(main,"_documentNodes")!).GetValueOrDefault(id);
            TreeViewItem? ObjectNode(int id)=>((Dictionary<int,TreeViewItem>)F(main,"_objectNodes")!).GetValueOrDefault(id);
            DocRow Doc(int id)=>((IEnumerable<DocRow>)F(main,"_docs")!).Single(d=>d.Id==id);
            bool Opened(int id,int owner)=>Idle()&&F(main,"_openDocumentId") is int current&&current==id&&
                ((IEnumerable<DocRow>)F(main,"_docs")!).Any(x=>x.Id==id&&x.ObjectId==owner)&&
                host.Content is EstimateView page&&page.CanTransferDocument&&F(page,"_estimate") is EstimateDocument d&&d.ContractId==id;
            void ExpandParents(TreeViewItem node)
            {
                for(var parent=ItemsControl.ItemsControlFromItemContainer(node) as TreeViewItem;parent is not null;
                    parent=ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem)
                    if(!parent.IsExpanded)parent.IsExpanded=true;
            }
            void SelectDocument(int id,int owner)
            {
                Program.PumpUntil(()=>Idle()&&Equals(F(main,"CurrentMode"),NavigationMode.Contracts)&&ObjectNode(owner) is not null,
                    "actual contract owner branch "+owner);
                var branch=ObjectNode(owner)!;
                Need(branch.Tag is ObjectRow objectRow&&objectRow.Id==owner&&!objectRow.Archived,"wrong current exact owner branch");
                // Fresh profiles deliberately create only lazy placeholders. Expand the actual
                // year/object controls first; ObjectNavigation_Expanded builds the documents.
                ExpandParents(branch);branch.IsExpanded=true;branch.BringIntoView();tree.UpdateLayout();
                Console.WriteLine($"LEGAL_TRANSFER_WPF_NAV owner={owner} expanded={branch.IsExpanded}");
                Program.PumpUntil(()=>Idle()&&DocumentNode(id) is not null,"actual expanded tree document "+id);
                var node=DocumentNode(id)!;
                Need(node.Tag is DocRow shown&&shown.Id==id&&shown.ObjectId==owner&&!shown.Locked,"wrong actual current document member");
                ExpandParents(node);node.BringIntoView();tree.UpdateLayout();
                var select=new System.Windows.Automation.Peers.TreeViewItemAutomationPeer(node).GetPattern(
                    System.Windows.Automation.Peers.PatternInterface.SelectionItem) as System.Windows.Automation.Provider.ISelectionItemProvider;
                Need(select is not null&&node.IsVisible,"actual visible document selection unavailable");
                select!.Select();node.Focus();
                Program.PumpUntil(()=>Opened(id,owner)&&DocumentNode(id) is {IsSelected:true},"actual document open "+id);
                Console.WriteLine($"LEGAL_TRANSFER_WPF_NAV opened={id} owner={owner}");
            }
            MenuItem OpenTransfer()
            {
                SelectDocument(proof.Main,Source);watched=DocumentNode(proof.Main);menu=null;
                Need(watched?.Tag is DocRow {Kind:"main",Locked:false} row&&row.Id==proof.Main&&row.ObjectId==Source&&
                    row.LegalIdentity?.AgreementId==proof.Legal&&ReferenceEquals(ContextMenuTarget.KeyboardTreeNode(tree),watched),"wrong main context anchor");
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[watched,true,-1d,-1d],null)!;
                watched!.RaiseEvent(args);Need(args.Handled,"actual keyboard tree context route not handled");
                Program.PumpUntil(()=>menu is {IsOpen:true},"legal transfer actual tree menu");
                var item=menu!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MenuCaption));
                Program.PumpUntil(()=>item.IsEnabled,"actual legal transfer menu enabled");
                return item;
            }
            SelectDocument(proof.Main,Source);
            var floor=(SqlWriteFeedCursor)F(main,"ScopedShellCursor")!;
            var basis=Await(SqlServerWorkspace.CaptureOwnedTransferAsync(pin.Connection,pin.Deployment,proof.Main,Source,Destination,floor));
            Need(basis.SourceLegalId==proof.Legal&&basis.Documents.Select(d=>d.Id).SequenceEqual(new long[]{proof.Main,proof.Dop}),"wrong immutable transfer basis");
            var body=$"Перенести приложение и связанные ДС (2 док.) из «{source.Name}» в «{destination.Name}»?\nДоговор: {basis.Legal.Caption}.\nОтменить перенос одной кнопкой нельзя.";

            phase="picker_cancel";DriveTransfer(main,OpenTransfer(),destination,body,choice:null,Idle);
            var afterPickerCancel=ReadGraph(pin);RequireGraph(baseline.Tables,afterPickerCancel.Tables);RequireJournal(proof.Prior,afterPickerCancel.Journal,0);
            phase="default_no";DriveTransfer(main,OpenTransfer(),destination,body,choice:false,Idle);
            var afterNo=ReadGraph(pin);RequireGraph(baseline.Tables,afterNo.Tables);RequireJournal(proof.Prior,afterNo.Journal,0);

            phase="actual_yes";var session=(Guid)F(main,"_legalTransferSession")!;
            Need(session!=Guid.Empty&&proof.Prior.All(j=>j.Session!=session),"actual window session reused setup owner");
            DriveTransfer(main,OpenTransfer(),destination,body,choice:true,Idle);
            Program.PumpUntil(()=>Opened(proof.Main,Destination),"actual transfer automatically opened moved main");
            var j5=ReadGraph(pin);RequireJournal(proof.Prior,j5.Journal,1);
            var native=j5.Journal.Single(j=>proof.Prior.All(p=>p.Operation!=j.Operation));
            Need(native.Session==session&&native.Generated is not null,"actual own generated legal receipt not confirmed");
            var expected=new Transfer(pin.Deployment,basis,native.Operation,session);
            var confirmed=Confirmed(native,expected.Intent,pin);
            var newLegal=SqlWriteGeneratedIds.Decode(native.Generated!,expected.Intent,pin.Deployment,1).Single();
            Need(newLegal>0&&newLegal!=proof.Legal&&Await(expected.ReadConfirmedTargetLegalIdAsync(pin.Connection,session,confirmed,basis.Cursor))==newLegal,
                "generated legal ID/terminal native readback differs");
            RequireEndpoints(pin,proof.Legal,proof.Main,proof.Dop,newLegal);
            RequireFields(proof.MainFields,ReadFields(pin,"contracts",proof.Main),"object_id","agreement_id");
            RequireFields(proof.DopFields,ReadFields(pin,"contracts",proof.Dop),"object_id","agreement_id");
            RequireFields(proof.LegalFields,ReadFields(pin,"agreements",proof.Legal));
            RequireFields(proof.LegalFields,ReadFields(pin,"agreements",newLegal),"id","object_id","created_utc","row_version");
            var foreignAfter=ReadGraph(pin,newLegal,[proof.Main,proof.Dop],proof.AuditMaxAtJ4);
            RequireGraph(proof.Foreign,foreignAfter.Tables);RequireJournal(j5.Journal,foreignAfter.Journal,0);
            Need(j5.Tables["[dbo].[agreements]"].Rows==proof.TablesAtJ4["[dbo].[agreements]"].Rows+1&&
                j5.Tables["[dbo].[contracts]"].Rows==proof.TablesAtJ4["[dbo].[contracts]"].Rows&&
                j5.Tables["[dbo].[change_log]"].Rows==proof.TablesAtJ4["[dbo].[change_log]"].Rows+2,
                "unexpected native transfer row/audit count");
            RequireTransferAudit(pin,proof.AuditMaxAtJ4,proof.Main,proof.Dop);

            phase="both_owners_reopen";
            Need(Doc(proof.Main).LegalIdentity?.AgreementId==newLegal&&Doc(proof.Dop).LegalIdentity?.AgreementId==newLegal&&
                Doc(proof.Dop).BaseContractId==proof.Main&&!((IEnumerable<DocRow>)F(main,"_docs")!).Any(d=>d.ObjectId==Source),
                "published exact owner/child tree mismatch");
            var oldNode=ObjectNode(Source);Need(oldNode is not null,"old legal owner tree missing");
            oldNode!.IsSelected=true;oldNode.BringIntoView();tree.UpdateLayout();
            Program.PumpUntil(()=>Idle()&&oldNode.IsSelected&&F(main,"_displayedObjectId") is int oldId&&oldId==Source&&
                ReferenceEquals(host.Content,main.FindName("ObjectPage")),"reopened source owner object");
            var oldCard=Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(pin.Connection,pin.Deployment,Source,proof.Legal,displayed:j5.Cursor));
            var newCard=Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(pin.Connection,pin.Deployment,Destination,newLegal,displayed:oldCard.ScopedCursor));
            Need(oldCard.SelectedLegal?.Id==proof.Legal&&oldCard.Documents.Count==0&&newCard.SelectedLegal?.Id==newLegal&&
                newCard.Documents.Select(d=>d.Document.Id).Order().SequenceEqual(new[]{proof.Main,proof.Dop}.Order()),
                "source legal card or destination document list did not reopen");
            SelectDocument(proof.Dop,Destination);
            SelectDocument(proof.Main,Destination);
            Need(host.Content is EstimateView final&&!Named<Button>(final,"UndoButton").IsEnabled&&!Named<Button>(final,"RedoButton").IsEnabled,
                "transfer should not invent Undo/Redo");
            var finalGraph=ReadGraph(pin);RequireGraph(j5.Tables,finalGraph.Tables);RequireJournal(j5.Journal,finalGraph.Journal,0);
            Need(!File.Exists(rev.ReportPath),"forbidden global meta.rev");
            main.Close();Need(!main.IsVisible,"clean shell close failed");shell=null;
            Mark(Path.Combine(Root,"wpf-legal-transfer-proof.json"),new{Database,DatabaseId,pin.Deployment,pin.Epoch,proof.Legal,newLegal,
                proof.Main,proof.Dop,Source,Destination,Operation=native.Operation,Session=session,ActualPickerCancel=true,ActualDefaultNo=true,
                ActualYes=true,Journal=5,OriginalAndForeignGraphExact=true,BothOwnersReopened=true,NoUndo=true});
            Console.WriteLine($"LEGAL_TRANSFER_ACTUAL_PASS J4->J5 source={Source} destination={Destination} main={proof.Main} dop={proof.Dop} old_legal={proof.Legal} generated_legal={newLegal} exact_receipt=true old_graph_exact=true picker_cancel=true default_no=true actual_yes=true no_fake_undo=true meta_rev=0");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("LEGAL_TRANSFER_ACTUAL_FAIL phase="+phase+" "+ex);Console.Error.Flush();
            if(File.Exists(WpfAttempt)&&shell is not null&&(F(shell,"_legalTransferBusy") is true||F(shell,"_legalTransferPending") is not null))Environment.Exit(1);
            return 1;
        }
        finally{shell?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;}
    }

    // Only the actual owned exact picker and the owned native exact question
    // are answered. A wrong body, title, process, owner, default or button
    // stops the harness without sending input to an unrelated window.
    private static void DriveTransfer(MainWindow main,MenuItem item,ObjectRow destination,string expectedBody,bool? choice,Func<bool> idle)
    {
        var ownerHandle=new WindowInteropHelper(main).Handle;var ownerThread=GetWindowThreadProcessId(ownerHandle,out var process);
        Need(ownerHandle!=0&&ownerThread!=0&&process==(uint)Environment.ProcessId,"wrong native main owner");
        using var stop=new CancellationTokenSource();
        Task<bool>? watcher=choice.HasValue?Task.Run(()=>AnswerQuestion(ownerThread,ownerHandle,expectedBody,choice.Value,stop.Token)):null;
        bool picked=false;var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            var dialogs=Application.Current.Windows.OfType<Window>().Where(w=>w.IsVisible&&ReferenceEquals(w.Owner,main)&&w.Title==Caption).ToArray();
            if(dialogs.Length==0)return;
            timer.Stop();
            try
            {
                Need(dialogs.Length==1&&!picked,"ambiguous actual transfer picker");
                var dialog=dialogs[0];var picker=CostTabToolbarChecks.Walk<ComboBox>(dialog).Single();
                var confirm=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,CheckCaption));
                var cancel=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel);
                var exact=picker.Items.OfType<ObjectRow>().Single(x=>x.Id==Destination&&x.Name==destination.Name&&!x.Archived);
                Need(picker.SelectedIndex==-1&&!confirm.IsEnabled&&!confirm.IsDefault,
                    "exact explicit destination chooser not admitted");
                picked=true;
                if(choice is null){Click(cancel);return;}
                picker.SelectedItem=exact;
                Need(ReferenceEquals(picker.SelectedItem,exact)&&confirm.IsEnabled,"actual destination selection failed");
                Click(confirm);
            }
            catch(Exception ex){Stop("picker proof failed: "+ex.GetType().Name);}
        };
        timer.Start();
        try
        {
            Click(item);
            Program.PumpUntil(()=>picked&&(watcher is null||watcher.IsCompleted)&&idle(),"actual transfer modal/receipt settled");
            if(watcher is not null)Need(watcher.GetAwaiter().GetResult(),"exact native confirmation not answered");
        }
        finally{timer.Stop();stop.Cancel();}
    }

    private static bool AnswerQuestion(uint ownerThread,nint owner,string body,bool accept,CancellationToken stop)
    {
        var elapsed=Stopwatch.StartNew();
        try
        {
            while(!stop.IsCancellationRequested)
            {
                var dialogs=new HashSet<nint>();
                EnumThreadWindows(ownerThread,(window,_) =>
                {
                    GetWindowThreadProcessId(window,out var process);
                    if(process==(uint)Environment.ProcessId&&IsWindowVisible(window)&&GetWindow(window,4)==owner&&
                        Class(window)=="#32770"&&WindowText(window)==Caption)dialogs.Add(window);
                    return true;
                },0);
                if(dialogs.Count>1)Stop("ambiguous native transfer questions");
                if(dialogs.Count==1)
                {
                    var window=dialogs.Single();var texts=new List<string>();
                    EnumChildWindows(window,(control,_)=>{if(IsWindowVisible(control)&&Class(control)=="Static")texts.Add(WindowText(control));return true;},0);
                    var yes=GetDlgItem(window,6);var no=GetDlgItem(window,7);
                    // DM_GETDEFID, low word IDNO. Read only; the affirmative
                    // action itself is the exact real native IDYES command.
                    var defaultId=SendMessage(window,0x0400,0,0).ToInt64();
                    static string Normalize(string s)=>s.Replace("\r\n","\n",StringComparison.Ordinal);
                    Need(texts.Any(text=>Normalize(text)==body)&&yes!=0&&no!=0&&Class(yes)=="Button"&&Class(no)=="Button"&&
                        IsWindowVisible(yes)&&IsWindowVisible(no)&&IsWindowEnabled(yes)&&IsWindowEnabled(no)&&
                        (defaultId&0xffff)==7,"native question body/buttons/default No proof failed");
                    Need(PostMessage(window,0x111,accept?6:7,accept?yes:no),"native own response not delivered");
                    return true;
                }
                if(elapsed.Elapsed>TimeSpan.FromSeconds(60))Stop("exact native question timed out");
                Thread.Sleep(20);
            }
        }
        catch(Exception ex){Stop("native exact question proof failed: "+ex.GetType().Name);}
        return false;
    }

    private static string Class(nint window){var b=new StringBuilder(128);GetClassName(window,b,b.Capacity);return b.ToString();}
    private static string WindowText(nint window){var b=new StringBuilder(4096);GetWindowText(window,b,b.Capacity);return b.ToString();}
    private delegate bool Visitor(nint window,nint state);
    [DllImport("user32.dll")]private static extern bool EnumThreadWindows(uint thread,Visitor visitor,nint state);
    [DllImport("user32.dll")]private static extern bool EnumChildWindows(nint window,Visitor visitor,nint state);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint window,out uint process);
    [DllImport("user32.dll")]private static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")]private static extern nint GetDlgItem(nint window,int id);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll")]private static extern bool PostMessage(nint window,uint message,nint wparam,nint lparam);
    [DllImport("user32.dll")]private static extern nint SendMessage(nint window,uint message,nint wparam,nint lparam);
}
