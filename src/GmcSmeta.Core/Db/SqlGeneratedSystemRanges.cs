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
