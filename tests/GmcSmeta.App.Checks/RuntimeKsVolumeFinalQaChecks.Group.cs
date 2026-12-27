using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static partial class RuntimeKsVolumeFinalQaChecks
{
    // Independently exercise the actual saved group card, not the act editor
    // export or an in-memory synthetic group. No group edits or external viewer.
    internal static int RunGroup(string manifestPath)=>RunGroupCore(manifestPath,requisitesOnly:false);
    internal static int RunGroupRequisites(string manifestPath)=>RunGroupCore(manifestPath,requisitesOnly:true);
    private static int RunGroupCore(string manifestPath,bool requisitesOnly)
    {
        Application? app=null;Window? host=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed disposable group copy only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");Need(!File.Exists(marker),"consumed mutation fixture");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&doc.Positions==PositionCount&&doc.LegalIdentity?.AgreementId==Agreement,"exact legal group owner differs");
            var baseline=Read(cs,lease.Nonce);Need(baseline.Journal==0&&baseline.Lines==LineCount&&baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before),"native baseline not pristine");
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-group-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);EstimateUiSettings.CheckProfileDirectory=scratch;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();var workspace=new ContractActsWorkspace();
            host=new Window{Content=workspace,Width=1250,Height=820,ShowInTaskbar=false};host.Show();host.Activate();
            var binding=new ContractActsWorkspace.ProgressExportBinding(doc,doc.Title,lease.Cursor);
            workspace.BindOwnedKs2(cs,lease.Nonce,Document,doc.Title,lease.Cursor,()=>binding);
            var editor=(ActsEditorView)workspace.FindName("EmbeddedEditor");
            Program.PumpUntil(()=>host.IsActive&&editor.CanNavigateWorkspace&&editor.ScopedReadCursor is {IsPartial:false}&&
                M(workspace,"_allActs") is AllContractActsWindow loadedOverview&&!loadedOverview.IsBusy&&M(loadedOverview,"CanUseTree") is true,"actual native KS tree ready");
            var overview=(AllContractActsWindow)M(workspace,"_allActs")!;var tree=(TreeView)overview.FindName("ActsTree");
            if(!tree.IsVisible)
            {
                var toggle=(ToggleButton)workspace.FindName("WorkspaceTreeToggle");Need(toggle.IsVisible&&toggle.IsEnabled,"real tree toggle unavailable");
                ((IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
                Program.PumpUntil(()=>tree.IsVisible,"real tree shown");
            }
            var scope=(SqlServerKsContractScope.Scope)M(overview,"_scope")!;
            Console.WriteLine($"FINAL_KS_GROUP_INVENTORY owner={scope.SelectedDocumentId} agreement={scope.LegalAgreementId} docs={string.Join(",",scope.Documents.Select(d=>d.Id))} acts={scope.Acts.Count} local={string.Join(";",scope.Acts.Where(a=>a.ContractId==Document).OrderBy(a=>a.Id).Select(a=>$"{a.Id}/{a.Signed}/{a.Lines}"))}");
            // The all-report export count is not the overview's legal member
            // count. Prove actual complete legal scope independently instead.
            Need(scope.SelectedDocumentId==Document&&scope.LegalAgreementId==Agreement&&scope.Acts.Where(a=>a.ContractId==Document).Select(a=>(a.Id,a.Signed,a.Lines)).OrderBy(v=>v.Id).SequenceEqual(
                new (long,bool,int)[]{(1,true,192),(3,true,119),(5,true,24),(6,false,547),(10054,false,147)}),"exact native local group inventory differs");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                var independent=SqlServerKsContractScope.Read(conn,Document,32,default,tx,requireOverview:true);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&scope.Storage is not null&&scope.Storage==independent.Storage&&
                    SqlServerKsContractScope.MatchesGroupWrite(scope,independent),"displayed legal group inventory differs from independent complete native scope");
                tx.Commit();
            }
            var group5=tree.Items.OfType<Ks3GroupVm>().Single(g=>g.Acts.Any(a=>a.Info.ContractId==Document&&a.Id==5));
            var group1=requisitesOnly?null:tree.Items.OfType<Ks3GroupVm>().Single(g=>g.Acts.Any(a=>a.Info.ContractId==Document&&a.Id==1));
            if(!requisitesOnly)Need(group1 is not null&&!ReferenceEquals(group5,group1)&&group5.Info.Key!=group1.Info.Key,"distinct exact signed groups not present");
            var content=(ContentControl)workspace.FindName("EditorGroupHost");
            (KsGroupReportWindow View,SqlServerKsPrintData.Package Package) Open(Ks3GroupVm selected,long actId,int lines)
            {
                tree.UpdateLayout();Program.PumpUntil(()=>tree.ItemContainerGenerator.ContainerFromItem(selected) is TreeViewItem,"actual group tree row");
                var node=(TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(selected);node.BringIntoView();
                var prior=content.Content;
                ((ISelectionItemProvider)new TreeViewItemAutomationPeer(node).GetPattern(PatternInterface.SelectionItem)!).Select();
                Program.PumpUntil(()=>content.Content is KsGroupReportWindow card&&!ReferenceEquals(prior,card)&&card.IsEmbeddedInstalled&&card.GroupKey==selected.Info.Key&&
                    M(card,"_package") is SqlServerKsPrintData.Package&&((Button)card.FindName("ExportButton")).IsEnabled,"actual selected saved KS3 card");
                var view=(KsGroupReportWindow)content.Content;var package=(SqlServerKsPrintData.Package)M(view,"_package")!;var r=package.Report;
                Need(ReferenceEquals(tree.SelectedItem,selected)&&view.IsScopedReadOnly&&view.IsSavedGroup&&package.Scope.SelectedDocumentId==Document&&
                    package.Scope.LegalAgreementId==Agreement&&package.ReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&
                    r.Acts.Any(a=>a.Id==actId&&a.ContractId==Document&&a.Signed&&a.Lines==lines)&&package.LinesFor(actId).Count==lines&&
                    r.Acts.Select(a=>a.Id).Order().SequenceEqual(selected.Acts.Select(a=>a.Id).Order()),"actual group/act owner or membership differs");
                var read=SqlServerKsPrintData.ReadOwnedGroupAsync(cs,lease.Nonce,package.ReadCursor!,Document,r.Key);
                Program.PumpUntil(()=>read.IsCompleted,"independent native saved group proof");var fresh=read.GetAwaiter().GetResult();
                Need(fresh.ReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&r==fresh.Report with {Acts=r.Acts,Previous=r.Previous}&&
                    r.Acts.SequenceEqual(fresh.Report.Acts)&&r.Previous.SequenceEqual(fresh.Report.Previous)&&package.Lines.SequenceEqual(fresh.Lines)&&package.Requisites==fresh.Requisites,
                    "actual saved card differs from independent native report");
                foreach(var (name,amount) in new[]{("PeriodText",r.PeriodNet),("NetTotalText",r.PeriodNet),("VatText",r.PeriodVat),("GrossText",r.PeriodGross),("YearText",r.YearNet),("StartText",r.SinceStartNet)})
                    Need(((TextBlock)view.FindName(name)).Text==Money.Format(amount),"actual group amount differs "+name);
                var grid=(DataGrid)view.FindName("ActGrid");Need(grid.IsReadOnly&&grid.Items.OfType<SqlServerActs.ActInfo>().SequenceEqual(r.Acts),"actual group member grid differs");
                var history=(Expander)view.FindName("HistoryExpander");var previous=(DataGrid)view.FindName("PreviousGrid");
                Need(previous.Items.OfType<KsPreviousGroup>().SequenceEqual(r.Previous),"actual previous report grid differs");
                if(!requisitesOnly)
                {
                    var historyPeer=(IExpandCollapseProvider)new ExpanderAutomationPeer(history).GetPattern(PatternInterface.ExpandCollapse)!;
                    if(!history.IsExpanded)historyPeer.Expand();Need(history.IsExpanded&&previous.IsVisible,"actual history expand failed");historyPeer.Collapse();Need(!history.IsExpanded,"actual history collapse failed");
                }
                Console.WriteLine($"FINAL_KS_GROUP_CARD act={actId} members={r.Acts.Count} prior={r.Previous.Count} lines={package.Lines.Count} net={r.PeriodNet} vat={r.PeriodVat} gross={r.PeriodGross} year={r.YearNet} start={r.SinceStartNet}");
                return (view,package);
            }
            var (report,accepted)=Open(group5,5,24);int protectedItems=0;
            if(!requisitesOnly)
            {
                var actsGrid=(DataGrid)report.FindName("ActGrid");var export=(Button)report.FindName("ExportButton");
                actsGrid.UnselectAll();Need(actsGrid.SelectedItem is null,"empty act selection not established");
                var menu=CostTabToolbarChecks.OpenMenu(export,()=>Click(export));
                Need(menu.Items.OfType<MenuItem>().Single(i=>i.Name=="ExcelButton").IsEnabled&&menu.Items.OfType<MenuItem>().Single(i=>i.Name=="PdfButton").IsEnabled&&
                    !menu.Items.OfType<MenuItem>().Single(i=>i.Name=="VorButton").IsEnabled,"actual empty selection export guard differs");menu.IsOpen=false;
                var member=accepted.Report.Acts.Single(a=>a.Id==5&&a.ContractId==Document);Need(GridSelectionScope.SelectSingleRow(actsGrid,member),"actual report member selection failed");
                menu=CostTabToolbarChecks.OpenMenu(export,()=>Click(export));Need(menu.Items.OfType<MenuItem>().Single(i=>i.Name=="VorButton").IsEnabled,"actual exact selected VOR unavailable");menu.IsOpen=false;
                var groupActions=(Button)report.FindName("GroupActionsButton");
                if(groupActions.IsEnabled)
                {
                    menu=CostTabToolbarChecks.OpenMenu(groupActions,()=>Click(groupActions));
                    foreach(var label in new[]{"Изменить номер и дату КС-3…","Удержания…","Добавить существующую КС-2","Перенести КС-2 из этой КС-3","Разъединить КС-3"})
                    {Need(!menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,label)).IsEnabled,"signed group mutation admitted "+label);protectedItems++;}
                    menu.IsOpen=false;
                }
                else Console.WriteLine("FINAL_KS_GROUP_ACTIONS native_toolbar_disabled=True");
            }
            var requisites=(Button)report.FindName("ViewReportRequisitesButton");Need(requisites.IsVisible&&requisites.IsEnabled&&report.CanViewPublishedReportRequisites,"actual report requisites button unavailable");
            var v=accepted.Requisites;var fields=new (string,string)[]{("CustomerFullBox",v.CustomerFull),("SiteFullBox",v.SiteFull),("SitePartBox",v.SitePart),
                ("CustOrgBox",v.CustomerOrganization),("CustPostBox",v.CustomerPosition),("CustNameBox",v.CustomerName),("SecondRoleBox",v.SecondRole),
                ("SecondOrgBox",v.SecondOrganization),("SecondPostBox",v.SecondPosition),("SecondNameBox",v.SecondName),("WorkTitleBox",v.WorkTitle),("WorksStartBox",v.WorksStart)};
            bool inspected=false;Exception? failure=null;var elapsed=Stopwatch.StartNew();var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                var dialogs=Application.Current.Windows.OfType<KsRequisitesWindow>().Where(w=>w.IsVisible&&ReferenceEquals(w.Owner,host)).ToArray();
                if(dialogs.Length>1){Console.Error.WriteLine("Ambiguous actual owned report requisites; stop test process.");Environment.Exit(3);}
                if(!inspected&&dialogs.Length==1)
                {
                    var dialog=dialogs[0];try
                    {
                        Need(M(dialog,"_reportSnapshotOnly") is true&&((TextBlock)dialog.FindName("ObjectTitle")).Text==v.ObjectName,"requisites opened another owner or editable route");
                        foreach(var (name,text) in fields){var box=(TextBox)dialog.FindName(name);Need(box.IsReadOnly&&box.IsEnabled&&box.Text==text,"actual report field differs or editable "+name);}
                        Need(dialog.FindName("SaveButton") is Button {IsEnabled:false,Visibility:Visibility.Collapsed}&&dialog.FindName("UndoSitePartButton") is Button {Visibility:Visibility.Collapsed},"report snapshot admitted a write");
                    }
                    catch(Exception ex){failure=ex;}
                    inspected=true;Click((Button)dialog.FindName("CloseButton"));
                }
                if(elapsed.Elapsed>TimeSpan.FromSeconds(90)){Console.Error.WriteLine("Exact own report requisites not resolved; stop test process.");Environment.Exit(3);}
            };
            timer.Start();try{Click(requisites);Program.PumpUntil(()=>inspected&&!Application.Current.Windows.OfType<KsRequisitesWindow>().Any(w=>w.IsVisible&&ReferenceEquals(w.Owner,host)),"actual read-only requisites Close");}finally{timer.Stop();}
            if(failure is not null)throw new InvalidOperationException("Actual report requisites failed",failure);
            if(requisitesOnly)
            {
                VerifyRaw(baseline,Read(cs,lease.Nonce),Before,0);Need(!File.Exists(marker),"read-only requisites created mutation marker");
                Console.WriteLine($"FINAL_KS_GROUP_REQUISITES_PASS act=5 actual_readonly_dialog=1 fields={fields.Length} save_hidden=True undo_hidden=True close=True journal=0 raw_graph_unchanged=True external_export=False");return 0;
            }
            Console.WriteLine($"FINAL_KS_GROUP_CONTROLS actual_export_menu=2 empty_vor_refused=True selected_vor_enabled=True protected_group_items={protectedItems} readonly_requisites_fields={fields.Length} close=True");
            var (newReport,_)=Open(group1!,1,192);Need(!ReferenceEquals(newReport,report)&&!report.IsEmbeddedInstalled&&M(report,"_closed") is true,"old report remains live after actual group switch");
            VerifyRaw(baseline,Read(cs,lease.Nonce),Before,0);Need(!File.Exists(marker),"read-only group created mutation marker");
            Console.WriteLine("FINAL_KS_GROUP_ACTUAL_PASS actual_cards=2 actual_readonly_dialog=1 previous_history=True signed_guard=True journal=0 raw_graph_unchanged=True external_export=False");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
