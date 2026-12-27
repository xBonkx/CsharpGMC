using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Administrative prerequisites for the protected generated-system Undo
// readers. This is only the native seek range, never authorization to delete,
// an FK/semantic-link proof, a manifest change, or UI-time DDL.
internal static class SqlGeneratedSystemRanges
{
    internal static readonly IReadOnlyList<(string Table,string Key)> Ranges=Array.AsReadOnly(
        new (string,string)[]{("systems","parent_id"),("systems","stage_sys_src")});
    internal static readonly string RangeProofSql=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(Ranges);

    internal static int[] Missing(IEnumerable<int> found)=>SqlAdministrativeLeadingRanges.Missing(Ranges.Count,found);

    internal static int[] ReadMissing(SqlConnection conn,SqlTransaction tx,CancellationToken token=default) =>
        SqlAdministrativeLeadingRanges.ReadMissing(conn,tx,Ranges.Count,RangeProofSql,token);

    internal static string CreateSql(int slot)=>slot switch
    {
        1=>SqlCatalogPurchaseIndexes.CreateSystemUndoRangeSql(stageSource:false),
        2=>SqlCatalogPurchaseIndexes.CreateSystemUndoRangeSql(stageSource:true),
        _=>throw new ArgumentOutOfRangeException(nameof(slot))
    };

    internal static bool Ensure(SqlConnection conn,SqlTransaction tx)=>
        SqlAdministrativeLeadingRanges.Ensure(conn,tx,Ranges.Count,RangeProofSql,CreateSql);
}

// The four remaining native incoming-contract ranges required by the existing
// lifecycle absence proof (empty KP and already deleted ordinary stage).
// This is index preparation only; signed, dependency, source receipt, owner,
// current membership and terminal checks still belong to the lifecycle writer.
internal static class SqlDocumentLifecycleRanges
{
    internal static readonly IReadOnlyList<(string Table,string Key)> Ranges=Array.AsReadOnly(
        new (string,string)[]{("smr_costs","contract_id"),("attachments","contract_id"),
            ("spec_revisions","contract_id"),("price_history","contract_id")});
    internal static readonly string RangeProofSql=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(Ranges);
    internal static int[] Missing(IEnumerable<int> found)=>SqlAdministrativeLeadingRanges.Missing(Ranges.Count,found);
    internal static int[] ReadMissing(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)=>
        SqlAdministrativeLeadingRanges.ReadMissing(conn,tx,Ranges.Count,RangeProofSql,token);
    internal static string CreateSql(int slot)=>SqlCatalogPurchaseIndexes.CreateDocumentLifecycleRangeSql(slot);
    internal static bool Ensure(SqlConnection conn,SqlTransaction tx)=>
        SqlAdministrativeLeadingRanges.Ensure(conn,tx,Ranges.Count,RangeProofSql,CreateSql);
}

// Same explicit administrative leading-key preparation for the reviewed
// independent sets. A compatible long key is sufficient regardless of name;
// no DROP, ALTER, implicit UI repair, or newly authorized writer.
internal static class SqlAdministrativeLeadingRanges
{
    // Shared typed native seek proof. Fixed code-owned key lists can ask for
    // mixed BIGINT/NVARCHAR ranges and for an enforced single-column identity;
    // the same predicate is used by rate transfer and the empty-KP opt-in.
    internal const string TypedMissingRangeHead = "SELECT TOP(1) CONCAT(N'dbo.',w.tbl,N'.',w.col) FROM (VALUES";
    internal const string TypedMissingRangeKeyProof = """
        ) w(tbl,col,type_id,needs_unique) WHERE NOT EXISTS(
            SELECT 1 FROM sys.tables t
            JOIN sys.indexes i ON i.object_id=t.object_id
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE t.object_id=OBJECT_ID(N'dbo.'+w.tbl,N'U') AND t.is_memory_optimized=0
              AND i.type IN(1,2) AND i.is_disabled=0 AND i.is_hypothetical=0
              AND i.has_filter=0 AND i.allow_row_locks=1 AND k.key_ordinal=1 AND k.is_included_column=0
              AND c.name=w.col AND c.is_computed=0 AND c.user_type_id=c.system_type_id AND c.system_type_id=w.type_id
        """;
    internal const string TypedMissingRangeTail = """
              AND (w.needs_unique=0 OR (i.is_unique=1 AND i.ignore_dup_key=0 AND c.is_nullable=0 AND NOT EXISTS(
                  SELECT 1 FROM sys.index_columns x
                  WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>1)))
        ) ORDER BY w.tbl,w.col;
        """;

    internal static string BuildMissingTypedRangeProof(IReadOnlyList<(string Table,string Column,int TypeId,bool Unique)> ranges,
        int minimumNvarcharBytes = 0)
    {
        if(ranges.Count==0 || minimumNvarcharBytes<0 || ranges.Any(r=>r.TypeId is not (127 or 231) ||
            SqlWriteTarget.Identifier(r.Table)!=r.Table || SqlWriteTarget.Identifier(r.Column)!=r.Column))
            throw new ArgumentException("Expected exact native BIGINT/NVARCHAR range keys.",nameof(ranges));
        var values=string.Join(",",ranges.Select(r=>FormattableString.Invariant($"(N'{r.Table}',N'{r.Column}',{r.TypeId},{(r.Unique?1:0)})")));
        var width=minimumNvarcharBytes==0 ? "" : FormattableString.Invariant($"      AND (w.type_id<>231 OR c.max_length>={minimumNvarcharBytes})\n");
        return TypedMissingRangeHead+"\n"+values+"\n"+TypedMissingRangeKeyProof+"\n"+width+TypedMissingRangeTail;
    }

    internal static int[] Missing(int count,IEnumerable<int> found)
    {
        var slots=found.ToHashSet();
        if(count<1 || slots.Any(i=>i<1 || i>count))throw new InvalidDataException("Unexpected native seek range.");
        return Enumerable.Range(1,count).Where(i=>!slots.Contains(i)).ToArray();
    }
    internal static int[] ReadMissing(SqlConnection conn,SqlTransaction tx,int count,string proof,CancellationToken token=default)=>
        Missing(count,SqlCatalogFillWorkRanges.IndexNames(conn,tx,proof,token).Keys);
    internal static bool Ensure(SqlConnection conn,SqlTransaction tx,int count,string proof,Func<int,string> createSql)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Native seek range preparation requires the administrative transaction.");
        int[] ReadMissing(SqlConnection c,SqlTransaction t)=>SqlAdministrativeLeadingRanges.ReadMissing(c,t,count,proof);
        var missing=ReadMissing(conn,tx);
        if(missing.Length==0)return false;
        foreach(var slot in missing)
        {
            using var create=new SqlCommand(createSql(slot),conn,tx){CommandTimeout=120};
            create.ExecuteNonQuery();
        }
        if(ReadMissing(conn,tx).Length!=0)throw new InvalidOperationException("Exact native seek ranges not confirmed.");
        return true;
    }
}
