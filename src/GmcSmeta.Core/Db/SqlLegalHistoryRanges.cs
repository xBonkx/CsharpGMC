using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The existing legal readers FORCESEEK these two exact names. A generic
// leading owner key is not enough for those readers. Prepare the reviewed
// composite indexes only under the existing explicit administrative barrier.
internal static class SqlLegalHistoryRanges
{
    private sealed record Definition(string Table,string Index,string[] Keys);
    private static readonly Definition[] Definitions =
    [
        new("attachments","IX_s1_attachments_owner",["contract_id","is_primary","id"]),
        new("agreement_files","IX_s1_agreement_files_history",["agreement_id","role","signed","id"])
    ];

    internal static IReadOnlyList<string> Labels { get; } =
        Array.AsReadOnly(Definitions.Select(d=>d.Table+"."+d.Index).ToArray());

    // Native key types, identity and trusted owner relations from the
    // reviewed restored AGR10/schema32. No alias, nullable conversion,
    // foreign or computed column is accepted as an equivalent key.
    internal static string NativeOwnerPredicate => SqlWriteProtocolAdmission.MetadataVisiblePredicate+" AND "+
        SqlServerWorkspace.SqlEmptyKpTrashCommand.IncomingMetadataVisiblePredicate+" "+"""
        AND NOT EXISTS(SELECT 1 FROM (VALUES
            (N'dbo.attachments',N'id',N'bigint',8,1),
            (N'dbo.attachments',N'contract_id',N'bigint',8,0),
            (N'dbo.attachments',N'is_primary',N'bit',1,0),
            (N'dbo.agreement_files',N'id',N'bigint',8,1),
            (N'dbo.agreement_files',N'agreement_id',N'bigint',8,0),
            (N'dbo.agreement_files',N'role',N'nvarchar',64,0),
            (N'dbo.agreement_files',N'signed',N'bit',1,0),
            (N'dbo.contracts',N'id',N'bigint',8,1),
            (N'dbo.agreements',N'id',N'bigint',8,1)
        ) wanted(tbl,col,typ,len,identity_col) WHERE NOT EXISTS(
            SELECT 1 FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
            WHERE t.object_id=OBJECT_ID(wanted.tbl,N'U') AND t.is_memory_optimized=0
              AND c.name COLLATE Latin1_General_100_BIN2=wanted.col
              AND DATALENGTH(c.name)=DATALENGTH(wanted.col)
              AND c.system_type_id=TYPE_ID(wanted.typ) AND c.user_type_id=c.system_type_id
              AND c.max_length=wanted.len AND c.is_nullable=0
              AND c.is_identity=wanted.identity_col AND c.is_computed=0
              AND c.is_hidden=0 AND c.generated_always_type=0))
        AND NOT EXISTS(SELECT 1 FROM (VALUES(N'dbo.attachments'),(N'dbo.agreement_files'),
            (N'dbo.contracts'),(N'dbo.agreements')) t(tbl) WHERE NOT EXISTS(
            SELECT 1 FROM sys.indexes i
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE i.object_id=OBJECT_ID(t.tbl,N'U') AND i.is_primary_key=1 AND i.is_unique=1
              AND i.type IN(1,2) AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
              AND i.ignore_dup_key=0 AND c.name=N'id' AND k.is_included_column=0
              AND NOT EXISTS(SELECT 1 FROM sys.index_columns more WHERE more.object_id=i.object_id
                  AND more.index_id=i.index_id AND more.key_ordinal>1)))
        AND NOT EXISTS(SELECT 1 FROM (VALUES
            (N'dbo.attachments',N'contract_id',N'dbo.contracts'),
            (N'dbo.agreement_files',N'agreement_id',N'dbo.agreements')
        ) edge(child_tbl,child_col,parent_tbl) WHERE (
            SELECT COUNT(*) FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns k ON k.constraint_object_id=fk.object_id AND k.constraint_column_id=1
            JOIN sys.columns c ON c.object_id=k.parent_object_id AND c.column_id=k.parent_column_id
            JOIN sys.columns p ON p.object_id=k.referenced_object_id AND p.column_id=k.referenced_column_id
            WHERE fk.parent_object_id=OBJECT_ID(edge.child_tbl,N'U')
              AND fk.referenced_object_id=OBJECT_ID(edge.parent_tbl,N'U')
              AND c.name=edge.child_col AND p.name=N'id'
              AND fk.is_disabled=0 AND fk.is_not_trusted=0 AND fk.is_not_for_replication=0
              AND fk.update_referential_action=0 AND fk.delete_referential_action=0
              AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns more
                  WHERE more.constraint_object_id=fk.object_id AND more.constraint_column_id>1))<>1)
        """;

    internal static readonly string RangeProofSql=BuildRangeProof();
    private static string BuildRangeProof()
    {
        // Both CREATE and the exact physical proof use the same fixed definitions.
        var indexes=string.Join(",",Definitions.Select((d,i)=>$"({i+1},N'dbo.{d.Table}',N'{d.Index}',{d.Keys.Length})"));
        var keys=string.Join(",",Definitions.SelectMany((d,i)=>d.Keys.Select((key,k)=>$"({i+1},{k+1},N'{key}')")));
        return $$"""
            SELECT w.slot,i.name
            FROM (VALUES {{indexes}}) w(slot,tbl,idx,key_count)
            JOIN sys.indexes i ON i.object_id=OBJECT_ID(w.tbl,N'U')
              AND DATALENGTH(i.name)=DATALENGTH(w.idx)
              AND CONVERT(varbinary(256),i.name)=CONVERT(varbinary(256),w.idx)
            WHERE i.type=2 AND i.is_unique=0 AND i.is_primary_key=0 AND i.is_unique_constraint=0
              AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
              AND i.allow_row_locks=1 AND i.allow_page_locks=1
              AND (SELECT COUNT(*) FROM sys.indexes same_name WHERE same_name.object_id=i.object_id
                  AND same_name.name COLLATE Latin1_General_100_CI_AI=w.idx)=1
              AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id=i.object_id
                  AND k.index_id=i.index_id AND k.key_ordinal>0)=w.key_count
              AND NOT EXISTS(SELECT 1 FROM sys.index_columns k WHERE k.object_id=i.object_id
                  AND k.index_id=i.index_id AND k.is_included_column=1)
              AND NOT EXISTS(SELECT 1 FROM (VALUES {{keys}}) expected(slot,ordinal,col)
                  WHERE expected.slot=w.slot AND NOT EXISTS(
                    SELECT 1 FROM sys.index_columns k JOIN sys.columns c
                      ON c.object_id=k.object_id AND c.column_id=k.column_id
                    WHERE k.object_id=i.object_id AND k.index_id=i.index_id
                      AND k.key_ordinal=expected.ordinal AND k.is_included_column=0 AND k.is_descending_key=0
                      AND c.name COLLATE Latin1_General_100_BIN2=expected.col
                      AND DATALENGTH(c.name)=DATALENGTH(expected.col)))
            ORDER BY w.slot;
            """;
    }

    internal sealed record Status(bool NativeOwnerShape,int[] MissingSlots,int[] IncompatibleSlots)
    {
        internal bool Ready=>NativeOwnerShape && MissingSlots.Length==0 && IncompatibleSlots.Length==0;
    }

    internal static Status ReadStatus(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        using var native=new SqlCommand("SELECT CASE WHEN "+NativeOwnerPredicate+" THEN 1 ELSE 0 END;",conn,tx) {CommandTimeout=5};
        if(!Equals(SqlReadCancellation.Scalar(native,token),1))
            return new(false,Enumerable.Range(1,Definitions.Length).ToArray(),[]);
        var absent=SqlAdministrativeLeadingRanges.ReadMissing(conn,tx,Definitions.Length,RangeProofSql,token);
        var missing=new List<int>(); var incompatible=new List<int>();
        foreach(var slot in absent)
        {
            var definition=Definitions[slot-1];
            using var collision=new SqlCommand("""
                SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID(@table,N'U')
                  AND name COLLATE Latin1_General_100_CI_AI=@index;
                """,conn,tx) {CommandTimeout=5};
            collision.Parameters.Add("@table",SqlDbType.NVarChar,128).Value="dbo."+definition.Table;
            collision.Parameters.Add("@index",SqlDbType.NVarChar,128).Value=definition.Index;
            (Equals(SqlReadCancellation.Scalar(collision,token),0)?missing:incompatible).Add(slot);
        }
        return new(true,missing.ToArray(),incompatible.ToArray());
    }

    internal static string CreateSql(int slot)
    {
        if(slot<1 || slot>Definitions.Length)throw new ArgumentOutOfRangeException(nameof(slot));
        var definition=Definitions[slot-1];
        var keys=string.Join(",",definition.Keys.Select(key=>"["+key+"] ASC"));
        return $$"""
            IF NOT ({{NativeOwnerPredicate}}) OR EXISTS(SELECT 1 FROM sys.indexes
                WHERE object_id=OBJECT_ID(N'dbo.{{definition.Table}}',N'U')
                  AND name COLLATE Latin1_General_100_CI_AI=N'{{definition.Index}}')
                THROW 51006,'Cannot prepare the exact legal history range index',1;
            CREATE NONCLUSTERED INDEX [{{definition.Index}}] ON dbo.[{{definition.Table}}]({{keys}})
                WITH (ALLOW_ROW_LOCKS=ON,ALLOW_PAGE_LOCKS=ON);
            """;
    }

    internal static bool Ensure(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Legal history range preparation requires the administrative transaction.");
        var status=ReadStatus(conn,tx);
        if(!status.NativeOwnerShape || status.IncompatibleSlots.Length!=0)
            throw new SqlWriteDependencyException("Exact native legal history owner shape or index definition not verified; no implicit repair.");
        if(status.Ready)return false;
        var added=SqlAdministrativeLeadingRanges.Ensure(conn,tx,Definitions.Length,RangeProofSql,CreateSql);
        if(!ReadStatus(conn,tx).Ready)
            throw new SqlWriteDependencyException("Exact legal history ranges are not verified after preparation.");
        return added;
    }
}
