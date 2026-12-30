using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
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
    {
        Need(button.IsEnabled&&button.IsVisible,"actual dialog action disabled");
        var invoke=new System.Windows.Automation.Peers.ButtonAutomationPeer(button).GetPattern(
            System.Windows.Automation.Peers.PatternInterface.Invoke) as System.Windows.Automation.Provider.IInvokeProvider;
        Need(invoke is not null,"actual dialog button invocation unavailable");invoke!.Invoke();
    }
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
            // Both actual owner branches must be selectable from Contracts. Open
            // the normal Requisites modal, verify the mounted legal snapshot and
            // visible source table, and use its actual Back action without saving.
            void ReopenOwnerCard(int owner,long legalId,int[] documents)
            {
                Program.PumpUntil(()=>Idle()&&Equals(F(main,"CurrentMode"),NavigationMode.Contracts)&&ObjectNode(owner) is not null,
                    "actual legal owner branch "+owner);
                var node=ObjectNode(owner)!;
                Need(node.Tag is ObjectRow {Archived:false,HasActiveLegalCard:true} row&&row.Id==owner,
                    "exact active legal owner is not visible in Contracts");
                ExpandParents(node);node.BringIntoView();tree.UpdateLayout();
                var select=new System.Windows.Automation.Peers.TreeViewItemAutomationPeer(node).GetPattern(
                    System.Windows.Automation.Peers.PatternInterface.SelectionItem) as System.Windows.Automation.Provider.ISelectionItemProvider;
                Need(select is not null&&node.IsVisible,"actual owner branch selection unavailable");
                select!.Select();node.Focus();
                var entry=Named<Button>(main,"ObjectPropertiesButton");
                Program.PumpUntil(()=>Idle()&&node.IsSelected&&F(main,"_displayedObjectId") is int selected&&selected==owner&&
                    ReferenceEquals(host.Content,main.FindName("ObjectPage"))&&entry.IsLoaded&&entry.IsVisible&&entry.IsEnabled,
                    "actual legal owner properties "+owner);
                Window? exactWindow=null;bool verified=false,closed=false;Exception? failure=null;
                var clock=Stopwatch.StartNew();
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_) =>
                {
                    if(closed){timer.Stop();return;}
                    if(clock.Elapsed>TimeSpan.FromSeconds(35))Stop("actual legal owner card reopen timed out "+owner);
                    var windows=Application.Current.Windows.OfType<Window>().Where(w=>ReferenceEquals(w.Owner,main)&&
                        w.IsVisible&&w.Content is AgreementCardView).ToArray();
                    if(windows.Length==0)return;
                    try
                    {
                        Need(windows.Length==1&&windows[0].Title=="Реквизиты договора",
                            "unexpected legal owner modal");
                        var modal=windows[0];
                        if(exactWindow is null){exactWindow=modal;modal.Closed+=(_,_)=>closed=true;}
                        Need(ReferenceEquals(exactWindow,modal),"replacement legal owner modal");
                        if(verified)return;
                        if(modal.Content is not AgreementCardView page||!page.IsLoaded||F(page,"_loadingCard") is true||
                            F(page,"_snapshot") is not SqlServerWorkspace.AgreementCardSnapshot snapshot)return;
                        var legal=snapshot.SelectedLegal??throw new InvalidOperationException("Actual selected legal card absent");
                        Need(snapshot.LegalEnabled&&!snapshot.RequiresLegalSelection&&snapshot.LegalCards.Count==1&&
                            legal.Id==legalId&&legal.ObjectId==owner&&legal.CompanyId==Company&&legal.Number==LegalNumber&&
                            snapshot.ScopedCursor?.IsCompletedContinuationOf(j5.Cursor)==true&&F(page,"_saving") is false&&
                            F(page,"_pendingPdf") is null&&F(page,"_ownedLegalCreatePending") is null&&
                            typeof(AgreementCardView).GetMethod("HasUnsavedOwnedSubject",Members)!.Invoke(page,[snapshot]) is false,
                            "actual legal modal did not reopen exact native owner/card");
                        Need(Equals(Named<ComboBox>(page,"LegalSelector").SelectedValue,legalId)&&
                            Named<TextBox>(page,"AgreementNumberBox").Text==legal.Number&&
                            snapshot.Documents.Select(d=>d.Document.Id).Order().SequenceEqual(documents.Order())&&
                            Named<DataGrid>(page,"SourceGrid").Items.OfType<SqlServerWorkspace.AgreementCardDocument>()
                                .Select(d=>d.Document.Id).Order().SequenceEqual(documents.Order()),
                            "mounted legal number or visible application list differs");
                        var back=CostTabToolbarChecks.Walk<Button>(page).Single(b=>b.IsVisible&&
                            Equals(b.Content,"К карточке договора"));
                        Need(back.IsEnabled,"actual card Back unavailable");verified=true;
                        Click(back);
                    }
                    catch(Exception ex){failure=ex;timer.Stop();Stop("exact legal owner card proof failed "+owner+" "+ex.GetType().Name);}
                };
                timer.Start();
                try
                {
                    Click(entry);
                    Program.PumpUntil(()=>verified&&closed&&Idle(),"actual legal owner modal closed "+owner);
                }
                finally{timer.Stop();}
                Need(failure is null&&verified&&closed&&exactWindow is {IsVisible:false}&&node.IsSelected&&
                    F(main,"_displayedObjectId") is int shown&&shown==owner&&ReferenceEquals(host.Content,main.FindName("ObjectPage")),
                    "actual legal owner did not safely return from read-only reopen");
                Console.WriteLine($"LEGAL_TRANSFER_WPF_CARD owner={owner} legal={legalId} actual_visible=true actual_documents={documents.Length} actual_back_closed=true");
            }
            ReopenOwnerCard(Source,proof.Legal,[]);
            ReopenOwnerCard(Destination,newLegal,[proof.Main,proof.Dop]);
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
                ActualYes=true,Journal=5,OriginalAndForeignGraphExact=true,BothOwnersReopened=true,ActualLegalOwnerModals=true,NoUndo=true});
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

    // StyledMessageBox is the application's real WPF Window. Both the picker
    // and the question use actual ButtonAutomationPeer invocation (IsCancel
    // has no explicit Click handler). Prove each owned Window closed before
    // reporting a successful gesture, never answer a foreign modal.
    private static void DriveTransfer(MainWindow main,MenuItem item,ObjectRow destination,string expectedBody,bool? choice,Func<bool> idle)
    {
        var known=Application.Current.Windows.OfType<Window>().ToHashSet();
        var elapsed=Stopwatch.StartNew();Window? pickerWindow=null,questionWindow=null;
        bool pickerInvoked=false,pickerClosed=false,answerInvoked=false,questionClosed=false;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            try
            {
                if(pickerInvoked&&!pickerClosed)
                {
                    if(pickerWindow!.IsVisible)
                    {
                        if(elapsed.Elapsed>TimeSpan.FromSeconds(60))Stop("actual destination picker did not close after invoke");
                        return;
                    }
                    pickerClosed=true;
                    Console.WriteLine(choice is null?"LEGAL_TRANSFER_WPF_PICKER actual_cancel_closed=true":
                        $"LEGAL_TRANSFER_WPF_PICKER target={Destination} actual_check_closed=true");
                    if(choice is null){timer.Stop();return;}
                }
                if(answerInvoked&&!questionClosed)
                {
                    if(questionWindow!.IsVisible)return; // after Yes, do not interrupt a possible submission
                    questionClosed=true;timer.Stop();
                    Console.WriteLine($"LEGAL_TRANSFER_WPF_QUESTION exact_body=true default_no=true actual_yes={choice!.Value} closed=true");
                    return;
                }
                if(elapsed.Elapsed>TimeSpan.FromSeconds(60))Stop(pickerClosed?"exact WPF question timed out":"exact WPF destination picker timed out");
                var dialogs=Application.Current.Windows.OfType<Window>().Where(w=>!known.Contains(w)&&
                    !ReferenceEquals(w,pickerWindow)&&!ReferenceEquals(w,questionWindow)&&w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,main)).ToArray();
                if(dialogs.Length==0)return;
                Need(dialogs.Length==1,"ambiguous actual transfer modal");
                var dialog=dialogs[0];Need(dialog.GetType()==typeof(Window)&&dialog.Title==Caption,"unexpected actual transfer modal");
                var controls=CostTabToolbarChecks.Walk<Button>(dialog).Where(b=>b.IsVisible).ToArray();
                var combos=CostTabToolbarChecks.Walk<ComboBox>(dialog).Where(c=>c.IsVisible).ToArray();
                string SafeButton(Button b)=>b.Content is string text&&text is "Да" or "Нет" or "Отмена" or "Проверить"?text:"other";
                Console.WriteLine($"LEGAL_TRANSFER_WPF_MODAL owned_caption=true combos={combos.Length} buttons={string.Join(",",controls.Select(b=>$"{SafeButton(b)}:{b.IsEnabled}:{b.IsDefault}"))}");
                if(!pickerInvoked)
                {
                    Need(combos.Length==1,"actual destination picker missing");var picker=combos[0];
                    var confirm=controls.Single(b=>Equals(b.Content,CheckCaption));var cancel=controls.Single(b=>b.IsCancel);
                    var exact=picker.Items.OfType<ObjectRow>().Single(x=>x.Id==Destination&&x.Name==destination.Name&&!x.Archived);
                    Need(picker.SelectedIndex==-1&&!confirm.IsEnabled&&!confirm.IsDefault&&cancel.IsEnabled,
                        "exact explicit destination chooser not admitted");
                    pickerInvoked=true;pickerWindow=dialog;
                    if(choice is null){Click(cancel);return;}
                    picker.SelectedItem=exact;
                    Need(ReferenceEquals(picker.SelectedItem,exact)&&confirm.IsEnabled,"actual destination selection failed");
                    Click(confirm);return;
                }
                Need(pickerClosed&&choice.HasValue&&combos.Length==0&&controls.Length==2,
                    "actual styled question control set differs");
                var texts=CostTabToolbarChecks.Walk<TextBlock>(dialog).Where(t=>t.IsVisible).Select(t=>t.Text).ToArray();
                static string Normalize(string s)=>s.Replace("\r\n","\n",StringComparison.Ordinal);
                var no=controls.Single(b=>Equals(b.Content,"Нет"));var yes=controls.Single(b=>Equals(b.Content,"Да"));
                var exactBody=texts.Count(t=>Normalize(t)==Normalize(expectedBody))==1;
                Console.WriteLine($"LEGAL_TRANSFER_WPF_QUESTION observed_exact_body={exactBody} default_no={no.IsDefault&&!yes.IsDefault}");
                Need(exactBody&&no.IsDefault&&!yes.IsDefault&&no.IsEnabled&&yes.IsEnabled,"exact styled question body/buttons/default No proof failed");
                answerInvoked=true;questionWindow=dialog;Click(choice.Value?yes:no);
            }
            catch(Exception ex){if(!answerInvoked)Stop("actual styled modal proof failed: "+ex.GetType().Name);else Console.Error.WriteLine("LEGAL_TRANSFER_WPF_POST_INVOKE "+ex.GetType().Name);}
        };
        timer.Start();
        try
        {
            Click(item);
            Program.PumpUntil(()=>pickerClosed&&(!choice.HasValue||questionClosed)&&idle(),"actual transfer modal/receipt settled");
            Need(pickerClosed&&(!choice.HasValue||questionClosed),"exact actual styled transfer prompt did not close");
        }
        finally{timer.Stop();}
    }
}