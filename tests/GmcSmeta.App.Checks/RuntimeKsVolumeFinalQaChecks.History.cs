using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static partial class RuntimeKsVolumeFinalQaChecks
{
    // Actual historical KS-3 navigation: use the existing exact routed mouse
    // gesture on a mounted, hit-tested row; never invoke its private delegate.
    internal static int RunHistory(string manifestPath)
    {
        Application? app=null;Window? host=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed disposable history copy only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");Need(!File.Exists(marker),"consumed mutation fixture");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&doc.Positions==PositionCount&&doc.LegalIdentity?.AgreementId==Agreement,"exact legal group owner differs");
            var baseline=Read(cs,lease.Nonce);Need(baseline.Journal==0&&baseline.Lines==LineCount&&baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before),"native baseline not pristine");
            SqlServerKsContractScope.Scope? legalBaseline=null;
            try
            {
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-history-"+Guid.NewGuid().ToString("N")));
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
            Need(scope.SelectedDocumentId==Document&&scope.LegalAgreementId==Agreement&&scope.Acts.Count==12&&
                scope.Documents.Select(d=>d.Id).OrderBy(id=>id).SequenceEqual(new long[]{9,10,11,12})&&scope.Documents.All(d=>d.ObjectId==ObjectId)&&
                scope.Acts.Where(a=>a.ContractId==Document).Select(a=>(a.Id,a.Signed,a.Lines)).OrderBy(v=>v.Id).SequenceEqual(
                new (long,bool,int)[]{(1,true,192),(3,true,119),(5,true,24),(6,false,547),(10054,false,147)}),"exact native local group inventory differs");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                var independent=SqlServerKsContractScope.Read(conn,Document,32,default,tx,requireOverview:true);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&scope.Storage is not null&&scope.Storage==independent.Storage&&
                    SqlServerKsContractScope.MatchesGroupWrite(scope,independent),"displayed legal group inventory differs from independent complete native scope");
                legalBaseline=independent;
                tx.Commit();
            }
            var group5=tree.Items.OfType<Ks3GroupVm>().Single(g=>g.Acts.Any(a=>a.Info.ContractId==Document&&a.Id==5));
            Need(group5.Info.Signed&&group5.Info.Acts is [{Id:5,ContractId:Document,Signed:true,Lines:24}],"exact signed starting history card differs");
            var content=(ContentControl)workspace.FindName("EditorGroupHost");
            tree.UpdateLayout();Program.PumpUntil(()=>tree.ItemContainerGenerator.ContainerFromItem(group5) is TreeViewItem,"actual current group tree row");
            var node=(TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(group5);node.BringIntoView();
            ((ISelectionItemProvider)new TreeViewItemAutomationPeer(node).GetPattern(PatternInterface.SelectionItem)!).Select();
            Program.PumpUntil(()=>content.Content is KsGroupReportWindow card&&card.IsEmbeddedInstalled&&card.GroupKey==group5.Info.Key&&
                M(card,"_package") is SqlServerKsPrintData.Package&&((Button)card.FindName("ExportButton")).IsEnabled,"actual current signed report card");
            var report=(KsGroupReportWindow)content.Content;var package=(SqlServerKsPrintData.Package)M(report,"_package")!;
            Need(report.IsScopedReadOnly&&report.IsSavedGroup&&M(report,"_historyInspection") is false&&report.SourceDocumentId==Document&&
                package.Scope.LegalAgreementId==Agreement&&package.ReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&
                package.Report.Acts.SequenceEqual(group5.Info.Acts)&&package.LinesFor(5).Count==24&&package.Report.Previous.Count==2,
                "exact current signed report history inventory differs");
            var history=(Expander)report.FindName("HistoryExpander");var previous=(DataGrid)report.FindName("PreviousGrid");
            Need(previous.IsReadOnly&&previous.Items.OfType<KsPreviousGroup>().SequenceEqual(package.Report.Previous),"actual history rows differ from accepted package");
            // The independently inventoried prior groups include a signed
            // annex (document 9). Do not restrict the actual legal scope to
            // the selected document, or substitute a guessed local group.
            var priorWitness=new[]{
                (KeyHash:"6B86B273FF34FCE19D6B804EFF5A3F5747ADA4EAA22F1D49C01E52DDB7875B4B",Date:new DateTime(2026,7,17),Net:2968862.70m,Vat:653149.79m,Gross:3622012.49m,
                    Members:new (long ContractId,long Id,bool Signed,int Lines)[]{(10,1,true,192),(9,2,true,13)}),
                (KeyHash:"D4735E3A265E16EEE03F59718B9B5D03019C07D8B6C51F90DA3A666EEC13AB35",Date:new DateTime(2026,8,13),Net:1302930.45m,Vat:286644.70m,Gross:1589575.15m,
                    Members:new (long ContractId,long Id,bool Signed,int Lines)[]{(10,3,true,119),(9,4,true,16)})};
            var nativeGroups=KsWorkspaceProjection.Build(legalBaseline!.Acts);
            var nativeHistory=KsGroupReport.Calculate(legalBaseline,group5.Info.Key,selectedDocumentOnly:false).Previous;
            Need(nativeHistory.SequenceEqual(package.Report.Previous),"accepted history differs from independent complete native report");
            var choices=package.Report.Previous.Select(row=>(Row:row,Group:tree.Items.OfType<Ks3GroupVm>().Single(g=>g.Info.Key==row.Key))).ToArray();
            Need(choices.Length==priorWitness.Length,"native prior group count differs");
            foreach(var (choice,witness) in choices.Zip(priorWitness))
            {
                var native=nativeGroups.Single(g=>g.Key==choice.Row.Key);
                Need(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(choice.Row.Key)))==witness.KeyHash&&
                    choice.Row.Date==witness.Date&&choice.Row.Net==witness.Net&&choice.Row.Vat==witness.Vat&&choice.Row.Gross==witness.Gross&&
                    choice.Group.Info.Key!=group5.Info.Key&&choice.Group.Info.Signed&&native.Signed&&choice.Group.Info.Acts.SequenceEqual(native.Acts)&&
                    native.Acts.Select(a=>(a.ContractId,a.Id,a.Signed,a.Lines)).SequenceEqual(witness.Members)&&
                    native.Acts.All(a=>a.Signed&&a.Date==witness.Date&&a.ExplicitKs3Date is null&&legalBaseline.Documents.Any(d=>d.Id==a.ContractId&&d.ObjectId==ObjectId)),
                    "prior signed legal group/date/amount or exact annex membership differs");
            }
            var selected=choices[0].Row;var targetGroup=choices[0].Group;
            var independentRead=SqlServerKsPrintData.ReadOwnedGroupAsync(cs,lease.Nonce,package.ReadCursor!,Document,selected.Key);
            Program.PumpUntil(()=>independentRead.IsCompleted,"independent exact prior report");var expected=independentRead.GetAwaiter().GetResult();
            Need(expected.ReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&expected.Scope.SelectedDocumentId==Document&&
                expected.Scope.LegalAgreementId==Agreement&&expected.Report.Key==selected.Key&&expected.Report.Date==selected.Date&&
                expected.Report.PeriodNet==selected.Net&&expected.Report.PeriodVat==selected.Vat&&expected.Report.PeriodGross==selected.Gross&&
                expected.Scope.Storage is not null&&expected.Scope.Storage==legalBaseline.Storage&&SqlServerKsContractScope.MatchesGroupWrite(legalBaseline,expected.Scope)&&
                expected.Report.Acts.SequenceEqual(targetGroup.Info.Acts)&&expected.Report.Acts.All(a=>expected.LinesFor(a.Id).Count==a.Lines)&&expected.Lines.Count==205,
                "independent prior report does not match displayed history row");
            Need(history.IsVisible&&history.IsEnabled,"actual history expander inaccessible");
            var historyPeer=(IExpandCollapseProvider)new ExpanderAutomationPeer(history).GetPattern(PatternInterface.ExpandCollapse)!;
            if(!history.IsExpanded)historyPeer.Expand();Program.PumpUntil(()=>history.IsExpanded&&previous.IsVisible,"actual history expander visible after dispatcher");
            var column=previous.Columns.Single(c=>Equals(c.Header,"Номер группы"));previous.ScrollIntoView(selected,column);previous.UpdateLayout();
            Program.PumpUntil(()=>GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(previous,selected,column) is not null,"actual hit-tested prior history cell");
            var cell=GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(previous,selected,column)!;
            Need(host.IsActive&&report.IsVisible&&ReferenceEquals(content.Content,report)&&ReferenceEquals(cell.DataContext,selected)&&
                ItemsControl.ContainerFromElement(previous,cell) is DataGridRow row&&ReferenceEquals(row.Item,selected)&&
                package.Report.Previous.Any(p=>ReferenceEquals(p,selected)),"actual history row owner or mount differs");
            // Log, but do not use as a bypass or preempt the actual gesture:
            // this is the exact stricter source gate that can reject navigation.
            var acceptedOverviewCursor=(SqlWriteFeedCursor?)M(overview,"_scopedCursor");
            var latestOverviewCursor=(SqlWriteFeedCursor?)M(overview,"_scopedOverviewFeedCursor");
            bool scopeMatches=SqlServerKsContractScope.MatchesGroupWrite(scope,package.Scope);
            Console.WriteLine($"FINAL_KS_HISTORY_PREVIEW prior_rows={package.Report.Previous.Count} prior_acts={expected.Report.Acts.Count} prior_lines={expected.Lines.Count} exact_overview_print_scope={scopeMatches} exact_scope_ref={ReferenceEquals(M(overview,"_scope"),scope)} can_use_tree={M(overview,"CanUseTree")} current_key={Equals(M(overview,"_selectedGroupKey"),report.GroupKey)} cursor_continuation={package.ReadCursor?.IsCompletedContinuationOf(latestOverviewCursor??acceptedOverviewCursor)==true} history_route={report.OpenOwnedPreviousGroup is not null}");
            int doubleClicks=0;previous.AddHandler(Control.MouseDoubleClickEvent,new MouseButtonEventHandler((_,_)=>doubleClicks++),handledEventsToo:true);
            GridEditingChecks.Click(cell,2);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Console.WriteLine($"FINAL_KS_HISTORY_GESTURE routed_double_clicks={doubleClicks} prior_card_replaced={!ReferenceEquals(content.Content,report)} prior_closed={M(report,"_closed")} native_guard_scope={scopeMatches}");
            Need(doubleClicks>0,"test did not deliver an actual routed double-click; no conclusion about navigation");
            Program.PumpUntil(()=>content.Content is KsGroupReportWindow current&&!ReferenceEquals(current,report)&&current.IsEmbeddedInstalled&&
                current.GroupKey==selected.Key&&M(current,"_package") is SqlServerKsPrintData.Package&&((Button)current.FindName("ExportButton")).IsEnabled,
                "actual previous signed KS3 navigation");
            var actual=(KsGroupReportWindow)content.Content;var currentPackage=(SqlServerKsPrintData.Package)M(actual,"_package")!;var r=currentPackage.Report;
            Need(actual.IsScopedReadOnly&&actual.IsSavedGroup&&M(actual,"_historyInspection") is true&&actual.SourceDocumentId==Document&&
                currentPackage.ReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&currentPackage.Scope.LegalAgreementId==Agreement&&
                r==expected.Report with {Acts=r.Acts,Previous=r.Previous}&&r.Acts.SequenceEqual(expected.Report.Acts)&&r.Previous.SequenceEqual(expected.Report.Previous)&&
                currentPackage.Lines.SequenceEqual(expected.Lines)&&currentPackage.Requisites==expected.Requisites,
                "actual previous history card differs from independent exact native report");
            foreach(var (name,amount) in new[]{("PeriodText",r.PeriodNet),("NetTotalText",r.PeriodNet),("VatText",r.PeriodVat),("GrossText",r.PeriodGross),("YearText",r.YearNet),("StartText",r.SinceStartNet)})
                Need(((TextBlock)actual.FindName(name)).Text==Money.Format(amount),"actual prior amount differs "+name);
            Need(((DataGrid)actual.FindName("ActGrid")).IsReadOnly&&((DataGrid)actual.FindName("ActGrid")).Items.OfType<SqlServerActs.ActInfo>().SequenceEqual(r.Acts)&&
                !actual.CanLeaveForOwnedGroupMutation&&!actual.CanUseOwnedGroupActions&&!((Button)actual.FindName("GroupActionsButton")).IsEnabled&&
                !report.IsEmbeddedInstalled&&M(report,"_closed") is true,"previous card admitted a write or old report retained ownership");
            Program.PumpUntil(()=>ReferenceEquals(tree.SelectedItem,targetGroup),"actual prior group tree selection synchronized");
            // Historical report settings may still expose read-only requisites;
            // the actual initial-cost action must not become editable.
            var settings=(Button)workspace.FindName("SettingsButton");Need(settings.IsEnabled&&settings.IsVisible&&actual.CanViewPublishedReportRequisites,"history read-only settings inaccessible");
            var menu=CostTabToolbarChecks.OpenMenu(settings,()=>Click(settings));
            try
            {
                Need(menu.Items.OfType<MenuItem>().Single(i=>i.Name=="RequisitesMenuItem").IsEnabled&&
                    !menu.Items.OfType<MenuItem>().Single(i=>i.Name=="InitialCostsMenuItem").IsEnabled,"previous history settings expanded mutation scope");
            }
            finally{menu.IsOpen=false;}
            Console.WriteLine($"FINAL_KS_HISTORY_ACTUAL_PASS prior_acts={r.Acts.Count} prior_lines={currentPackage.Lines.Count} net={r.PeriodNet} vat={r.PeriodVat} gross={r.PeriodGross} history_inspection=True old_closed=True read_only_settings=True mutation_refused=True");return 0;
            }
            finally
            {
                var terminal=Read(cs,lease.Nonce);VerifyRaw(baseline,terminal,Before,0);
                Need(terminal.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&!File.Exists(marker),"read-only history changed native checkpoint or marker");
                bool legalScopeUnchanged=false;
                if(legalBaseline is not null)
                {
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                    using var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot);
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                    var legalTerminal=SqlServerKsContractScope.Read(conn,Document,32,default,tx,requireOverview:true);
                    var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                    Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&legalTerminal.Storage==legalBaseline.Storage&&
                        SqlServerKsContractScope.MatchesGroupWrite(legalBaseline,legalTerminal),"read-only history changed exact legal scope");
                    legalScopeUnchanged=true;tx.Commit();
                }
                Console.WriteLine($"FINAL_KS_HISTORY_NATIVE_TERMINAL journal={terminal.Journal} raw_graph_unchanged=True native_cells={terminal.Cells.Count} legal_scope_unchanged={legalScopeUnchanged} marker=False");
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
