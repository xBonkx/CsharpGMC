using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Metadata preparation only. A complete address range does not attest a
// letter's payload, grant a GUID adapter or permit an old reader to open it.
internal static class SqlLetterOwnerRanges
{
    internal static readonly (string Table,string Key)[] Ranges =
        [("gmc_letter_files","letter_id"),("gmc_letter_history","letter_id"),("gmc_letter_releases","letter_id")];

    internal static readonly string RangeProofSql=SqlCatalogFillWorkRanges.BuildLeadingGuidRangeProof(Ranges);

    // Reuse the native physical keys already installed by the letter archive.
    // The files/letter/sending GUID namespaces and native BIGINT history/release
    // IDs are deliberately distinct. Each child has its exact trusted FK.
    internal const string NativeOwnerPredicate = """
        NOT EXISTS(SELECT 1 FROM (VALUES
          (N'dbo.gmc_letters',N'id',N'uniqueidentifier',16,0),
          (N'dbo.gmc_letter_files',N'id',N'uniqueidentifier',16,0),
          (N'dbo.gmc_letter_history',N'id',N'bigint',8,1),
          (N'dbo.gmc_letter_releases',N'id',N'bigint',8,1),
          (N'dbo.gmc_letter_sending',N'letter_id',N'uniqueidentifier',16,0)
        ) wanted(tbl,col,typ,len,identity_col)
        WHERE NOT EXISTS(SELECT 1 FROM sys.tables t
          JOIN sys.columns c ON c.object_id=t.object_id
          JOIN sys.indexes i ON i.object_id=t.object_id
          JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.column_id=c.column_id
          WHERE t.object_id=OBJECT_ID(wanted.tbl,N'U') AND t.is_memory_optimized=0
            AND c.name=wanted.col AND c.system_type_id=TYPE_ID(wanted.typ)
            AND c.user_type_id=c.system_type_id AND c.max_length=wanted.len
            AND c.is_nullable=0 AND c.is_computed=0 AND c.is_identity=wanted.identity_col
            AND i.is_primary_key=1 AND i.is_unique=1 AND i.type IN(1,2) AND i.has_filter=0
            AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.allow_row_locks=1
            AND k.key_ordinal=1 AND k.is_included_column=0
            AND NOT EXISTS(SELECT 1 FROM sys.index_columns tail WHERE tail.object_id=i.object_id
              AND tail.index_id=i.index_id AND tail.key_ordinal>1)))
        AND NOT EXISTS(SELECT 1 FROM (VALUES(N'dbo.gmc_letter_files'),(N'dbo.gmc_letter_history'),
          (N'dbo.gmc_letter_releases'),(N'dbo.gmc_letter_sending')) children(tbl)
        WHERE NOT EXISTS(SELECT 1 FROM sys.foreign_keys fk
          JOIN sys.foreign_key_columns edge ON edge.constraint_object_id=fk.object_id
          JOIN sys.columns child ON child.object_id=edge.parent_object_id AND child.column_id=edge.parent_column_id
          JOIN sys.columns parent_col ON parent_col.object_id=edge.referenced_object_id AND parent_col.column_id=edge.referenced_column_id
          WHERE fk.parent_object_id=OBJECT_ID(children.tbl,N'U') AND fk.referenced_object_id=OBJECT_ID(N'dbo.gmc_letters',N'U')
            AND fk.is_disabled=0 AND fk.is_not_trusted=0 AND fk.is_not_for_replication=0
            AND fk.delete_referential_action=0 AND fk.update_referential_action=0
            AND child.name=N'letter_id' AND child.system_type_id=TYPE_ID(N'uniqueidentifier')
            AND child.user_type_id=child.system_type_id AND child.max_length=16
            AND child.is_nullable=0 AND child.is_computed=0 AND parent_col.name=N'id'
            AND edge.constraint_column_id=1 AND NOT EXISTS(
              SELECT 1 FROM sys.foreign_key_columns more WHERE more.constraint_object_id=fk.object_id
                AND more.constraint_column_id>1)))
        """;

    internal sealed record Status(bool NativeOwnerShape,int[] MissingSlots)
    {
        internal bool Ready=>NativeOwnerShape && MissingSlots.Length==0;
    }

    internal static int[] Missing(IEnumerable<int> found)
    {
        var slots=found.ToHashSet();
        return Enumerable.Range(1,Ranges.Length).Where(slot=>!slots.Contains(slot)).ToArray();
    }

    internal static Status ReadStatus(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        using var native=new SqlCommand("SELECT CASE WHEN "+NativeOwnerPredicate+" THEN 1 ELSE 0 END;",conn,tx);
        if (!Equals(SqlReadCancellation.Scalar(native,token),1)) return new(false,Missing([]));
        var names=SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeProofSql,token);
        return new(true,Missing(names.Keys));
    }

    private static string IndexName(int slot)=>"IX_s1_"+Ranges[slot-1].Table+"_letter_id";

    internal static string CreateSql(int slot)
    {
        if (slot<1 || slot>Ranges.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        var (table,key)=Ranges[slot-1];
        var name=IndexName(slot);
        // No drop/rebuild of an incompatible same-name native index.
        return $"IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.{table}',N'U') AND name=N'{name}') "+
            "THROW 51006,'Cannot prepare the exact letter owner range index',1; "+
            $"CREATE NONCLUSTERED INDEX [{name}] ON dbo.[{table}]([{key}]);";
    }

    // Only the explicit idle admin installation/upgrade transaction may
    // prepare these prerequisites. Missing or unreviewed archive tables
    // never turn a normal installation into an implicit schema migration.
    internal static bool Ensure(SqlConnection conn,SqlTransaction tx,bool requireNativeOwnerShape)
    {
        if (!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Letter index preparation requires the administrative transaction.");
        var status=ReadStatus(conn,tx);
        if (!status.NativeOwnerShape)
        {
            if (requireNativeOwnerShape) throw new InvalidOperationException("Не подтверждены физические ключи архива писем.");
            return false;
        }
        if (status.Ready) return false;
        foreach(var slot in status.MissingSlots)
        {
            using var collision=new SqlCommand("SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID(@table,N'U') AND name=@index;",conn,tx);
            collision.Parameters.Add("@table",SqlDbType.NVarChar,128).Value="dbo."+Ranges[slot-1].Table;
            collision.Parameters.Add("@index",SqlDbType.NVarChar,128).Value=IndexName(slot);
            if (!Equals(collision.ExecuteScalar(),0))
            {
                if (requireNativeOwnerShape) throw new InvalidOperationException("Индекс архива с ожидаемым именем не соответствует нативному диапазону.");
                return false;
            }
        }
        foreach(var slot in status.MissingSlots)
        {
            using var create=new SqlCommand(CreateSql(slot),conn,tx){CommandTimeout=120};
            create.ExecuteNonQuery();
        }
        if (!ReadStatus(conn,tx).Ready) throw new InvalidOperationException("Не подтверждены адресные диапазоны архива писем.");
        return status.MissingSlots.Length>0;
    }
}
