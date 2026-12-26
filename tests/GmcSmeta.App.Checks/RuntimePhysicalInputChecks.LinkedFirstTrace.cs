using System.Data;
using System.Diagnostics;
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

// A single real routed input on a separately reviewed root, not a series or a benchmark.
// The caller supplies both native IDs and the expected and desired quantities. No discovery
// fallback, retries, forced admission, fixture mutations, Undo or recovery actions.
internal static partial class RuntimePhysicalInputChecks
{
    private const string TraceFlag="GMC_INPUT_LINKED_FIRST_TRACE";
    private const string TraceDatabase="GmcSmetaPilot_Test_Dot_LinkedFirstA1810Night_20261227";
    private static readonly Guid TraceDatabaseGuid=new("eb20de19-7792-4520-aa7a-4250232962bf");
    private static readonly Guid TraceEpoch=new("3ff28e93-6d5f-42c1-aacc-e9facf2cd958");
    private const string TraceDeployment="1e61363b5ad946f1b4062ffcafafe478";
    // One stable evidence location across builds and profiles. A different trace subdirectory,
    // a different desired value or a crash cannot re-arm a consumed root.
    private const string Evidence=@"C:\Users\user\GMC_S01_Dot_20261225\smr062-night\linked-first-a1810-stage";
    private const string AbDatabase="GmcSmetaPilot_Test_Dot_LinkedABNight_20261227";
    private static readonly Guid AbGuid=new("14846496-26ec-4da7-bfc6-b161b41d2a0b");
    private static readonly Guid AbEpoch=new("50e906b5-e757-4477-aa69-13ab9b17b350");
    private const string AbDeployment="01efd63478b240b1b8e8be0e229d3f23";
    private static readonly string AbEvidence=Path.Combine(Path.GetDirectoryName(Evidence)!,"linked-ab-stage");
    internal static bool LinkedTraceRequested=>Environment.GetEnvironmentVariables().Keys.Cast<string>()
        .Any(n=>n.StartsWith(TraceFlag,StringComparison.OrdinalIgnoreCase)) ||
        Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")?.StartsWith(Evidence+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)==true ||
        Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")?.StartsWith(AbEvidence+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)==true;
    private static void TraceNeed(bool valid,string phase)
    {
        if(valid)return;
        Console.Error.WriteLine("LINKED_FIRST_TRACE refused_phase="+phase+" no_replay=true");
        throw new InvalidOperationException("Linked first quantity diagnostic refused.");
    }
    internal sealed record LinkedTraceRequest(long Root,long Copy,decimal Before,decimal After,string TraceDir,bool Ab=false)
    {
        internal Guid ExpectedEpoch=>Ab?AbEpoch:TraceEpoch;
        private Guid ExpectedGuid=>Ab?AbGuid:TraceDatabaseGuid;
        private string EvidenceRoot=>Ab?AbEvidence:Evidence;
        internal void RequireTarget(string catalog,string guid,string deployment,string epoch,string doc)=>
            TraceNeed(catalog==(Ab?AbDatabase:TraceDatabase)&&Guid.TryParse(guid,out var g)&&g==ExpectedGuid&&
                deployment==(Ab?AbDeployment:TraceDeployment)&&Guid.TryParse(epoch,out var e)&&e==ExpectedEpoch&&doc=="13","fixture_identity");
        internal string CreatePrivateProfile()=>Directory.CreateDirectory(Path.Combine(EvidenceRoot,"profiles",Guid.NewGuid().ToString("N"))).FullName;
        internal void Consume(Guid session)
        {
            var path=Path.Combine(EvidenceRoot,$"{ExpectedGuid:N}-{ExpectedEpoch:N}-13-{Root}.consumed");
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            // Persist before even clicking. Never remove this marker, including on refusal/timeout.
            var bytes=System.Text.Encoding.ASCII.GetBytes(FormattableString.Invariant(
                $"root={Root} copy={Copy} before={Before} after={After} ab={Ab} session={session:D}\n"));
            file.Write(bytes);file.Flush(flushToDisk:true);
        }
    }

    internal static LinkedTraceRequest? ReadLinkedTraceRequest()
    {
        if(!LinkedTraceRequested)return null;
        string? Read(string suffix)=>Environment.GetEnvironmentVariable(TraceFlag+suffix);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",
            TraceFlag,TraceFlag+"_ROOT",TraceFlag+"_COPY",TraceFlag+"_BEFORE",TraceFlag+"_AFTER",TraceFlag+"_AB"};
        TraceNeed(Read("")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(n=>n.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(n)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(n))),"exclusive_opt_in");
        long Id(string suffix)
        {
            TraceNeed(long.TryParse(Read(suffix),NumberStyles.None,CultureInfo.InvariantCulture,out var id)&&
                id is >0 and <=int.MaxValue and not (4485 or 4486 or 7845 or 7846),"reviewed_fresh_id");return id;
        }
        decimal Qty(string suffix)
        {
            TraceNeed(decimal.TryParse(Read(suffix),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var q)&&
                q is >0 and <=1000000 && decimal.Round(q,3)==q,"small_literal");return q;
        }
        var root=Id("_ROOT");var copy=Id("_COPY");var before=Qty("_BEFORE");var after=Qty("_AFTER");
        TraceNeed(root!=copy&&after!=before&&Math.Abs(after-before)<=2,"distinct_small_edit");
        // Reviewed from the restored checksum-verified linked seed.
        // Exactly one fresh root/copy/native operand; earlier timed-out roots
        // remain prohibited, and this one has its own persistent consume file.
        bool ab=Read("_AB")=="1";
        TraceNeed(Read("_AB") is null or "" or "1","exact_probe_variant");
        TraceNeed(ab?root==4496&&copy==7852&&before==1m&&after==2m:
            root==4488&&copy==7848&&before==1m&&after==2m,"reviewed_fresh_operand");
        var dir=Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR");
        TraceNeed(StartupTrace.Enabled&&dir is not null&&Path.IsPathFullyQualified(dir)&&
            string.Equals(Path.GetDirectoryName(Path.GetFullPath(dir)),ab?AbEvidence:Evidence,StringComparison.OrdinalIgnoreCase)&&
            Path.GetFileName(dir).StartsWith("trace-",StringComparison.OrdinalIgnoreCase),"isolated_trace_directory");
        return new(root,copy,before,after,Path.GetFullPath(dir!),ab);
    }

    private sealed record TraceObservation(SqlWriteFeedCursor Cursor,long System,double Quantity,SqlWriteValue Formulas,
        int JournalRows,bool Applied,bool Fenced,bool ReceiptExact);

    private static TraceObservation ReadLinkedTraceSnapshot(string connection,string nonce,LinkedTraceRequest request,Guid session,
        SqlWritePreparedCommand? command=null,SqlWriteReceipt? receipt=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        using var query=new SqlCommand("""
            SELECT p.system_id,p.qty,p.formulas,c.id,cs.contract_id,st.stage_of,CONVERT(bit,st.stage_rest)
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            JOIN dbo.positions c ON c.stage_src=p.id JOIN dbo.systems cs ON cs.id=c.system_id
            JOIN dbo.contracts st ON st.id=cs.contract_id
            WHERE s.contract_id=13 AND p.id=@root AND p.parent_id IS NULL AND p.stage_src IS NULL
              AND st.locked=0 AND c.parent_id IS NULL AND ISNULL(c.out_of_kp,0)=0
              AND ISNULL(p.out_of_kp,0)=0
              AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id);
            SELECT TOP (2) operation_id,request_hash,receipt_version,outcome,
              CASE WHEN operation_id=@op AND DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END
            FROM dbo.gmc_write_operations WHERE client_session_id=@session;
            """,conn,tx){CommandTimeout=5};
        query.Parameters.Add("@root",SqlDbType.BigInt).Value=request.Root;
        query.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=command?.Intent.OperationId??Guid.Empty;
        query.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
        query.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
        using var r=query.ExecuteReader();
        TraceNeed(r.Read()&&r.GetValue(1) is double&&Convert.ToInt64(r.GetValue(3))==request.Copy&&
            Convert.ToInt64(r.GetValue(4))==17&&Convert.ToInt64(r.GetValue(5))==13&&r.GetBoolean(6),"native_copy_on_rest_stage");
        long system=Convert.ToInt64(r.GetValue(0));double qty=r.GetDouble(1);var formulas=SqlWriteValue.From(r.IsDBNull(2)?null:r.GetValue(2));
        TraceNeed(!r.Read()&&r.NextResult(),"unique_native_copy");
        bool applied=false,fenced=false,exact=false;int count=0;
        while(r.Read())
        {
            count++;applied|=r.GetByte(3)==1;fenced|=r.GetByte(3)==2;
            if(command is null||receipt is null||r.IsDBNull(4))continue;
            exact=r.GetGuid(0)==command.Intent.OperationId&&r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1&&
                ((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint))&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),command.Intent).Changes.SequenceEqual(receipt.Changes);
        }
        r.Close();tx.Commit();return new(cursor,system,qty,formulas,count,applied,fenced,count==1&&exact);
    }

    private static IEnumerable<string> TraceLines(string path)
    {
        // An unsettled worker may append its next phase while the diagnostic reads.
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(stream);
        while(reader.ReadLine() is {} line)yield return line;
    }

    internal static int RunLinkedTrace(EstimateView page,string connection,string nonce,LinkedTraceRequest request)
    {
        if(request.Ab)return RunLinkedAbTrace(page,connection,nonce,request);
        object? State(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State("_scopedUndo")!).ToArray();
        TraceNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&State("_scopedSession") is Guid session0&&session0!=Guid.Empty&&
            State("_estimate") is EstimateDocument {ContractId:13,Locked:false,MoneyFromStages:true}&&Equals(State("_visibleEstimateMode"),"estimate"),"mounted_owner");
        var session=(Guid)State("_scopedSession")!;
        Program.PumpUntil(()=>Idle()||Unsafe(),"fresh linked owner");
        var before=ReadLinkedTraceSnapshot(connection,nonce,request,session);
        var tree=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var grid=(DataGrid)page.FindName("EstimateGrid");var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==request.Root);
        TraceNeed(!Unsafe()&&Idle()&&History().Length==0&&before.JournalRows==0&&before.Cursor.ProtocolEpoch==TraceEpoch&&
            floor is not null&&floor.IsSameCompletedCheckpoint(before.Cursor)&&ReferenceEquals(State("_scopedIdentityCursor"),floor)&&
            tree?.Owner is {ContractId:13,StageOf:null,Locked:false,Kind:"kp"}&&tree.Nonce==nonce&&tree.Supports(request.Root,"qty")&&
            tree.Rows.TryGetValue(request.Root,out var selected)&&selected.Quantity.MatchesNative(before.Quantity)&&
            selected.System==before.System&&row.Source.SystemId==before.System&&selected.Formulas.Equals(before.Formulas)&&
            SqlFormulaKeyEvidence.Read(selected.Formulas,"qty").Value is null&&before.Quantity==(double)request.Before&&
            row.Source.Qty==request.Before&&!GridEditInteraction.HasPendingEdit(grid),"owned_checkpoint_and_native_preimage");
        Window.GetWindow(page)?.Activate();
        StartupTrace.Sample("linked_first_input_preflight");
        var metrics=Directory.EnumerateFiles(request.TraceDir,$"performance-{Environment.ProcessId}-*.csv").SingleOrDefault(f=>
            TraceLines(f).Any(l=>l.Contains(",linked_first_input_preflight,",StringComparison.Ordinal)));
        TraceNeed(metrics is not null,"phase_trace_writable");
        var sample=new Sample(new Slot(1,"qty",request.Root,true)){Input=request.After.ToString(CultureInfo.InvariantCulture)};
        request.Consume(session); // even an interrupted or refused gesture may not be repeated on this root
        PrintGuardState(page,State,"Estimate","before_single_gesture",1);
        bool entered=false,immediate=false;
        try
        {
            immediate=Gesture(grid,row,col,sample,()=>{},enterStarting:()=>entered=true);
        }
        catch(Exception ex){Console.Error.WriteLine("LINKED_FIRST_TRACE gesture_error="+ex.GetType().Name);}
        Console.WriteLine($"LINKED_FIRST_TRACE root={request.Root} first_symbol={sample.Ready} enter={entered} commit_events={sample.CommitEvents} immediate={immediate} enter_ms={sample.EnterMs:F1} reason={sample.Reason}");
        PrintGuardState(page,State,"Estimate","after_single_gesture",1);
        var watch=Stopwatch.StartNew();
        if(entered)Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length>0||watch.Elapsed>=TimeSpan.FromSeconds(30),"bounded single gesture");
        double waitMs=watch.Elapsed.TotalMilliseconds;
        PrintGuardState(page,State,"Estimate","terminal_observation",1);
        var history=History();var own=history.Length==1?history[0]:default;
        bool confirmed=own.Command is not null&&own.Command.Adapter is SqlEstimateIdentityCommand&&
            !own.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,own.Command.Intent,own.Result)&&
            own.Command.Intent.Changes.Any(d=>d.Target==new SqlWriteTarget(SqlWriteEntity.Position,request.Root,"qty")&&
                d.Expected.MatchesNative(before.Quantity)&&d.Desired.MatchesNative((double)request.After));
        var end=ReadLinkedTraceSnapshot(connection,nonce,request,session,confirmed?own.Command:null,confirmed?own.Result!.Receipt:null);
        bool nativeNew=end.Quantity==(double)request.After,nativeOld=end.Quantity==before.Quantity;
        bool uiNew=grid.Items.OfType<EditableEstimateRow>().SingleOrDefault(r=>PhysicalId(r)==request.Root) is {} published&&
            MatchesText("qty",Displayed(published,"qty"),sample.Input);
        // The producer only writes fixed phase names and a process-local operation sequence.
        // Consume lines after the test's own preflight fence, never earlier operations.
        var events=TraceLines(metrics!).SkipWhile(l=>!l.Contains(",linked_first_input_preflight,",StringComparison.Ordinal))
            .Skip(1).Select(l=>l.Split(',')).Where(parts=>parts.Length>=7&&parts[3].StartsWith("identity_qty_",StringComparison.Ordinal)).ToArray();
        bool correlated=events.Length>0&&events.Select(p=>p[2]).Distinct().Count()==1&&long.TryParse(events[0][2],out var seq)&&seq>0;
        if(correlated)
        {
            // Several phases are nested; do not sum them or call receipt-wait SQL time.
            foreach(var e in events)Console.WriteLine($"LINKED_FIRST_PHASE op={e[2]} phase={e[3]} ticks={e[4]} frequency={e[5]} duration_ms={e[6]}");
        }
        bool pass=entered&&immediate&&Idle()&&!Unsafe()&&confirmed&&end.ReceiptExact&&nativeNew&&uiNew&&correlated;
        Console.WriteLine($"LINKED_FIRST_TRACE root={request.Root} wait_ms={waitMs:F1} settled={Idle()} unsafe={Unsafe()} own_history={history.Length} journal_rows={end.JournalRows} journal_applied={end.Applied} journal_fenced={end.Fenced} exact_receipt={end.ReceiptExact} phases={events.Length} correlated={correlated} native_before={nativeOld} native_after={nativeNew} ui_after={uiNew} pass={pass} no_replay=true");
        return pass?0:1;
    }
}
