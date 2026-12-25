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

    internal static int[] Missing(IEnumerable<int> found)
    {
        var slots=found.ToHashSet();
        if(slots.Any(i=>i<1 || i>Ranges.Count)) throw new InvalidDataException("Unexpected generated-system seek range.");
        return Enumerable.Range(1,Ranges.Count).Where(i=>!slots.Contains(i)).ToArray();
    }

    internal static int[] ReadMissing(SqlConnection conn,SqlTransaction tx,CancellationToken token=default) =>
        Missing(SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeProofSql,token).Keys);

    internal static string CreateSql(int slot)=>slot switch
    {
        1=>SqlCatalogPurchaseIndexes.CreateSystemUndoRangeSql(stageSource:false),
        2=>SqlCatalogPurchaseIndexes.CreateSystemUndoRangeSql(stageSource:true),
        _=>throw new ArgumentOutOfRangeException(nameof(slot))
    };

    // Both indexes are prepared in the explicit idle admin transaction.
    // A compatible existing leading index (including a longer native key)
    // is already sufficient, regardless of name. No DROP/ALTER of an index.
    internal static bool Ensure(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Generated-system range preparation requires the administrative transaction.");
        var missing=ReadMissing(conn,tx);
        if(missing.Length==0)return false;
        foreach(var slot in missing)
        {
            using var create=new SqlCommand(CreateSql(slot),conn,tx){CommandTimeout=120};
            create.ExecuteNonQuery();
        }
        if(ReadMissing(conn,tx).Length!=0)throw new InvalidOperationException("Exact generated-system seek ranges not confirmed.");
        return true;
    }
}
