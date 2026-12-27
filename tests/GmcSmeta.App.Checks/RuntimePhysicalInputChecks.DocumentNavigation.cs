using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    internal const string TwinDocumentNavFlag="GMC_INPUT_TWIN_DOCUMENT_NAV";
    private sealed record NavDoc(int Id,int ObjectId,int Positions,long Row);
    private static readonly NavDoc[] NavDocs=[new(20066,10016,1248,57957),new(39,13,16,16762)];
    private static SqlWriteTarget NavPrice(NavDoc doc)=>new(SqlWriteEntity.Position,doc.Row,"price");
    private sealed record NavNative(SqlWriteFeedCursor Cursor,SqlFinancialGraphOriginal[] Originals,long Journal);
    internal static int RunTwinDocumentNavigation(MainWindow window,string connection,string nonce,int document,IReadOnlyList<DocRow> documents)
    {
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_DOCUMENT_NAV: "+why);}
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        string variant=Env("GMC_TWIN_NAV_DEFERRED_MODE") is {Length:>0} mode?mode:"auto";
        Need(variant is ("auto" or "cancel"),"exact deferred navigation variant");
        var builder=new SqlConnectionStringBuilder(connection);
        var manifest=Env("GMC_TWIN_NAV_MANIFEST").Split('|');
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",TwinDocumentNavFlag};
        Need(Env(TwinDocumentNavFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==NavDocs[0].Id&&Env("GMC_COST_DOCUMENT")=="20066"&&manifest.Length==9&&
            manifest[0].StartsWith("GmcSmetaPilot_TxMeasure_20261228",StringComparison.Ordinal)&&manifest[0]==builder.InitialCatalog&&
            manifest[1]==builder.DataSource&&manifest[2]==Env("GMC_INPUT_DATABASE_GUID")&&manifest[3]==Env("GMC_COST_DEPLOYMENT")&&
            manifest[4]==Env("GMC_COST_EPOCH")&&manifest[5]=="39"&&manifest[6]=="13"&&manifest[7]=="16"&&manifest[8]=="16762"&&
            SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"exact explicit fresh Twin navigation manifest");
        if(!Guid.TryParse(manifest[2],out var db)||db==Guid.Empty||!Guid.TryParse(manifest[4],out var epoch)||epoch==Guid.Empty)
            throw new InvalidOperationException("TWIN_DOCUMENT_NAV: exact nonempty database/epoch GUID required");
        SqlRuntimeAdmission.RequireEpoch(epoch);
        var metadata=NavDocs.Select(d=>documents.Single(m=>m.Id==d.Id)).ToArray();
        Need(metadata.Select((m,i)=>m is {Kind:"kp",StageOf:null,StageRest:false,Locked:false,IsKpArchived:false,CompanyId:2}&&
            m.ObjectId==NavDocs[i].ObjectId).All(x=>x),"exact two independent tree metadata owners");
        NavNative Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
            Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"native epoch changed");
            var originals=new List<SqlFinancialGraphOriginal>();
            foreach(var d in NavDocs)
            {
                using(var cmd=new SqlCommand("""
                    SELECT CONVERT(bit,CASE WHEN EXISTS(
                        SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                        WHERE c.id=@doc AND c.object_id=@owner AND c.company_id=2 AND c.kind=N'kp' AND c.locked=0
                        AND c.stage_of IS NULL AND c.stage_rest=0 AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND o.archived=0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@doc) AND [value] IS NOT NULL)
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@doc OR base_contract_id=@doc)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@doc)
                    AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc)=@positions
                    AND EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                        WHERE p.id=@position AND s.contract_id=@doc AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                        AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id)
                        AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
                        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sh WHERE sh.position_id=p.id)
                        AND (@doc<>39 OR p.system_id=1642)
                        AND (SELECT COUNT_BIG(*) FROM dbo.procurement q WHERE q.position_id=p.id)=1)
                    THEN 1 ELSE 0 END);
                    """,conn,tx))
                {
                    cmd.Parameters.AddWithValue("@doc",d.Id);cmd.Parameters.AddWithValue("@owner",d.ObjectId);
                    cmd.Parameters.AddWithValue("@positions",d.Positions);cmd.Parameters.AddWithValue("@position",d.Row);
                    Need(cmd.ExecuteScalar() is true,"independent native contract/row proof "+d.Id);
                }
                var graph=SqlFinancialGraphOriginal.Capture(conn,tx,d.Id,nonce,estimateCells:true);
                Need(graph.Identity is {Kind:"kp",CompanyId:2,StageOf:null,AgreementId:null,BaseContractId:null,Locked:false} owner&&
                    owner.ContractId==d.Id&&owner.ObjectId==d.ObjectId&&graph.Graph.HasCompleteNativeSnapshot&&!graph.Graph.HasOtherContract&&
                    graph.Graph.Cells.TryGetValue(NavPrice(d),out var price)&&price.Value is double raw&&double.IsFinite(raw),
                    "exact canonical native financial basis "+d.Id);
                originals.Add(graph);
            }
            using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
            var count=(long)journal.ExecuteScalar()!;
            tx.Commit();return new(cursor,originals.ToArray(),count);
        }
        var baseline=Read();
        Need(baseline.Journal==0,"fresh journal required; never replay");
        var markerDir=Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Document-Nav-Consumed");
        Directory.CreateDirectory(markerDir);
        using(var marker=new FileStream(Path.Combine(markerDir,$"{db:N}-{epoch:N}.once"),FileMode.CreateNew)){}
        var (tree,host,nodes)=RuntimeOpeningOverlapChecks.ResolveRealTreeTargets(window,metadata);
        var deferredHint=(TextBlock)window.FindName("NavigationRefusal");
        const string pendingHint="Выбранное КП откроется после сверки сохранения.";
        bool OwnHintVisible()=>deferredHint.IsVisible&&deferredHint.Text==pendingHint;
        bool Mounted(EstimateView v,int i)=>ReferenceEquals(host.Content,v)&&ReferenceEquals(tree.SelectedItem,nodes[i])&&
            v.IsLoaded&&v.MatchesDocumentIdentity(metadata[i])&&window.IsCurrentEstimatePage(NavDocs[i].Id,NavDocs[i].ObjectId,v);
        bool Unsafe(EstimateView v)=>v.HasCellRecovery||Member(v,"_serverConflict") is true||Member(v,"_saveError") is not null||Member(v,"_scopedUnresolved") is not null;
        bool Settled(EstimateView v)=>!v.HasUnsettledCacheWrites&&!v.CacheReadOrWriteInProgress&&!v.NestedCacheAsyncInProgress&&!Unsafe(v);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(EstimateView v,bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Member(v,undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        bool Same(SqlFinancialGraphOriginal x,SqlFinancialGraphOriginal y)=>x.Identity==y.Identity&&SqlLinkedFinancialGraph.Same(x.Graph,y.Graph);
        void ExactPriceOnly(SqlFinancialGraphOriginal prior,SqlFinancialGraphOriginal current,int i,SqlWriteValue wanted)
        {
            var target=NavPrice(NavDocs[i]);
            Need(prior.Identity==current.Identity&&SqlLinkedFinancialGraph.Snapshot.SameMembership(prior.Graph,current.Graph)&&
                prior.Graph.Cells.All(p=>current.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Key==target?wanted:p.Value)),
                "native price delta or independent collateral differs "+NavDocs[i].Id);
        }
        FrameworkElement Header(int i)
        {
            var node=nodes[i];node.BringIntoView();window.UpdateLayout();node.ApplyTemplate();
            return node.Template.FindName("HeaderBorder",node) is FrameworkElement {IsVisible:true} header?header:
                throw new InvalidOperationException("TWIN_DOCUMENT_NAV: real sidebar header not visible");
        }
        EstimateView Open(int i)
        {
            var clock=Stopwatch.StartNew();GridEditingChecks.Click(Header(i),1);
            if(host.Content is EstimateView previous&&!Mounted(previous,i))
                Console.WriteLine($"TWIN_NAV_CLICK_EDGE requested={NavDocs[i].Id} selected_target={ReferenceEquals(tree.SelectedItem,nodes[i])} pending={previous.HasUnsettledCacheWrites} nested={previous.HasNestedCacheActivity} cache_busy={previous.CacheReadOrWriteInProgress} transfer={previous.CanTransferDocument}");
            Program.PumpUntil(()=>host.Content is EstimateView v&&(Unsafe(v)||Mounted(v,i)&&Settled(v)&&v.CanTransferDocument),
                "actual sidebar open "+NavDocs[i].Id);
            var v=(EstimateView)host.Content;
            Need(Mounted(v,i)&&Settled(v)&&v.CanTransferDocument&&v.ScopedNonce==nonce&&
                v.ScopedCursor is {IsPartial:false}&&Member(v,"_estimate") is EstimateDocument d&&d.ContractId==NavDocs[i].Id,
                "destination publication/owner mismatch");
            Console.WriteLine($"TWIN_NAV_OPEN doc={NavDocs[i].Id} actual_header_click=true elapsed_ms={clock.Elapsed.TotalMilliseconds:F2}");
            return v;
        }
        Sample Prepare(EstimateView v,int i,out DataGrid grid,out EditableEstimateRow row,out DataGridColumn column)
        {
            grid=(DataGrid)v.FindName("EstimateGrid");
            row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==NavDocs[i].Row&&!r.IsSystem&&!r.IsSub&&!r.IsVirtual);
            column=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible);
            var sample=new Sample(new(i+1,"price",row.Id,true)){NativeBefore=baseline.Originals[i].Graph.Cells[NavPrice(NavDocs[i])].Value};
            sample.Input=InputFor(sample.Slot,sample.NativeBefore,"document-nav");
            return sample;
        }
        SqlWriteValue Desired(Sample sample)=>SqlWriteValue.From(double.Parse(sample.Input,CultureInfo.InvariantCulture));
        void Receipt(EstimateView v,int i,Sample sample,bool inverse=false)
        {
            var history=History(v,!inverse);
            Need(history.Length==1,"exact isolated own history "+NavDocs[i].Id);
            var (command,result)=history[0];
            var target=NavPrice(NavDocs[i]);
            var before=baseline.Originals[i].Graph.Cells[target];var after=Desired(sample);
            var session=(Guid)Member(v,"_scopedSession")!;
            var own=SqlWriteReceipt.RequireConfirmed(session,command.Intent,result);
            var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,NavDocs[i].Row,"formulas");
            var nativeMap=baseline.Originals[i].Graph.Cells[mapTarget];
            // Addressed literal sale always includes the unchanged raw
            // formula-map witness. It is not a second mutated field.
            Need(command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} graph&&
                graph.OwnFinancialRootValue(own,session) is {} scalar&&scalar.Target==target&&
                scalar.Before.Equals(inverse?after:before)&&scalar.After.Equals(inverse?before:after)&&
                own.Changes.Count==2&&own.Changes.SingleOrDefault(c=>c.Target==mapTarget) is {} map&&
                map.Before.Equals(nativeMap)&&map.After.Equals(nativeMap),
                "wrong history target or native before/after/map witness "+NavDocs[i].Id);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,command.Intent,result);
            Console.WriteLine($"TWIN_NAV_RECEIPT doc={NavDocs[i].Id} row={NavDocs[i].Row} inverse={inverse} own_exact=true");
        }
        var a=Open(0);
        Need(History(a).Length==0&&History(a,false).Length==0,"source owns no earlier history");
        var sa=Prepare(a,0,out var ag,out var ar,out var ac);
        var destinationHeader=Header(1); // prepare header before holding any SQL, not during the pending click.
        bool pendingRefused=false;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var hold=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using(var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,hold))
                {
                    cmd.Parameters.AddWithValue("@id",NavDocs[0].Row);cmd.Parameters.AddWithValue("@doc",NavDocs[0].Id);cmd.CommandTimeout=5;
                    Need(Convert.ToInt64(cmd.ExecuteScalar())==NavDocs[0].Row,"held exact independent source");
                }
                Need(Gesture(ag,ar,ac,sa)&&a.HasUnsettledCacheWrites&&!Unsafe(a),"first actual source input not pending");
                // Observe actual accepted SQL command (not merely provisional
                // editor admission) while the native row is held; no replay.
                Program.PumpUntil(()=>Unsafe(a)||Member(a,"_scopedCellBurst") is {} burst&&
                    Member(burst,"Preparation") is Task {IsCompletedSuccessfully:true}&&
                    (Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray() is [var input]&&
                    Member(input,"Completion") is Task {IsCompleted:false},"exact accepted native source while held");
                Need(!Unsafe(a)&&a.HasUnsettledCacheWrites,"accepted pending source lost");
                var watch=Stopwatch.StartNew();GridEditingChecks.Click(destinationHeader,1);
                var returnMs=watch.Elapsed.TotalMilliseconds;
                Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Input);
                pendingRefused=Mounted(a,0)&&a.HasUnsettledCacheWrites&&!a.CanTransferDocument&&!Unsafe(a);
                Console.WriteLine($"TWIN_NAV_PENDING source={NavDocs[0].Id} target={NavDocs[1].Id} return_ms={returnMs:F2} native_held=true refused_retained_owner={pendingRefused} cache_busy={a.CacheReadOrWriteInProgress} nested={a.HasNestedCacheActivity} transfer={a.CanTransferDocument}");
                Need(pendingRefused,"pending click did not retain the exact protected source; no forced navigation");
                Need(Member(window,"_deferredDocumentSelection") is not null,
                    "actual user header click did not retain exact deferred navigation intent");
                Need(OwnHintVisible(),"pending destination hint not actually visible in sidebar");
                Console.WriteLine("TWIN_NAV_HINT visible_while_held=true");
                if(variant=="cancel")
                {
                    GridEditingChecks.Click(Header(0),1);
                    Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Input);
                    Need(Mounted(a,0)&&a.HasUnsettledCacheWrites&&Member(window,"_deferredDocumentSelection") is null&&!OwnHintVisible(),
                        "later explicit current-document click did not cancel pending destination or its own sidebar hint");
                    Console.WriteLine("TWIN_NAV_CANCEL later_actual_source_click=true deferred_intent_cleared=true");
                }
            }
            finally{hold.Rollback();}
        }
        Program.PumpUntil(()=>Unsafe(a)||Settled(a),"source authoritative readback");
        Need(!Unsafe(a),"source readback failed; no replay");
        if(variant=="auto")
        {
            Program.PumpUntil(()=>host.Content is EstimateView dest&&(Unsafe(dest)||Mounted(dest,1)&&Settled(dest)&&dest.CanTransferDocument),
                "deferred exact actual destination after source confirmation, without second click");
            Need(host.Content is EstimateView dest&&Mounted(dest,1)&&Settled(dest)&&dest.CanTransferDocument&&
                Member(window,"_deferredDocumentSelection") is null&&!OwnHintVisible(),"deferred confirmed navigation or clearing its own hint not published");
            Console.WriteLine("TWIN_NAV_DEFERRED auto_destination_after_confirmation=true second_click=false");
        }
        else
        {
            Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Input);
            Need(Mounted(a,0)&&Member(window,"_deferredDocumentSelection") is null&&!OwnHintVisible(),"cancelled destination auto-navigated or retained its own sidebar hint");
        }
        Receipt(a,0,sa);
        var afterA=Read();
        Need(afterA.Journal==1&&Same(baseline.Originals[1],afterA.Originals[1]),"source write changed another document or journal");
        ExactPriceOnly(baseline.Originals[0],afterA.Originals[0],0,Desired(sa));
        Console.WriteLine($"TWIN_NAV_CONFIRMED owner={NavDocs[0].Id} unsettled={a.HasUnsettledCacheWrites} nested={a.HasNestedCacheActivity} cache_busy={a.CacheReadOrWriteInProgress} transfer={a.CanTransferDocument}");
        // This is the second deliberate user navigation gesture after the known
        // source receipt. It is not a replay of a write or an automatic retry.
        var b=variant=="auto"?(EstimateView)host.Content:Open(1);
        Need(History(b).Length==0&&History(b,false).Length==0,"destination borrowed source history");
        var sb=Prepare(b,1,out var bg,out var br,out var bc);
        Need(Gesture(bg,br,bc,sb),"destination independent physical numeric input refused");
        Program.PumpUntil(()=>Unsafe(b)||Settled(b),"destination authoritative readback");
        Need(!Unsafe(b)&&Mounted(b,1),"destination readback failed; no replay");
        Receipt(b,1,sb);
        var afterB=Read();
        Need(afterB.Journal==2&&Same(afterA.Originals[0],afterB.Originals[0]),"destination write changed source or journal");
        ExactPriceOnly(baseline.Originals[1],afterB.Originals[1],1,Desired(sb));
        void Undo(EstimateView v,int i,Sample sample)
        {
            Need(Mounted(v,i)&&Settled(v)&&History(v).Length==1&&History(v,false).Length==0,"own Undo admission");
            var undo=(Button)v.FindName("UndoButton");
            Need(undo.IsEnabled,"actual own Undo unavailable");undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe(v)||Settled(v)&&History(v).Length==0&&History(v,false).Length==1,"actual own Undo "+NavDocs[i].Id);
            Need(!Unsafe(v)&&Mounted(v,i),"own Undo did not settle");
            Receipt(v,i,sample,inverse:true);
        }
        Undo(b,1,sb);
        var undoB=Read();
        Need(undoB.Journal==3&&Same(undoB.Originals[0],afterA.Originals[0])&&Same(undoB.Originals[1],baseline.Originals[1]),
            "destination Undo did not restore only destination");
        var returned=Open(0);
        Need(ReferenceEquals(returned,a),"source cached owner/history was replaced on return");
        Receipt(returned,0,sa);
        Undo(returned,0,sa);
        var final=Read();
        Need(final.Journal==4&&final.Originals.Select((x,i)=>Same(x,baseline.Originals[i])).All(x=>x),
            "exact four own receipts and both native graphs restored");
        Console.WriteLine("TWIN_DOCUMENT_NAV SAFETY_PASS: held writer retained source; exact deferred destination after confirmation (or later-click cancellation), two independent owner receipts and two own Undo, J4, both exact native graphs restored. Pending SQL still owns active source.");
        return 0;
    }
}
