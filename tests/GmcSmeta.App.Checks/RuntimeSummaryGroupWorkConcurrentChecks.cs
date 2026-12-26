using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Actual normal Summary system-rate adapters, not WPF and not a simulated
// writer. Only the exact pristine installed private copy may execute.
internal static class RuntimeSummaryGroupWorkConcurrentChecks
{
    private const int Document=30072;
    private const long SystemA=42949;
    private static readonly Guid Epoch=Guid.Parse("8cb7953d-e924-4cf4-9798-70214ce88059");
    private static readonly Guid FilteredEpoch=Guid.Parse("d72e3cac-7d5d-4afd-85d4-98b59f725758");
    private static void Need(bool condition,string message)
    {if(!condition)throw new InvalidOperationException("ORDINARY_GROUP_WORK: "+message);}
    private sealed record Work(SqlWriteValue Cost,SqlWriteValue Sell);
    private sealed record Image(SqlWriteFeedCursor Cursor,string Owner,string Systems,string OtherPositionValues,
        Dictionary<long,Work> Values,Dictionary<(long,string),SqlScopedNumericCell> Numbers,long Journal,long Applied);

    private static string Digest(SqlDataReader reader,Action<SqlDataReader>? capture,
        out int count,params string[] omit)
    {
        int rows=0;
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(reader.FieldCount);
            while(reader.Read())
            {
                rows++;writer.Write(true);capture?.Invoke(reader);
                for(int i=0;i<reader.FieldCount;i++)
                {
                    var name=reader.GetName(i);writer.Write(name);
                    if(!omit.Contains(name,StringComparer.Ordinal))SqlNativeValueWitness.WriteEvidence(writer,reader,i);
                }
            }
            writer.Write(false);
        });
        count=rows;return digest;
    }

    internal static int Run(string cs,SqlRuntimeInstallTarget target,string deployment,Guid epoch,int document)
    {
        bool filtered=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_GROUP_FILTERED")=="1";
        Need((filtered ? target.Database=="GmcSmetaPilot_Test_Dot_GroupWorkFilteredPeer_20261227"&&
            target.DatabaseGuid==Guid.Parse("e5ce64c7-1082-4b98-8b87-9fb50e4253f8")&&
            deployment=="fa8cf639e4c949bdbb67b1da5dcb896a"&&epoch==FilteredEpoch :
            target.Database=="GmcSmetaPilot_Test_Dot_GroupWorkPeer_20261227"&&
            target.DatabaseGuid==Guid.Parse("da262617-cb80-49c1-b08b-308f3bc77047")&&
            deployment=="ace5833890294219a8804d3880b91be0"&&epoch==Epoch)&&document==Document,
            "exact fresh ordinary group test copy required");
        // Previously mounted search=123, exact partial A3/full4 and B2/full4.
        long SystemB=filtered?42950:42951;
        long[] fullA=[71124,71125,71126,71127],fullB=filtered?[71128,71129,71130,71131]:[71132,71133,71134,71135];
        long[] A=filtered?[71124,71125,71126]:fullA,B=filtered?[71129,71131]:fullB;
        Need(!fullA.Intersect(fullB).Any()&&A.All(fullA.Contains)&&B.All(fullB.Contains),"full selector reservation overlaps");
        using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
        Need(lease.Documents.Any(d=>d.Id==Document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest),"ordinary unlocked standalone KP required");
        var sa=Guid.NewGuid();var sb=Guid.NewGuid();
        var targets=fullA.Concat(fullB).Select(id=>((long)Document,id)).ToArray();
        Image Read(params (SqlPurchasePriceKeyCommand Command,SqlWriteExecutionResult Result)[] terminal)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
            Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"native generation changed");
            using var sql=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0
                    AND c.company_id IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                    AND c.stage_of IS NULL AND c.stage_sum IS NULL AND c.smr_mode=N'pos'
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
                SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
                SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                    WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
                    CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) THEN 1 ELSE 0 END,
                    CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id) THEN 1 ELSE 0 END
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                    WHERE s.contract_id=@doc AND s.id IN(@systemA,@systemB) ORDER BY p.id;
                SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END) FROM dbo.gmc_write_operations;
                """,conn,tx);
            sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;
            sql.Parameters.Add("@systemA",SqlDbType.BigInt).Value=SystemA;
            sql.Parameters.Add("@systemB",SqlDbType.BigInt).Value=SystemB;
            string owner,systems,other;long journal,applied;
            var work=new Dictionary<long,Work>();
            using(var r=sql.ExecuteReader())
            {
                owner=Digest(r,null,out int owners);Need(owners==1&&r.NextResult(),"exact ordinary owner no longer current");
                systems=Digest(r,null,out int systemCount);Need(systemCount==20&&r.NextResult(),"system set changed");
                int key=r.GetOrdinal("id"),cost=r.GetOrdinal("work_cost"),sell=r.GetOrdinal("work_sell");
                other=Digest(r,row=>work.Add(row.GetInt64(key),new(SqlWriteValue.From(row.IsDBNull(cost)?null:row.GetValue(cost)),
                    SqlWriteValue.From(row.IsDBNull(sell)?null:row.GetValue(sell)))),out int rows,"work_cost","work_sell");
                Need(rows==47&&r.NextResult(),"physical row set changed");
                var actualA=new List<long>();var actualB=new List<long>();
                while(r.Read())
                {
                    Need(r.IsDBNull(2)&&r.IsDBNull(3)&&!r.GetBoolean(4)&&r.GetInt32(5)==0&&r.GetInt32(6)==0,
                        "selected group member linked, hidden, has procurement or children");
                    (r.GetInt64(1)==SystemA?actualA:actualB).Add(r.GetInt64(0));
                }
                Need(actualA.SequenceEqual(fullA)&&actualB.SequenceEqual(fullB)&&r.NextResult()&&r.Read(),"full native group membership changed");
                journal=r.GetInt64(0);applied=r.GetInt64(1);Need(!r.Read()&&!r.NextResult(),"unexpected native snapshot result");
            }
            var numbers=SqlScopedNumericCell.FromProjection(
                SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.WorkCost,requireInEstimate:true)
                    .Concat(SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.WorkSell,requireInEstimate:true)).ToArray(),default)
                .ToDictionary(c=>(c.PositionId,SqlPositionNumericPolicy.Column(c.Field)));
            Need(numbers.Count==16&&numbers.Values.All(c=>c.ContractId==Document&&c.Identity.ProtocolEpoch==epoch&&
                c.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false}&&
                c.Identity.SystemId==(fullA.Contains(c.PositionId)?SystemA:SystemB)&&c.FormulaEvidence.Value is null&&
                c.Value.Equals(c.Field==SqlPositionNumericField.WorkCost?work[c.PositionId].Cost:work[c.PositionId].Sell)),"exact selected native planning originals changed");
            Need(terminal.All(t=>t.Command.MatchesOrdinarySummaryWorkReadback(conn,tx,t.Result.Receipt!,numbers,default)),
                "exact full group terminal receipt/native selector differs");
            tx.Commit();return new(cursor,owner,systems,other,work,numbers,journal,applied);
        }
        var original=Read();
        var nulls=new Work(SqlWriteValue.From(null),SqlWriteValue.From(null));
        Need(original.Journal==0&&original.Applied==0&&fullA.All(id=>original.Values[id]==nulls)&&
            fullB.All(id=>original.Values[id]==(filtered?nulls:new Work(SqlWriteValue.From(321d),SqlWriteValue.From(312312d)))),
            "not the pristine native group baseline; no replay");
        SqlPurchasePriceKeyCommand Make(long system,long[] ids,SqlPositionNumericField field,string input,Guid session,long[]? full=null)
        {
            string column=SqlPositionNumericPolicy.Column(field);
            var cells=ids.Select(id=>original.Numbers[(id,column)]).ToArray();
            var group=SqlCostGroupOriginal.FromOwnedSummary(cells,SqlCostGroupMode.System,systemId:system,fullGroupIds:full);
            var cmd=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(lease.Nonce,cells,Guid.NewGuid(),session,
                cells.ToDictionary(c=>c.PositionId,_=>input),Guid.NewGuid(),group,requireInEstimate:true);
            Need(cmd.RequiresOwnedSummarySaleJournalProof&&cmd.MatchesOwnedGroupComposition(ids)&&
                (full is null || !cmd.IsOwnedSummarySystemWorkGroup&&cmd.MatchesOwnedFilteredSummarySystemWorkGroup(system,ids))&&
                cmd.Intent.Changes.Count==ids.Length&&cmd.Intent.Changes.All(c=>c.Target.Field==column&&
                    c.Expected.Equals(original.Numbers[(c.Target.Id,column)].Value)),"normal full typed group writer not prepared");
            return cmd;
        }
        var a=Make(SystemA,A,SqlPositionNumericField.WorkCost,"7",sa,filtered?fullA:null);
        var b=Make(SystemB,B,SqlPositionNumericField.WorkSell,"0",sb,filtered?fullB:null);
        var stale=Make(SystemA,A,SqlPositionNumericField.WorkCost,"8",sb,filtered?fullA:null);
        // A plausible filtered packet missing one *unselected* member must
        // still fail the native full membership check, not just row count.
        var partial=filtered?Make(SystemB,B,SqlPositionNumericField.WorkSell,"9",sa,[71129,71130,71131]):
            Make(SystemB,B[..^1],SqlPositionNumericField.WorkSell,"9",sa);
        if(filtered)Need(!a.IsOwnedSummarySystemWorkGroup&&!b.IsOwnedSummarySystemWorkGroup&&
            a.MatchesOwnedFilteredSummarySystemWorkGroup(SystemA,A)&&b.MatchesOwnedFilteredSummarySystemWorkGroup(SystemB,B),
            "complete-only FIFO marker must not be borrowed");
        var ap=SqlWriteExecutor.Prepare(a.Intent,a);var bp=SqlWriteExecutor.Prepare(b.Intent,b);
        var sp=SqlWriteExecutor.Prepare(stale.Intent,stale);
        Need(!ap.DomainScope.ConflictsWith(bp.DomainScope)&&!ap.ExecutionScope.ConflictsWith(bp.ExecutionScope)&&
            ap.DomainScope.ConflictsWith(sp.DomainScope)&&a.PositionIds.All(id=>!b.PositionIds.Contains(id)),"expected exact disjoint native group plans");
        // Observe actual SQL advisory locks for the prepared domain keys. The
        // plans fit the normal transport budget; no writer or business DML.
        SqlWriteScopePlan NativePlan(SqlWritePreparedCommand cmd)=>new(cmd.DomainScope.Requests);
        using(var holder=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
        using(var hold=holder.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(holder,hold,NativePlan(ap),0);
            void Trial(SqlWriteScopePlan plan,bool expectedBlocked)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                bool blocked=false;
                try{SqlWriteScopeLocks.Acquire(conn,tx,plan,0);}
                catch(SqlWriteScopeLockException ex) when(ex.ReturnCode==-1){blocked=true;}
                finally{tx.Rollback();}
                Need(blocked==expectedBlocked,"native advisory header/member conflict differs");
            }
            Trial(NativePlan(bp),false);Trial(NativePlan(sp),true);
            foreach(var key in new[]{new SqlWriteScopeKey(SqlWriteEntity.Contract,Document,SqlWriteScopeRole.State),
                new(SqlWriteEntity.Contract,Document,SqlWriteScopeRole.Structure),new(SqlWriteEntity.Contract,Document,SqlWriteScopeRole.Membership),
                new(SqlWriteEntity.Contract,Document,SqlWriteScopeRole.Field,"form"),new(SqlWriteEntity.System,SystemA,SqlWriteScopeRole.Structure)})
                Trial(new([new(key,SqlWriteLockMode.Exclusive)]),true);
            Trial(new([new(new(SqlWriteEntity.System,SystemB,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive)]),false);
            hold.Rollback();
        }
        Console.WriteLine("PASS native advisory locks: independent B, overlapping A, contract state/structure/membership/form and exact system structure controls; no DML");
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand command,SqlWriteExecutionResult result,string step)
        {
            if(result.State==SqlWriteExecutionState.Unconfirmed)
            {
                result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,command.Intent);
                Console.WriteLine($"RECONCILE {step}: {result.State}, no replay");
            }
            Need(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result)&&
                result.Receipt!.Changes.Count==command.PositionIds.Count(),step+": "+result.State+"/"+result.ErrorType+"/"+result.SqlErrorNumber+"; no replay");
            return result;
        }
        SqlWriteExecutionResult Execute(SqlPurchasePriceKeyCommand command,string step)=>
            Confirm(command,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command)),step);
        void Refuse(SqlPurchasePriceKeyCommand command,string step)
        {
            var result=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command));
            bool uncertain=result.State==SqlWriteExecutionState.Unconfirmed;
            if(uncertain)result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,command.Intent);
            Need(SqlWriteReceipt.IsConfirmedNonApplication(command.Intent.ClientSessionId,command.Intent,result,journalOnly:uncertain),
                step+": expected definitive nonapplication, got "+result.State+"; no replay");
            Console.WriteLine($"PASS {step}: {result.State}/{result.ErrorType}/{result.SqlErrorNumber}, no applied mutation");
        }
        Dictionary<long,Work> Project(params SqlPurchasePriceKeyCommand[] commands)
        {
            var values=new Dictionary<long,Work>(original.Values);
            foreach(var command in commands)
                foreach(var change in command.Intent.Changes)
                {
                    var row=values[change.Target.Id];
                    values[change.Target.Id]=command.Field==SqlPositionNumericField.WorkCost?row with {Cost=change.Desired}:row with {Sell=change.Desired};
                }
            return values;
        }
        void Same(Image actual,Dictionary<long,Work> expected,long applied,string step)
        {
            Need(actual.Owner==original.Owner&&actual.Systems==original.Systems&&actual.OtherPositionValues==original.OtherPositionValues&&
                actual.Values.Count==expected.Count&&expected.All(x=>actual.Values.TryGetValue(x.Key,out var value)&&value==x.Value)&&
                actual.Applied==applied,step+": full native owner/header/systems/position values or journal differs");
        }
        Refuse(partial,filtered?"malformed filtered full native membership (omitted unselected row)":"incomplete native system membership");
        Same(Read(),original.Values,0,"incomplete membership did not mutate");
        var both=RuntimeFinancialRootSeriesConcurrentChecks.ConcurrentHeld(cs,lease.Nonce,ap,bp,(holder,hold)=>
        {
            // Exactly the selected physical rows; seek each existing
            // native PK, with no DML and no whole-document/table lock.
            using var row=new SqlCommand("""
                SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL;
                """,holder,hold){CommandTimeout=5};
            var idParam=row.Parameters.Add("@id",SqlDbType.BigInt);
            row.Parameters.Add("@system",SqlDbType.BigInt).Value=SystemA;
            foreach(var id in A)
            {
                idParam.Value=id;
                Need(Convert.ToInt64(row.ExecuteScalar())==id,"cannot hold exact selected physical A system");
            }
        },r=>Confirm(a,r,"held grouped A"),r=>Confirm(b,r,"independent grouped B"),heldB=>
        {
            var current=Read((b,heldB));
            Same(current,Project(b),1,"B durable while A physically held");
            Console.WriteLine($"PASS B's native readback ({B.Length}/{fullB.Length} members) and exactly one applied durable receipt before A lock release; all A originals and omitted A/B remain unchanged");
        });
        Same(Read((a,both.A),(b,both.B)),Project(a,b),2,"both independently committed groups");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var page=SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,original.Cursor);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,original.Cursor);
            Need(!page.MoreInWindow&&!page.HasSilentJournalEntries&&page.HasValidContinuationFrom(original.Cursor)&&
                cursor.Version==page.Cursor.Version&&cursor.IsCompletedContinuationOf(page.Cursor)&&page.Notifications.Count==2&&
                new[]{both.A.Receipt!,both.B.Receipt!}.All(receipt=>page.Notifications.Any(n=>
                    n.OperationId==receipt.OperationId&&n.ClientSessionId==receipt.ClientSessionId&&
                    n.RequestFingerprint==receipt.RequestFingerprint&&page.ContainsNotificationAfter(original.Cursor,n))),"exact complete actual two-session feed differs");
            tx.Commit();
        }
        Refuse(stale,"stale same-group native rate");
        Same(Read((a,both.A),(b,both.B)),Project(a,b),2,"stale same-group did not mutate");
        bool foreignDenied=false;
        try{_=a.CreateInverse(sb,both.A,Guid.NewGuid());}catch(InvalidOperationException){foreignDenied=true;}
        Need(foreignDenied,"foreign group Undo admitted");
        var inverseA=a.CreateInverse(sa,both.A,Guid.NewGuid());
        Need(inverseA.Intent.Changes.Count==A.Length&&inverseA.Intent.Changes.All(c=>c.Desired.Value is null),"A own inverse must restore native NULL");
        var undoneA=Execute(inverseA,"A own group inverse");
        Same(Read((inverseA,undoneA),(b,both.B)),Project(b),3,"A restored NULL; B peer zero retained");
        var inverseB=b.CreateInverse(sb,both.B,Guid.NewGuid());
                Need(inverseB.Intent.Changes.Count==B.Length&&inverseB.Intent.Changes.All(c=>filtered?c.Desired.Value is null:c.Desired.MatchesNative(312312d)),"B own inverse native bits changed");
        if(filtered)Need(inverseA.MatchesOwnedFilteredSummarySystemWorkGroup(SystemA,A)&&inverseB.MatchesOwnedFilteredSummarySystemWorkGroup(SystemB,B)&&
            !inverseA.IsOwnedSummarySystemWorkGroup&&!inverseB.IsOwnedSummarySystemWorkGroup,"own inverse lost exact filtered selector");
        var undoneB=Execute(inverseB,"B own group inverse");
        Same(Read((inverseA,undoneA),(inverseB,undoneB)),original.Values,4,"both own groups exact native restore");
        Console.WriteLine($"PASS {(filtered?"FILTERED_GROUP_WORK_PEER":"ORDINARY_GROUP_WORK")} independent native SQL sessions; 4 applied exact group receipts, {2*(A.Length+B.Length)} physical changes, A={A.Length}/{fullA.Length} B={B.Length}/{fullB.Length}, complete native owner and original bits restored, omitted members unchanged, no foreign Undo (not WPF input acceptance)");
        return 0;
    }
}
