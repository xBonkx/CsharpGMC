using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using LinkedIndexes=GmcSmeta.Core.Db.SqlFinancialGraphCommand.AddressedLinkedSale.Indexes;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Exact read-side native membership and operands for an explicit typed
    // rest-copy quantity command. No App caller or sparse publication proof.
    // The original LinkedQuantitySeries Capture remains no-copy only.
    internal sealed class LinkedRestCopyWitness
    {
        private readonly SqlFinancialGraphOriginal basis;
        private readonly SqlWriteFeedCursor floor;
        private readonly LinkedIndexes? indexes;
        internal long Root {get;}
        internal long Copy {get;}
        internal long RestStage {get;}
        internal long FixedStage {get;}
        internal double FixedSum {get;}
        // Native raw cells plus the extra area/map columns actually read.
        // Auxiliary paid/issued absence is verified separately, never
        // manufactured as a graph cell or inferred from missing graph keys.
        internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> NativeValues {get;}

        private LinkedRestCopyWitness(SqlFinancialGraphOriginal basis,SqlWriteFeedCursor floor,Candidate c,
            Dictionary<SqlWriteTarget,SqlWriteValue> native,LinkedIndexes? indexes)
        {
            this.basis=basis;this.floor=floor;this.indexes=indexes;Root=c.Root;Copy=c.Copy;RestStage=c.RestStage;
            FixedStage=c.FixedStage;FixedSum=c.FixedSum;
            NativeValues=new ReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>(native);
        }

        internal bool IsFor(SqlFinancialGraphOriginal original,SqlWriteFeedCursor cursor,long root) =>
            ReferenceEquals(basis,original)&&ReferenceEquals(floor,cursor)&&Root==root;

        internal bool IsNativeFor(SqlFinancialGraphOriginal original,SqlWriteFeedCursor cursor,long root)=>
            indexes is not null && IsFor(original,cursor,root);

        // For own history, a retained root may have its new quantity. Every
        // other exact native dependency, including the copy quantity and both
        // raw maps, must match the captured command. Never use text equality.
        internal bool SameOwnHistory(LinkedRestCopyWitness captured) =>
            indexes is not null&&captured.indexes is not null&&indexes.SameAs(captured.indexes)&&
            Root==captured.Root&&Copy==captured.Copy&&RestStage==captured.RestStage&&FixedStage==captured.FixedStage&&
            basis.Identity==captured.basis.Identity&&basis.FixtureNonce==captured.basis.FixtureNonce&&floor.IsCompletedContinuationOf(captured.floor)&&
            NativeValues.Count==captured.NativeValues.Count&&NativeValues.All(p=>p.Key==Target(P,Root,"qty")||
                captured.NativeValues.TryGetValue(p.Key,out var value)&&value.Equals(p.Value));

        // Called only after the common own-only window, exact combined native
        // terminal pair/terms, and every durable receipt have been verified.
        // Rebind existing small raw evidence, never mint a fresh decoder seal.
        internal LinkedRestCopyWitness? AdvanceVerified(SqlFinancialGraphOriginal terminal,SqlWriteFeedCursor next,SqlWriteAppliedChange? delta)
        {
            if(indexes is null||terminal.Identity!=basis.Identity||terminal.FixtureNonce!=basis.FixtureNonce||
                !next.IsCompletedContinuationOf(floor)||delta is not null&&(delta.Target!=Target(P,Root,"qty")||
                    !NativeValues[delta.Target].Equals(delta.Before)))return null;
            var candidate=CurrentCandidate(delta?.After);
            foreach(var pair in candidate.Values)
            {
                // The already verified native area/map cells are intentionally
                // absent from the financial graph. All graph-native fields
                // must still agree exactly, even for an untouched copy.
                if(pair.Key.Entity==P&&pair.Key.Field is "area_manual" or "extra_json")continue;
                if(!terminal.Graph.Cells.TryGetValue(pair.Key,out var value)||!value.Equals(pair.Value))return null;
            }
            return new(terminal,next,candidate,candidate.Values,indexes);
        }

        internal bool MatchesIdentity(SqlEstimateIdentityOriginal.Row row) => row.Id==Root&&
            new (string Field,SqlWriteValue Native)[]{("system_id",SqlWriteValue.From(row.System)),("parent_id",SqlWriteValue.From(row.Parent)),
                ("stage_src",SqlWriteValue.From(row.StageSource)),("out_of_kp",SqlWriteValue.From(row.Outside)),("name",row.Name),
                ("unit",row.Unit),("qty",row.Quantity),("area_manual",row.Manual),("extra_json",row.Extra),("formulas",row.Formulas)}
            .All(p=>NativeValues.TryGetValue(Target(P,Root,p.Field),out var value)&&value.Equals(p.Native));

        internal IEnumerable<SqlWriteExpectation> Dependencies()
        {
            foreach(var pair in NativeValues)
                if(pair.Key!=Target(P,Root,"qty"))yield return new(pair.Key,pair.Value);
            foreach(var dependency in NegativeDependencies())yield return dependency;
        }

        // The planning-work writer consumes every other native operand,
        // including the root quantity intentionally omitted by the qty writer.
        internal IEnumerable<SqlWriteExpectation> PlanningWorkDependencies(string field)
        {
            if(field is not ("work_cost" or "work_sell"))throw new ArgumentOutOfRangeException(nameof(field));
            foreach(var pair in NativeValues)
                if(pair.Key!=Target(P,Root,field))yield return new(pair.Key,pair.Value);
            foreach(var dependency in NegativeDependencies())yield return dependency;
        }

        private IEnumerable<SqlWriteExpectation> NegativeDependencies()
        {
            foreach(var (id,count) in new[]{(Root,1L),(Copy,0L)})
            {
                yield return new(Target(P,id,"linked_qty_global_incoming"),SqlWriteValue.From(count));
                yield return new(Target(P,id,"linked_qty_protected_refs_absent"),SqlWriteValue.From(true));
            }
            yield return new(Target(P,Root,"linked_qty_rest_copy"),SqlWriteValue.From(Copy));
            yield return new(Target(C,RestStage,"company_id"),SqlWriteValue.From(basis.Identity.CompanyId));
            yield return new(Target(C,RestStage,"agreement_id"),SqlWriteValue.From(null));
            yield return new(Target(C,RestStage,"base_contract_id"),SqlWriteValue.From(null));
        }

        internal IEnumerable<SqlWriteExpectation> RetainedLabelDependencies(string field)
        {
            if(field is not ("name" or "unit"))throw new ArgumentOutOfRangeException(nameof(field));
            foreach(var pair in NativeValues)
                if(pair.Key!=Target(P,Root,field))yield return new(pair.Key,pair.Value);
            foreach(var dependency in NegativeDependencies())yield return dependency;
        }
        internal bool CheckRetainedLabelNative(SqlConnection conn,SqlTransaction tx,string field,SqlWriteValue expected,CancellationToken token)
        {
            if(indexes is null||field is not ("name" or "unit")||!ReferenceEquals(conn,tx.Connection)||
                tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Snapshot)||expected.Value is not (null or string))return false;
            if(tx.IsolationLevel==IsolationLevel.Snapshot)SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var values=new Dictionary<SqlWriteTarget,SqlWriteValue>(NativeValues);
            var key=Target(P,Root,field);
            if(!values.ContainsKey(key))return false;
            values[key]=expected;
            return MatchCurrent(conn,tx,basis,floor,[new Candidate(Root,Copy,RestStage,FixedStage,FixedSum,values)],indexes,token,
                lockRanges:tx.IsolationLevel==IsolationLevel.ReadCommitted);
        }

        internal IEnumerable<SqlWriteScopeRequest> SharedScopes()=>NativeValues.Keys.Select(k=>(k.Entity,k.Id)).Distinct()
            .SelectMany(k=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Identity}
                .Select(role=>new SqlWriteScopeRequest(new(k.Entity,k.Id,role),SqlWriteLockMode.Shared)));

        private const SqlWriteEntity C=SqlWriteEntity.Contract,S=SqlWriteEntity.System,P=SqlWriteEntity.Position;
        private static SqlWriteTarget Target(SqlWriteEntity entity,long id,string field)=>new(entity,id,field);
        private static readonly string[] PositionFields=
        ["name","unit","system_id","stage_src","parent_id","out_of_kp","qty","price","purchase_price","formulas",
            "work_price","work_sell","work_cost"];
        private static readonly string[] MemberFields=["object_id","kind","stage_of","stage_rest","stage_sum","locked","smr_mode"];
        private static readonly string[] FixedFields=["object_id","kind","stage_of","stage_rest","stage_sum","locked"];
        private static readonly string[] AbsentFields=["has_child","has_act_line","has_procurement","has_shipment","has_movement","has_signed_act","has_based"];
        private static readonly string[] NativeFields=
            ["id",..PositionFields,"area_manual","extra_json","incoming_count",..AbsentFields,"member_contract_id","member_stage_sys_src",
                ..MemberFields.Select(f=>"member_"+f),"member_archived","member_company_id","member_agreement_id","member_base_contract_id",
                ..FixedFields.Select(f=>"fixed_"+f)];
        private sealed record Candidate(long Root,long Copy,long RestStage,long FixedStage,double FixedSum,
            Dictionary<SqlWriteTarget,SqlWriteValue> Values);

        // Derive candidates from the existing immutable linked topology, not
        // a second adjacency map or a substitute linked calculation.
        private static Candidate[]? Select(SqlFinancialGraphOriginal original,SqlWriteFeedCursor floor,
            IReadOnlyList<long> ids,CancellationToken token,bool openingSubset=false)
        {
            var owner=original.Identity;var graph=original.Graph;var cells=graph.Cells;
            if(original is not {EstimateCells:true,SummaryLink:null,HistoricalSale:null,ClientStageMoney:null} ||
                !LinkedQuantitySeries.Owner(owner)||graph.OwnerId!=owner.ContractId||!graph.HasOtherContract||
                floor.IsPartial||floor.ProtocolEpoch!=owner.ProtocolEpoch||
                ids.Count<1||ids.Count>(openingSubset?SqlPurchasePriceKeyCommand.MaxOwnedPositions:SqlWriteQueueMode.MaxPendingCommands)||
                ids.Any(id=>id<=0)||ids.Distinct().Count()!=ids.Count||
                !LinkedQuantitySeries.TryFixedStage(graph,owner,token,out long fixedStage,out double fixedSum))return null;
            var topology=graph.LinkedTopology(token);
            if(topology.ProtectedOwners.Contains(owner.ContractId))return null;
            var candidates=new List<Candidate>(ids.Count);
            var positions=new HashSet<long>();
            foreach(var root in ids)
            {
                token.ThrowIfCancellationRequested();
                if(SelectOne(root) is {} selected)
                {
                    if(!positions.Add(selected.Root)||!positions.Add(selected.Copy))return null;
                    candidates.Add(selected);
                }
                else if(!openingSubset)return null;
            }
            return candidates.Count!=0?candidates.ToArray():null;

            Candidate? SelectOne(long root)
            {
                var incoming=topology.Incoming(root);
                if(incoming is not [var copy]||copy<=0||copy==root||
                    topology.Incoming(copy).Count!=0||topology.Parents.Contains(root)||topology.Parents.Contains(copy)||
                    topology.ActPositions.Contains(root)||topology.ActPositions.Contains(copy))return null;
                var values=new Dictionary<SqlWriteTarget,SqlWriteValue>();
                bool Take(SqlWriteEntity e,long id,string field)
                {
                    var key=Target(e,id,field);
                    if(!cells.TryGetValue(key,out var native))return false;
                    values[key]=native;return true;
                }
                bool Is(SqlWriteEntity e,long id,string field,object? value)=>
                    Take(e,id,field)&&values[Target(e,id,field)].MatchesNative(value);
                long Id(SqlWriteEntity e,long id,string field)=>
                    Take(e,id,field)&&values[Target(e,id,field)].Value is long n&&n>0?n:0;
                foreach(var id in new[]{root,copy})
                {
                    if(PositionFields.Any(f=>!Take(P,id,f))||
                        !Is(P,id,"parent_id",null)||!Is(P,id,"out_of_kp",false)||
                        values[Target(P,id,"qty")].Value is not double qty||!double.IsFinite(qty)||qty<0||
                        new[]{"price","purchase_price","work_price","work_sell","work_cost"}.Any(f=>
                            values[Target(P,id,f)].Value is {} v&&(v is not double n||!double.IsFinite(n)||n<0)))return null;
                    try
                    {
                        if(SqlFormulaKeyEvidence.Read(values[Target(P,id,"formulas")],"qty").Value is not null)return null;
                    }
                    catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException){return null;}
                }
                long system=Id(P,root,"system_id"),copySystem=Id(P,copy,"system_id");
                long stage=copySystem>0?Id(S,copySystem,"contract_id"):0;
                if(system<=0||copySystem<=0||system==copySystem||stage<=0||stage==fixedStage||stage==owner.ContractId||
                    topology.ProtectedOwners.Contains(stage)||
                    !Is(P,root,"stage_src",null)||!Is(P,copy,"stage_src",root)||
                    !Is(S,system,"contract_id",owner.ContractId)||!Is(S,system,"stage_sys_src",null)||
                    !Is(S,copySystem,"stage_sys_src",system)||
                    !Is(C,owner.ContractId,"object_id",owner.ObjectId)||!Is(C,owner.ContractId,"kind","kp")||
                    !Is(C,owner.ContractId,"stage_of",null)||!Is(C,owner.ContractId,"stage_rest",false)||
                    !Is(C,owner.ContractId,"stage_sum",null)||!Is(C,owner.ContractId,"locked",false)||
                    !Is(C,owner.ContractId,"smr_mode","sum")||
                    !Is(SqlWriteEntity.Object,owner.ObjectId,"archived",false)||
                    !Is(C,stage,"object_id",owner.ObjectId)||!Is(C,stage,"kind","kp")||
                    !Is(C,stage,"stage_of",owner.ContractId)||!Is(C,stage,"stage_rest",true)||
                    !Is(C,stage,"locked",false)||!Is(C,stage,"stage_sum",null)||!Is(C,stage,"smr_mode","systems")||
                    !Is(C,fixedStage,"stage_of",owner.ContractId)||!Is(C,fixedStage,"object_id",owner.ObjectId)||
                    !Is(C,fixedStage,"kind","kp")||!Is(C,fixedStage,"stage_rest",false)||
                    !Is(C,fixedStage,"locked",true)||!Is(C,fixedStage,"stage_sum",fixedSum))return null;
                return new(root,copy,stage,fixedStage,fixedSum,values);
            }
        }

        // Optional read-only batch for a future owner that is still in the
        // same SQL Snapshot. No new query for today's existing no-copy route.
        internal static LinkedRestCopyWitness[]? Capture(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,
            SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,IReadOnlyList<long> ids,CancellationToken token)
        {
            // Both the exact canonical estimate original and actual completed
            // guarded checkpoint must belong to this same active Snapshot.
            // Refuse stale/retained/projected or cloned originals BEFORE SQL.
            if(!original.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx))return null;
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var floor=checkpoint.Cursor;
            if(Select(original,floor,ids,token) is not {} candidates)return null;
            using var cmd=NativeCommand(conn,tx,candidates,null);
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            return LinkedIndexes.DecodeCurrentResult(reader,token) is {} indexes&&reader.NextResult()
                ?Decode(original,floor,candidates,reader,token,indexes):null;
        }

        // Actual opening candidates come from the already authoritative
        // physical displayed roots. An unsupported row withholds its own
        // witness, not unrelated eligible roots. Still one exact native batch,
        // never a SQL read at the time of the next digit/cell input.
        internal static LinkedRestCopyWitness[]? CaptureEligible(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,
            SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,GmcSmeta.Core.Domain.EstimateDocument document,CancellationToken token)
        {
            if(!original.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx)||document.ContractId!=original.Identity.ContractId||
                !document.MoneyFromStages||document.Locked||document.SmrMode!="sum"||document.Positions!=document.PositionsInOrder.Count)return null;
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var ids=document.PositionsInOrder.Where(LinkedQuantitySeries.PhysicalRoot).Select(r=>(long)r.Id).ToArray();
            var floor=checkpoint.Cursor;
            if(Select(original,floor,ids,token,openingSubset:true) is not {} candidates)return null;
            using var cmd=NativeCommand(conn,tx,candidates,null,wholeOpening:true);
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            return LinkedIndexes.DecodeCurrentResult(reader,token) is {} indexes&&reader.NextResult()
                ?Decode(original,floor,candidates,reader,token,indexes,openingSubset:true):null;
        }

        // The same exact global closure query is used in the displayed
        // Snapshot and in a bounded ReadCommitted range probe. A positive
        // graph-local edge is not a proof of global absence from dbo.positions.
        private static SqlCommand NativeCommand(SqlConnection conn,SqlTransaction tx,Candidate[] candidates,LinkedIndexes? indexes,bool wholeOpening=false)
        {
            var cmd=new SqlCommand("",conn,tx){CommandTimeout=10};
            string selection;
            if(wholeOpening)
            {
                // Same bounded numeric OPENJSON selection already used by the
                // bulk native readers; no per-position roundtrip/SQL parameter
                // limit or persistent schema object on a large opening.
                cmd.Parameters.Add("@restIds",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(candidates.SelectMany(c=>new[]{c.Root,c.Copy}));
                selection="SELECT id FROM OPENJSON(@restIds) WITH(id bigint 'strict $')";
            }
            else selection=string.Join(",",candidates.SelectMany(c=>new[]{c.Root,c.Copy}).Select((id,i)=>
            {
                var name="@r"+i;cmd.Parameters.Add(name,SqlDbType.BigInt).Value=id;return name;
            }));
            cmd.Parameters.Add("@fixed",SqlDbType.BigInt).Value=candidates[0].FixedStage;
            string point=indexes is null?"":" WITH(HOLDLOCK,FORCESEEK)";
            string Range(string table,string column)=>indexes?.Hold(table,column)??"";
            string Absent(string table,string column,string value,string alias,string extra="")=>
                $"CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.{table} x{Range(table,column)} WHERE x.{column}={value}{extra}) THEN 1 ELSE 0 END) AS {alias}";
            // base_contract_id uses the same indexed HOLDLOCK/FORCESEEK
            // predicate as the preexisting linked-quantity no-copy lane.
            cmd.CommandText=LinkedIndexes.MetadataSql+";\n"+$"""
                SELECT p.id,p.name,p.unit,p.system_id,p.stage_src,p.parent_id,p.out_of_kp,p.qty,p.price,p.purchase_price,p.formulas,
                    p.work_price,p.work_sell,p.work_cost,p.area_manual,p.extra_json,
                    (SELECT COUNT_BIG(*) FROM (SELECT TOP(2) x.id FROM dbo.positions x{Range("positions","stage_src")} WHERE x.stage_src=p.id) limited) AS incoming_count,
                    {Absent("positions","parent_id","p.id","has_child")},
                    {Absent("act_lines","position_id","p.id","has_act_line")},
                    {Absent("procurement","position_id","p.id","has_procurement")},
                    {Absent("shipment_lines","position_id","p.id","has_shipment")},
                    {Absent("movements","position_id","p.id","has_movement")},
                    {Absent("acts","contract_id","member.id","has_signed_act"," AND (x.signed<>0 OR x.signed IS NULL)")},
                    CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts based{point} WHERE based.base_contract_id=member.id) THEN 1 ELSE 0 END) AS has_based,
                    sy.contract_id AS member_contract_id,sy.stage_sys_src AS member_stage_sys_src,
                    {string.Join(",",MemberFields.Select(f=>"member."+f+" AS member_"+f))},
                    ob.archived AS member_archived,member.company_id AS member_company_id,
                    member.agreement_id AS member_agreement_id,member.base_contract_id AS member_base_contract_id,
                    {string.Join(",",FixedFields.Select(f=>"fixedStage."+f+" AS fixed_"+f))}
                FROM dbo.positions p{point} JOIN dbo.systems sy{point} ON sy.id=p.system_id
                JOIN dbo.contracts member{point} ON member.id=sy.contract_id
                JOIN dbo.objects ob{point} ON ob.id=member.object_id
                JOIN dbo.contracts fixedStage{point} ON fixedStage.id=@fixed
                WHERE p.id IN ({selection}) ORDER BY p.id;
                """;
            return cmd;
        }

        // Read-only native range proof; neither command preparation nor write
        // admission. Keep the actual caller's ReadCommitted transaction open
        // after this returns to exercise the exact named shared range locks.
        // A later writer must additionally prove domain conflicts, terminal
        // identity/receipts and own inverse before this can be used there.
        internal static bool ReadLockedCurrent(SqlConnection conn,SqlTransaction tx,IReadOnlyList<LinkedRestCopyWitness> proofs,CancellationToken token)
        {
            if(!ReferenceEquals(conn,tx.Connection)||tx.IsolationLevel!=IsolationLevel.ReadCommitted||
                proofs.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands||proofs[0].indexes is not {} indexes||
                proofs.Any(p=>!ReferenceEquals(p.basis,proofs[0].basis)||!ReferenceEquals(p.floor,proofs[0].floor)||
                    !ReferenceEquals(p.indexes,indexes)||p.FixedStage!=proofs[0].FixedStage||p.FixedSum!=proofs[0].FixedSum)||
                proofs.SelectMany(p=>new[]{p.Root,p.Copy}).Distinct().Count()!=2*proofs.Count)return false;
            var basis=proofs[0].basis;var floor=proofs[0].floor;
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,basis.FixtureNonce,token);
            var candidates=proofs.Select(p=>p.CurrentCandidate(null)).ToArray();
            return MatchCurrent(conn,tx,basis,floor,candidates,indexes,token);
        }

        // Only used by the typed identity writer after RequireCurrent has
        // checked the exact selected root, current owner and executor scope.
        // Forward AND inverse check every prior raw operand, with only the
        // selected root qty replaced by the command's exact expected image.
        internal bool CheckNativeQuantity(SqlConnection conn,SqlTransaction tx,SqlWriteValue expectedQuantity,CancellationToken token)
        {
            if(indexes is null||!ReferenceEquals(conn,tx.Connection)||tx.IsolationLevel!=IsolationLevel.ReadCommitted||
                expectedQuantity.Value is not double quantity||!double.IsFinite(quantity)||quantity<0)return false;
            return MatchCurrent(conn,tx,basis,floor,[CurrentCandidate(expectedQuantity)],indexes,token);
        }

        // This is a separate planning-work target, never quantity or a
        // generic arbitrary field replacement. Preserve native NULL, zero,
        // and finite negative planning values in both owned directions.
        internal bool CheckNativePlanningWork(SqlConnection conn,SqlTransaction tx,string field,SqlWriteValue expectedWork,CancellationToken token)
        {
            if(indexes is null || field is not ("work_cost" or "work_sell") || !ReferenceEquals(conn,tx.Connection) ||
                tx.IsolationLevel!=IsolationLevel.ReadCommitted || expectedWork.Value is not (null or double) ||
                expectedWork.Value is double amount && !double.IsFinite(amount))return false;
            var values=new Dictionary<SqlWriteTarget,SqlWriteValue>(NativeValues);
            var key=Target(P,Root,field);
            if(!values.ContainsKey(key))return false;
            values[key]=expectedWork;
            var candidate=new Candidate(Root,Copy,RestStage,FixedStage,FixedSum,values);
            return MatchCurrent(conn,tx,basis,floor,[candidate],indexes,token);
        }

        internal bool PlanningWorkOpeningMatches(SqlFinancialGraphOriginal parent,SqlWriteFeedCursor parentCursor,
            SqlFinancialGraphOriginal tab,SqlWriteFeedCursor tabCursor,long root,string field)
        {
            if(!IsNativeFor(parent,parentCursor,root) || field is not ("work_cost" or "work_sell") ||
                !parentCursor.IsSameCompletedCheckpoint(tabCursor) || tab.Identity!=parent.Identity || tab.FixtureNonce!=parent.FixtureNonce ||
                tab is not {EstimateCells:false,SummaryLink:null,HistoricalSale:null} || !tab.Graph.HasCompleteNativeSnapshot ||
                !parent.Graph.HasCompleteNativeSnapshot || !SqlLinkedFinancialGraph.Same(parent.Graph,tab.Graph))return false;
            return NativeValues.All(p=>p.Key.Entity==P && p.Key.Field is ("area_manual" or "extra_json") ||
                tab.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value));
        }

        // A confirmed receipt can be read in the canonical full Snapshot
        // after another client committed an independent root. This is only
        // a postimage check; it never creates admission or locks write ranges.
        internal bool CheckSnapshotQuantity(SqlConnection conn,SqlTransaction tx,SqlWriteValue expectedQuantity,CancellationToken token)
        {
            if(indexes is null||!ReferenceEquals(conn,tx.Connection)||tx.IsolationLevel!=IsolationLevel.Snapshot||
                expectedQuantity.Value is not double quantity||!double.IsFinite(quantity)||quantity<0)return false;
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            return MatchCurrent(conn,tx,basis,floor,[CurrentCandidate(expectedQuantity)],indexes,token,lockRanges:false);
        }

        // Exact full System Work scalar edge. All copy fields, auxiliary
        // absence ranges, fixed-stage/owner metadata remain unchanged.
        internal static bool CheckSystemWorkNativeCurrent(SqlConnection conn,SqlTransaction tx,
            IReadOnlyList<LinkedRestCopyWitness> proofs,SqlLinkedFinancialGraph.Snapshot graph,long system,string field,bool snapshot,CancellationToken token)
        {
            if(field is not ("work_cost" or "work_sell")||!ReferenceEquals(conn,tx.Connection)||
                tx.IsolationLevel!=(snapshot?IsolationLevel.Snapshot:IsolationLevel.ReadCommitted)||
                proofs.Count is <2 or >8||proofs[0].indexes is not {} indexes||
                proofs.Any(p=>!ReferenceEquals(p.basis,proofs[0].basis)||!ReferenceEquals(p.floor,proofs[0].floor)||
                    !ReferenceEquals(p.indexes,indexes)||p.FixedStage!=proofs[0].FixedStage||p.FixedSum!=proofs[0].FixedSum)||
                proofs.SelectMany(p=>new[]{p.Root,p.Copy}).Distinct().Count()!=2*proofs.Count)return false;
            var basis=proofs[0].basis;var floor=proofs[0].floor;
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,basis.FixtureNonce,token);
            if(snapshot)SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var changes=new List<SqlWriteChange>(proofs.Count);var candidates=new List<Candidate>(proofs.Count);
            foreach(var p in proofs)
            {
                var target=Target(P,p.Root,field);
                if(!p.NativeValues.TryGetValue(target,out var old)||!graph.Cells.TryGetValue(target,out var next)||
                    next.Value is not (null or double)||next.Value is double n&&(!double.IsFinite(n)||n<0))return false;
                var values=new Dictionary<SqlWriteTarget,SqlWriteValue>(p.NativeValues){[target]=next};
                changes.Add(new(target,old,next));
                candidates.Add(new(p.Root,p.Copy,p.RestStage,p.FixedStage,p.FixedSum,values));
            }
            if(!SqlLinkedFinancialGraph.Same(basis.Graph.ProjectLinkedSystemWorkCells(system,field,changes),graph))return false;
            return MatchCurrent(conn,tx,basis,floor,candidates.ToArray(),indexes,token,lockRanges:!snapshot);
        }

        private Candidate CurrentCandidate(SqlWriteValue? expectedQuantity)
        {
            var values=new Dictionary<SqlWriteTarget,SqlWriteValue>(NativeValues);
            if(expectedQuantity is not null)values[Target(P,Root,"qty")]=expectedQuantity;
            return new(Root,Copy,RestStage,FixedStage,FixedSum,values);
        }

        private static bool MatchCurrent(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,SqlWriteFeedCursor floor,
            Candidate[] candidates,LinkedIndexes indexes,CancellationToken token,bool lockRanges=true)
        {
            if(tx.IsolationLevel!=(lockRanges?IsolationLevel.ReadCommitted:IsolationLevel.Snapshot))return false;
            // Same metadata/global row decoder, but a full authoritative
            // Snapshot uses no write-range hints. The writer keeps the exact
            // existing named HOLDLOCK/FORCESEEK ranges.
            using var cmd=NativeCommand(conn,tx,candidates,lockRanges?indexes:null);
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            return LinkedIndexes.DecodeCurrentResult(reader,token) is {} current&&indexes.SameAs(current)&&reader.NextResult()&&
                Decode(basis,floor,candidates,reader,token,indexes) is { } matches&&matches.Length==candidates.Length;
        }

        // For the exact own-only copied terminal window, use the complete
        // existing linked terms and the GLOBAL affected-pair reader in one
        // Snapshot packet. No second full graph or selected root-only query.
        internal static bool ConfirmTerminal(SqlConnection conn,SqlTransaction tx,SqlLinkedFinancialGraph.Snapshot terminal,
            IReadOnlyList<(LinkedRestCopyWitness Proof,SqlWriteAppliedChange Delta)> changes,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(changes.Count is <1 or >SqlLinkedFinancialGraph.MaxLinkedTerminalPositions/2||changes[0].Proof.indexes is not {} indexes||
                changes.SelectMany(p=>new[]{p.Proof.Root,p.Proof.Copy}).Distinct().Count()!=2*changes.Count)return false;
            var basis=changes[0].Proof.basis;var floor=changes[0].Proof.floor;
            if(basis.Graph.OwnerId!=terminal.OwnerId||changes.Any(p=>!ReferenceEquals(p.Proof.basis,basis)||!ReferenceEquals(p.Proof.floor,floor)||
                p.Proof.indexes is not {} current||!indexes.SameAs(current)||p.Proof.FixedStage!=changes[0].Proof.FixedStage||
                p.Delta.Target!=Target(P,p.Proof.Root,"qty")||!p.Proof.NativeValues[p.Delta.Target].Equals(p.Delta.Before)||
                !terminal.Cells.TryGetValue(p.Delta.Target,out var value)||!value.Equals(p.Delta.After)))return false;
            var candidates=changes.Select(p=>p.Proof.CurrentCandidate(p.Delta.After)).ToArray();
            // Tie each exact raw selected root/copy to the projected terminal,
            // including every linked member and fixed-stage term.
            foreach(var candidate in candidates)
                foreach(var pair in candidate.Values)
                {
                    if(pair.Key.Entity==P&&pair.Key.Field is "area_manual" or "extra_json")continue;
                    if(!terminal.Cells.TryGetValue(pair.Key,out var value)||!value.Equals(pair.Value))return false;
                }
            using var cmd=NativeCommand(conn,tx,candidates,null);
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=terminal.OwnerId;
            cmd.CommandText=SqlLinkedFinancialGraph.WarmLinkedTermsSql+"\n"+cmd.CommandText;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            return SqlLinkedFinancialGraph.DecodeWarmLinkedTermsCurrent(reader,terminal,token,positionTail:true)&&
                LinkedIndexes.DecodeCurrentResult(reader,token) is {} currentIndexes&&indexes.SameAs(currentIndexes)&&reader.NextResult()&&
                Decode(basis,floor,candidates,reader,token,indexes) is { } matches&&matches.Length==candidates.Length;
        }

        // Unit checks use an explicit native-shaped reader, not invented
        // graph absence. Live capture is the Snapshot-bound method above.
        internal static LinkedRestCopyWitness[]? Decode(SqlFinancialGraphOriginal original,SqlWriteFeedCursor floor,
            IReadOnlyList<long> ids,DbDataReader reader,CancellationToken token=default) =>
            Select(original,floor,ids,token) is {} candidates?Decode(original,floor,candidates,reader,token):null;

        private static LinkedRestCopyWitness[]? Decode(SqlFinancialGraphOriginal original,SqlWriteFeedCursor floor,
            Candidate[] candidates,DbDataReader reader,CancellationToken token,LinkedIndexes? indexes=null,bool openingSubset=false)
        {
            if(!Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).SequenceEqual(NativeFields))return null;
            var pending=candidates.SelectMany(c=>new[]{(c.Root,c),(c.Copy,c)}).ToDictionary(p=>p.Item1,p=>p.Item2);
            var invalid=new HashSet<long>();
            try
            {
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if(reader.IsDBNull(0)||!pending.Remove(SqlInteger.ReadInt64(reader,0),out var candidate))return null;
                    long id=SqlInteger.ReadInt64(reader,0);
                    if(invalid.Contains(candidate.Root))continue;
                    if(!MatchesNativeRow(original,candidate,id,reader))
                    {
                        if(!openingSubset)return null;
                        invalid.Add(candidate.Root);
                    }
                }
                if(pending.Count!=0||reader.NextResult())return null;
                var accepted=candidates.Where(c=>!invalid.Contains(c.Root)).Select(c=>new LinkedRestCopyWitness(original,floor,c,c.Values,indexes)).ToArray();
                return accepted.Length!=0?accepted:null;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidCastException or OverflowException)
            {return null;}
        }

        private static bool MatchesNativeRow(SqlFinancialGraphOriginal original,Candidate candidate,long id,DbDataReader reader)
        {
                for(int i=1;i<=PositionFields.Length;i++)
                {
                    string field=PositionFields[i-1];
                    var value=SqlWriteValue.From(reader.IsDBNull(i)?null:field is "system_id" or "stage_src" or "parent_id"?
                        SqlInteger.ReadInt64(reader,i):reader.GetValue(i));
                    if(!value.Equals(candidate.Values[Target(P,id,field)]))return false;
                }
                int aux=PositionFields.Length+1;
                SqlWriteValue Cell(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i));
                if(!reader.IsDBNull(aux)||!LinkedQuantitySeries.PlainExtra(Cell(aux+1))||
                    !Cell(aux+2).MatchesNative(id==candidate.Root?1L:0L)||
                    Enumerable.Range(aux+3,AbsentFields.Length).Any(i=>reader.IsDBNull(i)||reader.GetValue(i) is not false))return false;
                // Ids are already exact graph-native values, and the same
                // packet revalidates the true system/contract membership.
                int column=aux+3+AbsentFields.Length;
                long system=(long)candidate.Values[Target(P,id,"system_id")].Value!;
                long member=id==candidate.Root?original.Identity.ContractId:candidate.RestStage;
                bool Match(SqlWriteEntity entity,long key,string field)=>Cell(column++).Equals(candidate.Values[Target(entity,key,field)]);
                if(!Match(S,system,"contract_id")||!Match(S,system,"stage_sys_src")||
                    MemberFields.Any(f=>!Match(C,member,f))||!Match(SqlWriteEntity.Object,original.Identity.ObjectId,"archived")||
                    !Cell(column++).MatchesNative(original.Identity.CompanyId)||!reader.IsDBNull(column++)||!reader.IsDBNull(column++)||
                    FixedFields.Any(f=>!Match(C,candidate.FixedStage,f))||column!=NativeFields.Length)return false;
                bool Aux(string field,SqlWriteValue value)
                {
                    var key=Target(P,id,field);
                    if(candidate.Values.TryGetValue(key,out var expected))return value.Equals(expected);
                    candidate.Values.Add(key,value);return true;
                }
                if(!Aux("area_manual",Cell(aux))||!Aux("extra_json",Cell(aux+1)))return false;
            return true;
        }

    }
}
