using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Bounded optional native group role. A group is NOT a list of independent
    // scalar commands: one immutable root/copy cohort and one native range.
    private sealed class AddressedSystemWork
    {
        private readonly LinkedSystemWorkOpening opening;
        private readonly string memberIndex;
        private readonly AddressedRestCopySale[] pairs;

        private AddressedSystemWork(LinkedSystemWorkOpening opening,string memberIndex,AddressedRestCopySale[] pairs)
        {this.opening=opening;this.memberIndex=memberIndex;this.pairs=pairs.ToArray();}

        // Dedicated metadata: do not expand the sibling scalar index contract.
        // No guessed index or DDL and no scan fallback on missing capability.
        private const string MembershipIndexSql="""
            SELECT TOP(1) i.name FROM sys.indexes i
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE i.object_id=OBJECT_ID(N'dbo.positions',N'U') AND i.type IN(1,2) AND i.data_space_id>0
                AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                AND c.name=N'system_id' AND c.system_type_id=TYPE_ID(N'bigint')
                AND c.user_type_id=c.system_type_id AND c.max_length=8 AND c.is_computed=0
            ORDER BY i.index_id;
            """;
        private static string? ReadMemberIndex(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            using var cmd=new SqlCommand(MembershipIndexSql,conn,tx);
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            return r.Read()&&!r.IsDBNull(0)&&r.GetString(0) is {Length:>0 and <=128} name&&!r.Read()&&!r.NextResult()?name:null;
        }

        // Every position attached to this system counts, even a hidden child
        // or out-of-KP row. TOP n+1 makes an extra member a mandatory refusal.
        // The validated leading-key HOLDLOCK range survives until COMMIT.
        private static bool MemberRangeCurrent(SqlConnection conn,SqlTransaction tx,LinkedSystemWorkOpening opening,
            string index,bool snapshot,CancellationToken token)
        {
            if(!ReferenceEquals(conn,tx.Connection)||tx.IsolationLevel!=(snapshot?IsolationLevel.Snapshot:IsolationLevel.ReadCommitted)||
                !string.Equals(ReadMemberIndex(conn,tx,token),index,StringComparison.Ordinal))return false;
            if(snapshot)SqlFeedSnapshot.RequireSnapshot(conn,tx);
            string hint=snapshot?"":" WITH(HOLDLOCK,FORCESEEK(["+index.Replace("]","]]")+"]([system_id])))";
            using var cmd=new SqlCommand("SELECT TOP (@take) p.id FROM dbo.positions p"+hint+" WHERE p.system_id=@system ORDER BY p.id;",conn,tx){CommandTimeout=10};
            cmd.Parameters.Add("@take",SqlDbType.Int).Value=opening.Members.Length+1;
            cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=opening.System;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            var ids=new List<long>();
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                if(r.IsDBNull(0)||ids.Count>=opening.Members.Length+1)return false;
                ids.Add(SqlInteger.ReadInt64(r,0));
            }
            return !r.NextResult()&&ExactSystemWorkMemberIds(opening.Members,ids);
        }

        internal static AddressedSystemWork? Capture(SqlConnection conn,SqlTransaction tx,LinkedSystemWorkOpening opening,
            SqlWriteFeedCursor tabCursor,IReadOnlyList<SqlWriteChange> changes,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,opening.Summary.FixtureNonce,token);
            if(!opening.Cursor.IsSameCompletedCheckpoint(tabCursor)||changes.Count!=opening.Pairs.Count||
                ReadMemberIndex(conn,tx,token) is not {} index||!MemberRangeCurrent(conn,tx,opening,index,snapshot:true,token))return null;
            var pairs=new List<AddressedRestCopySale>();
            foreach(var witness in opening.Pairs)
            {
                token.ThrowIfCancellationRequested();
                // Reuse the AN scalar's read-only native packet, never its DML
                // factory, one command, or independent scalar continuation.
                if(!witness.PlanningWorkOpeningMatches(opening.Parent,opening.Cursor,opening.Summary,tabCursor,witness.Root,opening.Field)||
                    changes.SingleOrDefault(c=>c.Target.Id==witness.Root) is not {} change||
                    AddressedRestCopySale.CapturePlanningWork(conn,tx,opening.Summary,witness,opening.Field,token) is not {} pair||
                    !pair.MatchesPlanningWorkChange(change))return null;
                pairs.Add(pair);
            }
            var result=new AddressedSystemWork(opening,index,pairs.ToArray());
            // Validate native conflicting duplicates before reserving any writes.
            _=result.Dependencies(changes.Select(c=>c.Target).ToHashSet()).ToArray();
            return result;
        }

        internal IEnumerable<SqlWriteExpectation> Dependencies(IReadOnlySet<SqlWriteTarget> writes)
        {
            var targets=opening.Members.Select(id=>new SqlWriteTarget(SqlWriteEntity.Position,id,opening.Field)).ToHashSet();
            if(!targets.SetEquals(writes))throw Changed();
            var all=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            foreach(var dependency in pairs.SelectMany(p=>p.Dependencies(writes))
                .Concat(opening.Pairs.SelectMany(p=>p.PlanningWorkDependencies(opening.Field))))
            {
                if(writes.Contains(dependency.Target))throw Changed();
                if(all.TryGetValue(dependency.Target,out var old)&&!old.Equals(dependency.Expected))throw Changed();
                all[dependency.Target]=dependency.Expected;
            }
            all[new(SqlWriteEntity.System,opening.System,"linked_system_work_members")]=SqlWriteValue.From(string.Join(",",opening.Members));
            all[new(SqlWriteEntity.System,opening.System,"linked_system_work_member_index")]=SqlWriteValue.From(memberIndex);
            return all.Select(kv=>new SqlWriteExpectation(kv.Key,kv.Value));
        }
        internal SqlWriteScopePlan Scope(IReadOnlySet<SqlWriteTarget> writes)
        {
            var deps=Dependencies(writes).ToArray();
            return new(pairs.SelectMany(p=>p.Scope(writes,deps).Requests)
                .Concat(opening.Pairs.SelectMany(p=>p.SharedScopes()))
                .Append(new(new(SqlWriteEntity.System,opening.System,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)),
                estimateColorSelection:false,financialSelection:true);
        }

        internal bool Current(SqlConnection conn,SqlTransaction tx,SqlLinkedFinancialGraph.Snapshot graph,bool snapshot,
            CancellationToken token=default,bool terminal=false)
        {
            // Complete membership before reading individual pairs. The
            // membership key range plus parent's global incoming/protected
            // ranges exclude phantoms even from noncooperative raw SQL.
            if(!MemberRangeCurrent(conn,tx,opening,memberIndex,snapshot,token))return false;
            foreach(var original in pairs)
            {
                var current=original.Advance(graph);
                if(snapshot)
                {
                    if(!current.MatchesReadSnapshot(conn,tx,token))return false;
                }
                else current.RequireCurrent(conn,tx,terminal:terminal);
            }
            return true;
        }

        private static SqlWriteDependencyException Changed()=>new("Addressed linked System Work membership or native operands changed.");
    }

    // Pure decoder is independently tested, but never confers native authority.
    internal static bool ExactSystemWorkMemberIds(IReadOnlyList<long> expected,IReadOnlyList<long> actual)=>
        expected.Count is >=2 and <=8&&expected.All(id=>id>0)&&expected.Distinct().Count()==expected.Count&&
        actual.Count==expected.Count&&actual.SequenceEqual(expected.Order());
}
