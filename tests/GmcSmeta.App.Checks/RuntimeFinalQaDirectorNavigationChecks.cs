using System.IO;
using System.Reflection;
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

namespace GmcSmeta.App.Checks;

// Native ordinary navigation: the Director's KP row must open the object's
// actual available KP card and tree, even when the sidebar was Contracts.
// This helper never selects the destination mode/object after the gesture.
internal static class RuntimeFinalQaDirectorNavigationChecks
{
    private const int ObjectId=13,Document=39,Positions=16;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_DIRECTOR_NAVIGATION: "+why);}
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible,"actual button inaccessible "+b.Name);((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private static bool SameCards(ObjectDocuments? a,ObjectDocuments? b)=>a is not null&&b is not null&&a==b with {Cards=a.Cards}&&a.Cards.SequenceEqual(b.Cards);
    private static bool SameNavigation(Workspace.ScopedObjectNavigation a,Workspace.ScopedObjectNavigation b)=>
        a.Object==b.Object&&a.Documents.SequenceEqual(b.Documents)&&a.CardMode==b.CardMode&&a.Cursor.IsSameCompletedCheckpoint(b.Cursor)&&SameCards(a.Cards,b.Cards);
    private static bool SameRow(DirectorPreviewRow shown,DirectorRow native)=>shown.ObjectId==native.ObjectId&&shown.KpOnly==native.KpOnly&&
        shown.TotalValue==native.Total&&shown.ClosedValue==native.Closed&&shown.ClosedPercent==(native.Total!=0m?native.ClosedPct:(decimal?)null)&&
        shown.MarginValue==(native.MarginPct.HasValue?native.Margin:(decimal?)null)&&shown.CoverageValue==native.Coverage&&shown.SmrMarginValue==native.SmrMargin&&
        shown.OutCostValue==native.OutCost&&shown.EarnedValue==native.Earned&&shown.ProgressValue==native.Progress&&shown.LateValue==native.Late;
    private static bool SameDashboard(DataGrid grid,SqlServerDirector.ReadSnapshot expected)=>grid.IsReadOnly&&grid.Items.Count==expected.Rows.Count&&
        grid.Items.OfType<DirectorPreviewRow>().Select(r=>r.ObjectId).ToHashSet().SetEquals(expected.Rows.Select(r=>r.ObjectId))&&
        grid.Items.OfType<DirectorPreviewRow>().All(r=>SameRow(r,expected.Rows.Single(n=>n.ObjectId==r.ObjectId)));

    internal static int Run(string manifestPath)
    {
        Application? app=null;MainWindow? shell=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            string cs=lease.ConnectionString,nonce=lease.Nonce;
            using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var owner=lease.Objects.Single(o=>o.Id==ObjectId&&!o.Archived);
            var anchor=lease.Documents.Single(d=>d.Id==Document&&d.ObjectId==ObjectId);
            Need(anchor is {Kind:"kp",CompanyId:2,Positions:Positions,Locked:false,IsStage:false,StageRest:false,IsKpArchived:false}&&
                lease.Documents.Where(d=>d.ObjectId==ObjectId).Select(d=>d.Id).SequenceEqual(new[]{Document}),"reviewed sole KPI-only native owner differs");
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
                includeNumberAdmission:true,document:Document,objectId:ObjectId,positions:Positions);
            var baseline=Native();Need(baseline.Journal==0&&baseline.Cursor.Version==0&&baseline.Cursor.IsSameCompletedCheckpoint(lease.Cursor),"pristine native checkpoint differs");
            Workspace.ScopedObjectNavigation Cards(NavigationMode mode)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                using var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor),"native object card cursor differs");
                var nav=Workspace.ReadScopedObjectNavigation(conn,tx,ObjectId,null,cursor,default,mode);
                Need(nav.Object==owner&&nav.Cards is not null&&nav.CardMode==mode,"exact native object card differs");
                tx.Commit();return nav;
            }
            SqlServerDirector.ReadSnapshot DirectorNative(string mode)=>Task.Run(()=>SqlServerDirector.ReadOwned(cs,nonce,mode,baseline.Cursor,default)).GetAwaiter().GetResult();
            Workspace.ScopedObjectNavigation? kpNative=null,contractsNative=null;
            SqlServerDirector.ReadSnapshot? directorNative=null,directorContractsNative=null;
            try
            {
            var kp=kpNative=Cards(NavigationMode.Kp);var contracts=contractsNative=Cards(NavigationMode.Contracts);
            var active=kp.Documents.Where(d=>!d.IsKpArchived).ToArray();
            Need(active is [{Id:Document,Kind:"kp",IsKpArchived:false,StageOf:null,Locked:false}]&&
                kp.Cards!.Cards is [{Id:Document,Estimate.Systems:16,Estimate.Positions:Positions,Total:113992m}]&&kp.Cards.Total==113992m&&
                contracts.Cards!.Cards.Count==0&&contracts.Cards.Total==0m&&kp.Documents.SequenceEqual(contracts.Documents)&&
                WorkspaceNavigationPolicy.ForObject(false,NavigationMode.Contracts,active.Select(d=>d.Kind),owner.EmptyMode)==NavigationMode.Kp,
                "native sole KPI-only control does not demonstrate unavailable Contracts mode");
            var director=directorNative=DirectorNative("kp");var contractDirector=directorContractsNative=DirectorNative("contracts");
            Need(!director.ReusePublished&&!contractDirector.ReusePublished&&director.Cursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&
                contractDirector.Cursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&director.Day==DateTime.Today&&contractDirector.Day==director.Day&&
                director.Rows.Count==11&&contractDirector.Rows.Count==13&&!contractDirector.Rows.Any(r=>r.ObjectId==ObjectId),"exact native dashboard mode/membership differs");
            var expected=director.Rows.Single(r=>r.ObjectId==ObjectId);
            Need(expected.KpOnly&&expected.Total==113992m&&expected.Closed==0m&&expected.ClosedPct==0m&&expected.Revenue==113992m&&
                expected.Cost==68835m&&expected.Covered==113992m&&expected.Margin==45157m&&expected.MarginPct==39.614183451470278616043231100m&&
                expected.Coverage==100m&&expected.OutCost==0m&&expected.Smr==0m&&expected.SmrCost==0m&&expected.SmrMargin is null&&
                expected.Earned==45157m&&expected.Late==0&&expected.Progress==0m&&expected.LegalScope is null&&expected.Total==kp.Cards.Total,
                "exact native KPI dashboard/card financial witness differs");
            Console.WriteLine($"FINAL_DIRECTOR_NAV_NATIVE object={ObjectId} kp_docs={string.Join(",",kp.Cards.Cards.Select(c=>$"{c.Id}/{c.Estimate.Positions}"))} contracts_docs=0 latest_total={expected.Total} kp_dashboard={director.Rows.Count} contracts_dashboard={contractDirector.Rows.Count} contracts_target_absent=True cursor={baseline.Cursor.Version} journal={baseline.Journal}");
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-director-navigation-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);EstimateUiSettings.CheckProfileDirectory=scratch;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(scratch,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();shell.Activate();var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual director workspace");Need(init.GetAwaiter().GetResult(),"actual supplied workspace failed");
            var contractsMode=(RadioButton)shell.FindName("ContractsMode");var kpMode=(RadioButton)shell.FindName("KpMode");
            if(contractsMode.IsChecked!=true)((ISelectionItemProvider)new RadioButtonAutomationPeer(contractsMode).GetPattern(PatternInterface.SelectionItem)!).Select();
            Program.PumpUntil(()=>contractsMode.IsChecked==true&&kpMode.IsChecked!=true,"actual sidebar Contracts mode");
            var home=(Button)shell.FindName("SidebarBrandButton");Click(home);
            var content=(ContentControl)shell.FindName("PageHost");Program.PumpUntil(()=>content.Content is DirectorView ready&&ready.IsVisible&&M(ready,"_snapshotReady") is true,"actual Home director ready");
            var view=(DirectorView)content.Content;var combo=(ComboBox)view.FindName("ModeCombo");var grid=(DataGrid)view.FindName("DirectorGrid");
            Program.PumpUntil(()=>M(view,"_snapshotReady") is true&&M(view,"_readCancellation") is null&&
                combo.SelectedItem is ComboBoxItem {Tag:"contracts"}&&SameDashboard(grid,contractDirector),"actual original Contracts dashboard without KPI-only target");
            var kpItem=combo.Items.OfType<ComboBoxItem>().Single(i=>Equals(i.Tag,"kp"));
            if(!ReferenceEquals(combo.SelectedItem,kpItem))
            {
                var popup=(IExpandCollapseProvider)new ComboBoxAutomationPeer(combo).GetPattern(PatternInterface.ExpandCollapse)!;
                popup.Expand();Program.PumpUntil(()=>combo.IsDropDownOpen&&kpItem.IsVisible,"actual dashboard KPI mode item");
                var itemPeer=FrameworkElementAutomationPeer.CreatePeerForElement(kpItem);
                if(itemPeer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider select)select.Select();
                else GridEditingChecks.Click(kpItem,1);
                Program.PumpUntil(()=>ReferenceEquals(combo.SelectedItem,kpItem),"actual dashboard KPI mode selection");
                if(combo.IsDropDownOpen)popup.Collapse();
            }
            Program.PumpUntil(()=>M(view,"_snapshotReady") is true&&M(view,"_readCancellation") is null&&grid.Items.OfType<DirectorPreviewRow>().Any(r=>r.ObjectId==ObjectId&&r.KpOnly),"actual KPI dashboard current native projection");
            Need(ReferenceEquals(content.Content,view)&&contractsMode.IsChecked==true&&kpMode.IsChecked!=true&&view.OwnedNonce==nonce&&
                M(view,"_ownedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(baseline.Cursor)&&
                SameDashboard(grid,director),
                "actual KPI dashboard/source or deliberate sidebar mismatch differs");
            var selected=grid.Items.OfType<DirectorPreviewRow>().Single(r=>r.ObjectId==ObjectId);Need(SameRow(selected,expected),"actual clicked KPI row is not native owner");
            var column=grid.Columns.Single(c=>c.SortMemberPath=="DisplayObject");grid.ScrollIntoView(selected,column);grid.UpdateLayout();
            Program.PumpUntil(()=>ScopedEnterHarness.VisibleCell(grid,selected,column) is not null,"actual hit-tested director row");
            var cell=ScopedEnterHarness.VisibleCell(grid,selected,column)!;Need(shell.IsActive&&ReferenceEquals(cell.DataContext,selected)&&
                ItemsControl.ContainerFromElement(grid,cell) is DataGridRow row&&ReferenceEquals(row.Item,selected),"actual director hit owner differs");
            GridEditingChecks.Click(cell,1);Program.PumpUntil(()=>ReferenceEquals(grid.SelectedItem,selected),"actual director row selection");
            Program.PumpUntil(()=>ScopedEnterHarness.VisibleCell(grid,selected,column) is not null,"actual selected director row visible");
            cell=ScopedEnterHarness.VisibleCell(grid,selected,column)!;Need(ReferenceEquals(cell.DataContext,selected)&&ReferenceEquals(grid.SelectedItem,selected)&&
                ReferenceEquals(content.Content,view)&&contractsMode.IsChecked==true,"actual clicked director source/mode changed");
            int doubleClicks=0;grid.AddHandler(Control.MouseDoubleClickEvent,new MouseButtonEventHandler((_,_)=>doubleClicks++),handledEventsToo:true);
            GridEditingChecks.Click(cell,2);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Console.WriteLine($"FINAL_DIRECTOR_NAV_GESTURE object={ObjectId} routed_double_clicks={doubleClicks} dashboard_kp=True sidebar_before=Contracts");
            Need(doubleClicks>0,"test did not deliver an actual routed double-click; no navigation conclusion");
            // No direct setting of destination mode, selected object or tree
            // after the actual callback. An empty wrong-mode card is observable.
            var objectPage=(FrameworkElement)shell.FindName("ObjectPage");var totals=(FrameworkElement)shell.FindName("ObjectTotals");
            var scroll=(ScrollViewer)shell.FindName("ObjectCardsScroll");var tree=(TreeView)shell.FindName("NavigationTree");
            Program.PumpUntil(()=>ReferenceEquals(content.Content,objectPage)&&M(shell,"_objectCardTransitionPending") is false&&M(shell,"_displayedObjectId") is int displayed&&displayed==ObjectId&&totals.DataContext is ObjectDocuments,
                "actual director destination object card settled");
            var actual=(ObjectDocuments)totals.DataContext;bool exactKp=SameCards(actual,kp.Cards),wrongContracts=SameCards(actual,contracts.Cards);
            bool ownerCurrent=M(shell,"_selectedObject") is ObjectRow current&&current==owner;
            bool treeCurrent=tree.SelectedItem is TreeViewItem selectedNode&&selectedNode.Tag is ObjectRow selectedObject&&selectedObject.Id==ObjectId&&selectedNode.IsSelected;
            Console.WriteLine($"FINAL_DIRECTOR_NAV_DESTINATION object={ObjectId} sidebar_kp={kpMode.IsChecked==true} sidebar_contracts={contractsMode.IsChecked==true} cards={actual.Cards.Count} total={actual.Total} exact_kp={exactKp} wrong_contracts={wrongContracts} owner={ownerCurrent} tree={treeCurrent}");
            Need(kpMode.IsChecked==true&&contractsMode.IsChecked!=true&&exactKp&&!wrongContracts&&ownerCurrent&&treeCurrent&&scroll.IsVisible&&
                M(shell,"ScopedShellCursor") is SqlWriteFeedCursor destination&&destination.IsSameCompletedCheckpoint(baseline.Cursor)&&!view.IsVisible,
                "actual director navigation did not select the available KPI mode/card/tree");
            var visibleCards=(ItemsControl)shell.FindName("DocumentCards");Need(visibleCards.Items.OfType<ObjectDocumentCard>().Any(c=>c.Id==Document),"actual exact native KPI card not mounted");
            Console.WriteLine($"FINAL_DIRECTOR_NAV_ACTUAL_PASS object={ObjectId} card_count={actual.Cards.Count} kp_mode=True exact_cards=True current_tree=True current_owner=True no_forced_destination=True");return 0;
            }
            finally
            {
                var after=Native();Need(after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&after.Metadata==baseline.Metadata&&
                    after.Basis.Identity.SameNative(baseline.Basis.Identity)&&after.Basis.Controls==baseline.Basis.Controls&&after.Basis.Row==baseline.Basis.Row&&
                    after.IncomingBase==baseline.IncomingBase&&SqlLinkedFinancialGraph.Same(baseline.Graph,after.Graph)&&!File.Exists(meta.ReportPath),
                    "read-only director navigation changed exact native KPI graph/metadata/journal");
                bool nativeCardsUnchanged=false,nativeDashboardUnchanged=false;
                if(kpNative is not null&&contractsNative is not null)
                {
                    Need(SameNavigation(kpNative,Cards(NavigationMode.Kp))&&SameNavigation(contractsNative,Cards(NavigationMode.Contracts)),"native object cards changed");nativeCardsUnchanged=true;
                }
                if(directorNative is not null&&directorContractsNative is not null)
                {
                    var last=DirectorNative("kp");var lastContracts=DirectorNative("contracts");
                    Need(last.Day==directorNative.Day&&last.Cursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&last.Rows.SequenceEqual(directorNative.Rows)&&
                        lastContracts.Day==directorContractsNative.Day&&lastContracts.Cursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&lastContracts.Rows.SequenceEqual(directorContractsNative.Rows),
                        "native dashboard modes changed");nativeDashboardUnchanged=true;
                }
                Console.WriteLine($"FINAL_DIRECTOR_NAV_NATIVE_TERMINAL journal={after.Journal} raw_graph_unchanged=True cards_unchanged={nativeCardsUnchanged} dashboard_unchanged={nativeDashboardUnchanged} meta_rev_guard=True");
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;
        }
    }
}
