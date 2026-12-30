using System.Data;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using DateCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlAgreementDateCommand;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaOwnedLegalTransferChecks
{
    // One exact fresh DATE scenario. Reuse the previously accepted legal
    // startup, native graph, real tree, modal controls and receipt decoder.
    // No direct business DML and no private editor method invocation.
    internal static int RunDate(string manifest)
    {
        SelectDateFixture(manifest);
        Application? app=null;MainWindow? shell=null;string phase="preflight";
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        using var timeout=new System.Threading.Timer(_=>Stop("DATE timeout phase="+phase),null,TimeSpan.FromSeconds(245),Timeout.InfiniteTimeSpan);
        try
        {
            var pin=ReadPin(manifest);var proof=LoadSetup(pin);
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                pin.Connection,pin.Deployment,pin.Epoch,default,pin.ContractVersion));
            using var rev=SqlStrictMetaRevGuard.BeginOwned(pin.Connection,pin.Deployment);
            var baseline=ReadGraph(pin);RequireGraph(proof.TablesAtJ4,baseline.Tables);RequireJournal(proof.Prior,baseline.Journal,0);
            Need(baseline.AuditMax==proof.AuditMaxAtJ4,"DATE J4 audit boundary changed");
            RequireEndpoints(pin,proof.Legal,proof.Main,proof.Dop);
            RequireFields(proof.MainFields,ReadFields(pin,"contracts",proof.Main));
            RequireFields(proof.DopFields,ReadFields(pin,"contracts",proof.Dop));
            RequireFields(proof.LegalFields,ReadFields(pin,"agreements",proof.Legal));
            var original=lease.Documents.Where(d=>d.Id==proof.Main||d.Id==proof.Dop).ToDictionary(d=>d.Id);
            Need(original.Count==2&&original.Values.All(d=>d.ObjectId==Source&&d.LegalIdentity is {ActiveCard:true} legal&&
                legal.AgreementId==proof.Legal&&SqlServerAgreements.Date(legal.Date)==SqlServerAgreements.Date(Day))&&!lease.Documents.Any(d=>d.ObjectId==Destination),
                "same pristine native linked MAIN and direct DOP required");
            var directory=Path.Combine(Root,"profile-legal-date-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);EstimateUiSettings.CheckProfileDirectory=directory;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            Mark(WpfAttempt,new{Database,DatabaseId,pin.Deployment,pin.Epoch,proof.Legal,proof.Main,proof.Dop,Source,Destination,
                StartedUtc=DateTime.UtcNow});
            app=Program.CreateApplication();GridEditInteraction.Install();
            var main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};shell=main;
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(directory,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();var initialization=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>initialization.IsCompleted,"DATE actual workspace");Need(initialization.GetAwaiter().GetResult(),"DATE workspace startup refused");
            main.Activate();Named<RadioButton>(main,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(main,"NavigationTree");var host=Named<ContentControl>(main,"PageHost");
            bool Idle()=>F(main,"_objectCardTransitionPending") is false&&F(main,"_startupClosed") is false;
            TreeViewItem? ObjectNode()=>((Dictionary<int,TreeViewItem>)F(main,"_objectNodes")!).GetValueOrDefault(Source);
            TreeViewItem? DocumentNode(int id)=>((Dictionary<int,TreeViewItem>)F(main,"_documentNodes")!).GetValueOrDefault(id);
            DocRow Doc(int id)=>((IEnumerable<DocRow>)F(main,"_docs")!).Single(d=>d.Id==id);
            bool CurrentDocument(DocRow doc,string date)=>original.TryGetValue(doc.Id,out var prior)&&
                doc.ObjectId==Source&&doc.Kind==prior.Kind&&doc.Date==prior.Date&&doc.Number==prior.Number&&
                doc.BaseContractId==prior.BaseContractId&&doc.LegalIdentity is {ActiveCard:true} link&&
                link.AgreementId==proof.Legal&&SqlServerAgreements.Date(link.Date)==SqlServerAgreements.Date(date)&&link.Number==LegalNumber&&link.CompanyId==Company;
            void ExpandParents(TreeViewItem node)
            {
                for(var parent=ItemsControl.ItemsControlFromItemContainer(node) as TreeViewItem;parent is not null;
                    parent=ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem)
                    if(!parent.IsExpanded)parent.IsExpanded=true;
            }
            void Select(TreeViewItem node)
            {
                ExpandParents(node);node.BringIntoView();tree.UpdateLayout();
                var provider=new TreeViewItemAutomationPeer(node).GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
                Need(provider is not null&&node.IsVisible,"actual visible tree selection unavailable");
                provider!.Select();node.Focus();
            }
            void SelectOwner()
            {
                Program.PumpUntil(()=>Idle()&&Equals(F(main,"CurrentMode"),NavigationMode.Contracts)&&ObjectNode() is not null,"actual DATE owner branch");
                var node=ObjectNode()!;
                Need(node.Tag is ObjectRow {Archived:false,HasActiveLegalCard:true} row&&row.Id==Source,"actual DATE legal owner hidden");
                Select(node);
                var button=Named<Button>(main,"ObjectPropertiesButton");
                Program.PumpUntil(()=>Idle()&&ObjectNode() is {IsSelected:true}&&F(main,"_displayedObjectId") is int owner&&owner==Source&&
                    ReferenceEquals(host.Content,main.FindName("ObjectPage"))&&button.IsLoaded&&button.IsVisible&&button.IsEnabled,
                    "actual DATE owner card");
            }
            void SelectDocument(int id,string date)
            {
                Program.PumpUntil(()=>Idle()&&ObjectNode() is not null,"DATE document owner branch");
                var branch=ObjectNode()!;ExpandParents(branch);branch.IsExpanded=true;branch.BringIntoView();tree.UpdateLayout();
                Program.PumpUntil(()=>Idle()&&DocumentNode(id) is not null,"DATE expanded document "+id);
                var node=DocumentNode(id)!;Need(node.Tag is DocRow shown&&CurrentDocument(shown,date),"actual DATE tree link/physical document differs");
                Select(node);
                Program.PumpUntil(()=>Idle()&&F(main,"_openDocumentId") is int selected&&selected==id&&host.Content is EstimateView page&&
                    page.CanTransferDocument&&F(page,"_estimate") is EstimateDocument doc&&doc.ContractId==id&&
                    F(page,"_doc") is DocRow metadata&&CurrentDocument(metadata,date)&&DocumentNode(id) is {IsSelected:true},
                    "DATE actual current document reopen "+id);
                Console.WriteLine($"LEGAL_DATE_WPF_NAV actual_open={id} owner={Source} real_legal_date={date} raw_document_date_unchanged=true");
            }
            SqlServerWorkspace.AgreementCardSnapshot? Snapshot(AgreementCardView page)=>F(page,"_snapshot") as SqlServerWorkspace.AgreementCardSnapshot;
            bool CardIdle(AgreementCardView page)=>page.IsLoaded&&F(page,"_loadingCard") is false&&F(page,"_saving") is false&&
                F(page,"_ownedDateRead") is null&&F(page,"_ownedLegalCreatePending") is null&&F(page,"_pendingPdf") is null;
            bool VisibleCard(AgreementCardView page,string date)=>CardIdle(page)&&Snapshot(page) is { } snapshot&&
                snapshot.LegalEnabled&&!snapshot.RequiresLegalSelection&&snapshot.LegalCards.Count==1&&
                snapshot.SelectedLegal is { } legal&&legal.Id==proof.Legal&&legal.ObjectId==Source&&legal.Number==LegalNumber&&
                legal.Date==date&&legal.CompanyId==Company&&snapshot.ScopedCursor?.IsCompletedContinuationOf(baseline.Cursor)==true&&
                snapshot.Documents.Select(d=>d.Document.Id).Order().SequenceEqual(new[]{proof.Main,proof.Dop}.Order())&&
                Equals(Named<ComboBox>(page,"LegalSelector").SelectedValue,proof.Legal)&&
                Named<TextBox>(page,"AgreementNumberBox").Text==LegalNumber&&Named<TextBox>(page,"AgreementDateBox").Text==date;
            void TextValue(TextBox box,string value)
            {
                Need(box.IsVisible&&box.IsEnabled&&!box.IsReadOnly,"actual DATE text editor is not writable");
                var provider=new TextBoxAutomationPeer(box).GetPattern(PatternInterface.Value) as IValueProvider;
                Need(provider is not null&&!provider.IsReadOnly,"actual DATE value pattern unavailable");
                provider!.SetValue(value);Need(box.Text==value,"actual DATE text entry not reflected");
            }
            void OpenCard(string date,Action<AgreementCardView> drive)
            {
                SelectOwner();var entry=Named<Button>(main,"ObjectPropertiesButton");
                bool verified=false,closed=false;Window? exactWindow=null;Exception? failure=null;
                var clock=Stopwatch.StartNew();
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_) =>
                {
                    if(closed){timer.Stop();return;}
                    if(clock.Elapsed>TimeSpan.FromSeconds(45)){timer.Stop();Stop("DATE actual legal modal timeout phase="+phase);return;}
                    var windows=Application.Current.Windows.OfType<Window>().Where(w=>ReferenceEquals(w.Owner,main)&&w.IsVisible&&w.Content is AgreementCardView).ToArray();
                    if(windows.Length==0)return;
                    try
                    {
                        Need(windows.Length==1&&windows[0].Title=="Реквизиты договора","unexpected actual DATE modal");
                        var modal=windows[0];if(exactWindow is null){exactWindow=modal;modal.Closed+=(_,_)=>closed=true;}
                        Need(ReferenceEquals(exactWindow,modal),"replacement DATE owner modal");
                        var page=(AgreementCardView)modal.Content;if(!VisibleCard(page,date))return;
                        // Stop the modal watcher while pumping asynchronous UI
                        // operations. A nested Dispatcher frame cannot repeat a click.
                        timer.Stop();drive(page);Need(CardIdle(page),"DATE card still unsettled");
                        var back=CostTabToolbarChecks.Walk<Button>(page).Single(b=>b.IsVisible&&Equals(b.Content,"К карточке договора"));
                        Need(back.IsEnabled,"actual DATE Back unavailable");verified=true;Click(back);
                    }
                    catch(Exception ex){failure=ex;timer.Stop();Stop("DATE modal failure phase="+phase+" "+ex.GetType().Name);}
                };
                timer.Start();
                try{Click(entry);Program.PumpUntil(()=>verified&&closed&&Idle(),"actual DATE modal return");}
                finally{timer.Stop();}
                Need(failure is null&&verified&&closed&&exactWindow is {IsVisible:false},"actual DATE modal did not close");
            }
            var prior=baseline;var previousVersion=proof.LegalFields["row_version"];Guid? session=null;var operations=new List<Guid>();
            void RequireStep(AgreementCardView page,string expected,string oldDate,int step,bool redo)
            {
                Program.PumpUntil(()=>VisibleCard(page,expected)&&F(page,"_dateUndo") is not null&&
                    Named<Button>(page,"UndoAddressButton") is {IsVisible:true,IsEnabled:true},"actual DATE acknowledgement J"+step);
                var history=F(page,"_dateUndo")!;var own=(Guid)F(page,"_legalCreateSession")!;
                Need(own!=Guid.Empty&&proof.Prior.All(j=>j.Session!=own)&&(!session.HasValue||session.Value==own),"DATE modal receipt owner differs");
                session=own;
                Need(F(history,"Command") is DateCommand&&F(history,"Result") is SqlWriteExecutionResult&&
                    F(history,"Redo") is bool canRedo&&canRedo==redo,"actual DATE history step or direction differs");
                var command=(DateCommand)F(history,"Command")!;var ack=(SqlWriteExecutionResult)F(history,"Result")!;
                Need(!ack.AlreadyRecorded,"DATE history unexpectedly replayed");
                var actual=ReadGraph(pin);RequireJournal(prior.Journal,actual.Journal,1);
                var row=actual.Journal.Single(j=>!prior.Journal.Any(old=>old.Operation==j.Operation));
                Need(row.Operation==command.Intent.OperationId&&row.Session==own&&row.Generated is null&&command.Kind==DateCommand.FixtureKind,
                    "DATE receipt has incorrect operation/owner or generated identity");
                var acknowledged=SqlWriteReceipt.RequireConfirmed(own,command.Intent,ack);
                var durable=SqlWriteReceipt.RequireConfirmed(own,command.Intent,Confirmed(row,command.Intent,pin));
                var change=durable.Changes.Single();Need(acknowledged.Changes.SequenceEqual(durable.Changes)&&
                    change.Target==new SqlWriteTarget(SqlWriteEntity.Agreement,proof.Legal,"agreement_date")&&
                    change.Before.MatchesNative(SqlServerAgreements.Date(oldDate))&&change.After.MatchesNative(SqlServerAgreements.Date(expected)),
                    "wrong exact durable native DATE CAS transition");
                Need(actual.Journal.Length==step&&actual.Tables["[dbo].[agreements]"].Rows==proof.TablesAtJ4["[dbo].[agreements]"].Rows&&
                    actual.Tables["[dbo].[contracts]"].Rows==proof.TablesAtJ4["[dbo].[contracts]"].Rows&&
                    actual.Tables["[dbo].[change_log]"].Rows==proof.TablesAtJ4["[dbo].[change_log]"].Rows+step-4,
                    "DATE generated extra business rows or wrong audit count");
                RequireEndpoints(pin,proof.Legal,proof.Main,proof.Dop);
                RequireFields(proof.MainFields,ReadFields(pin,"contracts",proof.Main));
                RequireFields(proof.DopFields,ReadFields(pin,"contracts",proof.Dop));
                var legal=ReadFields(pin,"agreements",proof.Legal);
                RequireFields(proof.LegalFields,legal,"agreement_date","row_version");
                Need(legal["row_version"]!=previousVersion&&
                    (expected==Day?legal["agreement_date"]==proof.LegalFields["agreement_date"]:legal["agreement_date"]!=proof.LegalFields["agreement_date"]),
                    "DATE native column/hash/rowversion did not advance exactly");
                RequireNativeDate(pin,proof.Legal,expected);
                previousVersion=legal["row_version"];
                var foreign=ReadGraph(pin,proof.Legal,[proof.Main,proof.Dop],proof.AuditMaxAtJ4);
                RequireGraph(proof.Foreign,foreign.Tables);RequireJournal(actual.Journal,foreign.Journal,0);
                RequireDateAudit(pin,proof.AuditMaxAtJ4,step-4);
                var undo=Named<Button>(page,"UndoAddressButton");
                Need(Equals(undo.Content,redo?"Повторить изменение даты":"Отменить изменение даты"),"actual DATE history caption/direction differs");
                prior=actual;operations.Add(row.Operation);
                Console.WriteLine($"LEGAL_DATE_ACTUAL_STEP J{step} operation={row.Operation:D} owner={own:D} old={oldDate} new={expected} real_button=true exact_receipt=true native_graph_exact=true redo_available={redo}");
            }

            phase="actual_date_edit";
            OpenCard(Day,page=>
            {
                var box=Named<TextBox>(page,"AgreementDateBox");
                Need(box.IsReadOnly,"DATE opened writable without action-specific proof");
                box.Focus();var source=PresentationSource.FromVisual(box)??throw new InvalidOperationException("actual DATE keyboard surface missing");
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.F2){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                box.RaiseEvent(key);
                Program.PumpUntil(()=>CardIdle(page)&&!box.IsReadOnly&&F(page,"_ownedDateEditor") is not null,"actual DATE F2 eligibility");
                Need(key.Handled&&Named<Button>(page,"SaveButton").IsEnabled,"actual DATE eligibility or Save missing");
                phase="noop";
                TextValue(box,"2026-12-30");Click(Named<Button>(page,"SaveButton"));
                Program.PumpUntil(()=>VisibleCard(page,Day)&&!box.IsReadOnly,"actual native DATE no-op normalized");
                var unchanged=ReadGraph(pin);RequireGraph(baseline.Tables,unchanged.Tables);RequireJournal(proof.Prior,unchanged.Journal,0);
                Need(F(page,"_dateUndo") is null&&F(page,"_dateNavigation") is null,"no-op created DATE history/refresh");
                Console.WriteLine("LEGAL_DATE_ACTUAL_NOOP J4 native_equal=true no_receipt=true");
                phase="save";TextValue(box,ChangedDate);Click(Named<Button>(page,"SaveButton"));
                RequireStep(page,ChangedDate,Day,5,false);
                phase="undo";Click(Named<Button>(page,"UndoAddressButton"));RequireStep(page,Day,ChangedDate,6,true);
                phase="redo";Click(Named<Button>(page,"UndoAddressButton"));RequireStep(page,ChangedDate,Day,7,false);
            });
            phase="canonical_reopen";
            Program.PumpUntil(()=>Idle()&&original.Keys.All(id=>CurrentDocument(Doc(id),ChangedDate)),
                "DATE canonical affected owner navigation after confirmed modal");
            OpenCard(ChangedDate,_=>{}); // actual fresh legal-card reopen, no additional Save
            SelectDocument(proof.Dop,ChangedDate);SelectDocument(proof.Main,ChangedDate);
            var final=ReadGraph(pin);RequireGraph(prior.Tables,final.Tables);RequireJournal(prior.Journal,final.Journal,0);
            Need(!File.Exists(rev.ReportPath),"forbidden global meta.rev");
            main.Close();Need(!main.IsVisible,"DATE clean shell close failed");shell=null;
            Mark(Path.Combine(Root,"wpf-legal-date-proof.json"),new{Database,DatabaseId,pin.Deployment,pin.Epoch,proof.Legal,
                proof.Main,proof.Dop,Source,Session=session,Operations=operations,Journal=7,NoOp=true,ActualSave=true,ActualUndo=true,
                ActualRedo=true,CanonicalOwnerAndBothDocumentsReopened=true,RawDocumentDatesAndForeignNativeGraphExact=true});
            Console.WriteLine($"LEGAL_DATE_ACTUAL_PASS J4->J7 legal={proof.Legal} main={proof.Main} dop={proof.Dop} noop=true save=true undo=true redo=true actual_reopen=true raw_dates_unchanged=true foreign_graph_exact=true meta_rev=0");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("LEGAL_DATE_ACTUAL_FAIL phase="+phase+" "+ex);Console.Error.Flush();
            if(File.Exists(WpfAttempt)&&Application.Current?.Windows.OfType<Window>().Any(w=>w.IsVisible&&w.Content is AgreementCardView card&&
                (F(card,"_saving") is true||F(card,"_ownedLegalCreatePending") is not null))==true)Environment.Exit(1);
            return 1;
        }
        finally{shell?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;}
    }

    private static void RequireNativeDate(Pin pin,long legal,string expected)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);RequireIdentity(conn,tx,pin);
        using var q=new SqlCommand("SELECT agreement_date FROM dbo.agreements WHERE id=@id AND object_id=@owner AND archived=0",conn,tx);
        q.Parameters.AddWithValue("@id",legal);q.Parameters.AddWithValue("@owner",Source);
        using var r=q.ExecuteReader();
        Need(r.Read()&&r.GetDataTypeName(0)=="date"&&r.GetValue(0) is DateTime value&&value==SqlServerAgreements.Date(expected)&&
            DateCommand.IsNativeDate(value)&&!r.Read()&&!r.NextResult(),"native legal DATE value/type differs");
        r.Close();tx.Commit();
    }

    private static void RequireDateAudit(Pin pin,long boundary,int count)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(pin.Connection,pin.Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);RequireIdentity(conn,tx,pin);
        using var q=new SqlCommand("SELECT entity,entity_id,action,contract_id,object_id FROM dbo.change_log WHERE id>@last ORDER BY id",conn,tx);
        q.Parameters.AddWithValue("@last",boundary);
        using var r=q.ExecuteReader();
        for(int i=0;i<count;i++)
            Need(r.Read()&&r.GetString(0)=="object"&&SqlInteger.ReadInt64(r,1)==Source&&r.GetString(2)=="ks_requisites"&&
                r.IsDBNull(3)&&SqlInteger.ReadInt64(r,4)==Source,"wrong DATE audit subject/owner");
        Need(!r.Read()&&!r.NextResult(),"unexpected additional DATE audit");r.Close();tx.Commit();
    }
}
