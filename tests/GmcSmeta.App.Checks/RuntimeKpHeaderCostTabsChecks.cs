using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.App.Checks;

// CTX-023: real header properties from each active financial tab, including
// unchanged save, actual cancel, one name mutation and its own inverse.
internal static class RuntimeKpHeaderCostTabsChecks
{
    internal const string Flag="GMC_INPUT_KP_HEADER_COST_TABS_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private sealed record Fixture(string Database,string Deployment,Guid DatabaseGuid,Guid Epoch,string Attempt,bool TotalsOnly);
    private static readonly Fixture FixtureB=new("GmcSmetaPilot_Test_Dot_KpHeaderCostTabs_20261227B",
        "7652643765274cebac4f05158112f287",Guid.Parse("074f36a4-ba66-45f1-bcdc-38b66ff6c697"),
        Guid.Parse("556cc243-3022-4529-ac9f-5e0e09390a76"),"kpHeaderCostTabsB-attempt.json",false);
    private static readonly Fixture FixtureC=new("GmcSmetaPilot_Test_Dot_KpHeaderCostTabs_20261227C",
        "7b726fdef9d44c9d9561dda79bec6833",Guid.Parse("7c3e7b1e-8487-4377-86b9-99b1fe669c53"),
        Guid.Parse("fedbeb96-6f27-41d2-af6d-bb542abfbe39"),"kpHeaderCostTabsC-attempt.json",true);
    private static Fixture? _fixture;
    private static Fixture CurrentFixture=>_fixture??throw new InvalidOperationException("Exact header fixture not selected");
    private static string Database=>CurrentFixture.Database;
    private static string Deployment=>CurrentFixture.Deployment;
    private static Guid DatabaseGuid=>CurrentFixture.DatabaseGuid;
    private static Guid Epoch=>CurrentFixture.Epoch;
    private const int Document=24,ObjectId=1;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",CurrentFixture.Attempt);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("KP_HEADER_COST_TABS: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        var selected=new[]{FixtureB,FixtureC}.SingleOrDefault(f=>f.Database==catalog&&f.DatabaseGuid==guid&&
            f.Deployment==deployment&&f.Epoch==epoch)??throw new InvalidOperationException("Exact reviewed header fixture required");
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeKpPhaseMenuChecks.Flag))&&
            document==Document&&(_fixture is null||ReferenceEquals(_fixture,selected)),
            "exact fresh reviewed standalone header test required; never replay");
        _fixture=selected;
        Need(!File.Exists(AttemptPath),"header fixture already consumed; never replay");
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T match)yield return match;
            foreach(var descendant in Descendants<T>(child))yield return descendant;
        }
    }
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsEnabled,"actual button inaccessible: "+button.Name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        RuntimeKpPhaseMenuChecks.Native Read(bool pristine=false)=>
            RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,pristine);
        var baseline=Read(pristine:true);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,StartedUtc=DateTime.UtcNow});
        string original=baseline.Basis.Row.Name??throw new InvalidOperationException("Native original name is NULL");
        Need(original.Length>0&&original.Trim()==original&&baseline.Metadata.Name==original&&
            baseline.Basis.Row.Note=="","reviewed name or note changed");
        string edited=original+" [header-tab-test]";
        object? F(string name)=>page.GetType().GetField(name,Members)?.GetValue(page)??page.GetType().GetProperty(name,Members)?.GetValue(page);
        object? Method(string name,params object[] args)=>page.GetType().GetMethod(name,Members)!.Invoke(page,args);
        bool Failed()=>F("_serverConflict") is true||F("_saveError") is not null||F("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            F("_scopedContractHeaderOpening") is false&&!Failed();
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("Missing actual page owner");
        var session=(Guid)F("_scopedSession")!;
        var button=(Button)page.FindName("EditTitleButton");
        var title=(TextBlock)page.FindName("TitleText");
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)F(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(string phase,Func<bool> until)
        {
            try { Program.PumpUntil(()=>Failed()||until(),phase); }
            finally
            {
                if(Failed()||!until())
                {
                    var tab=F("_visibleEstimateMode");
                    Console.WriteLine($"KP_HEADER_WAIT phase={phase} mode={tab} transfer={page.CanTransferDocument} "+
                        $"busy={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} "+
                        $"header_open={F("_scopedContractHeaderOpening")} header_ready={HeaderReady()} "+
                        $"material_request={F("ScopedMaterialsRequestReady")} material_same={SameFloor("_scopedMaterialsCursor")} "+
                        $"summary_display={F("SummaryDisplayCurrent")} summary_same={SameFloor("_scopedSummaryCursor")} "+
                        $"totals_writer_ready={F("TotalsSnapshotReady")} totals_same={SameFloor("_totalsPublishedCursor")} "+
                        $"totals_revision={F("_totalsRevision")} parent_revision={page.ServerRevision} "+
                        $"totals_data={F("_costTotalsData") is CostTotalsData} totals_shown={F("_totalsShownData") is CostTotalsData} "+
                        $"totals_packet={F("_totalsPublishedRead") is SqlServerCostTotals.OwnedTotals} "+
                        $"totals_owner_same={ReferenceEquals(F("_totalsFeedOwner"),F("_scopedCursor"))} "+
                        $"totals_binding_incomplete={F("_totalsBindingIncomplete")} totals_grid_rows={(F("TotalsGrid") as DataGrid)?.Items.Count} "+
                        $"material_loading={F("_materialsLoading")} summary_loading={F("_summaryLoading")} totals_loading={F("_totalsLoading")} "+
                        $"status=<{((TextBlock)main.FindName("StatusText")).Text}>");
                }
            }
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        FrameworkElement Panel(string tab)=>(FrameworkElement)page.FindName(tab+"Panel");
        bool Current(string tab)=>Equals(F("_visibleEstimateMode"),tab.ToLowerInvariant())&&Panel(tab).IsVisible&&
            ReferenceEquals(Panel(tab),Method("ScopedContractHeaderPanel"))&&main.IsCurrentEstimatePage(Document,ObjectId,page)&&
            Equals(F("_scopedReadNonce"),nonce)&&Equals(F("_scopedSession"),session);
        bool HeaderReady()=>F("_estimate") is EstimateDocument snapshot&&Method("CanStartScopedContractHeader",snapshot) is true;
        bool SameFloor(string field)=>F("_scopedCursor") is SqlWriteFeedCursor owner&&
            F(field) is SqlWriteFeedCursor displayed&&displayed.IsSameCompletedCheckpoint(owner);
        // MaterialsSnapshotReady is the legacy writer's predicate, impossible in an
        // owned scope. The header uses current displayed native data, not a row writer.
        bool DisplayReady(string tab)=>tab switch
        {
            "Materials"=>F("ScopedMaterialsRequestReady") is true&&F("_materialsData") is CostMaterialsData&&
                SameFloor("_scopedMaterialsCursor")&&ReferenceEquals(F("_scopedMaterialsCursor"),F("_materialsFeedBasis")),
            "Summary"=>F("SummaryDisplayCurrent") is true&&F("_costSummaryData") is CostSummaryData&&
                SameFloor("_scopedSummaryCursor")&&ReferenceEquals(F("_scopedSummaryOwner"),F("_scopedCursor")),
            // The article writer original is a separate role. Header properties
            // need the actual settled displayed native Totals, even read-only articles.
            "Totals"=>F("_totalsLoading") is false&&F("_totalsBindingIncomplete") is false&&
                Equals(F("_totalsRevision"),page.ServerRevision)&&F("_costTotalsData") is CostTotalsData totals&&
                F("_totalsShownData") is CostTotalsData shown&&shown.SameTotals(totals)&&
                F("TotalsGrid") is DataGrid {IsVisible:true,Items.Count:>0}&&
                F("_totalsPublishedRead") is SqlServerCostTotals.OwnedTotals read&&ReferenceEquals(read.Totals,totals)&&
                SameFloor("_totalsPublishedCursor")&&ReferenceEquals(F("_totalsFeedOwner"),F("_scopedCursor"))&&
                ReferenceEquals(read.Cursor,F("_totalsPublishedCursor")),
            _=>false
        };
        bool TabReady(string tab)=>Ready()&&Current(tab)&&DisplayReady(tab)&&HeaderReady();
        void Tab(string tab)
        {
            ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
            Wait(tab+" native visible tab",()=>TabReady(tab));
            Console.WriteLine($"KP_HEADER_TAB mode={tab} ready={TabReady(tab)} display_ready={DisplayReady(tab)} "+
                $"header_ready={HeaderReady()} totals_article_writer_ready={F("TotalsSnapshotReady")}");
        }
        void Frame(string tab,string name,long journal)
        {
            var a=Read();
            var expectedRow=baseline.Basis.Row with {Name=name,Display=baseline.Basis.Row.Display with {Name=name}};
            var expectedMetadata=baseline.Metadata with {Name=name,Title=AgreementPresentation.FormatDocumentTitle(
                baseline.Metadata.KindTitle,baseline.Metadata.Number,baseline.Metadata.Date,name)};
            var nameTarget=new SqlWriteTarget(SqlWriteEntity.Contract,Document,"name");
            Need(a.Journal==journal&&a.Basis.Controls==baseline.Basis.Controls&&a.Basis.Identity.SameNative(baseline.Basis.Identity)&&
                a.Basis.Row==expectedRow&&a.Metadata==expectedMetadata&&a.Graph.OwnerId==baseline.Graph.OwnerId&&
                a.Graph.Cells.Count==baseline.Graph.Cells.Count&&baseline.Graph.Cells.ContainsKey(nameTarget)&&
                baseline.Graph.Cells.All(p=>a.Graph.Cells.TryGetValue(p.Key,out var value)&&
                    (p.Key==nameTarget?value.MatchesNative(name):p.Value.Equals(value))),
                "native header, collateral or graph mismatch");
            Need(Current(tab)&&F("_estimate") is EstimateDocument d&&d.ContractId==Document&&d.Title.Contains(name,StringComparison.Ordinal)&&
                title.Text==EstimateVisualPolicy.HeaderText(d.Title,d.AnnexDisplayTitle,d.ObjectName,d.KindTitle,d.Company).Title&&
                title.Text.Contains(name,StringComparison.Ordinal)&&F("_doc") is DocRow m&&m.Id==Document&&m.Name==name&&
                F("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(a.Cursor),
                "visible header, current financial panel, owner or checkpoint differs");
            Console.WriteLine($"KP_HEADER_FRAME mode={tab} journal={journal} native_graph_cells={a.Graph.Cells.Count} name_exact=true");
        }
        void Modal(string tab,string name,string? next,bool cancel)
        {
            Need(TabReady(tab)&&button.IsVisible&&button.IsEnabled&&F("_estimate") is EstimateDocument snapshot&&
                Method("CanStartScopedContractHeader",snapshot) is true,"actual header guard not ready");
            var current=F("_estimate");var doc=F("_doc");var floor=F("_scopedCursor");var visit=F("_scopedEstimateVisit");
            Exception? error=null;
            bool opened=false;
            CostTabToolbarChecks.OpenModal<ContractDialog>(()=>Click(button),dialog=>
            {
                try
                {
                    Need(dialog.Owner==main&&Current(tab)&&ReferenceEquals(doc,F("_doc"))&&ReferenceEquals(current,F("_estimate"))&&
                        ReferenceEquals(floor,F("_scopedCursor"))&&Equals(visit,F("_scopedEstimateVisit"))&&
                        F("_scopedContractHeaderOpening") is true&&dialog.NameBox.Text==name&&!dialog.NameBox.IsReadOnly&&
                        dialog.NoteBox.Text==baseline.Basis.Row.Display.Note&&dialog.SelectedCompanyId==baseline.Basis.Identity.CompanyId&&
                        dialog.DateBox.Text==baseline.Basis.Identity.Date&&dialog.NumberBox.Text==baseline.Basis.Identity.Number&&
                        dialog.KindCombo.IsEnabled==false,"modal contents or exact active panel owner differ");
                    if(next is not null)dialog.NameBox.Text=next;
                    opened=true;
                    Click(cancel?Descendants<Button>(dialog).Single(b=>b.IsCancel):dialog.OkButton);
                }
                catch(Exception ex){error=ex;dialog.DialogResult=false;}
            });
            Need(opened&&error is null,"actual ContractDialog failed: "+error?.Message);
        }
        if(!CurrentFixture.TotalsOnly)
        {
            Tab("Materials");Frame("Materials",original,0);
            Modal("Materials",original,edited,cancel:true);
            Wait("materials cancel settles",()=>TabReady("Materials"));Frame("Materials",original,0);
            Need(History().Length==0&&History(false).Length==0,"cancel wrote history");
            Console.WriteLine("KP_HEADER_MODAL materials cancel edited draft: journal0");
            Tab("Summary");Frame("Summary",original,0);
            Modal("Summary",original,null,cancel:false);
            Wait("summary unchanged save settles",()=>TabReady("Summary"));Frame("Summary",original,0);
            Need(History().Length==0&&History(false).Length==0,"unchanged save wrote history");
            Console.WriteLine("KP_HEADER_MODAL summary unchanged Save: journal0");
        }
        else Need(History().Length==0&&History(false).Length==0,"fresh Totals-only history required");
        Tab("Totals");Frame("Totals",original,0);
        var operations=new HashSet<Guid>();
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,string before,string after)
        {
            var cmd=step.Command;
            Need(cmd.Adapter is Command {IsKpPhaseChange:false}&&operations.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,Document,"name")&&
                change.Expected.MatchesNative(before)&&change.Desired.MatchesNative(after),"wrong name intent/owner");
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
            var basis=Command.ReadInSnapshot(conn,tx,Document,ObjectId,Epoch,default);
            Need(((Command)cmd.Adapter).MatchesReadback(basis,receipt)&&basis.Row.Name==after,"wrong native receipt/readback");
            tx.Commit();
            Console.WriteLine($"KP_HEADER_RECEIPT operation={cmd.Intent.OperationId:D} native=true");
        }
        Modal("Totals",original,edited,cancel:false);
        Wait("Totals header save authoritative",()=>TabReady("Totals")&&History().Length==1&&F("_doc") is DocRow m&&m.Name==edited);
        Frame("Totals",edited,1);Verify(History()[^1],original,edited);
        var undo=(Button)page.FindName("UndoButton");
        Need(undo.IsVisible&&undo.IsEnabled,"Totals own Undo not enabled");
        Click(undo);
        Wait("Totals own header Undo authoritative",()=>TabReady("Totals")&&History().Length==0&&History(false).Length==1&&
            F("_doc") is DocRow m&&m.Name==original);
        Frame("Totals",original,2);Verify(History(false)[^1],edited,original);
        Need(operations.Count==2,"wrong history receipt count");
        Console.WriteLine(CurrentFixture.TotalsOnly
            ?"KP_HEADER_TOTALS_ONLY PASS: actual Totals name Save + own Undo, exact active owner/panel/native collateral graph, journal0/1/2; Materials/Summary evidence is separate B."
            :"KP_HEADER_COST_TABS PASS: actual Materials Cancel, unchanged Summary Save, Totals name Save + own Undo; exact active owner/panel/native collateral graph, journal0/0/1/2.");
        return 0;
    }
}
