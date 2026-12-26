using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using LinkedIndexes=GmcSmeta.Core.Db.SqlFinancialGraphCommand.AddressedLinkedSale.Indexes;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // READ-SIDE EVIDENCE ONLY. Not an admission, writer, or history proof.
    // The existing LinkedQuantitySeries still requires *no incoming copies*.
    // A future linked quantity lane must separately protect/revalidate these
    // ranges in SQL, prove own receipts/inverses and publish exact readback.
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
            IReadOnlyList<long> ids,CancellationToken token)
        {
            var owner=original.Identity;var graph=original.Graph;var cells=graph.Cells;
            if(original is not {EstimateCells:true,SummaryLink:null,HistoricalSale:null,ClientStageMoney:null} ||
                !LinkedQuantitySeries.Owner(owner)||graph.OwnerId!=owner.ContractId||!graph.HasOtherContract||
                floor.IsPartial||floor.ProtocolEpoch!=owner.ProtocolEpoch||
                ids.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands||ids.Any(id=>id<=0)||ids.Distinct().Count()!=ids.Count||
                !LinkedQuantitySeries.TryFixedStage(graph,owner,token,out long fixedStage,out double fixedSum))return null;
            var topology=graph.LinkedTopology(token);
            if(topology.ProtectedOwners.Contains(owner.ContractId))return null;
            var candidates=new List<Candidate>(ids.Count);
            var positions=new HashSet<long>();
            foreach(var root in ids)
            {
                token.ThrowIfCancellationRequested();
                var incoming=topology.Incoming(root);
                if(incoming is not [var copy]||copy<=0||copy==root||!positions.Add(root)||!positions.Add(copy)||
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
                candidates.Add(new(root,copy,stage,fixedStage,fixedSum,values));
            }
            return candidates.ToArray();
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

        // The same exact global closure query is used in the displayed
        // Snapshot and in a bounded ReadCommitted range probe. A positive
        // graph-local edge is not a proof of global absence from dbo.positions.
        private static SqlCommand NativeCommand(SqlConnection conn,SqlTransaction tx,Candidate[] candidates,LinkedIndexes? indexes)
        {
            var cmd=new SqlCommand("",conn,tx){CommandTimeout=10};
            var parameters=candidates.SelectMany(c=>new[]{c.Root,c.Copy}).Select((id,i)=>
            {
                var name="@r"+i;cmd.Parameters.Add(name,SqlDbType.BigInt).Value=id;return name;
            }).ToArray();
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
                WHERE p.id IN ({string.Join(",",parameters)}) ORDER BY p.id;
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
            var candidates=proofs.Select(p=>new Candidate(p.Root,p.Copy,p.RestStage,p.FixedStage,p.FixedSum,new(p.NativeValues))).ToArray();
            using var cmd=NativeCommand(conn,tx,candidates,indexes);
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            return LinkedIndexes.DecodeCurrentResult(reader,token) is {} current&&indexes.SameAs(current)&&reader.NextResult()&&
                Decode(basis,floor,candidates,reader,token,indexes) is { } matches&&matches.Length==proofs.Count;
        }

        // Unit checks use an explicit native-shaped reader, not invented
        // graph absence. Live capture is the Snapshot-bound method above.
        internal static LinkedRestCopyWitness[]? Decode(SqlFinancialGraphOriginal original,SqlWriteFeedCursor floor,
            IReadOnlyList<long> ids,DbDataReader reader,CancellationToken token=default) =>
            Select(original,floor,ids,token) is {} candidates?Decode(original,floor,candidates,reader,token):null;

        private static LinkedRestCopyWitness[]? Decode(SqlFinancialGraphOriginal original,SqlWriteFeedCursor floor,
            Candidate[] candidates,DbDataReader reader,CancellationToken token,LinkedIndexes? indexes=null)
        {
            if(!Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).SequenceEqual(NativeFields))return null;
            var pending=candidates.SelectMany(c=>new[]{(c.Root,c),(c.Copy,c)}).ToDictionary(p=>p.Item1,p=>p.Item2);
            try
            {
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if(reader.IsDBNull(0)||!pending.Remove(SqlInteger.ReadInt64(reader,0),out var candidate))return null;
                    long id=SqlInteger.ReadInt64(reader,0);
                    for(int i=1;i<=PositionFields.Length;i++)
                    {
                        string field=PositionFields[i-1];
                        var value=SqlWriteValue.From(reader.IsDBNull(i)?null:field is "system_id" or "stage_src" or "parent_id"?
                            SqlInteger.ReadInt64(reader,i):reader.GetValue(i));
                        if(!value.Equals(candidate.Values[Target(P,id,field)]))return null;
                    }
                    int aux=PositionFields.Length+1;
                    SqlWriteValue Cell(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i));
                    if(!reader.IsDBNull(aux)||!LinkedQuantitySeries.PlainExtra(Cell(aux+1))||
                        !Cell(aux+2).MatchesNative(id==candidate.Root?1L:0L)||
                        Enumerable.Range(aux+3,AbsentFields.Length).Any(i=>reader.IsDBNull(i)||reader.GetValue(i) is not false))return null;
                    // Ids are already exact graph-native values, and the same
                    // packet revalidates the true system/contract membership.
                    int column=aux+3+AbsentFields.Length;
                    long system=(long)candidate.Values[Target(P,id,"system_id")].Value!;
                    long member=id==candidate.Root?original.Identity.ContractId:candidate.RestStage;
                    bool Match(SqlWriteEntity entity,long key,string field)=>Cell(column++).Equals(candidate.Values[Target(entity,key,field)]);
                    if(!Match(S,system,"contract_id")||!Match(S,system,"stage_sys_src")||
                        MemberFields.Any(f=>!Match(C,member,f))||!Match(SqlWriteEntity.Object,original.Identity.ObjectId,"archived")||
                        !Cell(column++).MatchesNative(original.Identity.CompanyId)||!reader.IsDBNull(column++)||!reader.IsDBNull(column++)||
                        FixedFields.Any(f=>!Match(C,candidate.FixedStage,f))||column!=NativeFields.Length)return null;
                    bool Aux(string field,SqlWriteValue value)
                    {
                        var key=Target(P,id,field);
                        if(candidate.Values.TryGetValue(key,out var expected))return value.Equals(expected);
                        candidate.Values.Add(key,value);return true;
                    }
                    if(!Aux("area_manual",Cell(aux))||!Aux("extra_json",Cell(aux+1)))return null;
                }
                if(pending.Count!=0||reader.NextResult())return null;
                return candidates.Select(c=>new LinkedRestCopyWitness(original,floor,c,c.Values,indexes)).ToArray();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidCastException or OverflowException)
            {return null;}
        }
    }
}
