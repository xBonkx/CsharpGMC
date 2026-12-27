using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native read-only A: actual estimate search removes every visible
// insertion anchor. Never invoke Add on a real position. Only old visible
// buttons with a proven empty/current-null grid are actually clicked.
internal static class RuntimeFinalQaAddRowSearchGateChecks
{
    private const int Document=39,Owner=13,Anchor=16762,SystemId=1642;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private const string NoMatch="zzgmcqanomatchingestimate9a4f56b30";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),
        Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_ADD_ROW_SEARCH_GATE: "+why);
    }
    private static object? F(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)??
        target.GetType().GetProperty(name,Members)?.GetValue(target);
    private static T Field<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static void Idle()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    private static void Click(Button button)
    {
        Need(button.IsLoaded&&button.IsVisible&&button.IsEnabled&&PresentationSource.FromVisual(button) is not null,
            "actual current toolbar action unavailable");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static IEnumerable<T> Visual<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visual<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? main=null;
        var step="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_ADD_ROW_SEARCH_EXPECT");
            Need(expectation is "old-enables" or "fixed-disables","explicit baseline/fixed expectation required");
            var old=expectation=="old-enables";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(
                connection,nonce,Database,DatabaseGuid,Epoch,includeNumberAdmission:true,
                document:Document,objectId:Owner,positions:16);
            Need(lease.Documents.Single(d=>d.Id==Document) is {ObjectId:Owner,Positions:16,Locked:false},
                "exact supplied opening card differs");
            var before=Native();
            Need(before.Journal==0&&before.IncomingBase==0,"exact pristine standalone native basis required");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-add-row-search-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual native shell");
            Need(init.GetAwaiter().GetResult(),"actual native shell failed");
            main.RetentionOpen(Document);
            var host=(ContentControl)main.FindName("PageHost");
            Program.PumpUntil(()=>F(main,"_openDocumentId") is int id&&id==Document&&host.Content is EstimateView p&&
                p.IsLoaded&&p.IsVisible&&p.CanTransferDocument&&!p.HasCellRecovery&&!p.HasUnsettledCacheWrites,
                "actual current settled document");
            var page=(EstimateView)host.Content;
            var grid=(DataGrid)page.FindName("EstimateGrid");
            var search=(TextBox)page.FindName("EstimateSearch");
            var top=(Button)page.FindName("AddRowButton");
            var bottom=(Button)page.FindName("BottomAddRowButton");
            var options=(Button)page.FindName("AddOptionsButton");
            var catalog=(Button)page.FindName("CatalogAddButton");
            var status=(TextBlock)main.FindName("StatusText");
            bool Ready()=>F(main,"_openDocumentId") is int id&&id==Document&&ReferenceEquals(host.Content,page)&&
                page.IsLoaded&&page.IsVisible&&page.CanTransferDocument&&!page.HasCellRecovery&&!page.HasUnsettledCacheWrites&&
                F(page,"_materialsPrewarmScheduled") is false&&F(page,"_scopedCellBurst") is null&&
                F(page,"_blankBurst") is null&&F(page,"_searchPending") is false&&F(page,"_estimateProjectionPublishing") is false&&
                F(page,"_publishedEstimateRevision") is string published&&published.Length>0&&
                Equals(published,F(page,"_serverRevision"))&&TableColumnMenu.CanChange(grid)&&
                !GridEditInteraction.HasPendingEdit(grid);
            Program.PumpUntil(Ready,"actual clean estimate layout");

            var document=Field<EstimateDocument>(page,"_estimate");
            var originals=Field<IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>?>(page,"_scopedPositionInsertOriginals");
            var cursor=F(page,"_scopedCursor");
            var session=F(page,"_scopedSession");
            var visit=F(page,"_scopedEstimateVisit");
            var structure=F(page,"_scopedStructureIdentity");
            Need(document.ContractId==Document&&document.Positions==16&&document.Systems==16&&
                new EstimateSearchIndex(document.Rows).Match(NoMatch).Count==0&&
                originals is not null&&originals.TryGetValue(SystemId,out var section)&&section.RequiresProtectedIdentity&&
                section.SystemId==SystemId&&Equals(section.Identity,structure)&&
                section.Members is [{Id:Anchor,ParentId:null,Order:0,StageSource:null,Outside:false}],
                "exact ordinary owner/native insertion section or zero-result query differs");
            bool SameOwner()=>ReferenceEquals(F(page,"_estimate"),document)&&ReferenceEquals(F(page,"_scopedPositionInsertOriginals"),originals)&&
                ReferenceEquals(F(page,"_scopedCursor"),cursor)&&Equals(F(page,"_scopedSession"),session)&&
                Equals(F(page,"_scopedEstimateVisit"),visit)&&Equals(F(page,"_scopedStructureIdentity"),structure)&&
                Equals(F(page,"_scopedReadNonce"),nonce);
            var visible=grid.Items.OfType<EditableEstimateRow>().ToArray();
            Need(visible.Length==32&&visible.Count(r=>r.IsSystem)==16&&visible.Count(r=>!r.IsSystem)==16&&
                visible.All(r=>!r.IsPendingInsert),"exact native 16 sections/16 rows not mounted");
            var row=visible.Single(r=>r.Id==Anchor&&!r.IsSystem);
            Need(row.Source.SystemId==SystemId&&!row.IsSub&&!row.IsVirtual&&!row.IsAreaSummary&&!row.OutOfKp&&
                row.Source.ParentPositionId is null&&!EstimateStatistics.IsWorkName(row.Source.Name),
                "exact physical anchor differs");
            var column=grid.Columns.Single(c=>c.SortMemberPath=="name"&&c.Visibility==Visibility.Visible);
            bool BlankReady(EditableEstimateRow? target)=>typeof(EstimateView).GetMethod("BlankInsertActionReady",Members)!
                .Invoke(page,new object?[]{target,false}) is true;
            void SelectAnchor()
            {
                grid.ScrollIntoView(row,column);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,row,column)??
                    throw new InvalidOperationException("exact native anchor cell not realized");
                if(!ReferenceEquals(grid.SelectedItem,row)||!ReferenceEquals(grid.CurrentItem,row))
                    GridEditingChecks.Click(cell,1);
                Need(ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentItem,row)&&grid.SelectedItems.Count==1&&
                    !cell.IsEditing&&!GridEditInteraction.HasPendingEdit(grid),"actual single row selection differs");
            }
            void IndependentActions()
            {
                Need(options.IsLoaded&&options.IsVisible&&options.IsEnabled&&catalog.IsLoaded&&catalog.IsVisible&&catalog.IsEnabled,
                    "independent system/Excel options or catalogue browse availability lost");
            }
            void Positive(string point)
            {
                SelectAnchor();
                Program.PumpUntil(()=>Ready()&&BlankReady(row)&&top.IsEnabled&&bottom.IsEnabled,
                    "actual current anchor readiness "+point);
                Need(SameOwner()&&top.IsLoaded&&top.IsVisible&&bottom.IsLoaded&&bottom.IsVisible,
                    "actual positive row action/owner differs");
                IndependentActions();
                Console.WriteLine($"FINAL_QA_ADD_ROW_POSITIVE point={point} exact_anchor={Anchor} top_enabled=true bottom_enabled=true common_action=true no_valid_insert_invoked=true");
            }
            step="positive";
            Positive("before_search");

            step="zero_search";
            Need(search.IsLoaded&&search.IsVisible&&search.IsEnabled&&!search.IsReadOnly,"actual search input unavailable");
            ((IValueProvider)new TextBoxAutomationPeer(search).GetPattern(PatternInterface.Value)!).SetValue(NoMatch);
            Need(search.Text==NoMatch,"actual estimate search did not receive exact query");
            bool Empty()=>grid.Items.Count==0&&grid.SelectedItems.Count==0&&grid.SelectedItem is null&&
                grid.CurrentItem is null&&grid.CurrentCell.Item is not EditableEstimateRow;
            Program.PumpUntil(()=>Ready()&&Empty(),"actual settled no-match estimate projection");
            Idle();
            Need(Empty()&&SameOwner()&&!BlankReady(null)&&top.IsLoaded&&top.IsVisible&&
                bottom.IsLoaded&&bottom.IsVisible&&Ready(),"exact no-anchor state/owner differs");
            IndependentActions();
            var emptySource=grid.ItemsSource;
            var statusBefore=status.Text;
            var topEnabled=top.IsEnabled;var bottomEnabled=bottom.IsEnabled;
            var clicks=0;
            void InertOldClick(Button button)
            {
                // No valid insertion can be invoked in this state. Check
                // exact context and absent item immediately before each click.
                Need(Ready()&&Empty()&&SameOwner()&&!BlankReady(null)&&F(page,"_blankBurst") is null,
                    "unsafe non-empty/stale entry to the no-anchor action");
                Click(button);clicks++;
                Idle();
                Need(Ready()&&Empty()&&SameOwner()&&ReferenceEquals(grid.ItemsSource,emptySource)&&
                    status.Text==statusBefore&&F(page,"_blankBurst") is null,
                    "old no-anchor click changed owner/projection/status or pending state");
            }
            if(old)
            {
                Need(topEnabled&&bottomEnabled,"baseline top/bottom Add Row not both enabled at settled zero search");
                InertOldClick(top);InertOldClick(bottom);
            }
            else Need(!topEnabled&&!bottomEnabled,"fixed Add Row is still enabled without any anchor");
            Console.WriteLine($"FINAL_QA_ADD_ROW_EMPTY settled_zero=true no_current_row=true top_enabled={topEnabled} bottom_enabled={bottomEnabled} actual_clicks={clicks} no_pending_or_native_submit=true unchanged_status={status.Text==statusBefore} independent_actions_enabled=true");

            step="clear_search";
            page.UpdateLayout();
            var clear=Visual<Button>(page).Single(b=>b.IsVisible&&ReferenceEquals(GridSearchChrome.GetClearTarget(b),search));
            Click(clear);
            Need(search.Text=="","actual bound search clear did not clear the query");
            Program.PumpUntil(()=>Ready()&&grid.Items.Count==visible.Length,"actual restored native projection after Clear Search");
            Need(SameOwner()&&grid.Items.OfType<EditableEstimateRow>().SequenceEqual(visible,ReferenceEqualityComparer.Instance),
                "actual search clear did not restore exact mounted rows");
            Positive("clear_search");
            Need(clicks==(old?2:0),"unexpected insert button action count");

            step="native_terminal";
            var after=Native();
            Need(after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&
                after.Metadata==before.Metadata&&after.Basis.Identity.SameNative(before.Basis.Identity)&&
                after.Basis.Controls==before.Basis.Controls&&after.Basis.Row==before.Basis.Row&&
                SqlLinkedFinancialGraph.Same(before.Graph,after.Graph)&&!File.Exists(guard.ReportPath),
                "no-anchor toolbar action or filter changed exact native originals/journal");
            Console.WriteLine($"FINAL_QA_ADD_ROW_SEARCH_RESULT actual_search_clear=true no_anchor_clicks={clicks} valid_insert_invoked=false top_bottom_positive=true independent_actions_enabled=true native_originals_exact=true meta_rev=0 journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_ADD_ROW_SEARCH FAIL step="+step+" "+ex);return 1;}
        finally
        {
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
