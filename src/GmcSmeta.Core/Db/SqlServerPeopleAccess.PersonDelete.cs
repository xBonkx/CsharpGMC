using System.Collections.ObjectModel;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    internal static bool ReviewedPersonDeleteShape(SqlConnection conn,SqlTransaction tx)=>
        ReviewedPersonDirectoryShape(conn,tx,activeShapeProven:false,"DELETE",generated:false)&&ReviewedPersonDeletionReferences(conn,tx);

    // Confirmed receipt recovery only needs SELECT, never requires the write
    // permission to remain present just to prove the authoritative absence.
    internal static bool ReviewedPersonDeleteReadbackShape(SqlConnection conn,SqlTransaction tx)=>
        ReviewedPersonDirectoryShape(conn,tx,activeShapeProven:false,"SELECT",generated:false)&&ReviewedPersonDeletionReferences(conn,tx);

    private static bool ReviewedPersonDeletionReferences(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=Command(conn,tx,"""
            DECLARE @p int=OBJECT_ID(N'dbo.people',N'U'),@a int=OBJECT_ID(N'dbo.access_lists',N'U');
            SELECT CASE WHEN @p IS NOT NULL AND @a IS NOT NULL
              AND EXISTS(SELECT 1 FROM sys.tables WHERE object_id=@p AND is_memory_optimized=0)
              AND NOT EXISTS(SELECT 1 FROM sys.columns k JOIN sys.tables t ON t.object_id=k.object_id
                WHERE k.name COLLATE Latin1_General_100_CI_AS IN(N'person_id',N'personid',N'employee_id',N'employeeid',N'people_id',N'peopleid'))
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=@a)=7
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=@a AND user_type_id=system_type_id
                    AND is_computed=0 AND is_hidden=0 AND generated_always_type=0 AND is_nullable=0 AND
                    ((name=N'created_at' AND system_type_id IN(TYPE_ID(N'datetime2'),TYPE_ID(N'datetime')))
                    OR (name=N'user' AND system_type_id=TYPE_ID(N'nvarchar') AND (max_length>=128 OR max_length=-1))
                    OR (name=N'file' AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=-1)))=3
              AND EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                  JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                  WHERE i.object_id=@a AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
                    AND i.type IN(1,2) AND k.key_ordinal=1 AND c.name=N'id' AND NOT EXISTS(SELECT 1 FROM sys.index_columns other
                        WHERE other.object_id=i.object_id AND other.index_id=i.index_id AND other.key_ordinal>1))
              THEN 1 ELSE 0 END;
            """);
        return Equals(cmd.ExecuteScalar(),1);
    }

    internal sealed record PersonDeleteAdmission(IReadOnlyDictionary<long,DateTime> Eligible,DirectoryHistoryProof History);

    // Only the opt-in delete button needs this read-only eligibility projection;
    // the whole directory read remains usable when proof is incompatible.
    internal static PersonDeleteAdmission ReadPersonDeleteAdmission(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        var history=ReadPersonDeleteHistory(conn,tx,token);
        var eligible=new Dictionary<long,DateTime>();var seen=new HashSet<long>();
        using var cmd=Command(conn,tx,$"SELECT TOP({MaxPersonCreateDirectory+1}) id,created_at FROM dbo.people ORDER BY id;");
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id=SqlInteger.ReadInt64(reader,0);
            if(id<=0||seen.Count==MaxPersonCreateDirectory||!seen.Add(id)||reader.IsDBNull(1))throw PersonDeleteChanged();
            if(!history.Referenced.Contains(id))eligible.Add(id,reader.GetDateTime(1));
        }
        if(reader.NextResult())throw PersonDeleteChanged();
        return new(new ReadOnlyDictionary<long,DateTime>(eligible),history);
    }

    // Same physical generation timestamp as the existing directory proof.
    internal static DateTime ReadPersonDeleteTimeForUpdate(SqlConnection conn,SqlTransaction tx,long id)=>
        VerifyCreatedDirectoryTime(conn,tx,id,person:true);

    internal static SqlWriteDependencyException PersonDeleteChanged()=>
        new("\u0423\u0434\u0430\u043b\u0435\u043d\u0438\u0435 \u0441\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a\u0430 \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u043e. \u041e\u0431\u043d\u043e\u0432\u0438\u0442\u0435 \u0441\u043f\u0438\u0441\u043e\u043a.");
}
