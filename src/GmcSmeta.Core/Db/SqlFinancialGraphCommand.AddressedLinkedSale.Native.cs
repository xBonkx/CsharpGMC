using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed partial class AddressedLinkedSale
    {
        // An optional capability from the same authoritative Snapshot. No
        // assumption about index names, no installation and no fallback table
        // scan: an absent/disabled/filtered/non-leading key withholds this route.
        internal sealed class Indexes
        {
            private static readonly (string Table,string Column)[] Fields=
            [
                ("contracts","stage_of"),("positions","stage_src"),("positions","parent_id"),
                ("act_lines","position_id"),("acts","contract_id"),("procurement","position_id"),
                ("shipment_lines","position_id"),("movements","position_id")
            ];
            private readonly string[] names;
            private Indexes(string[] names)=>this.names=names.ToArray();

            internal static Indexes? Capture(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
            {
                SqlFeedSnapshot.RequireSnapshot(conn,tx);
                return Read(conn,tx,token);
            }

            private static Indexes? Read(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
            {
                // Same reviewed leading-key metadata shape as the native
                // procurement ledger seek admission, batched for this scope.
                using var cmd=new SqlCommand(MetadataSql,conn,tx);
                using var cancel=SqlReadCancellation.Register(cmd,token);
                using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
                return DecodeCurrentResult(reader,token) is {} indexes&&!reader.NextResult()?indexes:null;
            }

            // Reuse the same metadata result inside a caller-owned bounded
            // native witness packet; no second cursor or metadata roundtrip.
            internal const string MetadataSql="""
                SELECT w.slot,chosen.name
                FROM (VALUES (0,N'contracts',N'stage_of'),(1,N'positions',N'stage_src'),
                    (2,N'positions',N'parent_id'),(3,N'act_lines',N'position_id'),(4,N'acts',N'contract_id'),
                    (5,N'procurement',N'position_id'),(6,N'shipment_lines',N'position_id'),
                    (7,N'movements',N'position_id')) w(slot,t,col)
                OUTER APPLY(
                    SELECT TOP(1) i.name FROM sys.indexes i
                    JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1
                    JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                    WHERE i.object_id=OBJECT_ID(N'dbo.'+w.t,N'U') AND i.type IN(1,2) AND i.data_space_id>0
                        AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                        AND c.name=w.col AND c.system_type_id=TYPE_ID(N'bigint')
                        AND c.user_type_id=c.system_type_id AND c.max_length=8 AND c.is_computed=0
                    ORDER BY i.index_id
                ) chosen ORDER BY w.slot;
                """;
            internal static Indexes? DecodeCurrentResult(DbDataReader reader,CancellationToken token)
            {
                var names=new string[Fields.Length];
                for(int i=0;i<names.Length;i++)
                {
                    token.ThrowIfCancellationRequested();
                    if(!reader.Read() || reader.GetInt32(0)!=i || reader.IsDBNull(1) || reader.GetString(1) is not {Length:>0 and <=128} name)
                        return null;
                    names[i]=name;
                }
                return !reader.Read()?new(names):null;
            }

            internal bool SameAs(Indexes current)=>names.SequenceEqual(current.names,StringComparer.Ordinal);

            internal void RequireCurrent(SqlConnection conn,SqlTransaction tx)
            {
                if(Read(conn,tx) is not { } current || !SameAs(current))
                    throw new SqlWriteDependencyException("Addressed linked sale native seek indexes changed.");
            }

            internal string Hold(string table,string column)
            {
                int index=Array.IndexOf(Fields,(table,column));
                if(index<0)throw new ArgumentException("Unreviewed linked-sale index.");
                return " WITH(HOLDLOCK,FORCESEEK(["+names[index].Replace("]","]]")+
                    "](["+column+"])))";
            }
        }

        // Every predicate is checked before mutation and again after the
        // immutable journal insert, retaining the native ranges until COMMIT.
        // Foreign/unreviewed copies cannot masquerade as an empty owner range.
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,bool terminal=false)
        {
            if(tx.IsolationLevel!=IsolationLevel.ReadCommitted)
                throw Invalid();
            indexes.RequireCurrent(conn,tx);
            root.RequireCurrent(conn,tx); // exact owner/root + procurement/act/shipment/movement absence
            using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
            cmd.Parameters.Add("@root",SqlDbType.BigInt).Value=Position;
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=basis.Identity.ContractId;

            string AliasList(IEnumerable<long> ids,string prefix)
            {
                var parameters=ids.Select((id,i)=>(Id:id,Name:"@"+prefix+i)).ToArray();
                foreach(var item in parameters)cmd.Parameters.Add(item.Name,SqlDbType.BigInt).Value=item.Id;
                return string.Join(",",parameters.Select(p=>p.Name));
            }
            var eligibleCopies=copies.Where(c=>c.EligiblePrice is not null).ToArray();
            var copyIds=AliasList(eligibleCopies.Select(c=>c.Id),"copy");
            var stageIds=AliasList(eligibleCopies.Select(c=>c.Owner).Distinct(),"stage");
            // Only untouched eligible copy prices depend on absence of an act;
            // other incoming copies are fenced by their exact excluded headers.
            var actsAbsent=eligibleCopies.Length==0?"":$"""
                OR EXISTS(SELECT 1 FROM dbo.act_lines{indexes.Hold("act_lines","position_id")} WHERE position_id IN({copyIds}))
                OR EXISTS(SELECT 1 FROM dbo.acts{indexes.Hold("acts","contract_id")}
                    WHERE contract_id IN({stageIds}) AND (signed<>0 OR signed IS NULL))
                """;
            cmd.CommandText=$"""
                SELECT price,qty,extra_json FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,FORCESEEK) WHERE id=@root;
                SELECT id,object_id,kind,stage_of,stage_rest,stage_sum,locked
                FROM dbo.contracts{indexes.Hold("contracts","stage_of")} WHERE stage_of=@owner ORDER BY id;
                SELECT p.id,p.system_id,sy.contract_id,p.parent_id,p.out_of_kp,p.stage_src,p.price
                FROM dbo.positions p{indexes.Hold("positions","stage_src")}
                LEFT JOIN dbo.systems sy WITH(HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                WHERE p.stage_src=@root ORDER BY p.id;
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.positions{indexes.Hold("positions","parent_id")} WHERE parent_id=@root)
                    {actsAbsent} THEN 0 ELSE 1 END;
                """ + (terminal?"SELECT CASE WHEN ("+SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+") THEN 1 ELSE 0 END;":"");
            using var reader=cmd.ExecuteReader();
            SqlWriteValue Cell(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i));
            if(!reader.Read() || !Cell(0).Equals(price) || !Cell(1).Equals(qty) ||
                !IsOrdinaryQuantityRow(reader,new SqlFeedProjectionBudget(),2) || reader.Read() || !reader.NextResult())throw Invalid();
            foreach(var stage in stages)
                if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=stage.Id || !Cell(1).Equals(stage.Object) ||
                    !Cell(2).Equals(stage.Kind) || !Cell(3).Equals(stage.Source) || !Cell(4).Equals(stage.Rest) ||
                    !Cell(5).Equals(stage.Sum) || !Cell(6).Equals(stage.Locked))throw Invalid();
            if(reader.Read() || !reader.NextResult())throw Invalid();
            foreach(var copy in copies)
                if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=copy.Id ||
                    SqlInteger.ReadInt64(reader,1)!=copy.System || reader.IsDBNull(2) || SqlInteger.ReadInt64(reader,2)!=copy.Owner ||
                    !Cell(3).Equals(copy.Parent) || !Cell(4).Equals(copy.Outside) || !Cell(5).Equals(copy.Source) ||
                    copy.EligiblePrice is { } old && !Cell(6).Equals(old))throw Invalid();
            if(reader.Read() || !reader.NextResult() || !reader.Read() || reader.GetInt32(0)!=1 || reader.Read())throw Invalid();
            if(terminal && (!reader.NextResult() || !reader.Read() || reader.GetInt32(0)!=1 || reader.Read()))throw Invalid();
            if(reader.NextResult())throw Invalid();
        }

        // Publication of an exact own-only guarded journal window. Reuse the
        // existing selected root native/absence + ALL linked header/tag reader;
        // the additional bounded result only contains the remaining price/qty,
        // area and incoming copy/child evidence of the tested fixed-only roots.
        internal static bool ConfirmFixedSeries(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,
            IReadOnlyDictionary<long,AddressedLinkedSale> expected,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(expected.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
                expected.Any(p=>p.Key!=p.Value.Position || !p.Value.FixedOnly || p.Value.basis.Identity!=basis.Identity ||
                    p.Value.basis.FixtureNonce!=basis.FixtureNonce))return false;
            var ordered=expected.OrderBy(p=>p.Key).Select(p=>p.Value).ToArray();
            var ids=string.Join(",",Enumerable.Range(0,ordered.Length).Select(i=>"@root"+i));
            using var cmd=AddressedPurchase.SeriesCommand(conn,tx,basis,ordered.Select(p=>p.Position).ToArray());
            cmd.CommandText+="\n"+$"""
                SELECT p.id,p.price,p.qty,p.extra_json FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@owner AND p.id IN({ids}) ORDER BY p.id;
                SELECT p.stage_src,p.id,p.system_id,sy.contract_id,p.parent_id,p.out_of_kp FROM dbo.positions p
                LEFT JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE p.stage_src IN({ids}) ORDER BY p.stage_src,p.id;
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.positions WHERE parent_id IN({ids})) THEN 0 ELSE 1 END;
                """;
            for(int i=0;i<ordered.Length;i++)cmd.Parameters.Add("@root"+i,SqlDbType.BigInt).Value=ordered[i].Position;
            using var cancellation=SqlReadCancellation.Register(cmd,token);
            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
            if(!AddressedPurchase.MatchesSeriesTerms(reader,basis,expected.ToDictionary(p=>p.Key,p=>p.Value.RootProof),token) ||
                !reader.NextResult())return false;
            SqlWriteValue Cell(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i));
            var budget=new SqlFeedProjectionBudget();
            foreach(var post in ordered)
            {
                token.ThrowIfCancellationRequested();
                if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=post.Position ||
                    !Cell(1).Equals(post.price) || !Cell(2).Equals(post.qty) ||
                    !IsOrdinaryQuantityRow(reader,budget,3))return false;
            }
            if(reader.Read() || !reader.NextResult())return false;
            foreach(var post in ordered)
                foreach(var copy in post.copies)
                {
                    token.ThrowIfCancellationRequested();
                    if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=post.Position || !Cell(0).Equals(copy.Source) ||
                        SqlInteger.ReadInt64(reader,1)!=copy.Id || SqlInteger.ReadInt64(reader,2)!=copy.System ||
                        reader.IsDBNull(3) || SqlInteger.ReadInt64(reader,3)!=copy.Owner ||
                        !Cell(4).Equals(copy.Parent) || !Cell(5).Equals(copy.Outside))return false;
                }
            return !reader.Read() && reader.NextResult() && reader.Read() && reader.GetInt32(0)==1 &&
                !reader.Read() && !reader.NextResult();
        }

        private static SqlWriteDependencyException Invalid()=>new("Addressed linked sale native stage, incoming membership or root changed.");
    }
}
