using System.Data;
using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Series = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries;

namespace GmcSmeta.App.Checks;

// Deliberately only for a GUID-pinned disposable copy of ordinary KP 20066 or explicit absent-mode KP 37/38.
// Every mutation goes through the actual prepared financial writer, journal
// and confirmed inverse. Holding the root itself uses the existing native
// range guard in a transaction that does no DML.
internal static class RuntimeFinancialRootSeriesConcurrentChecks
{
    private sealed record Captured(SqlFinancialGraphOriginal Original,Series Roots,SqlWriteFeedCursor Cursor);

    internal static int Run()
    {
        try
        {
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
            if(Env("GMC_INPUT_DISPOSABLE_COPY")!="YES")throw new InvalidOperationException("Explicit disposable test copy required");
            var cs=Env("GMC_SMETA_SQL_CONNECTION");
            var builder=new SqlConnectionStringBuilder(cs);
            if(!builder.InitialCatalog.StartsWith("GmcSmetaPilot_TxMeasure_",StringComparison.Ordinal) &&
                !builder.InitialCatalog.StartsWith("GmcSmetaPilot_Test_",StringComparison.Ordinal))
                throw new InvalidOperationException("Use a disposable local measurement database");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")));
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            var deployment=Env("GMC_COST_DEPLOYMENT");var epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            var document=int.Parse(Env("GMC_COST_DOCUMENT"),CultureInfo.InvariantCulture);
            // Five actual clients share one reviewed fresh fixture in two owner documents.
            if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_FIVE_NATURAL")=="1")
            {
                if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF")!="1" ||
                    new[]{"GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL","GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL",
                        "GMC_FINANCIAL_ROOT_CONCURRENT_GROUP_WORK","GMC_FINANCIAL_ROOT_CONCURRENT_ORDINARY",
                        "GMC_FINANCIAL_ROOT_CONCURRENT_WORK","GMC_FINANCIAL_ROOT_CONCURRENT_ABSENT"}
                        .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
                    throw new InvalidOperationException("Natural five is an exclusive five-WPF disposable fixture");
                return RuntimeOrdinaryTwoWpfClientsChecks.Run(cs,target,deployment,epoch,document);
            }
            // The distinct fresh natural three-client pin is never a SQL-only or pair run.
            if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL")=="1")
            {
                if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF")!="1" ||
                    new[]{"GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL","GMC_FINANCIAL_ROOT_CONCURRENT_GROUP_WORK",
                        "GMC_FINANCIAL_ROOT_CONCURRENT_ORDINARY","GMC_FINANCIAL_ROOT_CONCURRENT_WORK",
                        "GMC_FINANCIAL_ROOT_CONCURRENT_ABSENT"}
                        .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
                    throw new InvalidOperationException("Natural Twin triple is an exclusive three-WPF disposable fixture");
                return RuntimeOrdinaryTwoWpfClientsChecks.Run(cs,target,deployment,epoch,document);
            }
            // This natural retained-root copy is one-shot two-WPF only, not a SQL-only runner.
            if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL")=="1")
            {
                if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF")!="1" ||
                    new[]{"GMC_FINANCIAL_ROOT_CONCURRENT_GROUP_WORK","GMC_FINANCIAL_ROOT_CONCURRENT_ORDINARY",
                        "GMC_FINANCIAL_ROOT_CONCURRENT_WORK","GMC_FINANCIAL_ROOT_CONCURRENT_ABSENT"}
                        .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
                    throw new InvalidOperationException("Natural Twin is an exclusive two-WPF disposable fixture");
                return RuntimeOrdinaryTwoWpfClientsChecks.Run(cs,target,deployment,epoch,document);
            }
            if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_GROUP_WORK")=="1")
                return RuntimeSummaryGroupWorkConcurrentChecks.Run(cs,target,deployment,epoch,document);
            if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF")=="1")
                return RuntimeOrdinaryTwoWpfClientsChecks.Run(cs,target,deployment,epoch,document);
            if(Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_ORDINARY")=="1")
                return RunOrdinary(cs,target,deployment,epoch,document);
            var workMode=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WORK")=="1";
            var absenceMode=workMode||Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_ABSENT")=="1";
            if(workMode&&(builder.InitialCatalog!="GmcSmetaPilot_Test_Dot_WorkCompanyPeer_20261225"||
                target.DatabaseGuid!=Guid.Parse("c7b49836-cc9c-4d3a-94ca-80869b8bff46")||
                deployment!="6c4a433ad90443629092646bb0adf64b"||
                epoch!=Guid.Parse("3149bbdf-72a6-4bc2-b557-b97d0da12660")||document!=37))
                throw new InvalidOperationException("Exact fresh company work peer fixture only");
            if(absenceMode ? document is not (37 or 38) : document!=20066)
                throw new InvalidOperationException("This reviewed test is only on disposable ordinary KP 20066, or explicit absent-mode 37/38");
            var positions=Env("GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS").Split(',').Select(s=>long.Parse(s,CultureInfo.InvariantCulture)).ToArray();
            if(positions.Length!=2 || positions.Any(id=>id<=0) || positions.Distinct().Count()!=2)
                throw new InvalidOperationException("Exactly two distinct ordinary physical roots required");
            long aId=positions[0],bId=positions[1];
            if(workMode&&!positions.SequenceEqual(new long[]{15866,15867}))
                throw new InvalidOperationException("Exact two selected company work roots required");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            if(!lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest))
                throw new InvalidOperationException("Exact ordinary full KP required");
            var sessionA=Guid.NewGuid();var sessionB=Guid.NewGuid();

            Captured Read()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                var basis=SqlFinancialGraphOriginal.Capture(conn,tx,document,lease.Nonce,estimateCells:true);
                if(basis.Identity.ProtocolEpoch!=epoch || cursor.ProtocolEpoch!=epoch || basis.Identity.ContractId!=document ||
                    basis.Identity.CompanyId is not >0 || basis.Identity.Locked || basis.Graph.HasOtherContract)
                    throw new InvalidOperationException("Unexpected ordinary company KP");
                var roots=Series.CaptureNative(conn,tx,basis)??throw new InvalidOperationException("Native financial root capture refused");
                foreach(var id in positions)
                {
                    if(!roots.Operands.TryGetValue(id,out var row) || row.ProcurementId is <=0 ||
                        (!absenceMode && row.ProcurementId is null) ||
                        (absenceMode && row.ProcurementId is not null) ||
                        (row.ProcurementId is null && basis.IndependentCompanyQuantities?.Contains(id)!=true) ||
                        row.Fact.Value is not null || row.Quantity is null ||
                        (workMode?new[]{"work_cost","work_sell"}:new[]{"qty","price","purchase_price"}).Any(f=>!roots.CanReserve(basis,id,f)))
                        throw new InvalidOperationException($"Root {id} outside the exact captured procurement/absence literal scope");
                    SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,basis.Identity,id,
                        retainedRootPlan:row.ProcurementId);
                }
                tx.Commit();
                return new(basis,roots,cursor);
            }

            string Input(SqlMaterialMarkupOriginal row,string field,decimal delta)
            {
                var old=field switch {"qty"=>row.Quantity!,"price"=>row.Sale.Price,"purchase_price"=>row.Plan.Price,
                    "work_cost"=>row.WorkCost!,"work_sell"=>row.WorkSell!,
                    _=>throw new ArgumentException(field)};
                if(old.Value is not (null or double))throw new InvalidOperationException("Native float required");
                var value=old.Value is double d?Convert.ToDecimal(d):0m;
                var desired=value+delta;
                if(desired>NumberText.MaxNumber)desired=value-delta;
                if(desired<0m || desired==value)throw new InvalidOperationException("Cannot choose changed bounded literal");
                return desired.ToString("0.############################",CultureInfo.InvariantCulture);
            }

            Series.Reservation Reserve(Captured basis,long id,string field,decimal delta,Series.Reservation? previous=null)
            {
                var input=Input(previous?.After??basis.Roots.Operands[id],field,delta);
                if(!basis.Roots.TryProject(basis.Original,id,field,input,previous,out var reservation))
                    throw new InvalidOperationException($"Native reservation refused ({id}/{field})");
                return reservation;
            }

            SqlFinancialGraphCommand Prepare(Captured basis,Series.Reservation reservation,Guid session,
                SqlFinancialGraphCommand? predecessor=null,SqlWriteExecutionResult? confirmation=null)
            {
                var command=basis.Roots.Prepare(basis.Original,reservation,Guid.NewGuid(),session,predecessor,confirmation);
                if(!command.IsAddressedFinancialRoot || !basis.Roots.OwnsCommand(command,basis.Original,reservation.Position,
                    reservation.Field,reservation) ||
                    command.Intent.Changes.Count!=(reservation.Field is "work_cost" or "work_sell"?1:2) || !command.Intent.Changes.Contains(reservation.Change))
                    throw new InvalidOperationException("Reservation did not produce the exact native root writer");
                return command;
            }

            SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command,SqlWriteExecutionResult result,Guid session,string operation)
            {
                if(result.State==SqlWriteExecutionState.Unconfirmed)
                {
                    // Unknown COMMIT: recover the original durable fingerprint only.
                    result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,command.Intent);
                    Console.WriteLine($"RECONCILE {operation}: {result.State}, no replay");
                }
                if(!SqlWriteReceipt.IsConfirmed(session,command.Intent,result) ||
                    command.OwnFinancialRootValue(result.Receipt!,session) is null)
                    throw new InvalidOperationException($"{operation}: {result.State}/{result.ErrorType}/{result.SqlErrorNumber}; no replay or inverse");
                return result;
            }

            SqlWriteExecutionResult Execute(SqlFinancialGraphCommand command,Guid session,string operation)=>
                Confirm(command,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command)),session,operation);

            SqlWriteExecutionResult Refuse(SqlFinancialGraphCommand command,Guid session,string operation)
            {
                var result=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command));
                bool uncertain=result.State==SqlWriteExecutionState.Unconfirmed;
                if(uncertain)result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,command.Intent);
                if(!SqlWriteReceipt.IsConfirmedNonApplication(session,command.Intent,result,journalOnly:uncertain))
                    throw new InvalidOperationException($"{operation}: expected definitive refusal, got {result.State}; no replay");
                return result;
            }

            static void Denied(Action operation,string description)
            {
                try{operation();}
                catch(InvalidOperationException){return;}
                throw new InvalidOperationException(description+" unexpectedly accepted");
            }

            SqlLinkedFinancialGraph.Snapshot Project(SqlLinkedFinancialGraph.Snapshot start,params SqlFinancialGraphCommand[] writes)
            {
                // Receipt-affecting cells only, in their true order, including
                // the raw map. This independent oracle retains the peer's row.
                foreach(var write in writes)start=start.ProjectCells(write.Intent.Changes);
                return start;
            }

            void Same(SqlLinkedFinancialGraph.Snapshot expected,string step)
            {
                var actual=Read();
                if(!SqlLinkedFinancialGraph.Same(expected,actual.Original.Graph))
                    throw new InvalidOperationException(step+": complete authoritative graph differs");
            }

            void Undo(SqlFinancialGraphCommand original,SqlWriteExecutionResult result,Guid session,string step)
            {
                var inverse=original.CreateInverse(session,result,Guid.NewGuid());
                if(!inverse.IsAddressedFinancialRoot)throw new InvalidOperationException("Own inverse lost native root scope");
                _=Execute(inverse,session,step);
            }

            (SqlWriteExecutionResult A,SqlWriteExecutionResult B) Concurrent(Captured original,
                SqlFinancialGraphCommand a,SqlFinancialGraphCommand b) =>
                ConcurrentHeld(cs,lease.Nonce,SqlWriteExecutor.Prepare(a.Intent,a),SqlWriteExecutor.Prepare(b.Intent,b),
                    (holder,hold)=>SqlFinancialGraphCommand.RequireIndependentCompanyRow(holder,hold,original.Original.Identity,aId,
                        retainedRootPlan:original.Roots.Operands[aId].ProcurementId),
                    r=>Confirm(a,r,sessionA,"held A"),r=>Confirm(b,r,sessionB,"independent B"));

            void MixedFeed(Captured displayed,SqlLinkedFinancialGraph.Snapshot expected,
                IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> own,
                SqlFinancialGraphCommand peer,SqlWriteReceipt peerReceipt)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var page=SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,displayed.Cursor);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,displayed.Cursor);
                var current=SqlFinancialGraphOriginal.Capture(conn,tx,document,lease.Nonce,estimateCells:true);
                var native=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,document,[aId,bId],
                    snapshotRead:true,includeQuantity:true).ToDictionary(r=>r.PositionId);
                var ownIds=own.Select(x=>x.Receipt.OperationId).ToArray();
                if(page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(displayed.Cursor) ||
                    cursor.Version!=page.Cursor.Version || !cursor.IsCompletedContinuationOf(page.Cursor) ||
                    page.Notifications.Count!=own.Count+1 ||
                    page.Notifications.Any(n=>!page.ContainsNotificationAfter(displayed.Cursor,n)) ||
                    !page.Notifications.Where(n=>n.ClientSessionId==sessionA).Select(n=>n.OperationId).SequenceEqual(ownIds) ||
                    !page.Notifications.Any(n=>n.OperationId==peerReceipt.OperationId && n.ClientSessionId==sessionB &&
                        n.RequestFingerprint==peerReceipt.RequestFingerprint) ||
                    !SqlLinkedFinancialGraph.Same(expected,current.Graph) ||
                    SqlFinancialGraphCommand.ReadOwnFinancialRootSeries(conn,tx,displayed.Original,own,
                        new Dictionary<long,SqlMaterialMarkupOriginal>{{aId,native[aId]}},sessionA,displayed.Cursor,page,cursor) is not null ||
                    SqlFinancialGraphCommand.MatchesFinancialRootSeries(displayed.Original,own,current,
                        sessionA,displayed.Cursor,page,cursor) ||
                    !own[^1].Command.MatchesAddressedFinancialRootReceipt(conn,tx,current,native[aId],own[^1].Receipt,sessionA) ||
                    !peer.MatchesAddressedFinancialRootReceipt(conn,tx,current,native[bId],peerReceipt,sessionB))
                    throw new InvalidOperationException("Mixed actual journal may not publish the own-only graph or lose the terminal native root proofs");
                tx.Commit();
                Console.WriteLine("PASS actual mixed journal refused own-only sparse publication; authoritative full graph retained each terminal root receipt");
            }

            // Preflight both real rows and project all three edits BEFORE
            // submitting any work. The queue is one series, not three writers.
            var baseline=Read();
            if(workMode)
            {
                if(positions.Any(id=>baseline.Roots.Operands[id] is not {WorkCost:{Value:null},WorkSell:{Value:null},ProcurementId:null}))
                    throw new InvalidOperationException("Unexpected original work values: stop before any DML");
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
                using(var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn))
                    if(Convert.ToInt64(count.ExecuteScalar())!=0)
                        throw new InvalidOperationException("Work peer fixture is not fresh: no replay");

                void Terminal(params (SqlFinancialGraphCommand Command,SqlWriteExecutionResult Result,Guid Session)[] receipts)
                {
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                    using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                    var current=SqlFinancialGraphOriginal.Capture(conn,tx,document,lease.Nonce,estimateCells:true);
                    var native=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,document,positions,
                        snapshotRead:true,includeQuantity:true,includeWork:true).ToDictionary(r=>r.PositionId);
                    foreach(var (cmd,result,session) in receipts)
                    {
                        var id=cmd.Intent.Changes.Single().Target.Id;
                        if(!cmd.MatchesAddressedFinancialRootReceipt(conn,tx,current,native[id],result.Receipt!,session))
                            throw new InvalidOperationException("Missing exact selected work terminal proof");
                    }
                    tx.Commit();
                }

                var workA=Prepare(baseline,Reserve(baseline,aId,"work_cost",7m),sessionA);
                var workB=Prepare(baseline,Reserve(baseline,bId,"work_sell",8m),sessionB);
                var sameRowB=Prepare(baseline,Reserve(baseline,aId,"work_sell",9m),sessionB);
                var staleA=Prepare(baseline,Reserve(baseline,aId,"work_cost",11m),sessionB);
                if(workA.PrepareScope(workA.Intent).ConflictsWith(sameRowB.PrepareScope(sameRowB.Intent))||
                    !workA.PrepareScope(workA.Intent).ConflictsWith(staleA.PrepareScope(staleA.Intent)))
                    throw new InvalidOperationException("Disjoint same-root work scope/overlap not correctly distinguished");
                var both=Concurrent(baseline,workA,workB);
                var initial=Project(baseline.Original.Graph,workA,workB);
                Same(initial,"Independent real held work writes");
                Terminal((workA,both.A,sessionA),(workB,both.B,sessionB));
                var other=Execute(sameRowB,sessionB,"peer disjoint same-root work_sell from original snapshot");
                var workChanged=Project(initial,sameRowB);
                Same(workChanged,"Disjoint work fields of the same root retained native values");
                Terminal((workA,both.A,sessionA),(workB,both.B,sessionB),(sameRowB,other,sessionB));
                _=Refuse(staleA,sessionB,"stale overlapping work_cost");
                Same(workChanged,"Stale work_cost refused without overwriting peer");
                Denied(()=>{_=workA.CreateInverse(sessionB,both.A,Guid.NewGuid());},"Foreign own work Undo");
                var workUnknown=new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed);
                Denied(()=>{_=workA.CreateInverse(sessionA,workUnknown,Guid.NewGuid());},"Unknown work Undo");
                var confirmed=Confirm(workA,SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,workA.Intent),
                    sessionA,"work lost ACK recovery");
                Undo(workA,confirmed,sessionA,"own work_cost inverse, preserve peer work_sell");
                Same(Project(baseline.Original.Graph,workB,sameRowB),"Own inverse preserved both peer values");
                Terminal((workB,both.B,sessionB),(sameRowB,other,sessionB));
                Undo(sameRowB,other,sessionB,"peer same-root work_sell inverse");
                Undo(workB,both.B,sessionB,"peer independent work_sell inverse");
                Same(baseline.Original.Graph,"All own work inverses fully restored exact authoritative graph");
                Console.WriteLine("PASS WORK company same FIFO native root: real independent held writers, distinct same-root work fields, stale overlap, own inverse preserves peer, unknown reconciled without replay");
                return 0;
            }
            var qty=Reserve(baseline,aId,"qty",1m);
            var sale=Reserve(baseline,aId,"price",1.25m,qty);
            var purchase=Reserve(baseline,aId,"purchase_price",2.25m,sale);
            var a1=Prepare(baseline,qty,sessionA);
            var b=Prepare(baseline,Reserve(baseline,bId,"qty",2m),sessionB);
            var stale=Prepare(baseline,Reserve(baseline,aId,"qty",3m),sessionB);
            if(!a1.PrepareScope(a1.Intent).ConflictsWith(stale.PrepareScope(stale.Intent)))
                throw new InvalidOperationException("Same-row write does not share the exclusive native scope");
            Console.WriteLine($"PREFLIGHT native roots={aId},{bId} graph_cells={baseline.Original.Graph.Cells.Count}");
            var result=Concurrent(baseline,a1,b);
            var firstGraph=Project(baseline.Original.Graph,a1,b);
            Same(firstGraph,"Concurrent first own quantity and independent peer quantity");

            // Lost ACK on an actual committed operation. Never submit the
            // original command again, even if the caller got no answer.
            var unknown=new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed);
            Denied(()=>{_=Prepare(baseline,sale,sessionA,a1,unknown);},"Unknown ACK predecessor");
            Denied(()=>{_=a1.CreateInverse(sessionA,unknown,Guid.NewGuid());},"Unknown ACK inverse");
            Denied(()=>{_=a1.CreateInverse(sessionB,result.A,Guid.NewGuid());},"Foreign Undo");
            var recovered=Confirm(a1,SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,a1.Intent),sessionA,"lost ACK recovery");
            var recoveredReceipt=recovered.Receipt!;
            if(!recoveredReceipt.Changes.SequenceEqual(result.A.Receipt!.Changes))
                throw new InvalidOperationException("Recovered fingerprint changed the committed receipt");

            var a2=Prepare(baseline,sale,sessionA,a1,recovered);
            if(!baseline.Roots.FollowsConfirmedPrefix(a2,[(a1,recoveredReceipt)],sessionA))
                throw new InvalidOperationException("Second reservation not following exact recovered receipt");
            var r2=Execute(a2,sessionA,"same-root sale");
            var a3=Prepare(baseline,purchase,sessionA,a2,r2);
            if(!baseline.Roots.FollowsConfirmedPrefix(a3,[(a1,recoveredReceipt),(a2,r2.Receipt!)],sessionA))
                throw new InvalidOperationException("Third reservation not following both exact receipts");
            var r3=Execute(a3,sessionA,"same-root purchase");
            var combined=Project(firstGraph,a2,a3);
            Same(combined,"Own qty/sale/purchase retains independent peer");
            MixedFeed(baseline,combined,[(a1,recoveredReceipt),(a2,r2.Receipt!),(a3,r3.Receipt!)],b,result.B.Receipt!);
            _=Refuse(stale,sessionB,"stale same-root overlap");
            Same(combined,"Rejected stale overlap");

            Undo(a3,r3,sessionA,"own inverse purchase");
            Same(Project(firstGraph,a2),"Undo purchase preserves peer and preceding own cells");
            Undo(a2,r2,sessionA,"own inverse sale");
            Same(firstGraph,"Undo sale preserves peer and own quantity");
            Undo(a1,recovered,sessionA,"own inverse quantity");
            Same(b.ExpectedGraph,"All own inverses preserve independent peer");
            Undo(b,result.B,sessionB,"peer own inverse");
            Same(baseline.Original.Graph,"Both owners restored exact original graph");
            Console.WriteLine("PASS own repeated native qty/sale/purchase, stale overlap, foreign Undo, lost ACK recovered without replay, independent peer preserved");

            // Real middle failure: peer edits the SAME captured quantity
            // after A's first ACK. A's next sale must reject, although sale
            // itself still has its original value.
            var middle=Read();
            var m1=Reserve(middle,aId,"qty",1m);
            var m2=Reserve(middle,aId,"price",1.25m,m1);
            var m3=Reserve(middle,aId,"purchase_price",2.25m,m2);
            var c1=Prepare(middle,m1,sessionA);var c1r=Execute(c1,sessionA,"middle first quantity");
            var c2=Prepare(middle,m2,sessionA,c1,c1r);
            var freshPeer=Read();
            var peerQty=Prepare(freshPeer,Reserve(freshPeer,aId,"qty",2m),sessionB);
            if(!c2.PrepareScope(c2.Intent).ConflictsWith(peerQty.PrepareScope(peerQty.Intent)))
                throw new InvalidOperationException("Captured quantity no longer shares a peer CAS scope");
            var pr=Execute(peerQty,sessionB,"overlapping peer quantity");
            var changed=Project(middle.Original.Graph,c1,peerQty);
            var rejected=Refuse(c2,sessionA,"middle stale sale after peer quantity");
            Denied(()=>{_=Prepare(middle,m3,sessionA,c2,rejected);},"Rejected middle predecessor");
            Same(changed,"Middle refusal retained the actual peer quantity and no sale change");

            var staleUndo=c1.CreateInverse(sessionA,c1r,Guid.NewGuid());
            _=Refuse(staleUndo,sessionA,"Undo attempting to overwrite peer quantity");
            Same(changed,"Stale own Undo preserved later peer value");
            Undo(peerQty,pr,sessionB,"overlapping peer own inverse");
            Same(c1.ExpectedGraph,"Peer own inverse restored previous native quantity");
            Undo(c1,c1r,sessionA,"first own inverse after definitive refusal and peer restore");
            Same(baseline.Original.Graph,"Rejected middle and both own inverses restored exact original graph");

            // A never-submitted exact operation is durably fenced. Do not
            // submit it after reconciliation, even when the data is unchanged.
            var missingBasis=Read();
            var missing=Prepare(missingBasis,Reserve(missingBasis,aId,"qty",4m),sessionA);
            var fence=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,missing.Intent);
            if(fence.State!=SqlWriteExecutionState.ConfirmedFenced ||
                !SqlWriteReceipt.IsConfirmedNonApplication(sessionA,missing.Intent,fence,journalOnly:true))
                throw new InvalidOperationException($"Missing unknown operation not fenced: {fence.State}; no replay");
            Same(baseline.Original.Graph,"Unknown never-submitted operation fenced without native DML");
            Console.WriteLine("PASS middle peer conflict rejected, later reservation and stale own Undo denied, missing exact intent durably fenced without replay");

            if(absenceMode)
            {
                // In the current application the first-procurement writer still
                // requires company_id IS NULL. Verify the actual admission on
                // this company root instead of fabricating a peer receipt or
                // mutating procurement directly to claim a false concurrency PASS.
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var absences=SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn,tx,document,[aId,bId],
                    projectFirstAssignment:true);
                if(absences.Any(r=>r.OrdinaryRootForm is not null))
                    throw new InvalidOperationException("Company procurement creation admission changed; add the real typed peer receipt/Undo test");
                tx.Commit();
                Console.WriteLine("PASS ABSENT actual two-client numeric hold, own FIFO qty/price/purchase, stale overlap, own inverse and no unknown replay");
                Console.WriteLine("GAP ABSENT: actual first procurement create is not admitted for company owner; no peer creation/Undo receipt claim");
            }
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);
            Console.Error.WriteLine("CHECK FAILED: do not replay uncertain operations; inspect the explicit disposable copy.");
            return 1;
        }
    }
    // Actual typed ordinary KP writers, two independent application SQL sessions.
    // This is not a two-window WPF acceptance test.
    private static int RunOrdinary(string cs,SqlRuntimeInstallTarget target,string deployment,Guid epoch,int document)
    {
        const long aId=71128,bId=71130;
        if(target.Database!="GmcSmetaPilot_Test_Dot_PosPairPeerOrdinary_20261226" ||
            target.DatabaseGuid!=Guid.Parse("de8cfa22-4e96-4b95-b40e-91d4a16782b2") ||
            deployment!="db5475cc36a9478e9d79c0937e4e42df" ||
            epoch!=Guid.Parse("66b8a794-649a-4118-91a1-fcf7768ba767") || document!=30072 ||
            Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS")!="71128,71130")
            throw new InvalidOperationException("Exact fresh ordinary peer fixture only");
        using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
        if(!lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest))
            throw new InvalidOperationException("Exact ordinary standalone KP required");
        var sa=Guid.NewGuid();var sb=Guid.NewGuid();
        (SqlLinkedFinancialGraph.Snapshot Graph,IReadOnlyDictionary<(long,string),SqlScopedNumericCell> Numbers,
            SqlWriteFeedCursor Cursor) Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
            var graph=SqlLinkedFinancialGraph.Read(conn,tx,document);
            (long ContractId,long PositionId)[] targets=[(document,aId),(document,bId)];
            var cells=SqlScopedNumericCell.FromProjection(
                SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.Quantity,requireInEstimate:true)
                    .Concat(SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.SalePrice,requireInEstimate:true)).ToArray(),default)
                .ToDictionary(c=>(c.PositionId,SqlPositionNumericPolicy.Column(c.Field)));
            if(cursor.ProtocolEpoch!=epoch || graph.HasOtherContract || cells.Count!=4 ||
                cells.Values.Any(c=>c.ContractId!=document || c.Identity.ProtocolEpoch!=epoch ||
                    c.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                    c.FormulaEvidence.Value is not null || c.Value.Value is not double) ||
                cells.Values.Any(c=>!graph.Cells.TryGetValue(new(SqlWriteEntity.Position,c.PositionId,SqlPositionNumericPolicy.Column(c.Field)),out var native)
                    || !native.Equals(c.Value)))
                throw new InvalidOperationException("Exact ordinary native selected originals missing");
            tx.Commit();return (graph,cells,cursor);
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
        using(var preflight=new SqlCommand("""
            SELECT CASE WHEN
                (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)=0
                AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=30072 AND company_id IS NULL AND locked=0
                    AND stage_of IS NULL AND kind=N'kp')
                AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                     WHERE s.contract_id=30072)=47
                AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                     WHERE s.contract_id=30072 AND p.id IN (71128,71130) AND p.parent_id IS NULL
                     AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.purchase_price=3 AND p.work_price=2
                     AND p.area_manual IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
                     AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id))=2
                THEN 1 ELSE 0 END;
            """,conn))
            if(Convert.ToInt32(preflight.ExecuteScalar())!=1)
                throw new InvalidOperationException("Ordinary peer fixture is not fresh/exact; no replay");
        var original=Read();
        if(!original.Numbers[(aId,"qty")].Value.MatchesNative(1d) ||
            !original.Numbers[(aId,"price")].Value.MatchesNative(1183d) ||
            !original.Numbers[(bId,"qty")].Value.MatchesNative(2d) ||
            !original.Numbers[(bId,"price")].Value.MatchesNative(1d))
            throw new InvalidOperationException("Wrong initial literal values");

        SqlPurchasePriceKeyCommand Make(long id,string field,string input,Guid session)
        {
            // Same factory and parameters as PrepareScopedNumeric -> CreateDirectScopedRootNumber.
            var command=SqlPurchasePriceKeyCommand.CreateOwnedLogical(lease.Nonce,original.Numbers[(id,field)],
                Guid.NewGuid(),session,input,requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            if(!command.IsOrdinaryInputLiteral || command.OrdinarySaleLiteral() is null || command.Intent.Changes.Count!=2 ||
                !command.PositionIds.SequenceEqual([id]) ||
                !command.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field)
                    && c.Expected.Equals(original.Numbers[(id,field)].Value)
                    && c.Desired.MatchesNative(double.Parse(input,CultureInfo.InvariantCulture))) ||
                command.Intent.Changes.Count(c=>c.Expected.Value is null && c.Desired.Value is null)!=1)
                throw new InvalidOperationException("Ordinary KP editor did not prepare the exact typed literal/formula-key writer");
            return command;
        }
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand command,SqlWriteExecutionResult result,string step)
        {
            if(result.State==SqlWriteExecutionState.Unconfirmed)
            {
                result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,command.Intent);
                Console.WriteLine($"RECONCILE {step}: {result.State}, no replay");
            }
            if(!SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result))
                throw new InvalidOperationException($"{step}: {result.State}/{result.ErrorType}/{result.SqlErrorNumber}; no replay or inverse");
            _=command.AdvanceOwnedLogical(command.Intent.ClientSessionId,result);
            return result;
        }
        SqlWriteExecutionResult Execute(SqlPurchasePriceKeyCommand command,string step)=>
            Confirm(command,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command)),step);
        static SqlLinkedFinancialGraph.Snapshot Project(SqlLinkedFinancialGraph.Snapshot prior,SqlPurchasePriceKeyCommand write) =>
            prior.ProjectCell(write.Intent.Changes.Single(c=>c.Target.Field==SqlPositionNumericPolicy.Column(write.Field)));
        void Same(SqlLinkedFinancialGraph.Snapshot expected,string step,
            params (SqlPurchasePriceKeyCommand Command,SqlWriteExecutionResult Result)[] terminal)
        {
            var actual=Read();
            if(!SqlLinkedFinancialGraph.Same(expected,actual.Graph) ||
                terminal.Any(t=>!t.Command.MatchesOwnedReadback(t.Result.Receipt!,actual.Numbers)))
                throw new InvalidOperationException(step+": exact complete native graph or selected receipts differ");
        }
        static void Denied(Action operation,string description)
        {
            try{operation();}catch(InvalidOperationException){return;}
            throw new InvalidOperationException(description+" unexpectedly accepted");
        }

        var a=Make(aId,"qty","2",sa);var b=Make(bId,"price","4",sb);
        var stale=Make(aId,"qty","3",sb);
        if(!a.PrepareScope(a.Intent).ConflictsWith(stale.PrepareScope(stale.Intent)))
            throw new InvalidOperationException("Stale same-target write must share the exact field scope");
        var both=ConcurrentHeld(cs,lease.Nonce,SqlWriteExecutor.Prepare(a.Intent,a),SqlWriteExecutor.Prepare(b.Intent,b),
            (holder,hold)=>
            {
                using var row=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
                    JOIN dbo.systems s ON s.id=p.system_id
                    WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL;
                    """,holder,hold){CommandTimeout=5};
                row.Parameters.Add("@id",SqlDbType.BigInt).Value=aId;
                row.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                if(Convert.ToInt64(row.ExecuteScalar())!=aId)throw new InvalidOperationException("Cannot hold exact physical A root");
            },r=>Confirm(a,r,"ordinary held A"),r=>Confirm(b,r,"ordinary independent B"));
        var combined=Project(Project(original.Graph,a),b);
        Same(combined,"Both independent ordinary KP values", (a,both.A),(b,both.B));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var page=SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,original.Cursor);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,original.Cursor);
            if(page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(original.Cursor) ||
                cursor.Version!=page.Cursor.Version || !cursor.IsCompletedContinuationOf(page.Cursor) ||
                page.Notifications.Count!=2 || page.Notifications.Any(n=>!page.ContainsNotificationAfter(original.Cursor,n)) ||
                !new[]{both.A.Receipt!,both.B.Receipt!}.All(r=>page.Notifications.Any(n=>n.OperationId==r.OperationId &&
                    n.ClientSessionId==r.ClientSessionId && n.RequestFingerprint==r.RequestFingerprint)))
                throw new InvalidOperationException("Actual mixed own/peer journal did not retain both exact receipts");
            tx.Commit();
        }
        var refused=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(stale.Intent,stale));
        bool uncertain=refused.State==SqlWriteExecutionState.Unconfirmed;
        if(uncertain)refused=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,stale.Intent);
        if(!SqlWriteReceipt.IsConfirmedNonApplication(sb,stale.Intent,refused,journalOnly:uncertain))
            throw new InvalidOperationException($"Stale ordinary A not definitively refused: {refused.State}; no replay");
        Same(combined,"Stale overlap refused",(a,both.A),(b,both.B));
        Denied(()=>{_=a.CreateInverse(sb,both.A,Guid.NewGuid());},"Foreign own Undo");
        Denied(()=>{_=a.CreateInverse(sa,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid());},"Unknown own Undo");
        // Discard the ACK and recover only its exact durable fingerprint, never replay the mutation.
        var recovered=Confirm(a,SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,a.Intent),"ordinary lost ACK recovery");
        if(!recovered.Receipt!.Changes.SequenceEqual(both.A.Receipt!.Changes))
            throw new InvalidOperationException("Recovered ordinary fingerprint changed native receipt");
        var inverseA=a.CreateInverse(sa,recovered,Guid.NewGuid());
        var undoneA=Execute(inverseA,"ordinary own A inverse");
        Same(Project(original.Graph,b),"A own inverse preserved peer B",(inverseA,undoneA),(b,both.B));
        var inverseB=b.CreateInverse(sb,both.B,Guid.NewGuid());
        var undoneB=Execute(inverseB,"ordinary peer B own inverse");
        Same(original.Graph,"Both owners exact native restore",(inverseA,undoneA),(inverseB,undoneB));
        var missing=Make(aId,"qty","5",sa);
        var fence=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,missing.Intent);
        if(fence.State!=SqlWriteExecutionState.ConfirmedFenced ||
            !SqlWriteReceipt.IsConfirmedNonApplication(sa,missing.Intent,fence,journalOnly:true))
            throw new InvalidOperationException($"Never-submitted ordinary intent not fenced: {fence.State}; no replay");
        Same(original.Graph,"Unknown never-submitted fingerprint fenced without DML",(inverseA,undoneA),(inverseB,undoneB));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
        using(var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE outcome=1",conn))
            if(Convert.ToInt64(count.ExecuteScalar())!=4)throw new InvalidOperationException("Exactly four applied native own receipts required");
        Console.WriteLine("PASS ORDINARY two independent application SQL sessions: native qty/price held, four actual own receipts, stale overlap, peer retained, unknown recovered/fenced without replay; exact graph restored (not two WPF clients)");
        return 0;
    }

    internal static (SqlWriteExecutionResult A,SqlWriteExecutionResult B) ConcurrentHeld(
        string cs,string nonce,SqlWritePreparedCommand ap,SqlWritePreparedCommand bp,
        Action<SqlConnection,SqlTransaction> holdFirst,
        Func<SqlWriteExecutionResult,SqlWriteExecutionResult> confirmA,
        Func<SqlWriteExecutionResult,SqlWriteExecutionResult> confirmB,
        Action<SqlWriteExecutionResult>? whileHeld=null)
    {
        if(ap.Intent.ClientSessionId==bp.Intent.ClientSessionId || ap.DomainScope.ConflictsWith(bp.DomainScope))
            throw new InvalidOperationException("Independent rows must have distinct sessions and nonoverlapping logical write scopes");
        using var holder=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var hold=holder.BeginTransaction(IsolationLevel.ReadCommitted);
        holdFirst(holder,hold);

        Task<(SqlWriteExecutionResult Result,double Ms)> Dispatch(SqlWritePreparedCommand prepared)=>Task.Run(()=>
        {
            var clock=Stopwatch.StartNew();
            return (SqlWriteExecutor.ExecutePrepared(cs,prepared),clock.Elapsed.TotalMilliseconds);
        });
        var at=Dispatch(ap);
        Task<(SqlWriteExecutionResult Result,double Ms)>? bt=null;
        bool blocked=false,bFinishedWhileHeld=false,aStillWaiting=false;
        Exception? observationFailure=null;
        try
        {
            // Observe the real writer waiting for the actual native
            // row. No simulated adapter, sleeps in the writer, nor DML
            // to seed a lock. Bound the deliberate test hold.
            using var inspect=new SqlCommand("""
                SELECT COUNT(*) FROM sys.dm_exec_requests
                WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID();
                """,holder,hold){CommandTimeout=2};
            var clock=Stopwatch.StartNew();
            while(!at.IsCompleted && clock.Elapsed<TimeSpan.FromSeconds(5))
            {
                if(Convert.ToInt32(inspect.ExecuteScalar(),CultureInfo.InvariantCulture)>0)
                {blocked=true;break;}
                Thread.Sleep(20);
            }
            if(blocked)
            {
                bt=Dispatch(bp);
                bFinishedWhileHeld=bt.Wait(TimeSpan.FromSeconds(5)) &&
                    SqlWriteReceipt.IsConfirmed(bp.Intent.ClientSessionId,bp.Intent,bt.Result.Result);
                if(bFinishedWhileHeld && !at.IsCompleted) whileHeld?.Invoke(bt.Result.Result);
                aStillWaiting=!at.IsCompleted;
            }
        }
        catch(Exception ex){observationFailure=ex;}
        finally{hold.Rollback();}
        if(!at.Wait(TimeSpan.FromSeconds(60)) || bt is not null && !bt.Wait(TimeSpan.FromSeconds(60)))
            throw new TimeoutException("Concurrent writer did not terminate after the read-only hold; no re-execution");
        var ra=confirmA(at.Result.Result);
        if(bt is null)throw new InvalidOperationException($"Did not observe actual A lock wait; A operation {ap.Intent.OperationId} confirmed; no concurrency PASS",observationFailure);
        var rb=confirmB(bt.Result.Result);
        if(observationFailure is not null)throw new InvalidOperationException("Two native operations confirmed, but concurrency observation failed",observationFailure);
        if(!blocked || !bFinishedWhileHeld || !aStillWaiting)
            throw new InvalidOperationException("B did not commit while A was actually waiting; no concurrency PASS");
        Console.WriteLine($"PASS actual two-client hold independent B committed while A blocked; scope={ap.DomainScope.Requests.Count}/{bp.DomainScope.Requests.Count} ms={at.Result.Ms:F1}/{bt.Result.Ms:F1}");
        return (ra,rb);
    }

}
