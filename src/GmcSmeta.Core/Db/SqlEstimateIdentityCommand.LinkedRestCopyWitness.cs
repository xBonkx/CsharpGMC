using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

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
            Dictionary<SqlWriteTarget,SqlWriteValue> native)
        {
            this.basis=basis;this.floor=floor;Root=c.Root;Copy=c.Copy;RestStage=c.RestStage;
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
        private static readonly string[] NativeFields=
            ["id",..PositionFields,"area_manual","extra_json","has_procurement","has_shipment","has_movement"];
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
                    !Is(C,owner.ContractId,"stage_of",null)||!Is(C,owner.ContractId,"locked",false)||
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
            using var cmd=new SqlCommand("",conn,tx);
            var parameters=candidates.SelectMany(c=>new[]{c.Root,c.Copy}).Select((id,i)=>
            {
                var name="@r"+i;cmd.Parameters.Add(name,SqlDbType.BigInt).Value=id;return name;
            }).ToArray();
            cmd.CommandText="""
                SELECT p.id,p.name,p.unit,p.system_id,p.stage_src,p.parent_id,p.out_of_kp,p.qty,p.price,p.purchase_price,p.formulas,
                    p.work_price,p.work_sell,p.work_cost,p.area_manual,p.extra_json,
                    CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement x WHERE x.position_id=p.id) THEN 1 ELSE 0 END) AS has_procurement,
                    CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.shipment_lines x WHERE x.position_id=p.id) THEN 1 ELSE 0 END) AS has_shipment,
                    CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.movements x WHERE x.position_id=p.id) THEN 1 ELSE 0 END) AS has_movement
                FROM dbo.positions p WHERE p.id IN (
                """+string.Join(",",parameters)+") ORDER BY p.id;";
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            return Decode(original,floor,candidates,reader,token);
        }

        // Unit checks use an explicit native-shaped reader, not invented
        // graph absence. Live capture is the Snapshot-bound method above.
        internal static LinkedRestCopyWitness[]? Decode(SqlFinancialGraphOriginal original,SqlWriteFeedCursor floor,
            IReadOnlyList<long> ids,DbDataReader reader,CancellationToken token=default) =>
            Select(original,floor,ids,token) is {} candidates?Decode(original,floor,candidates,reader,token):null;

        private static LinkedRestCopyWitness[]? Decode(SqlFinancialGraphOriginal original,SqlWriteFeedCursor floor,
            Candidate[] candidates,DbDataReader reader,CancellationToken token)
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
                    if(!reader.IsDBNull(aux)||
                        Enumerable.Range(aux+2,3).Any(i=>reader.IsDBNull(i)||reader.GetValue(i) is not false))return null;
                    var extra=SqlWriteValue.From(reader.IsDBNull(aux+1)?null:reader.GetValue(aux+1));
                    if(!LinkedQuantitySeries.PlainExtra(extra))return null;
                    candidate.Values.Add(Target(P,id,"area_manual"),SqlWriteValue.From(null));
                    candidate.Values.Add(Target(P,id,"extra_json"),extra);
                }
                if(pending.Count!=0||reader.NextResult())return null;
                return candidates.Select(c=>new LinkedRestCopyWitness(original,floor,c,c.Values)).ToArray();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidCastException or OverflowException)
            {return null;}
        }
    }
}
