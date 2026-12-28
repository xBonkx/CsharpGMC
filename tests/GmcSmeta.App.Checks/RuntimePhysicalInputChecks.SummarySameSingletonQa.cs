using System.Data;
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
    internal const string SummarySameSingletonQaFlag="GMC_INPUT_SUMMARY_SAME_SINGLETON";
    internal const string SummarySameSingletonQaManifest="GMC_INPUT_SUMMARY_SAME_SINGLETON_MANIFEST";
    private const string SummarySameSingletonQaDb="GmcSmetaPilot_Test_Dot_SummarySameSingleton_20261228";
    private sealed record SameLabelNative(SqlFinancialGraphOriginal Graph,SqlEstimateIdentityOriginal Identity,
        SqlWriteFeedCursor Cursor,long Journal);

    internal static int RunSummarySameSingletonQa(EstimateView page,string connection,string nonce,int document)
    {
        static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("SAME_LABEL_QA "+why);}
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySameSingletonQaFlag,SummarySameSingletonQaManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        var manifestPath=Path.GetFullPath(Env(SummarySameSingletonQaManifest));
        using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
        string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(Pin("DatabaseGuid"));var epoch=Guid.Parse(Pin("Epoch"));
        var builder=new SqlConnectionStringBuilder(connection);
        Need(Env(SummarySameSingletonQaFlag)=="1" && Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && Env("GMC_INPUT_PHYSICAL_MIXED")=="1" &&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!="") && document==20066 && Env("GMC_COST_DOCUMENT")=="20066" &&
            builder.InitialCatalog==SummarySameSingletonQaDb && Pin("Database")==SummarySameSingletonQaDb && Pin("DataSource")==builder.DataSource &&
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
        Console.WriteLine($"SAME_LABEL_PREFLIGHT native={opening.Identity.Rows.Count} journal={opening.Journal} canonical={data.Rows.Count} groups={groups.Count}/{costKeys.Count} merged={visible.Count(r=>r.IsMerged)} history={History().Length}/{History("_scopedRedo").Length}");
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
        var candidates=visible.Where(r=>r.Kind=="pos" && !r.IsWork && !r.IsTransport && !r.IsFact && !r.HasKids &&
            r.MemberIds.Length==1 && r.MemberIds[0]==r.PositionId && !otherIds.Contains(r.PositionId)).SelectMany(r=>
        {
            var key=MaterialsMerge.IdentityKey(r.Name,r.Unit);
            var roots=nativeKeys[key].ToArray();var rows=costKeys[key].ToArray();
            if(roots is not [var prior] || rows is not [var shown] || prior.Id!=r.PositionId || shown.Id!=prior.Id ||
                prior.System!=r.SystemId || prior.StageSource is not null || prior.SourceOwner is not null || prior.Outside!=false ||
                prior.Manual.Value is not null || !prior.Name.MatchesNative(r.Name) || !prior.Unit.MatchesNative(r.Unit) ||
                prior.Catalog.Value is not long || !Retained(parentBasis,prior.Id) || !Retained(costBasis,prior.Id) ||
                opening.Identity.HasChildren(prior.Id) || SqlEstimateIdentityOriginal.Summary(prior) ||
                shown.Work || shown.Fact || shown.FactPrice is not null || shown.Kids || !shown.ProcurementIdentityKnown ||
                !Area.EmptyExtra(prior.Extra.Value as string) || EstimateStatistics.IsWorkName(r.Name) || Area.AutoArea(r.Name,r.Unit).Value is not null)
                return Array.Empty<CostSummaryRow>();
            return new[]{shown};
        }).ToArray();
        var chosen=candidates.GroupBy(p=>p.NativeProcurementId is null).Select(g=>g.OrderBy(p=>p.Id).First()).ToArray();
        Console.WriteLine($"SAME_LABEL_FIXTURE present={candidates.Count(r=>r.NativeProcurementId is >0)} absent={candidates.Count(r=>r.NativeProcurementId is null)}");
        if(chosen.Length==0){Console.WriteLine("SAME_LABEL_NOT_EXERCISED no complete candidate; no writes");return 3;}
        var marker=Path.Combine(Path.GetDirectoryName(manifestPath)!,guid.ToString("N")+".same-singleton.consumed");
        using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(file,leaveOpen:true)){writer.WriteLine(session.ToString("D"));writer.Flush();file.Flush(true);}
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField("Summary",string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath)
             ??RuntimeInputBurstChecks.NativeField("Summary",c.Header?.ToString()??""))==f);
        EstimateView.SummaryRow UI(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="pos" && !r.IsMerged && r.PositionId==id && r.MemberIds.SequenceEqual([id]));
        var touched=chosen.Select(r=>r.Id).Concat(otherIds).Distinct().ToArray();
        var proc=ClickCommitProcurement(connection,nonce,document,touched);
        long CheckReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,long id,string field,string before,string after,long oldCatalog)
        {
            Need(!step.Result.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result) &&
                step.Command.Adapter is SqlEstimateIdentityCommand && step.Result.Receipt!.GeneratedIdentity is not null &&
                step.Result.Receipt.Changes is [var change] && change.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field) &&
                change.Before.MatchesNative(before) && change.After.MatchesNative(after),"exact_selected_receipt");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,step.Command.Intent,step.Result);
            var bytes=step.Result.Receipt!.GeneratedIdentity!;
            var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,step.Command.Intent,bytes.Length,default);
            Need(payload is not null&&payload.AsSpan().SequenceEqual(bytes),"durable_catalog_artifact");
            var delta=((SqlEstimateIdentityCommand)step.Command.Adapter).DecodeProof(bytes,new SqlWriteGeneratedIds.RequestIdentity(step.Command.Intent));
            Need(delta.Count==1 && delta.TryGetValue(id,out var d) && d.Before==oldCatalog && d.After is >0,"exact_catalog_reassignment");
            var catalog=delta[id].After!.Value;
            using var cmd=new SqlCommand("SELECT [key] FROM dbo.catalog_items WHERE id=@cat",conn,tx);
            cmd.Parameters.AddWithValue("@cat",catalog);
            var original=opening.Identity.Rows[id];
            Need(Equals(cmd.ExecuteScalar(),Catalog.Key(field=="name"?after:(string)original.Name.Value!,field=="unit"?after:(string)original.Unit.Value!)),"native_catalog_key");
            tx.Commit();return catalog;
        }
        int count=0;
        foreach(var target in chosen)
        foreach(var field in new[]{"name","unit"})
        {
            long id=target.Id; var raw=opening.Identity.Rows[id];
            var before=(string)(field=="name"?raw.Name.Value:raw.Unit.Value)!;
            var after=field=="name"?"QA singleton "+Guid.NewGuid().ToString("N"):"qa"+Guid.NewGuid().ToString("N")[..4];
            Need(Area.AutoArea(field=="name"?after:target.Name,field=="unit"?after:target.Unit).Value is null &&
                !costKeys.Contains(MaterialsMerge.IdentityKey(field=="name"?after:target.Name,field=="unit"?after:target.Unit)),"unique_dataset_label");
            Need(Native().Journal==count,"no_interleaved_before_forward");
            var sample=new Sample(new Slot(1,field,id,true)){Input=after,NativeBefore=before};
            Need(Gesture(grid,UI(id),Col(field),sample,enterStarting:()=>{}),"physical_input_"+field+"_"+sample.Reason);
            Wait(()=>SummaryReady() && History().Length==1,"forward_idle");
            var step=History().Single();var oldCat=(long)raw.Catalog.Value!;
            var cat=CheckReceipt(step,id,field,before,after,oldCat);
            var changed=Native();
            var post=field=="name"?raw with {Name=SqlWriteValue.From(after),Catalog=SqlWriteValue.From(cat)}:
                raw with {Unit=SqlWriteValue.From(after),Catalog=SqlWriteValue.From(cat)};
            bool OtherState(SameLabelNative snapshot,SqlEstimateIdentityOriginal.Row selected,string label,long catalog)=>
                snapshot.Identity.Rows.Count==opening.Identity.Rows.Count &&
                opening.Identity.Rows.All(kv=>snapshot.Identity.Rows.TryGetValue(kv.Key,out var actual)&&actual==(kv.Key==id?selected:kv.Value)) &&
                snapshot.Graph.Graph.Cells.Count==opening.Graph.Graph.Cells.Count &&
                opening.Graph.Graph.Cells.All(kv=>snapshot.Graph.Graph.Cells.TryGetValue(kv.Key,out var value)&&
                    value.Equals(kv.Key==new SqlWriteTarget(SqlWriteEntity.Position,id,field)?SqlWriteValue.From(label):
                        kv.Key==new SqlWriteTarget(SqlWriteEntity.Position,id,"catalog_id")?SqlWriteValue.From(catalog):kv.Value)) &&
                SameClickProcurement(proc,ClickCommitProcurement(connection,nonce,document,touched)) &&
                grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="pos" && r.IsMerged && r.MemberIds.SequenceEqual(otherIds));
            Need(changed.Journal==count+1 && OtherState(changed,post,after,cat) && Displayed(UI(id),field)==after,"exact_forward_graph_neighbor");
            Need(page.FindName("UndoButton") is Button {IsEnabled:true},"own_undo_button");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>SummaryReady() && History().Length==0 && History("_scopedRedo").Length==1,"undo_idle");
            var inverse=History("_scopedRedo").Single();
            Need(CheckReceipt(inverse,id,field,after,before,cat)==oldCat,"own_inverse_catalog");
            var restored=Native();
            Need(restored.Journal==count+2 && OtherState(restored,raw,before,oldCat) && Displayed(UI(id),field)==before,"exact_undo_graph_neighbor");
            count+=2;
            Console.WriteLine($"SAME_LABEL_PROVED field={field} procurement={(target.NativeProcurementId is null?"absent":"present")} enter_ms={sample.EnterMs:F1} journal={restored.Journal} restored=True");
        }
        return 0;
    }
}
