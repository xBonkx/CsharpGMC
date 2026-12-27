using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Exact fresh H read-only diagnostic. No commit, no global input, no SQL
// mutation, no private admission call (only observe native sealed witnesses).
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaLinkedCostIdleDb = "GmcSmetaPilot_Test_Dot_FinalQA_Context_20261227H";
    private const string FinalQaLinkedCostIdleDeployment = "14f8ce8ca1534e25aeab559c9fad6190";
    private static readonly Guid FinalQaLinkedCostIdleGuid = new("c22b0972-d98c-46e7-bfab-ad0b52405cc4"), FinalQaLinkedCostIdleEpoch = new("82349bd9-6634-42b0-831d-0f23c2c387a8");
    internal static int RunFinalQaLinkedCostIdle()
    {
        Application? app = null; MainWindow? main = null;
        var settings = EstimateUiSettings.CheckProfileDirectory;
        string phase = "preflight";
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            string Env(string n) => Environment.GetEnvironmentVariable(n) ?? "";
            var expected = Env("GMC_FINALQA_LINKED_COST_IDLE_EXPECT");
            FinalQaLinkedNeed(expected is "old-refused" or "fixed-offered", "cost_idle_exact_expectation");
            var fixedOffer = expected == "fixed-offered";
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "GMC_INPUT_DISPOSABLE_COPY", "GMC_INPUT_DATABASE_GUID" };
            var epochValid=Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch);
            FinalQaLinkedNeed(!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k =>
                k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase) && !allowed.Contains(k) && Env(k)!="") &&
                Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && Env("GMC_COST_DOCUMENT")=="13" &&
                Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==FinalQaLinkedCostIdleGuid &&
                epochValid && epoch==FinalQaLinkedCostIdleEpoch &&
                Env("GMC_COST_DEPLOYMENT")==FinalQaLinkedCostIdleDeployment &&
                new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION")).InitialCatalog==FinalQaLinkedCostIdleDb,
                "cost_idle_exact_H_fixture");
            var cs=Env("GMC_SMETA_SQL_CONNECTION");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,FinalQaLinkedCostIdleDb,FinalQaLinkedCostIdleGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,FinalQaLinkedCostIdleDeployment,epoch,default).GetAwaiter().GetResult();
            FinalQaLinkedNeed(lease.Documents.Any(d=>d.Id==13 && d.Kind=="kp" && !d.IsStage && !d.StageRest && !d.Locked && d.CompanyId==2 &&
                d.BaseContractId is null && d.LegalIdentity.AgreementId is null),"cost_idle_exact_parent");
            var profile=Path.Combine(Path.GetTempPath(),"gmc-linked-cost-idle-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile); EstimateUiSettings.CheckProfileDirectory=profile;
            app=Program.CreateApplication(); GridEditInteraction.Install();
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,
                Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            main.InitializeWorkspaceNavigation();main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"cost idle actual workspace");
            FinalQaLinkedNeed(init.GetAwaiter().GetResult(),"cost_idle_workspace");
            main.RetentionOpen(13);var host=(ContentControl)main.FindName("PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView p && p.IsLoaded && p.CanTransferDocument,"cost idle parent opening");
            var page=(EstimateView)host.Content;main.Activate();
            var before=ReadFinalQaLinkedNative(cs,lease.Nonce,witness:true,expectedEpoch:epoch);
            FinalQaLinkedNeed(before.Journal==0&&before.Applied==0&&before.Unique==0&&before.CopyA==7846,"cost_idle_pristine_copy");
            object? State(string name)=>Member(page,name);
            bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
            bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
            const long id=4486;
            var parentBasis=State("_scopedEstimateFinancial");
            var parent=parentBasis is null?null:Member(parentBasis,"Original") as SqlFinancialGraphOriginal;
            var series=parentBasis is null?null:Member(parentBasis,"LinkedQuantities") as SqlEstimateIdentityCommand.LinkedQuantitySeries;
            var document=State("_estimate") as EstimateDocument;
            var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
            var floor=State("_scopedCursor") as SqlWriteFeedCursor;
            var parentGrid=(DataGrid)page.FindName("EstimateGrid");
            var nativeRow=parentGrid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==id);
            FinalQaLinkedNeed(parent is not null&&series is not null&&document is {MoneyFromStages:true,Locked:false}&&identity is not null&&floor is {IsPartial:false}&&
                ReferenceEquals(Member(parentBasis!,"Cursor"),floor)&&ReferenceEquals(State("_scopedIdentityCursor"),floor)&&
                before.Cursor.IsSameCompletedCheckpoint(floor)&&SqlLinkedFinancialGraph.Same(before.Original.Graph,parent.Graph)&&
                series.HasRestCopy(id)&&series.CanReserve(identity,parent,document,floor,nativeRow.Source),"cost_idle_parent_sealed_rest");
            bool all=true;
            foreach(var tab in new[]{"Materials","Summary"})
            {
                phase=tab+"_open";
                ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
                Program.PumpUntil(()=>Idle()&&!Unsafe()&&State("_visibleEstimateMode")?.ToString()==tab.ToLowerInvariant()&&
                    State(tab=="Materials"?"_materialsData":"_costSummaryData") is not null,"cost idle "+tab+" open");
                page.UpdateLayout();
                var grid=(DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
                var basis=State("_scoped"+tab+"Financial");
                var original=basis is null?null:Member(basis,"Original") as SqlFinancialGraphOriginal;
                var cursor=State("_scoped"+tab+"Cursor") as SqlWriteFeedCursor;
                var observed=State(tab=="Materials"?"_materialsFeedObserved":"_summaryFeedObserved") as SqlWriteFeedCursor;
                var feedBasis=State(tab=="Materials"?"_materialsFeedBasis":"_summaryFeedBasis");
                bool dual=original is not null&&cursor is {IsPartial:false}&&observed is {IsPartial:false}&&
                    ReferenceEquals(Member(basis!,"Cursor"),cursor)&&ReferenceEquals(feedBasis,cursor)&&
                    cursor.IsSameCompletedCheckpoint(floor!)&&observed.IsSameCompletedCheckpoint(cursor)&&
                    original.Identity==parent!.Identity&&original.FixtureNonce==parent.FixtureNonce&&
                    original.Graph.OwnerId==13&&ReferenceEquals(parentBasis,State("_scopedEstimateFinancial"))&&ReferenceEquals(floor,State("_scopedCursor"))&&
                    ReferenceEquals(document,State("_estimate"))&&series!.CanReserve(identity!,parent,document!,floor!,nativeRow.Source);
                bool Same(string field,out SqlWriteValue native)
                {
                    var key=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
                    native=parent!.Graph.Cells.GetValueOrDefault(key)!;
                    return native is not null&&original is not null&&original.Graph.Cells.TryGetValue(key,out var local)&&native.Equals(local);
                }
                bool raws=new[]{"qty","formulas","system_id","name","unit","price","purchase_price","parent_id","stage_src","out_of_kp"}.All(f=>Same(f,out _));
                Same("qty",out var qty);Same("price",out var price);
                var row=grid.Items.Cast<object>().Single(r=>PhysicalId(r)==id);
                bool singleton=false,rawSource=false;
                if(row is EstimateView.MaterialsRow material && material.Source is {} source&&State("_materialsData") is CostMaterialsData data)
                {
                    singleton=material is {IsGroup:false,IsSystemHeader:false,IsSub:false,HasChildren:false,HasFact:false}&&
                        source is {Id:4486,ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Supplier.Length:0}&&
                        data.Positions.SingleOrDefault(r=>r.Id==id) is {} retained&&ReferenceEquals(retained,source)&&
                        source.SystemId==nativeRow.Source.SystemId&&source.Name==nativeRow.Source.Name&&source.Unit==nativeRow.Source.Unit&&
                        source.Qty==nativeRow.Source.Qty&&source.Price==nativeRow.Source.Price;
                    rawSource=source.NativeReadValues is {} v&&v.MatchesSaleBefore("qty",qty)&&v.MatchesSaleBefore("price",price);
                }
                else if(row is EstimateView.SummaryRow summary&&State("_costSummaryData") is CostSummaryData summaryData)
                {
                    var summarySource=summaryData.Rows.SingleOrDefault(r=>r.Id==id);
                    singleton=summary is {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierMixed:false,SupplierGroupKey:null,MemberIds:[4486]}&&
                        summarySource is {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false,Supplier.Length:0}&&
                        summarySource.SystemId==nativeRow.Source.SystemId&&summarySource.Name==nativeRow.Source.Name&&summarySource.Unit==nativeRow.Source.Unit&&
                        summarySource.Qty==nativeRow.Source.Qty&&summarySource.UPrice==nativeRow.Source.Price;
                    rawSource=summarySource?.NativeReadValues is {} v&&v.MatchesSaleBefore("qty",qty)&&v.MatchesSaleBefore("price",price);
                }
                Console.WriteLine($"FINALQA_LINKED_COST_IDLE_PROOF tab={tab} root={id} copy={before.CopyA} dual_owner={dual} native_operands={raws} singleton_absence={singleton} published_raw={rawSource}");
                FinalQaLinkedNeed(dual&&raws&&singleton&&rawSource,"cost_idle_dual_native_row_"+tab);
                var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
                    (RuntimeInputBurstChecks.NativeField(tab,string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath) ??
                        RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??""))=="qty");
                var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
                if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
                FinalQaLinkedNeed(cell is not null,"cost_idle_mounted_cell_"+tab);
                DataGridBeginningEditEventArgs? begun=null;int commits=0;bool opened=false,refused=false,clean=false;
                void Begin(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column))begun=e;}
                void End(object? _,DataGridCellEditEndingEventArgs e){if(e.EditAction==DataGridEditAction.Commit)commits++;}
                grid.BeginningEdit+=Begin;grid.CellEditEnding+=End;
                phase=tab+"_type_cancel";
                try
                {
                    GridEditingChecks.Click(cell!,1);
                    FinalQaLinkedNeed(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&
                        cell!.IsKeyboardFocusWithin&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,"cost_idle_single_select_"+tab);
                    var typed=GridEditingChecks.TypeAtCell(cell!,"4");
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    opened=typed.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text=="4";
                    refused=editor is null&&!cell!.IsEditing&&(begun is null||begun.Cancel);
                }
                finally
                {
                    if(ReferenceEquals(grid.CurrentCell.Item,row)&&(cell!.IsEditing||GridEditInteraction.HasPendingEdit(grid)))
                    {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                    clean=!cell!.IsEditing&&commits==0&&!GridEditInteraction.HasPendingEdit(grid);
                    grid.BeginningEdit-=Begin;grid.CellEditEnding-=End;
                }
                Program.PumpUntil(()=>Idle()&&!Unsafe(),"cost idle editor canceled "+tab);
                Console.WriteLine($"FINALQA_LINKED_COST_IDLE tab={tab} opened={opened} refused={refused} begin_seen={begun is not null} canceled={begun?.Cancel} clean={clean} commit_events={commits}");
                all&=clean&&(fixedOffer?opened:refused);
            }
            var after=ReadFinalQaLinkedNative(cs,lease.Nonce,expectedEpoch:epoch);
            bool unchanged=after.Journal==0&&after.Applied==0&&after.Unique==0&&
                before.Cursor.IsSameCompletedCheckpoint(after.Cursor)&&SqlLinkedFinancialGraph.Same(before.Original.Graph,after.Original.Graph);
            Console.WriteLine($"FINALQA_LINKED_COST_IDLE_TERMINAL all={all} graph_unchanged={unchanged} journal={after.Journal} writes=0 no_replay=true");
            return all&&unchanged?0:1;
        }
        catch(Exception ex){Console.Error.WriteLine("FINALQA_LINKED_COST_IDLE_FAIL phase="+phase+" "+ex);return 1;}
        finally {main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=settings;}
    }
}
