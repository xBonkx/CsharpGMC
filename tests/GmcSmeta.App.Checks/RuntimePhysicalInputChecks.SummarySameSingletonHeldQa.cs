using System.Data;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySameSingletonHeldQaFlag="GMC_INPUT_SUMMARY_SAME_SINGLETON_HELD";
    internal const string SummarySameSingletonHeldQaManifest="GMC_INPUT_SUMMARY_SAME_SINGLETON_HELD_MANIFEST";
    private const string SummarySameSingletonHeldQaDb="GmcSmetaPilot_Test_Dot_SummarySameSingletonHeld_20261229B";
    internal static int RunSummarySameSingletonHeldQa(EstimateView page,string connection,string nonce,int document)
    {
        static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("SAME_LABEL_HELD_QA "+why);}
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySameSingletonHeldQaFlag,SummarySameSingletonHeldQaManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        var manifestPath=Path.GetFullPath(Env(SummarySameSingletonHeldQaManifest));
        using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
        string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(Pin("DatabaseGuid"));var epoch=Guid.Parse(Pin("Epoch"));
        var builder=new SqlConnectionStringBuilder(connection);
        Need(Env(SummarySameSingletonHeldQaFlag)=="1" && Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && Env("GMC_INPUT_PHYSICAL_MIXED")=="1" &&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!="") && document==20066 && Env("GMC_COST_DOCUMENT")=="20066" &&
            builder.InitialCatalog==SummarySameSingletonHeldQaDb && Pin("Database")==SummarySameSingletonHeldQaDb && Pin("DataSource")==builder.DataSource &&
            guid!=Guid.Empty && guid==Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")) && epoch!=Guid.Empty && epoch==Guid.Parse(Env("GMC_COST_EPOCH")) &&
            Pin("Deployment").Length==32 && Pin("Deployment")==Env("GMC_COST_DEPLOYMENT") &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && SqlRuntimeAdmission.Active,"exact_fixture");
        object? State(string key)=>Member(page,key);
        var session=(Guid)State("_scopedSession")!;
        bool Unsafe()=>page.HasCellRecovery || State("_saveError") is not null || State("_scopedUnresolved") is not null || State("_serverConflict") is true ||
            State("_scopedQueue") is ContractCellSaveQueue q&&q.Blocked;
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        // Grouping sets _summaryMode before its detached projection completes;
        // NestedCacheAsyncInProgress does not cover that Summary view worker.
        bool SummaryReady()=>Idle() && Equals(State("_visibleEstimateMode"),"summary") && State("SummarySnapshotReady") is true &&
            State("_summaryProjection") is {} projection && Member(projection,"IsPending") is false &&
            State("_summarySearchProjection") is {} search && Member(search,"IsPending") is false &&
            State("_summaryDeferredRows") is null && State("_summaryPendingView") is null &&
            State("_costSummaryData") is CostSummaryData owned &&
            State("_summaryAggregateBaseline") is EstimateView.SummaryProjection {Filtered:false} published &&
            published.Shown==owned.Rows.Count && ReferenceEquals(published.AmountSnapshot.Data,owned) &&
            ReferenceEquals(published.AmountSnapshot,State("_summaryPublishedAmounts"));
        void Wait(Func<bool> done,string why){Program.PumpUntil(()=>Unsafe()||done(),why);Need(!Unsafe()&&done(),why);}
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(stack)!).ToArray();
        SameLabelNative Native()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var q=new SqlCommand("SELECT CASE WHEN (SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())=@g THEN COUNT_BIG(*) ELSE -1 END FROM dbo.gmc_write_operations",conn,tx);
            q.Parameters.Add("@g",SqlDbType.UniqueIdentifier).Value=guid;
            var journal=Convert.ToInt64(q.ExecuteScalar());
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(journal>=0 && !cp.HistoryLost && !cp.Cursor.IsPartial && cp.Cursor.ProtocolEpoch==epoch &&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null} &&
                graph.Identity.ProtocolEpoch==epoch && !graph.Graph.HasOtherContract,"exact_native_owner");
            var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,default,estimateCells:true);
            tx.Commit();return new(graph,identity,cp.Cursor,journal);
        }
        Wait(Idle,"original_idle");
        Need(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"summary_button");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Wait(SummaryReady,"summary_mounted");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"SummaryGrid");
        if(!Equals(State("_summaryMode"),"same"))
            CostTabToolbarChecks.Choose(CostTabToolbarChecks.Named<Button>(panel,"SummaryGroupButton"),"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435");
        Wait(()=>SummaryReady() && Equals(State("_summaryMode"),"same") && State("ScopedSummaryUnfiltered") is true,"same_unfiltered");
        page.UpdateLayout();
        var opening=Native();var data=(CostSummaryData)State("_costSummaryData")!;
        var visible=grid.Items.OfType<EstimateView.SummaryRow>().ToArray();
        var neighbor=visible.FirstOrDefault(r=>r.Kind=="pos" && r.IsMerged && r.PositionId==0 && r.MemberIds.Length>=2);
        var costKeys=data.Rows.ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        var groups=visible.Where(r=>r.Kind=="pos").ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        Console.WriteLine($"SAME_LABEL_HELD_PREFLIGHT native={opening.Identity.Rows.Count} journal={opening.Journal} canonical={data.Rows.Count} groups={groups.Count}/{costKeys.Count} merged={visible.Count(r=>r.IsMerged)} history={History().Length}/{History("_scopedRedo").Length}");
        Need(session!=Guid.Empty,"clean_session");
        Need(opening.Journal==0,"clean_journal");
        Need(opening.Identity.Rows.Count==1248,"exact_native_row_count");
        Need(History().Length==0 && History("_scopedRedo").Length==0,"clean_history");
        Need(State("_scopedCursor") is SqlWriteFeedCursor floor && floor.IsSameCompletedCheckpoint(opening.Cursor),"clean_checkpoint");
        Need(groups.Count==costKeys.Count && !visible.Any(r=>r.Kind=="system") && costKeys.All(g=>
            groups[g.Key].ToArray() is [var shown] && shown.MemberIds.Length==g.Count() &&
            shown.MemberIds.Order().SequenceEqual(g.Select(r=>r.Id).Order()) &&
            shown.PositionId==(shown.MemberIds.Length==1?shown.MemberIds[0]:0)),"exact_mounted_group_partition");
        Need(neighbor is not null,"mounted_merged_neighbor");
        var otherIds=neighbor!.MemberIds.ToArray();
        var parentBasis=State("_scopedEstimateFinancial");var costBasis=State("_scopedSummaryFinancial");
        bool Retained(object? basis,long id)=>basis is not null && Member(basis,"Original") is SqlFinancialGraphOriginal graph &&
            Member(basis,"FinancialRoots") is SqlFinancialGraphCommand.FinancialRootSeries roots &&
            roots.MatchesIdentityOriginal(graph,(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!,id,"name") &&
            roots.MatchesIdentityOriginal(graph,(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!,id,"unit");
        var nativeKeys=opening.Identity.Rows.Values.Where(r=>r.Parent is null && r.Outside!=true)
            .ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        // These are reviewed exact native physical roots in the restored TVINS
        // fixture (one procured, one with proven absence). No chosen fallback
        // root, empty or changed native form can silently replace them.
        var requested=new[]{(Id:71171L,System:32594L,Catalog:55175L,Procurement:(long?)4604L,Field:"name",Sale:5496d,Plan:3297.6d),
            (Id:68663L,System:32647L,Catalog:161L,Procurement:(long?)null,Field:"unit",Sale:0d,Plan:1000000d)};
        Need(Equals(State("_summarySort"),"kp") && State("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal displayed &&
            displayed.Owner==opening.Identity.Owner,"exact native and document order");
        var samples=new List<Sample>();
        var ids=requested.Select(p=>p.Id).ToArray();
        var source=(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!;
        var tab=(SqlFinancialGraphOriginal)Member(costBasis!,"Original")!;
        var roots=(SqlFinancialGraphCommand.FinancialRootSeries)Member(costBasis!,"FinancialRoots")!;
        foreach(var target in requested)
        {
            var raw=opening.Identity.Rows[target.Id];
            var row=visible.Single(r=>r.Kind=="pos" && r.PositionId==target.Id && r.MemberIds.SequenceEqual([target.Id]));
            var native=costKeys[MaterialsMerge.IdentityKey(row.Name,row.Unit)].Single();
            Need(raw==source.Rows[target.Id] && raw is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} &&
                raw.System==target.System && raw.Catalog.MatchesNative(target.Catalog) && raw.Manual.Value is null && raw.Quantity.MatchesNative(1d) &&
                raw.Name.MatchesNative(row.Name) && raw.Unit.MatchesNative(row.Unit) && !opening.Identity.HasChildren(raw.Id) &&
                !otherIds.Contains(raw.Id) && opening.Graph.Graph.Cells[new(SqlWriteEntity.Position,target.Id,"price")].MatchesNative(target.Sale) &&
                opening.Graph.Graph.Cells[new(SqlWriteEntity.Position,target.Id,"purchase_price")].MatchesNative(target.Plan) &&
                nativeKeys[MaterialsMerge.IdentityKey(row.Name,row.Unit)].Single().Id==target.Id &&
                native.Id==target.Id && native.NativeProcurementId==target.Procurement && native is
                    {Work:false,Fact:false,FactPrice:null,Kids:false,ProcurementIdentityKnown:true} &&
                Area.EmptyExtra(raw.Extra.Value as string) && !EstimateStatistics.IsWorkName(row.Name) &&
                Area.AutoArea(row.Name,row.Unit).Value is null && Retained(parentBasis,target.Id) && Retained(costBasis,target.Id) &&
                roots.CanReserveIndependentIdentity(tab,source,target.Id,target.Field,[]) &&
                SqlEstimateIdentityCommand.SupportsSummarySameSingletonText(source,data,target.Id,row.SystemId,row.Name,row.Unit,target.Field,target.Procurement),
                "reviewed singleton "+target.Id);
            var before=(string)(target.Field=="name"?raw.Name.Value:raw.Unit.Value)!;
            var after=target.Field=="name"?"QA held singleton "+guid.ToString("N"):"qa"+guid.ToString("N")[..4];
            Need(before!=after && !costKeys.Contains(MaterialsMerge.IdentityKey(target.Field=="name"?after:row.Name,target.Field=="unit"?after:row.Unit)) &&
                Area.AutoArea(target.Field=="name"?after:row.Name,target.Field=="unit"?after:row.Unit).Value is null,"unique candidate input");
            samples.Add(new(new Slot(samples.Count+1,target.Field,target.Id,true)){Input=after,NativeBefore=before});
        }
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField("Summary",string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath)
             ??RuntimeInputBurstChecks.NativeField("Summary",c.Header?.ToString()??""))==f);
        EstimateView.SummaryRow UI(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="pos" && !r.IsMerged && r.PositionId==id && r.MemberIds.SequenceEqual([id]));
        var procIds=opening.Identity.Rows.Values.Where(r=>r.Parent is null).Select(r=>r.Id).ToArray();
        var proc=ClickCommitProcurement(connection,nonce,document,procIds);
        var marker=Path.Combine(Path.GetDirectoryName(manifestPath)!,guid.ToString("N")+".same-singleton-held.consumed");
        Need(!File.Exists(marker),"unused reviewed fixture");

        var expected=opening.Identity.Rows.ToDictionary(p=>p.Key,p=>p.Value);
        var expectedCells=opening.Graph.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        var seen=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int ix,bool inverse)
        {
            var sample=samples[ix];var target=requested[ix];long id=target.Id;var field=target.Field;
            var before=inverse?sample.Input:(string)sample.NativeBefore!;var after=inverse?(string)sample.NativeBefore!:sample.Input;
            var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
            Need(!step.Result.AlreadyRecorded && seen.Add(receipt.OperationId) && step.Command.Adapter is SqlEstimateIdentityCommand &&
                receipt.Changes is [var change] && change.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field) &&
                change.Before.MatchesNative(before) && change.After.MatchesNative(after) && receipt.GeneratedIdentity is not null,"own receipt "+id);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,step.Command.Intent,step.Result);
            var bytes=receipt.GeneratedIdentity!;
            var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,step.Command.Intent,bytes.Length,default);
            Need(payload is not null&&payload.AsSpan().SequenceEqual(bytes),"durable generated catalog id");
            var cmd=(SqlEstimateIdentityCommand)step.Command.Adapter;
            var delta=cmd.DecodeProof(bytes,new SqlWriteGeneratedIds.RequestIdentity(step.Command.Intent));
            var old=(long)expected[id].Catalog.Value!;
            Need(delta.Count==1 && delta.TryGetValue(id,out var d) && d.Before==old && d.After is >0,"exact generated delta");
            var catalog=delta[id].After!.Value;
            Need(!inverse || catalog==target.Catalog,"undo original catalog");
            var changed=field=="name"?expected[id] with {Name=SqlWriteValue.From(after),Catalog=SqlWriteValue.From(catalog)}:
                expected[id] with {Unit=SqlWriteValue.From(after),Catalog=SqlWriteValue.From(catalog)};
            if(!inverse)Need(cmd.CompanyFinancialRootTextAfter(source,receipt,session)==changed,"typed shared financial label receipt");
            expected[id]=changed;
            expectedCells[new(SqlWriteEntity.Position,id,field)]=SqlWriteValue.From(after);
            var catalogCell=new SqlWriteTarget(SqlWriteEntity.Position,id,"catalog_id");
            if(expectedCells.ContainsKey(catalogCell))expectedCells[catalogCell]=SqlWriteValue.From(catalog);
            using var read=new SqlCommand("SELECT [key] FROM dbo.catalog_items WHERE id=@id",conn,tx);
            read.Parameters.AddWithValue("@id",catalog);
            Need(Equals(read.ExecuteScalar(),Catalog.Key((string)changed.Name.Value!,(string)changed.Unit.Value!)),"exact catalog lookup");
            tx.Commit();
        }
        void Readback()
        {
            var native=Native();
            Need(native.Journal==seen.Count && native.Identity.Rows.Count==expected.Count &&
                expected.All(p=>native.Identity.Rows.TryGetValue(p.Key,out var value)&&value==p.Value) &&
                native.Graph.Graph.Cells.Count==expectedCells.Count && expectedCells.All(p=>native.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value)) &&
                SameClickProcurement(proc,ClickCommitProcurement(connection,nonce,document,procIds)) &&
                State("_scopedCursor") is SqlWriteFeedCursor shown && shown.IsSameCompletedCheckpoint(native.Cursor) &&
                grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="pos"&&r.IsMerged&&r.MemberIds.SequenceEqual(otherIds)),"exact full readback");
            foreach(var target in requested)
                Need(UI(target.Id).Name==(string)expected[target.Id].Name.Value! && UI(target.Id).Unit==(string)expected[target.Id].Unit.Value!,"actual canonical mounted label");
            Console.WriteLine($"SAME_LABEL_HELD_NATIVE J={native.Journal} identity={native.Identity.Rows.Count} graph={native.Graph.Graph.Cells.Count} procurement={proc.Length} neighbor_restored=True");
        }
        var first=samples[0];var second=samples[1];double nextEditor=double.NaN;long enter=0;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                // Execute the reviewed schema-32 SELECT against its exact
                // system_id and physical root BEFORE consuming the test. A
                // column/fixture/preflight error cannot have entered WPF.
                using var hold=new SqlCommand("SELECT id FROM dbo.positions WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE id=@id AND system_id=@sys AND parent_id IS NULL AND stage_src IS NULL",conn,tx){CommandTimeout=3};
                hold.Parameters.AddWithValue("@id",requested[0].Id);hold.Parameters.AddWithValue("@sys",requested[0].System);
                Need(Convert.ToInt64(hold.ExecuteScalar())==requested[0].Id,"exact held physical first root");
                using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(file,leaveOpen:true)){writer.WriteLine(session.ToString("D"));writer.Flush();file.Flush(true);}
                Need(Gesture(grid,UI(first.Slot.Id),Col(first.Slot.Field),first,enterStarting:()=>enter=Stopwatch.GetTimestamp()),"first real gesture "+first.Reason);
                var burst=State("_scopedCellBurst");
                Need(burst is not null && Member(burst,"FinancialRootBasis") is not null && History().Length==0,"first common FIFO reservation before ACK");
                Need(Gesture(grid,UI(second.Slot.Id),Col(second.Slot.Field),second,editorReady:()=>{
                    nextEditor=Stopwatch.GetElapsedTime(enter).TotalMilliseconds;
                    Need(ReferenceEquals(burst,State("_scopedCellBurst"))&&History().Length==0,"same pending native owner at second editor");
                },enterStarting:()=>{}),"second real gesture "+second.Reason);
                Need(ReferenceEquals(burst,State("_scopedCellBurst")) && Member(burst!,"FinancialTextReservations") is System.Collections.IDictionary {Count:2} &&
                    History().Length==0 && Displayed(UI(first.Slot.Id),first.Slot.Field)==first.Input && Displayed(UI(second.Slot.Id),second.Slot.Field)==second.Input,
                    "two reserved and immediately painted slots before ACK");
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;var watch=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||watch.ElapsedMilliseconds>=2500,"actual held first SQL writer");
                Need(blocked && History().Length==0 && Native().Journal==0,"actual SQL block, no first ACK or write before next editor");
                Console.WriteLine($"SAME_LABEL_HELD first_enter_ms={first.EnterMs:F1} second_editor_ms={nextEditor:F1} second_enter_ms={second.EnterMs:F1} reservations=2 blocked=True journal=0");
            }
            finally{tx.Rollback();}
        }
        Wait(()=>SummaryReady()&&History().Length==2,"actual pair settled");
        Receipt(History()[0],0,false);Receipt(History()[1],1,false);Readback();
        for(int i=1;i>=0;i--)
        {
            Need(page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own undo available");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>SummaryReady()&&History().Length==i&&History("_scopedRedo").Length==2-i,"own undo settled");
            Receipt(History("_scopedRedo")[^1],i,true);Readback();
        }
        Need(expected.All(p=>opening.Identity.Rows[p.Key]==p.Value)&&expectedCells.All(p=>opening.Graph.Graph.Cells[p.Key].Equals(p.Value)),"full original restored");
        Console.WriteLine("SAME_LABEL_HELD_PROVED forward=2 undo=2 J=4 original_restored=True");
        return 0;
    }
}