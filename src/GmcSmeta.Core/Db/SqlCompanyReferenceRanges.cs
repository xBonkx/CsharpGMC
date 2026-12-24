using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Both inbound owner columns must be covered. Trusted single-column FKs
// already prevent pre-existing dangling owners. Otherwise only an exact
// addressable native company_id range may prove absence of a newly allocated ID.
internal static class SqlCompanyReferenceRanges
{
    internal static readonly IReadOnlyList<(string Table,string Key)> Ranges=
        Array.AsReadOnly(new (string,string)[]{("contracts","company_id"),("agreements","company_id")});
    // Empty string is a trusted-FK witness, not an index name.
    // The shared index probe returns actual escaped non-empty index names.
    internal const string TrustedForeignKeyPredicate="""
        EXISTS(SELECT 1 FROM sys.foreign_keys f
            JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
            JOIN sys.columns p ON p.object_id=k.parent_object_id AND p.column_id=k.parent_column_id
            JOIN sys.columns c ON c.object_id=k.referenced_object_id AND c.column_id=k.referenced_column_id
            WHERE f.parent_object_id=OBJECT_ID(wanted.tbl,N'U') AND f.referenced_object_id=OBJECT_ID(N'dbo.companies',N'U')
              AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0 AND p.name=N'company_id' AND c.name=N'id'
              AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns other WHERE other.constraint_object_id=f.object_id
                    AND other.constraint_column_id<>k.constraint_column_id))
        """;
    private const string Wanted="(VALUES(1,N'dbo.contracts'),(2,N'dbo.agreements')) wanted(slot,tbl)";
    internal static readonly string ProofSql=
        "WITH native_indexes AS ("+SqlCatalogFillWorkRanges.BuildLeadingRangeProof(Ranges).Trim().TrimEnd(';')+
        ") SELECT wanted.slot,proof.name FROM "+Wanted+
        " LEFT JOIN native_indexes idx ON idx.slot=wanted.slot " +
        " CROSS APPLY(SELECT CASE WHEN "+TrustedForeignKeyPredicate+
        " THEN N'' ELSE idx.name END AS name) proof WHERE proof.name IS NOT NULL;";

    private const string NativeKeysSql="""
        SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM
        (VALUES(N'dbo.contracts'),(N'dbo.agreements')) wanted(tbl)
        WHERE NOT EXISTS(SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id
          WHERE c.object_id=OBJECT_ID(wanted.tbl,N'U') AND t.is_memory_optimized=0
            AND c.name=N'company_id' AND c.system_type_id=TYPE_ID(N'bigint')
            AND c.user_type_id=c.system_type_id AND c.max_length=8 AND c.is_computed=0))
        THEN 1 ELSE 0 END;
        """;

    internal static Dictionary<int,string> ReadProof(SqlConnection conn,SqlTransaction tx)=>
        SqlCatalogFillWorkRanges.IndexNames(conn,tx,ProofSql,default);

    internal static bool Complete(IReadOnlyDictionary<int,string> proof)=>
        proof.Count==2 && proof.ContainsKey(1) && proof.ContainsKey(2);

    // In a fresh install or authorized idle upgrade, prepare only missing
    // ranges whose native key columns are proven. Never repair a named but
    // incompatible index, create a foreign key or change any document.
    internal static bool Ensure(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Company range preparation requires the administrative transaction.");
        var proof=ReadProof(conn,tx);
        if(Complete(proof)) return true;
        using(var shape=new SqlCommand(NativeKeysSql,conn,tx))
            if(!Equals(shape.ExecuteScalar(),1)) return false;
        foreach(var slot in new[]{1,2})
        {
            if(proof.ContainsKey(slot)) continue;
            using var create=new SqlCommand(SqlCatalogPurchaseIndexes.CreateCompanyReferenceSql(slot==1),conn,tx)
                { CommandTimeout=120 };
            create.ExecuteNonQuery();
        }
        if(!Complete(ReadProof(conn,tx)))
            throw new InvalidOperationException("Не подтверждены адресные связи организаций.");
        return true;
    }

    // Only the untrusted side needs a range read. Trusted FKs already proved
    // there cannot have been a dangling owner before the insert.
    internal static string? CreationAbsenceSql(IReadOnlyDictionary<int,string> proof)
    {
        if(!Complete(proof))
            throw new SqlWriteDependencyException("Не подтверждены адресные связи организаций.");
        var checks=Ranges.Select((range,i)=>(range,Index:proof[i+1]))
            .Where(item=>item.Index.Length!=0)
            .Select(item=>"EXISTS(SELECT 1 FROM dbo."+item.range.Table+" AS d "+
                SqlCatalogFillWorkRanges.Seek(item.Index,item.range.Key,hold:true)+" WHERE d.company_id=@id)");
        var predicate=string.Join(" OR ",checks);
        return predicate.Length==0?null:"SELECT CASE WHEN "+predicate+" THEN 1 ELSE 0 END;";
    }

    internal static void RequireCreationAbsence(SqlConnection conn,SqlTransaction tx,
        IReadOnlyDictionary<int,string> proof,long id)
    {
        if(id<=0 || !ReferenceEquals(tx.Connection,conn) ||
           tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Serializable))
            throw new SqlWriteDependencyException("Нет защищённого ID новой организации.");
        if(CreationAbsenceSql(proof) is not { } sql) return;
        // An absence seek acquires a key-range lock held through the receipt
        // and COMMIT. An existing dangling row fails the entire insert.
        // Parameterized FORCESEEK cannot degrade to a table scan.
        using var check=new SqlCommand(sql,conn,tx);
        check.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        if(!Equals(check.ExecuteScalar(),0))
            throw new SqlWriteDependencyException("Новый ID организации уже используется документом. Создание отменено.");
    }
}
