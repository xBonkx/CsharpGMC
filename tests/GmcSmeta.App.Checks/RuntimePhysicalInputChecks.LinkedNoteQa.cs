using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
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
    internal const string LinkedNoteQaFlag="GMC_INPUT_LINKED_NOTE_QA";
    private const int LinkedNoteDocument=13,LinkedNoteA=6863,LinkedNoteB=7060,LinkedNoteCopyA=17414,LinkedNoteCopyB=7261,LinkedNoteC=6632,LinkedNoteCopyC=8506;
    private const string LinkedNoteProposal="S01 linked note exact diagnostic";
    private sealed record LinkedNoteFixture(string Database,Guid Guid,string Deployment,Guid Epoch,bool AfterQuantity,bool AfterNotePlan=false,bool CancelProof=false,bool LiteralProof=false);
    private static LinkedNoteFixture LinkedNoteTarget()=>Environment.GetEnvironmentVariable(LinkedNoteQaFlag) switch
    {
        "idle"=>new("GmcSmetaPilot_TxMeasure_20261228LinkedNoteIdle1",new("72d23e31-b272-486c-b834-fef62564dc41"),"d70b5b2a9d724e88aed3e9f663a7f382",new("8bc5f5fd-d8bd-41a0-af03-b73fdfdb0255"),false),
        "after-quantity"=>new("GmcSmetaPilot_TxMeasure_20261228LinkedQtyNote2",new("536edb97-63b4-4cbf-86a9-990444a87c2e"),"c97894f9a9ef4fd68a66b7c4970cd85a",new("dd2e2713-d3b3-4056-a4ea-518bac4a481b"),true),
        "after-quantity-note-plan"=>new("GmcSmetaPilot_TxMeasure_20261228LinkedQtyNotePlan2",new("247659d9-bd01-444a-aa6e-80a5e0312d79"),"7c0ed8d77e00412bbb4645a33e684243",new("80e0a858-5869-476b-9176-a1761f1005ed"),true,true),
        "after-quantity-note-plan-cancel"=>new("GmcSmetaPilot_TxMeasure_20261228LinkedQtyNotePlan3",new("68f09cc8-423e-4187-be86-7106f96032af"),"2c0d927dbeb34f8f8a464ed6b2e6cc61",new("a5225f37-b057-457f-a04f-9586add438b1"),true,true,CancelProof:true),
        "after-quantity-note-plan-literal"=>new("GmcSmetaPilot_TxMeasure_20261228LinkedQtyNotePlan4",new("e3038fa0-d146-4dc9-81f1-7dbbd2e2f3e1"),"8654d56cd4764660b7933081bbecbd9e",new("d5884376-4ecd-485a-b774-9c9ef96f98cd"),true,true,LiteralProof:true),
        _=>throw new InvalidOperationException("Unknown exact linked note QA mode")
    };
    private static void LinkedNoteNeed(bool condition,string cause)
    {if(!condition)throw new InvalidOperationException("LINKED_NOTE_QA: "+cause);}
    internal static void ValidateLinkedNoteQaSelector()
    {
        if(Environment.GetEnvironmentVariable(LinkedNoteQaFlag) is null)return;
        var f=LinkedNoteTarget();string Env(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){LinkedNoteQaFlag,"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        var cs=new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION"));
        LinkedNoteNeed(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            cs.InitialCatalog==f.Database&&cs.DataSource=="localhost"&&Env("GMC_COST_DOCUMENT")=="13"&&Env("GMC_COST_DEPLOYMENT")==f.Deployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==f.Guid&&Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==f.Epoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(key=>key.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(key)&&Env(key)!=""),"exact reviewed disposable local selector");
    }
    private sealed record LinkedNoteNative(SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,
        Dictionary<long,Dictionary<string,object?>> Rows,Dictionary<long,Dictionary<string,object?>> Procurement,Dictionary<long,Dictionary<string,object?>> Contracts,
        HashSet<Guid> Journal,SqlNoteWriteBaseline? Note,string NoteReadError);
    private static LinkedNoteNative ReadLinkedNoteNative(string connection,string nonce,LinkedNoteFixture fixture,Guid session,bool readNote=false)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce,ct);
            using(var verify=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                verify.Parameters.AddWithValue("@db",fixture.Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
                verify.Parameters.AddWithValue("@guid",fixture.Guid);verify.Parameters.AddWithValue("@deployment",fixture.Deployment);verify.Parameters.AddWithValue("@epoch",fixture.Epoch);
                LinkedNoteNeed(verify.ExecuteScalar() is true,"exact active native target");
            }
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
            var original=SqlFinancialGraphOriginal.Capture(conn,tx,LinkedNoteDocument,nonce,estimateCells:true);
            LinkedNoteNeed(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==fixture.Epoch&&original.Identity is
                {ContractId:13,ObjectId:2,CompanyId:2,Kind:"kp",Form:"",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&
                original.Identity.ProtocolEpoch==fixture.Epoch&&original.Graph.HasOtherContract,"exact linked native owner/family");
            using var cmd=new SqlCommand("""
                SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id IN (13,14,15,16,17,40) ORDER BY p.id;
                SELECT q.* FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id IN (13,14,15,16,17,40) ORDER BY q.id;
                SELECT c.* FROM dbo.contracts c WHERE c.id=13 OR c.stage_of=13 ORDER BY c.id;
                SELECT operation_id,client_session_id,outcome FROM dbo.gmc_write_operations;
                """,conn,tx);
            using var reader=cmd.ExecuteReader();
            Dictionary<long,Dictionary<string,object?>> Rows()
            {
                var result=new Dictionary<long,Dictionary<string,object?>>();
                while(reader.Read())
                {
                    var row=new Dictionary<string,object?>(StringComparer.Ordinal);
                    for(int i=0;i<reader.FieldCount;i++)row.Add(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i));
                    result.Add(Convert.ToInt64(row["id"],CultureInfo.InvariantCulture),row);
                }
                return result;
            }
            var rows=Rows();LinkedNoteNeed(reader.NextResult(),"procurement image");var procs=Rows();LinkedNoteNeed(reader.NextResult(),"contracts image");var contracts=Rows();
            LinkedNoteNeed(contracts.Keys.ToHashSet().SetEquals([13L,14L,15L,16L,17L,40L])&&contracts.All(p=>
                Convert.ToInt64(p.Value["object_id"])==2&&Convert.ToInt64(p.Value["company_id"])==2&&p.Value["agreement_id"] is null&&p.Value["base_contract_id"] is null&&
                p.Value["form"] is string form&&form==""&&p.Value["locked"] is bool locked&&locked==(p.Key is 14 or 15 or 16)&&
                (p.Key==13?p.Value["stage_of"] is null:Convert.ToInt64(p.Value["stage_of"])==13)),"exact legal family and protected stage roles");
            LinkedNoteNeed(reader.NextResult(),"journal image");var journal=new HashSet<Guid>();
            while(reader.Read())LinkedNoteNeed(reader.GetGuid(1)==session&&Convert.ToInt32(reader.GetValue(2))==1&&journal.Add(reader.GetGuid(0)),"only unique own applied journal expected");
            LinkedNoteNeed(!reader.NextResult(),"no extra result");reader.Close();
            SqlNoteWriteBaseline? note=null;string noteError="none";
            if(readNote)try{note=SqlPlainPositionRead.ReadSchema32Notes(conn,tx,[(13L,(long)LinkedNoteB)],ct,field:"note",estimateScalarOnly:true).Single();}
                catch(Exception ex) when(ex is SqlWriteDependencyException or SqlException or InvalidOperationException)
                {noteError=ex.GetType().Name+(ex is SqlException se?":"+se.Number:"");}
            return new LinkedNoteNative(original,cp.Cursor,rows,procs,contracts,journal,note,noteError);
        },default).GetAwaiter().GetResult();

    private static int RunLinkedNoteQa(EstimateView page,string connection,string nonce,int document,Func<string,object?> state,Func<bool> idle)
    {
        string phase="preflight";
        try
        {
            ValidateLinkedNoteQaSelector();var fixture=LinkedNoteTarget();
            string proposal=fixture.AfterNotePlan?"S01 physical 195437000-31":LinkedNoteProposal;
            LinkedNoteNeed(document==13&&nonce==fixture.Deployment&&state("_scopedSession") is Guid sessionValue&&sessionValue!=Guid.Empty&&
                state("_doc") is DocRow {Id:13,ObjectId:2,CompanyId:2,Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false}&&idle(),"mounted exact linked owner/session");
            Guid session=(Guid)state("_scopedSession")!;
            bool Unsafe()=>state("_scopedUnresolved") is not null||state("_saveError") is not null||state("_serverConflict") is true||
                state("_scopedQueue") is ContractCellSaveQueue q&&(q.Blocked||q.FirstFailure is not null);
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack)=>
                state(stack) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
            LinkedNoteNative Read(bool note=false)=>ReadLinkedNoteNative(connection,nonce,fixture,session,note);
            var initial=Read(note:true);var opening=state("_scopedCursor") as SqlWriteFeedCursor;
            LinkedNoteNeed(initial.Journal.Count==0&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&!Unsafe()&&
                state("_estimate") is EstimateDocument {ContractId:13,Locked:false,MoneyFromStages:true}&&opening is not null&&
                opening.IsSameCompletedCheckpoint(initial.Cursor)&&ReferenceEquals(opening,state("_scopedIdentityCursor")),"fresh J0/native linked opening");
            var rawA=initial.Rows[LinkedNoteA];var rawB=initial.Rows[LinkedNoteB];var copyA=initial.Rows[LinkedNoteCopyA];var copyB=initial.Rows[LinkedNoteCopyB];
            bool Root(Dictionary<string,object?> row,long system,double qty,double price,object? plan)=>Convert.ToInt64(row["system_id"])==system&&
                row["parent_id"] is null&&row["stage_src"] is null&&row["out_of_kp"] is false&&row["formulas"] is string {Length:0}&&
                AreaNativeEqual(row["qty"],qty)&&AreaNativeEqual(row["price"],price)&&AreaNativeEqual(row["purchase_price"],plan);
            LinkedNoteNeed(Root(rawA,736,1d,1325d,800d)&&Root(rawB,597,27.807058999999999d,206d,null)&&rawA["note"] is string {Length:0}&&
                rawB["note"] is string oldNote&&System.Text.Encoding.Unicode.GetByteCount(oldNote)==52&&copyB["note"] is string copyNote&&System.Text.Encoding.Unicode.GetByteCount(copyNote)==52&&
                AreaNativeEqual(copyA["qty"],1d)&&Convert.ToInt64(copyA["stage_src"])==LinkedNoteA&&Convert.ToInt64(copyB["stage_src"])==LinkedNoteB&&
                initial.Rows.Values.Count(r=>r["stage_src"] is {} src&&Convert.ToInt64(src)==LinkedNoteA)==1&&
                initial.Rows.Values.Count(r=>r["stage_src"] is {} src&&Convert.ToInt64(src)==LinkedNoteB)==1&&
                !initial.Rows.Values.Any(r=>r["parent_id"] is {} parent&&Convert.ToInt64(parent) is LinkedNoteA or LinkedNoteB)&&
                !initial.Procurement.Values.Any(r=>Convert.ToInt64(r["position_id"]) is LinkedNoteA or LinkedNoteB),"exact selected independent source rows and one protected stage copy each");
            // Stage membership is part of the complete canonical graph, not inferred from stage_src alone.
            LinkedNoteNeed(CopyOwner(initial.Original.Graph,LinkedNoteCopyA,40)&&CopyOwner(initial.Original.Graph,LinkedNoteCopyB,15),"exact native copy owner roles");
            if(fixture.AfterNotePlan)
            {
                var c=initial.Rows[LinkedNoteC];var copy=initial.Rows[LinkedNoteCopyC];
                LinkedNoteNeed(Root(c,720,2d,4647d,2806d)&&c["note"] is string {Length:0}&&
                    Convert.ToInt64(copy["system_id"])==960&&Convert.ToInt64(copy["stage_src"])==LinkedNoteC&&
                    AreaNativeEqual(copy["qty"],2d)&&AreaNativeEqual(copy["price"],4647d)&&AreaNativeEqual(copy["purchase_price"],2806d)&&
                    copy["formulas"] is string {Length:0}&&copy["note"] is string {Length:0}&&
                    initial.Rows.Values.Count(r=>r["stage_src"] is {} src&&Convert.ToInt64(src)==LinkedNoteC)==1&&
                    !initial.Rows.Values.Any(r=>r["parent_id"] is {} parent&&Convert.ToInt64(parent) is LinkedNoteC or LinkedNoteCopyC)&&
                    !initial.Procurement.Values.Any(r=>Convert.ToInt64(r["position_id"]) is LinkedNoteC or LinkedNoteCopyC)&&
                    CopyOwner(initial.Original.Graph,LinkedNoteCopyC,17)&&initial.Contracts[17]["stage_rest"] is true,"exact third plan root/rest copy with raw EMPTY operands");
                var toggle=(CheckBox)page.FindName("PurchaseToggle");LinkedNoteNeed(toggle.IsVisible&&toggle.IsEnabled,"real purchase column toggle unavailable");toggle.IsChecked=true;
            }
            var grid=(DataGrid)page.FindName("EstimateGrid");
            EditableEstimateRow Row(int id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem&&!r.IsVirtual&&!r.IsGroup&&!r.IsSub&&!r.IsAreaSummary&&!r.OutOfKp);
            DataGridColumn Column(string field)
            {
                var candidates=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)==field).ToArray();
                LinkedNoteNeed(candidates.Length==1,$"unique visible native field column {field} (found {candidates.Length})");
                return candidates[0];
            }
            if(fixture.AfterNotePlan)
            {
                // Actual purchase column uses WPF key "purchase", not SQL field "purchase_price".
                // Verify both exact row and mapped visible column before consuming the fixture or entering A.
                var cRow=Row(LinkedNoteC);var cColumn=Column("purchase_price");
                LinkedNoteNeed(!cColumn.IsReadOnly&&MatchesText("purchase_price",Displayed(cRow,"purchase_price"),"2806"),"exact visible third native plan editor preflight");
                Console.WriteLine($"LINKED_NOTE_PLAN_PREFLIGHT row={cRow.Id} mapped_field=purchase_price key={cColumn.SortMemberPath} visible=True");
            }
            SqlNoteWriteBaseline? MountedNote()=>state("_scopedCells") is {} cells&&Member(cells,"Notes") is IReadOnlyDictionary<long,SqlNoteWriteBaseline> notes?notes.GetValueOrDefault(LinkedNoteB):null;
            bool SameNative(LinkedNoteNative native,SqlLinkedFinancialGraph.Snapshot graph,Dictionary<long,Dictionary<string,object?>> rows,HashSet<Guid> journal)=>
                initial.Original.Identity==native.Original.Identity&&SqlLinkedFinancialGraph.Same(graph,native.Original.Graph)&&AreaRowsEqual(rows,native.Rows)&&
                AreaRowsEqual(initial.Procurement,native.Procurement)&&AreaRowsEqual(initial.Contracts,native.Contracts)&&native.Journal.SetEquals(journal);
            var expectedRows=initial.Rows.ToDictionary(p=>p.Key,p=>new Dictionary<string,object?>(p.Value,StringComparer.Ordinal));
            var expectedGraph=initial.Original.Graph;var journal=new HashSet<Guid>();
            var qty=new SqlWriteTarget(SqlWriteEntity.Position,LinkedNoteA,"qty");var qtyKey=new SqlWriteTarget(SqlWriteEntity.Position,LinkedNoteA,"formula_qty");
            var noteTarget=new SqlWriteTarget(SqlWriteEntity.Position,LinkedNoteB,"note");var beforeNote=SqlWriteValue.From(rawB["note"]);var afterNote=SqlWriteValue.From(proposal);
            void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool quantity,bool inverse)
            {
                var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
                Console.WriteLine($"LINKED_NOTE_RECEIPT writer={step.Command.Adapter.GetType().Name} quantity={quantity} inverse={inverse} changes={receipt.Changes.Count} fields={string.Join('|',receipt.Changes.Select(c=>c.Target.Field))} artifact_bytes={receipt.GeneratedIdentity?.Length??0}");
                LinkedNoteNeed(!step.Result.AlreadyRecorded&&(quantity?
                    step.Command.Adapter is SqlEstimateIdentityCommand quantityCommand&&quantityCommand.MatchesCompanyQuantityArtifact(receipt)&&receipt.Changes.Count==2&&receipt.Changes.All(c=>c.Target==qty?
                        c.Before.MatchesNative(inverse?2.25d:1d)&&c.After.MatchesNative(inverse?1d:2.25d):c.Target==qtyKey&&c.Before.Value is null&&c.After.Value is null):
                    receipt.GeneratedIdentity is null&&step.Command.Adapter is SqlSchema32NoteCommand&&receipt.Changes is [var change]&&change.Target==noteTarget&&
                    change.Before.Equals(inverse?afterNote:beforeNote)&&change.After.Equals(inverse?beforeNote:afterNote)),"exact actual own receipt not another writer or replay");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,step.Command.Intent,step.Result);
                if(quantity)
                {
                    var adapter=(SqlEstimateIdentityCommand)step.Command.Adapter;
                    var artifact=receipt.GeneratedIdentity!;
                    var proof=adapter.DecodeProof(artifact,new(step.Command.Intent));
                    var oldCatalog=rawA["catalog_item_id"] is {} catalog?Convert.ToInt64(catalog):(long?)null;
                    LinkedNoteNeed(proof.Count==1&&proof.TryGetValue(LinkedNoteA,out var delta)&&delta.Before==oldCatalog&&delta.After==oldCatalog&&
                        SqlWriteGeneratedIds.ReadPayload(conn,tx,step.Command.Intent,artifact.Length,default) is {} durable&&durable.AsSpan().SequenceEqual(artifact),
                        "exact native persisted catalog artifact unchanged for own quantity/inverse");
                }
                tx.Commit();
                LinkedNoteNeed(journal.Add(step.Command.Intent.OperationId),"unique own operation");
            }
            var planTarget=new SqlWriteTarget(SqlWriteEntity.Position,LinkedNoteC,"purchase_price");
            var planMap=new SqlWriteTarget(SqlWriteEntity.Position,LinkedNoteC,"formulas");
            var planKey=new SqlWriteTarget(SqlWriteEntity.Position,LinkedNoteC,"formula_purchase_price");
            bool VerifyPlan((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool inverse,bool? expectedFull=null)
            {
                var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
                bool full=step.Command.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:false};
                Console.WriteLine($"LINKED_NOTE_PLAN_RECEIPT writer={step.Command.Adapter.GetType().Name} inverse={inverse} changes={receipt.Changes.Count} fields={string.Join('|',receipt.Changes.Select(c=>c.Target.Field))}");
                if(fixture.LiteralProof)
                    LinkedNoteNeed(!step.Result.AlreadyRecorded&&receipt.GeneratedIdentity is null&&step.Command.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:true}&&
                        receipt.Changes.Count==2&&receipt.Changes.Select(c=>c.Target).ToHashSet().SetEquals([planTarget,planMap])&&
                        receipt.Changes.All(c=>c.Target==planTarget?c.Before.MatchesNative(inverse?2807.25d:2806d)&&c.After.MatchesNative(inverse?2806d:2807.25d):
                            c.Before.MatchesNative("")&&c.After.MatchesNative("")),"literal addressed plan must preserve raw EMPTY map exactly for own receipt/inverse");
                else LinkedNoteNeed(!step.Result.AlreadyRecorded&&receipt.GeneratedIdentity is null&&(expectedFull is null||expectedFull==full)&&
                    (full||step.Command.Adapter is SqlPurchasePriceKeyCommand)&&receipt.Changes.Count==2&&
                    receipt.Changes.Select(c=>c.Target).ToHashSet().SetEquals([planTarget,full?planMap:planKey])&&
                    receipt.Changes.All(c=>c.Target==planTarget?c.Before.MatchesNative(inverse?2807.25d:2806d)&&c.After.MatchesNative(inverse?2806d:2807.25d):
                    full?c.Before.MatchesNative(inverse?"{}":"")&&c.After.MatchesNative(inverse?"":"{}"):c.Before.Value is null&&c.After.Value is null),
                    "exact third purchase root-only receipt and expected raw/logical map; no replay");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,step.Command.Intent,step.Result);
                LinkedNoteNeed(journal.Add(step.Command.Intent.OperationId),"unique third own operation");return full;
            }
            ClaimChaos(document,fixture.LiteralProof?134:fixture.CancelProof?133:fixture.AfterNotePlan?132:fixture.AfterQuantity?131:130);Window.GetWindow(page)?.Activate();
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? appliedA=null;
            if(fixture.AfterQuantity)
            {
                phase="quantity";var sample=new Sample(new Slot(1,"qty",LinkedNoteA,true)){Input="2.25"};
                bool accepted=Gesture(grid,Row(LinkedNoteA),Column("qty"),sample,()=>{},enterStarting:()=>{});
                LinkedNoteNeed(accepted&&sample.Ready&&sample.CommitEvents==1,"actual A quantity did not enter; no B");
                // The next note uses the same natural publication edge as the original chaotic scenario. Do not wait for the caller's Task finally or perform SQL before B.
                Program.PumpUntil(()=>Unsafe()||History("_scopedUndo").Length==1&&state("_scopedCursor") is SqlWriteFeedCursor next&&
                    !ReferenceEquals(next,opening)&&ReferenceEquals(next,state("_scopedIdentityCursor"))&&state("_saveAwaitingReadback") is false&&
                    state("_refreshing") is false&&state("_scopedWritePending") is false,"linked A natural published owner");
                LinkedNoteNeed(!Unsafe()&&History("_scopedUndo") is [var a]&&Row(LinkedNoteA).Source.Qty==2.25m,"A natural terminal own history unavailable");
                appliedA=History("_scopedUndo")[0];expectedRows[LinkedNoteA]["qty"]=2.25d;
                expectedGraph=expectedGraph.ProjectCell(new(qty,SqlWriteValue.From(1d),SqlWriteValue.From(2.25d)));
                Console.WriteLine(FormattableString.Invariant($"LINKED_NOTE_A_PRE_B actual_enter_ms={sample.EnterMs:F2} published=True caller_async_not_waited=True"));
            }
            phase="note";
            var mountedNote=MountedNote();
            Console.WriteLine($"LINKED_NOTE_BASELINE mounted={mountedNote is not null} native_at_open={initial.Note is not null} native_error={initial.NoteReadError} same_native_identity={mountedNote is not null&&initial.Note is not null&&SqlPlainPositionRead.SameIdentity(mountedNote,initial.Note)} same_raw={mountedNote?.OriginalNote.Equals(beforeNote)} estimate_scalar={mountedNote?.EstimateScalarOnly} independent_role={mountedNote?.IsIndependentCompanyRootNote} note_owner_matches={mountedNote?.NoteOwner==initial.Original.Identity} after_quantity={fixture.AfterQuantity}");
            var exceptions=new ConcurrentQueue<string>();
            void OnException(object? _,FirstChanceExceptionEventArgs args)
            {
                var ex=args.Exception;if(ex is not (SqlWriteDependencyException or SqlWriteConflictException or SqlException or InvalidOperationException)||exceptions.Count>=24)return;
                var methods=new StackTrace(ex,false).GetFrames()?.Select(f=>f.GetMethod()).Where(m=>m?.DeclaringType?.Name is {} type&&
                    (type.Contains("SqlNoteWriteBatchAdapter",StringComparison.Ordinal)||type.Contains("SqlPlainPositionRead",StringComparison.Ordinal)||
                     type.Contains("SqlWriteExecutor",StringComparison.Ordinal)||type.Contains("SqlSchema32NoteCommand",StringComparison.Ordinal)||type.Contains("SqlWriteScope",StringComparison.Ordinal)))
                    .Select(m=>m!.DeclaringType!.Name+"."+m.Name).Distinct().Take(8).ToArray()??[];
                if(methods.Length>0)exceptions.Enqueue(ex.GetType().Name+":"+(ex is SqlException se?se.Number:0)+":"+string.Join('|',methods));
            }
            var bSample=new Sample(new Slot(2,"note",LinkedNoteB,false)){Input=proposal};
            var bRow=Row(LinkedNoteB);var bCol=Column("note");DataGridBeginningEditEventArgs? begun=null;
            void Begin(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,bRow)&&ReferenceEquals(e.Column,bCol))begun=e;}
            SqlWritePreparedCommand? bCommand=null,cCommand=null;Task<ContractCellSaveQueue.Receipt>? bCompletion=null,cCompletion=null;
            Sample? cSample=null;bool attemptedC=false,acceptedC=false,cPendingAtAttempt=false,cPendingAtEditor=false,cPendingAtEnter=false;
            string? cHarnessFailure=null;
            bool revisionBeforeC=false,revisionAfterC=false,reservedBeforeC=false,reservedAfterC=false,exactBReservationRetained=false,cCommitCancelled=false,bPendingAfterC=false;
            SqlWritePreparedCommand? reservedBCommand=null;
            void CaptureTicket()
            {
                if(state("_scopedCellBurst") is {} burst&&Member(burst,"Accepted") is IEnumerable entries)
                foreach(var entry in entries.Cast<object>())
                    if(Equals(Member(entry,"Id"),(long)LinkedNoteB)&&Equals(Member(entry,"Field"),"note"))
                    {bCommand=Member(entry,"Command") as SqlWritePreparedCommand;bCompletion=Member(entry,"Completion") as Task<ContractCellSaveQueue.Receipt>;}
                    else if(fixture.AfterNotePlan&&Equals(Member(entry,"Id"),(long)LinkedNoteC)&&Equals(Member(entry,"Field"),"purchase_price"))
                    {cCommand=Member(entry,"Command") as SqlWritePreparedCommand;cCompletion=Member(entry,"Completion") as Task<ContractCellSaveQueue.Receipt>;}
            }
            AppDomain.CurrentDomain.FirstChanceException+=OnException;grid.BeginningEdit+=Begin;bool acceptedB;
            try
            {
                acceptedB=Gesture(grid,bRow,bCol,bSample,()=>{},enterStarting:()=>{});CaptureTicket();
                if(fixture.AfterNotePlan&&acceptedB&&!Unsafe())
                {
                    // A normal Input dispatcher turn, exactly as the chaotic loop; no sleep, lock or SQL before C.
                    grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
                    {
                        if(Unsafe())return;
                        CaptureTicket();var burst=state("_scopedCellBurst");
                        bool BPending()=>!History("_scopedUndo").Any(h=>h.Command.Intent.Changes.Any(d=>d.Target==noteTarget))&&bCompletion?.IsCompleted!=true;
                        cPendingAtAttempt=BPending();
                        string? publishedBefore=state("_publishedEstimateRevision") as string;
                        revisionBeforeC=!string.IsNullOrEmpty(publishedBefore)&&Equals(publishedBefore,state("_serverRevision"));
                        var beforePreparation=burst is null?null:Member(burst,"Preparation") as Task;
                        bool BReserved(object? owner)=>owner is not null&&Member(owner,"CompanyRows") is IReadOnlySet<long> roots&&roots.Contains(LinkedNoteB)&&
                            Member(owner,"AddressedPurchaseLane") is true;
                        SqlWritePreparedCommand? BReservedCommand(object? owner)=>owner is not null&&
                            Member(owner,"FinancialTextReservations") is IReadOnlyDictionary<(long,string),(SqlWritePreparedCommand Command,SqlNoteWriteBaseline? Original)> text&&
                            text.TryGetValue((LinkedNoteB,"note"),out var entry)?entry.Command:null;
                        reservedBCommand=BReservedCommand(burst)??bCommand;
                        reservedBeforeC=BReserved(burst)&&cPendingAtAttempt&&(beforePreparation is {IsCompleted:false}||
                            bCommand is not null&&bCompletion is {IsCompleted:false});
                        Console.WriteLine($"LINKED_NOTE_C_OWNER_BEFORE revision_exact={revisionBeforeC} B_reserved={reservedBeforeC} B_pending={cPendingAtAttempt} B_typed_reservation={reservedBCommand is not null}");
                        Console.WriteLine($"LINKED_NOTE_PLAN_BEFORE_C pending_B={cPendingAtAttempt} addressed_lane={ (burst is null?null:Member(burst,"AddressedPurchaseLane"))} company_rows={(burst is not null&&Member(burst,"CompanyRows") is not null)}");
                        string cPhase="lookup";
                        try
                        {
                        var cRow=Row(LinkedNoteC);var cCol=Column("purchase_price");DataGridBeginningEditEventArgs? cBegin=null;DataGridCellEditEndingEventArgs? cEnd=null;
                        void ObserveCEnd(object? _,DataGridCellEditEndingEventArgs e)
                        {if(e.EditAction==DataGridEditAction.Commit&&ReferenceEquals(e.Row.Item,cRow)&&ReferenceEquals(e.Column,cCol))cEnd=e;}
                        void ObserveC(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,cRow)&&ReferenceEquals(e.Column,cCol))cBegin=e;}
                        cSample=new Sample(new Slot(35,"purchase_price",LinkedNoteC,true)){Input="2807.25"};attemptedC=true;
                        cPhase="gesture";grid.BeginningEdit+=ObserveC;grid.CellEditEnding+=ObserveCEnd;
                        try{acceptedC=Gesture(grid,cRow,cCol,cSample,()=>cPendingAtEditor=BPending(),enterStarting:()=>cPendingAtEnter=BPending());}
                        finally{grid.BeginningEdit-=ObserveC;grid.CellEditEnding-=ObserveCEnd;}
                        CaptureTicket();
                        var afterBurst=state("_scopedCellBurst");
                        string? publishedAfter=state("_publishedEstimateRevision") as string;
                        revisionAfterC=!string.IsNullOrEmpty(publishedAfter)&&Equals(publishedAfter,state("_serverRevision"))&&Equals(publishedAfter,publishedBefore);
                        bPendingAfterC=BPending();reservedAfterC=BReserved(afterBurst);
                        var afterCommand=BReservedCommand(afterBurst)??bCommand;
                        exactBReservationRetained=ReferenceEquals(burst,afterBurst)&&reservedAfterC&&bPendingAfterC&&
                            ReferenceEquals(beforePreparation,Member(afterBurst!,"Preparation"))&&
                            (reservedBCommand is null||ReferenceEquals(reservedBCommand,afterCommand));
                        cCommitCancelled=cEnd?.Cancel==true;
                        Console.WriteLine($"LINKED_NOTE_C_OWNER_AFTER revision_exact={revisionAfterC} B_reserved={reservedAfterC} B_pending={bPendingAfterC} B_exact_reservation={exactBReservationRetained} C_commit_canceled={cCommitCancelled}");
                        Console.WriteLine(FormattableString.Invariant($"LINKED_NOTE_C ready={cSample.Ready} native_begin_cancel={cBegin?.Cancel} commit_events={cSample.CommitEvents} immediate={acceptedC} enter_ms={cSample.EnterMs:F2} B_pending_at_editor={cPendingAtEditor} B_pending_at_enter={cPendingAtEnter} reason={cSample.Reason}"));
                        }
                        catch(Exception ex)
                        {
                            // A failed probe must not exit the application before an already admitted B settles.
                            // Do not retry C, force an editor or cancel another row in this catch.
                            cHarnessFailure=cPhase+":"+ex.GetType().Name;
                            Console.WriteLine($"LINKED_NOTE_C_PROBE_FAILURE phase={cPhase} type={ex.GetType().Name} waiting_B_terminal=True no_retry=True");
                        }
                    }));
                }
                Program.PumpUntil(()=>{CaptureTicket();return (Unsafe()||cHarnessFailure is not null)&&state("_scopedWritePending") is false&&Equals(state("_pendingWrites"),0)&&
                    (bCompletion is null||bCompletion.IsCompleted)&&(cCompletion is null||cCompletion.IsCompleted)||idle()&&
                    (History("_scopedUndo").Length>=(fixture.AfterQuantity?2:1)||!acceptedB);},"actual B and optional C terminal");
            }
            finally{grid.BeginningEdit-=Begin;AppDomain.CurrentDomain.FirstChanceException-=OnException;}
            if(appliedA is {} aStep)Verify(aStep,true,false);
            var history=History("_scopedUndo");var result=bCompletion?.IsCompletedSuccessfully==true?bCompletion.Result:(ContractCellSaveQueue.Receipt?)null;
            var recovery=state("_cellRecovery") is CellEditRecoveryLedger ledger?ledger.Snapshot():[];
            bool retained=recovery.Any(f=>f.Edit.PositionIds.SequenceEqual([(long)LinkedNoteB])&&f.Edit.Field=="note"&&f.Edit.Input==proposal&&!f.UnknownCommit);
            foreach(var error in exceptions.Distinct())Console.WriteLine("LINKED_NOTE_FIRST_CHANCE "+error);
            Console.WriteLine(FormattableString.Invariant($"LINKED_NOTE_B actual_ready={bSample.Ready} native_begin_cancel={begun?.Cancel} commit_events={bSample.CommitEvents} immediate={acceptedB} enter_ms={bSample.EnterMs:F2} writer={bCommand?.Adapter.GetType().Name} completion={result?.ScopedResult?.State} error_type={result?.ScopedResult?.ErrorType} sql_number={result?.ScopedResult?.SqlErrorNumber} unknown={result?.UnknownCommit} recovery_retained={retained} save_error={state("_saveError") is not null} server_conflict={state("_serverConflict")} unresolved={state("_scopedUnresolved") is not null}"));
            int bIndex=fixture.AfterQuantity?1:0;
            bool ownB=history.Length>bIndex&&history[bIndex].Command.Adapter is SqlSchema32NoteCommand&&history[bIndex].Command.Intent.Changes is [{Target:{Id:LinkedNoteB,Field:"note"}}];
            if(!ownB)
            {
                var denied=Read(note:true);
                LinkedNoteNeed(SameNative(denied,expectedGraph,expectedRows,journal)&&state("_scopedUnresolved") is null&&result?.UnknownCommit!=true&&
                    (!acceptedB||retained),"unconfirmed B native outcome or recovery; no replay");
                Console.WriteLine($"RED LINKED_NOTE_QA definite_absent_B=True journal={denied.Journal.Count} native_unchanged_except_A=True actual_recovery={retained} no_more_writes=True");return 1;
            }
            LinkedNoteNeed(bSample.Ready&&bSample.CommitEvents==1,"B own receipt but actual gesture not proved");
            if(fixture.CancelProof)
                LinkedNoteNeed(attemptedC&&cSample is {Ready:true,CommitEvents:1}&&cPendingAtAttempt&&cPendingAtEditor&&cPendingAtEnter&&
                    reservedBeforeC&&revisionBeforeC&&
                    (reservedBCommand is null||ReferenceEquals(reservedBCommand,history[bIndex].Command))&&
                    !acceptedC&&revisionAfterC&&reservedAfterC&&exactBReservationRetained&&cCommitCancelled,
                    "actual C cancellation did not retain the exact B reservation/published revision");
            Verify(history[bIndex],false,false);expectedRows[LinkedNoteB]["note"]=proposal;
            bool ownC=fixture.AfterNotePlan&&history.Length==bIndex+2&&history[^1].Command.Intent.Changes.Any(d=>d.Target==planTarget);
            if(fixture.CancelProof)LinkedNoteNeed(!ownC,"cancel-only fixture forbids a C native receipt");
            if(fixture.LiteralProof)
                LinkedNoteNeed(ownC&&attemptedC&&acceptedC&&cSample is {Ready:true,CommitEvents:1}&&
                    cPendingAtAttempt&&cPendingAtEditor&&cPendingAtEnter&&reservedBeforeC&&revisionBeforeC&&revisionAfterC&&!cCommitCancelled&&
                    (reservedBCommand is null||ReferenceEquals(reservedBCommand,history[bIndex].Command)),
                    "literal fixture requires actual pending B and accepted C with exact preserved publication");
            bool fullC=false;
            if(ownC)
            {
                LinkedNoteNeed(attemptedC&&cSample is {Ready:true,CommitEvents:1},"C own receipt not tied to actual gesture");
                fullC=VerifyPlan(history[^1],false);expectedRows[LinkedNoteC]["purchase_price"]=2807.25d;
                if(fullC)expectedRows[LinkedNoteC]["formulas"]="{}";
                expectedGraph=fullC?expectedGraph.ProjectCells([new(planTarget,SqlWriteValue.From(2806d),SqlWriteValue.From(2807.25d)),new(planMap,SqlWriteValue.From(""),SqlWriteValue.From("{}"))]):
                    expectedGraph.ProjectCell(new(planTarget,SqlWriteValue.From(2806d),SqlWriteValue.From(2807.25d)));
            }
            if(fixture.AfterNotePlan)
            {
                var cResult=cCompletion?.IsCompletedSuccessfully==true?cCompletion.Result:(ContractCellSaveQueue.Receipt?)null;
                Console.WriteLine($"LINKED_NOTE_C_TERMINAL attempted={attemptedC} own={ownC} B_pending_at_editor={cPendingAtEditor} B_pending_at_enter={cPendingAtEnter} writer={cCommand?.Adapter.GetType().Name} completion={cResult?.ScopedResult?.State} error_type={cResult?.ScopedResult?.ErrorType} unknown={cResult?.UnknownCommit} B_confirmed=True");
                if(fixture.CancelProof&&!ownC)
                    LinkedNoteNeed(cCommand is null&&cCompletion is null&&cCommitCancelled&&!acceptedC&&revisionAfterC&&exactBReservationRetained,
                        "C refusal must not enqueue a native write or invalidate the pending B owner");
                LinkedNoteNeed(cResult?.UnknownCommit!=true&&state("_scopedUnresolved") is null&&
                    (ownC||!acceptedC&&cResult?.ScopedResult?.State!=SqlWriteExecutionState.ConfirmedApplied),"C admitted but not definitively terminal; no inverse");
            }
            if(cHarnessFailure is not null)
            {
                // The B receipt is already verified from the native journal. Do not claim C or force readback of a retained editor.
                LinkedNoteNeed(SameNative(Read(),expectedGraph,expectedRows,journal)&&state("_scopedUnresolved") is null,"failed C probe left uncertain native state; no replay");
                Console.WriteLine($"RED LINKED_NOTE_C_PROBE_FAILURE reason={cHarnessFailure} B_durable=True journal={journal.Count} native_exact=True no_more_writes=True");return 1;
            }
            var after=Read(note:true);LinkedNoteNeed(SameNative(after,expectedGraph,expectedRows,journal)&&Row(LinkedNoteB).Source.Note==proposal&&
                (!fixture.AfterNotePlan||MatchesText("purchase_price",Displayed(Row(LinkedNoteC),"purchase_price"),ownC?"2807.25":"2806")),"actual B exact linked native and visible postimage");
            LinkedNoteNeed(!Unsafe()&&idle()&&cHarnessFailure is null&&(!fixture.AfterNotePlan||attemptedC),
                $"B native confirmed but unresolved UI or C probe unavailable ({cHarnessFailure??"none"}); no inverse");
            phase="undo";
            if(ownC)
            {
                int prior=History("_scopedUndo").Length,redo=History("_scopedRedo").Length;
                var button=(Button)page.FindName("UndoButton");Program.PumpUntil(()=>Unsafe()||idle()&&button.IsVisible&&button.IsEnabled,"linked C own native Undo ready");
                LinkedNoteNeed(!Unsafe()&&History("_scopedUndo").Length==prior,"third own inverse unavailable");CostTabToolbarChecks.Click(button);
                Program.PumpUntil(()=>Unsafe()||idle()&&History("_scopedUndo").Length==prior-1&&History("_scopedRedo").Length==redo+1,"actual linked third own inverse");
                LinkedNoteNeed(!Unsafe()&&History("_scopedRedo").Length==redo+1,"third inverse unresolved; no replay");_=VerifyPlan(History("_scopedRedo")[^1],true,fullC);
                expectedRows[LinkedNoteC]["purchase_price"]=2806d;expectedRows[LinkedNoteC]["formulas"]="";
                expectedGraph=fullC?expectedGraph.ProjectCells([new(planTarget,SqlWriteValue.From(2807.25d),SqlWriteValue.From(2806d)),new(planMap,SqlWriteValue.From("{}"),SqlWriteValue.From(""))]):
                    expectedGraph.ProjectCell(new(planTarget,SqlWriteValue.From(2807.25d),SqlWriteValue.From(2806d)));
                LinkedNoteNeed(SameNative(Read(),expectedGraph,expectedRows,journal),"third own inverse exact linked native restore");
            }
            foreach(bool quantity in fixture.AfterQuantity?new[]{false,true}:new[]{false})
            {
                int prior=History("_scopedUndo").Length,redo=History("_scopedRedo").Length;
                var button=(Button)page.FindName("UndoButton");Program.PumpUntil(()=>Unsafe()||idle()&&button.IsVisible&&button.IsEnabled,"linked own native Undo ready");
                LinkedNoteNeed(!Unsafe()&&History("_scopedUndo").Length==prior,"own inverse unavailable");CostTabToolbarChecks.Click(button);
                Program.PumpUntil(()=>Unsafe()||idle()&&History("_scopedUndo").Length==prior-1&&History("_scopedRedo").Length==redo+1,"actual linked own inverse");
                LinkedNoteNeed(!Unsafe()&&History("_scopedRedo").Length==redo+1,"own inverse unresolved; no replay");Verify(History("_scopedRedo")[^1],quantity,true);
                if(quantity){expectedRows[LinkedNoteA]["qty"]=1d;expectedGraph=initial.Original.Graph;}
                else expectedRows[LinkedNoteB]["note"]=rawB["note"];
                var restored=Read();LinkedNoteNeed(SameNative(restored,expectedGraph,expectedRows,journal),"own inverse exact complete linked native restore");
            }
            LinkedNoteNeed(journal.Count==(fixture.AfterQuantity?4:2)+(ownC?2:0)&&AreaRowsEqual(initial.Rows,expectedRows)&&SqlLinkedFinancialGraph.Same(initial.Original.Graph,expectedGraph)&&
                Row(LinkedNoteA).Source.Qty==1m&&Row(LinkedNoteB).Source.Note==(rawB["note"] as string)&&
                (!fixture.AfterNotePlan||MatchesText("purchase_price",Displayed(Row(LinkedNoteC),"purchase_price"),"2806")),"exact terminal inverse count and restore");
            Console.WriteLine($"PASS LINKED_NOTE_QA after_quantity={fixture.AfterQuantity} after_note_plan={fixture.AfterNotePlan} cancel_proof={fixture.CancelProof} literal_proof={fixture.LiteralProof} revision_before_C={revisionBeforeC} revision_after_C={revisionAfterC} B_exact_reservation={exactBReservationRetained} C_owned={ownC} B_pending_at_attempt={cPendingAtAttempt} B_pending_at_enter={cPendingAtEnter} journal={journal.Count} full_native_restored=True locked_copy_unmodified=True no_replay=True");return 0;
        }
        catch(Exception ex){Console.WriteLine($"FAIL LINKED_NOTE_QA phase={phase} type={ex.GetType().Name} reason={(ex is InvalidOperationException&&ex.Message.StartsWith("LINKED_NOTE_QA:",StringComparison.Ordinal)?ex.Message:"bounded failure")} no_replay=True");return 1;}
    }
    private static bool CopyOwner(SqlLinkedFinancialGraph.Snapshot graph,long row,long owner)=>
        graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row,"system_id"),out var system)&&system.Value is long id&&
        graph.Cells.TryGetValue(new(SqlWriteEntity.System,id,"contract_id"),out var contract)&&contract.MatchesNative(owner);
}