using System.Data;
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

// Optional additional acceptance fence on the established active cross-tab
// native harness. Both branches use the same exact independent parent pair
// on a disposable restore; no three-tab writer authority is manufactured.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TvinsCrossHeldFlag="GMC_INPUT_TVINS_ACTIVE_CROSS_HELD";
    internal const string TvinsCrossHeldManifest="GMC_TVINS_ACTIVE_CROSS_HELD_MANIFEST";
    internal const string TvinsCrossEdgeTraceFlag="GMC_SMETA_TEST_CROSS_EDGE_DIAGNOSTICS";
    private const string CrossHeldEvidenceStem="tvins-cross-held-CAdaptive-20261229";
    private static string CrossHeldEvidenceDirectory(string kind)=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225",CrossHeldEvidenceStem+kind);
    private const int CrossHeldDoc=20066;
    private const string CrossHeldDb="GmcSmetaPilot_Test_Dot_TvinsCrossHeld_20261229CAdaptive";
    private static readonly long[] CrossHeldIds=[57957,57973];
    private static readonly Guid CrossHeldGuid=new("f3ca92c6-9869-4237-a50a-1819c3e5758a");
    private static readonly Guid CrossHeldEpoch=new("f6f2ec82-c375-4c9e-a492-88ecee49e4ab");
    private const string CrossHeldDeployment="129c6d330ca04fffa6dfd98ce6e2605a";

    private sealed record CrossHeldFixture(string Database,string Server,Guid DatabaseGuid,string Deployment,Guid Epoch,string MarkerPrefix="tvins-cross-held-")
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225",MarkerPrefix+DatabaseGuid.ToString("N")+".consumed");
    }
    private static void CrossHeldNeed(bool ok,string reason)
    {if(!ok)throw new InvalidOperationException("TVINS_CROSS_HELD "+reason);}

    private static CrossHeldFixture RequireTvinsCrossHeld(string connection,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var wire=new SqlConnectionStringBuilder(connection);var manifest=Env(TvinsCrossHeldManifest).Split('|');
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){TvinsCrossHeldFlag,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_FINANCIAL_MIXED",
            "GMC_INPUT_FINANCIAL_ACTIVE_CROSS_NAVIGATION","GMC_INPUT_PHYSICAL_NATIVE_PHASES","GMC_INPUT_PHYSICAL_DISPATCHER_PHASES"};
        CrossHeldNeed(Env(TvinsCrossHeldFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_FINANCIAL_MIXED")=="1"&&
            Env("GMC_INPUT_FINANCIAL_ACTIVE_CROSS_NAVIGATION")=="1"&&Env("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&
            Env("GMC_INPUT_PHYSICAL_DISPATCHER_PHASES")=="1"&&manifest.Length==5&&wire.InitialCatalog==CrossHeldDb&&
            manifest[0]==CrossHeldDb&&manifest[1]==wire.DataSource&&wire.DataSource=="localhost"&&document==CrossHeldDoc&&Env("GMC_COST_DOCUMENT")=="20066"&&
            Env(TvinsCrossEdgeTraceFlag)=="1"&&StartupTrace.LiveInputEnabled&&StartupTrace.Enabled&&
            StringComparer.OrdinalIgnoreCase.Equals(Env("GMC_SMETA_TEST_DIAGNOSTICS_DIR"),CrossHeldEvidenceDirectory("-live-input"))&&
            StringComparer.OrdinalIgnoreCase.Equals(Env("GMC_SMETA_STARTUP_TRACE_DIR"),CrossHeldEvidenceDirectory("-trace"))&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!=""),
            "exclusive fresh native two-branch selector and manifest, separate exact C adaptive traces");
        if(!Guid.TryParse(manifest[2],out var guid)||!Guid.TryParse(manifest[4],out var epoch))
            throw new InvalidOperationException("TVINS_CROSS_HELD missing identity");
        var fixture=new CrossHeldFixture(manifest[0],manifest[1],guid,manifest[3],epoch);
        CrossHeldNeed(fixture.DatabaseGuid==CrossHeldGuid&&fixture.Epoch==CrossHeldEpoch&&fixture.Deployment==CrossHeldDeployment&&
            fixture.Deployment==Env("GMC_COST_DEPLOYMENT")&&Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==fixture.DatabaseGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==fixture.Epoch&&!File.Exists(fixture.Marker),
            "only separate pristine reviewed deployment/epoch/DB GUID; no replay");
        return fixture;
    }

    internal static void ValidateTvinsCrossHeldSelector(string connection,int document)
    {
        _=RequireTvinsCrossHeld(connection,document);
        // This is the pre-SQL selector only. The mounted check calls Require
        // again after trace output begins; there must never be a replay.
        foreach(var dir in new[]{CrossHeldEvidenceDirectory("-live-input"),CrossHeldEvidenceDirectory("-trace")})
            CrossHeldNeed(!File.Exists(dir)&&(!Directory.Exists(dir)||!Directory.EnumerateFileSystemEntries(dir).Any()),
                "fresh independent C adaptive trace directory required");
    }

    private sealed record CrossHeldFrame(SqlFinancialGraphOriginal Native,SqlWriteFeedCursor Cursor,object?[][] Procurement,
        long Journal,long Applied,int Unique,int Clients,bool ReceiptsExact);

    private sealed class CrossHeldAcceptance
    {
        private readonly EstimateView page;
        private readonly string connection,nonce;
        private readonly Func<string,object?> state;
        private readonly Func<bool> idle,unsafeState;
        private readonly CrossHeldFixture fixture;
        private readonly bool quickReturn;
        internal int LastRestoredForward {get;private set;}
        private readonly Guid session;
        private readonly CrossHeldFrame opening;
        private readonly List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> allSteps=[];
        private readonly HashSet<Guid> operations=[];
        private SqlWriteChange[]? planned;
        private bool consumed;
        private int completedPairs;

        internal CrossHeldAcceptance(EstimateView page,string connection,string nonce,int document,
            Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState,bool quickReturn=false)
        {
            this.page=page;this.connection=connection;this.nonce=nonce;this.state=state;this.idle=idle;this.unsafeState=unsafeState;
            this.quickReturn=quickReturn;
            fixture=quickReturn?RequireTvinsQuickReturn(connection,document):RequireTvinsCrossHeld(connection,document);
            CrossHeldNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.Enabled,
                "active official isolated runtime and phase trace");
            Program.PumpUntil(()=>unsafeState()||idle(),"cross held original KP owner");
            session=state("_scopedSession") is Guid sid?sid:Guid.Empty;
            CrossHeldNeed(!unsafeState()&&session!=Guid.Empty&&state("_estimate") is
                EstimateDocument {ContractId:CrossHeldDoc,Locked:false,MoneyFromStages:false,SmrMode:"sum",Rows.Count:1338}&&
                state("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal&&History().Length==0&&History("_scopedRedo").Length==0,
                "actual ordinary company KP");
            opening=Read();
            CrossHeldNeed(opening.Journal==0&&opening.Applied==0&&opening.Cursor.Version==0&&
                state("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
                ReferenceEquals(floor,state("_scopedIdentityCursor")),"fresh checkpoint and empty native journal");
            CheckReviewedPair();
        }
        private (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)state(stack)!).ToArray();

        private CrossHeldFrame Read()
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            using(var q=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@g)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@d AND p.epoch=@e) THEN 1 ELSE 0 END);
                """,c,tx))
            {
                q.Parameters.Add("@db",SqlDbType.NVarChar,128).Value=fixture.Database;
                q.Parameters.Add("@g",SqlDbType.UniqueIdentifier).Value=fixture.DatabaseGuid;
                q.Parameters.Add("@d",SqlDbType.NVarChar,32).Value=fixture.Deployment;
                q.Parameters.Add("@e",SqlDbType.UniqueIdentifier).Value=fixture.Epoch;
                CrossHeldNeed(q.ExecuteScalar() is true,"actual SQL identity differs");
            }
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            var original=SqlFinancialGraphOriginal.Capture(c,tx,CrossHeldDoc,nonce,estimateCells:true);
            CrossHeldNeed(checkpoint.Cursor.ProtocolEpoch==fixture.Epoch&&!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&
                original.Identity is {ContractId:CrossHeldDoc,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                original.Identity.ProtocolEpoch==fixture.Epoch&&!original.Graph.HasOtherContract,
                "exact current native owner and generation");
            var procurements=new List<object?[]>();
            // Entire native procurement relation for this document, not only
            // the two clicked roots. SQL NULL remains distinct from zero.
            using(var q=new SqlCommand("SELECT p.id,pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id "+
                "JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id,pr.id",c,tx))
            {
                q.Parameters.AddWithValue("@doc",CrossHeldDoc);
                using var r=q.ExecuteReader();
                while(r.Read())procurements.Add(Enumerable.Range(0,r.FieldCount).Select(i=>r.IsDBNull(i)?null:r.GetValue(i)).ToArray());
            }
            long journal,applied;int unique,clients;
            using(var q=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",c,tx))
            using(var r=q.ExecuteReader())
            {CrossHeldNeed(r.Read(),"native journal counts");journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);clients=r.GetInt32(3);}
            bool receipts=true;
            foreach(var step in allSteps)
            {
                using var q=new SqlCommand("""
                    SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length,
                        CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END AS receipt_payload,DATALENGTH(notification) AS notification_length,
                        CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @max THEN HASHBYTES('SHA2_256',notification) END AS notification_hash
                    FROM dbo.gmc_write_operations WHERE operation_id=@op
                    """,c,tx);
                q.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
                q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=step.Command.Intent.OperationId;
                SqlWriteJournalResult stored;
                using(var r=q.ExecuteReader(CommandBehavior.SequentialAccess))
                    stored=SqlWriteReceiptStore.ReadLookup(r,step.Command.Intent);
                receipts&=stored.State==SqlWriteJournalState.Recorded&&stored.Receipt is {} exact&&
                    step.Result.Receipt is {} own&&exact.Changes.SequenceEqual(own.Changes);
            }
            tx.Commit();return new(original,checkpoint.Cursor,procurements.ToArray(),journal,applied,unique,clients,receipts);
        }

        private bool FrameMatches(CrossHeldFrame frame,IReadOnlyList<SqlWriteChange> delta)
        {
            var a=opening.Native.Graph;var b=frame.Native.Graph;var values=delta.ToDictionary(x=>x.Target,x=>x.Desired);
            return frame.Native.Identity==opening.Native.Identity&&a.OwnerId==b.OwnerId&&!b.HasOtherContract&&a.Cells.Count==b.Cells.Count&&
                a.Cells.All(p=>b.Cells.TryGetValue(p.Key,out var value)&&value.Equals(values.GetValueOrDefault(p.Key,p.Value)))&&
                SameClickProcurement(opening.Procurement,frame.Procurement)&&frame.ReceiptsExact&&
                frame.Journal==allSteps.Count&&frame.Applied==allSteps.Count&&frame.Unique==allSteps.Count&&frame.Clients==(allSteps.Count==0?0:1)&&
                state("_scopedCursor") is SqlWriteFeedCursor published&&published.IsSameCompletedCheckpoint(frame.Cursor);
        }

        private void CheckReviewedPair()
        {
            var identity=state("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
            var basis=state("_scopedEstimateFinancial");
            var native=basis is null?null:Member(basis,"Original") as SqlFinancialGraphOriginal;
            var series=basis is null?null:Member(basis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
            CrossHeldNeed(identity is not null&&native is not null&&series is not null&&identity.Owner==opening.Native.Identity&&
                SqlLinkedFinancialGraph.Same(native.Graph,opening.Native.Graph),"exact mounted native financial parent");
            var graph=opening.Native.Graph;
            SqlWriteValue Raw(long id,string field)=>graph.Cells[new(SqlWriteEntity.Position,id,field)];
            // Independent restored native preflight pins these raw operands,
            // not formatted UI values or current writer results.
            CrossHeldNeed(Raw(57957,"price").MatchesNative(115059d)&&Raw(57973,"price").MatchesNative(1716d)&&
                Raw(57957,"qty").MatchesNative(2d)&&Raw(57973,"qty").MatchesNative(1d)&&
                Raw(57957,"purchase_price").MatchesNative(69035.399999999994d)&&Raw(57973,"purchase_price").MatchesNative(858d)&&
                Raw(57957,"formulas").MatchesNative("{}")&&Raw(57973,"formulas").MatchesNative("{}")&&
                CrossHeldIds.All(id=>identity!.Rows.TryGetValue(id,out var row)&&row.System==32560&&
                    row is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&
                    !SqlEstimateIdentityOriginal.Summary(row)&&row.Manual.Value is null&&
                    series!.Operands.TryGetValue(id,out var operand)&&operand.ProcurementId==(id==57957?4587L:4255L)&&operand.Fact.Value is null)&&
                series!.CanReserve(native!,57957,"price")&&series.CanReserve(native!,57973,quickReturn?"price":"purchase_price"),
                "independently reviewed exact existing-procurement NULL-fact literal pair");
        }

        internal void BeginPair(string target,Sample first,Sample second)
        {
            CrossHeldNeed(planned is null&&!unsafeState()&&idle()&&History().Length==0&&
                target==(completedPairs==0?"Materials":"Summary")&&(!quickReturn||completedPairs==0)&&
                first.Slot.Id==57957&&first.Slot.Field=="price"&&second.Slot.Id==57973&&second.Slot.Field==(quickReturn?"price":"purchase_price"),
                "exact sequential warm branch and pinned pair; no substitute");
            var before=Read();CrossHeldNeed(FrameMatches(before,[]),"before pair original native graph or history changed");
            CheckReviewedPair();
            planned=new[]{first,second}.Select(s=>new SqlWriteChange(new(SqlWriteEntity.Position,s.Slot.Id,s.Slot.Field),
                SqlWriteValue.From(s.NativeBefore),SqlWriteValue.From(double.Parse(s.Input,CultureInfo.InvariantCulture)))).ToArray();
            CrossHeldNeed(planned.All(c=>opening.Native.Graph.Cells[c.Target].Equals(c.Expected)&&!c.Expected.Equals(c.Desired)),
                "actual literal raw preimages, independent changes");
            if(!consumed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fixture.Marker)!);
                using var file=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                System.Text.Json.JsonSerializer.Serialize(file,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,
                    Document=CrossHeldDoc,Session=session,Positions=CrossHeldIds,StartedUtc=DateTime.UtcNow});
                file.Flush(true);consumed=true;
            }
        }

        internal bool ObservePreAck(SqlConnection c,SqlTransaction tx,string target,object? burst,bool committed)
        {
            using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
            bool blocked=false;var wait=System.Diagnostics.Stopwatch.StartNew();
            Program.PumpUntil(()=>unsafeState()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||wait.ElapsedMilliseconds>=3000,
                target+" actual SQL blocked on held first row");
            int count=committed?2:1;
            var reservations=burst is null?null:Member(burst,"FinancialReservations") as IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>;
            var entries=burst is null?null:(Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var j=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            long journal=(long)j.ExecuteScalar()!;
            bool exact=blocked&&!unsafeState()&&planned is not null&&reservations is not null&&
                reservations.Select(r=>r.Change).SequenceEqual(planned.Take(count))&&
                ReferenceEquals(burst,state("_scopedCellBurst"))&&Member(burst!,"GroupLane") is null&&
                entries is {Length:>0}&&entries.All(e=>Member(e,"Completion") is Task {IsCompleted:false})&&
                History().Length==0&&journal==allSteps.Count;
            Console.WriteLine($"TVINS_CROSS_HELD_PREACK target={target} actual_sql_wait={blocked} routed_target={committed} exact_prefix={exact} reservations={reservations?.Count()} pending_receipts={entries?.Length} J={journal} no_retry=true");
            return exact;
        }

        private void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,SqlWriteChange change,bool inverse)
        {
            var formula=new SqlWriteTarget(SqlWriteEntity.Position,change.Target.Id,"formulas");
            var map=opening.Native.Graph.Cells[formula];var intent=step.Command.Intent;var receipt=step.Result.Receipt;
            SqlWriteAppliedChange[] exact=[new(formula,map,map),new(change.Target,inverse?change.Desired:change.Expected,inverse?change.Expected:change.Desired)];
            CrossHeldNeed((inverse||step.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&
                operations.Add(intent.OperationId)&&intent.AtomicGroupId is null&&!step.Result.AlreadyRecorded&&
                SqlWriteReceipt.IsConfirmed(session,intent,step.Result)&&receipt is not null&&receipt.Changes.SequenceEqual(exact),
                "exact own independent price/formula receipt; inverse="+inverse);
        }

        // Even a refused next input can leave one known source receipt.
        // Restore only the exact independently proven prefix. If receipt
        // history/native state is uncertain, do not attempt any inverse.
        internal bool FinishPair(string target,List<Sample> samples)
        {
            if(planned is not {Length:2} desired||samples.Count is <1 or >2||unsafeState()||!idle()||
                samples.Any(s=>!s.Committed||!s.Verified||!s.FinancialReceipt||!s.FinancialLane))return false;
            var forward=History();if(forward.Length!=samples.Count||!forward.Select(h=>h.Command.Intent.OperationId).SequenceEqual(samples.Select(s=>s.OperationId)))return false;
            for(int i=0;i<forward.Length;i++)VerifyReceipt(forward[i],desired[i],false);
            allSteps.AddRange(forward);
            var after=Read();
            CrossHeldNeed(FrameMatches(after,desired.Take(forward.Length).ToArray()),"whole native graph/procurement/forward durable receipt mismatch; no inverse");
            for(int i=forward.Length-1;i>=0;i--)
            {
                var undo=(Button)page.FindName("UndoButton");
                CrossHeldNeed(!unsafeState()&&idle()&&undo.IsVisible&&undo.IsEnabled&&History().Length==i+1,"actual own inverse unavailable");
                undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(()=>unsafeState()||idle()&&History().Length==i&&History("_scopedRedo").Length==forward.Length-i,
                    target+" exact native own inverse "+i);
                CrossHeldNeed(!unsafeState()&&idle(),"inverse unresolved/failed");
                var step=History("_scopedRedo")[^1];VerifyReceipt(step,desired[i],true);allSteps.Add(step);
            }
            var terminal=Read();
            CrossHeldNeed(History().Length==0&&FrameMatches(terminal,[]),"full original graph/procurement and all durable inverses not restored");
            completedPairs++;planned=null;LastRestoredForward=forward.Length;
            Console.WriteLine($"TVINS_CROSS_HELD_RESTORED target={target} forward={forward.Length} own_undo={forward.Length} full_graph_cells={terminal.Native.Graph.Cells.Count} procurement_rows={terminal.Procurement.Length} graph_restored=true durable={terminal.ReceiptsExact} journal={terminal.Journal}");
            return forward.Length==2;
        }
    }
}
