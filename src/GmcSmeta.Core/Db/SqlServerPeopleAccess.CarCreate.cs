using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    internal static bool ReviewedCarCreateShape(SqlConnection conn,SqlTransaction tx) =>
        ReviewedCarDirectoryShape(conn,tx,"INSERT",generated:true);

    internal static bool ReviewedCarReorderShape(SqlConnection conn,SqlTransaction tx) =>
        ReviewedCarDirectoryShape(conn,tx,"UPDATE",generated:false);

    private static bool ReviewedCarDirectoryShape(SqlConnection conn,SqlTransaction tx,string permission,bool generated)
    {
        using var cmd=Command(conn,tx,"""
            DECLARE @c int=OBJECT_ID(N'dbo.cars',N'U'), @a int=OBJECT_ID(N'dbo.access_lists',N'U');
            SELECT CASE WHEN @c IS NOT NULL AND @a IS NOT NULL
              AND EXISTS(SELECT 1 FROM sys.tables WHERE object_id=@c AND is_memory_optimized=0)
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=@c)=7
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=@c
                AND user_type_id=system_type_id AND is_computed=0 AND is_hidden=0 AND generated_always_type=0
                AND ((name=N'id' AND system_type_id=TYPE_ID(N'bigint') AND max_length=8 AND is_identity=1 AND is_nullable=0)
                  OR (name=N'model' AND system_type_id=TYPE_ID(N'nvarchar') AND (max_length>=256 OR max_length=-1) AND is_identity=0 AND is_nullable=0)
                  OR (name=N'plate' AND system_type_id=TYPE_ID(N'nvarchar') AND (max_length>=64 OR max_length=-1) AND is_identity=0 AND is_nullable=0)
                  OR (name=N'note' AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=-1 AND is_identity=0 AND is_nullable=0)
                  OR (name=N'active' AND system_type_id=TYPE_ID(N'bit') AND max_length=1 AND is_identity=0 AND is_nullable=0)
                  OR (name=N'sort_order' AND system_type_id IN(TYPE_ID(N'int'),TYPE_ID(N'bigint')) AND is_identity=0)
                  OR (name=N'created_at' AND system_type_id IN(TYPE_ID(N'datetime2'),TYPE_ID(N'datetime')) AND is_identity=0 AND is_nullable=0)))=7
              AND EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.object_id=@c AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
                  AND i.type IN(1,2) AND k.key_ordinal=1 AND c.name=N'id' AND NOT EXISTS(SELECT 1 FROM sys.index_columns other
                    WHERE other.object_id=i.object_id AND other.index_id=i.index_id AND other.key_ordinal>1))
              AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=@c OR referenced_object_id=@c)
              AND NOT EXISTS(SELECT 1 FROM sys.columns k JOIN sys.tables t ON t.object_id=k.object_id
                WHERE k.name COLLATE Latin1_General_100_CI_AS IN(N'car_id',N'carid'))
              AND
            """ + DirectoryCreateHistoryShape + """

              AND HAS_PERMS_BY_NAME(N'dbo.cars',N'OBJECT',@permission)=1
              AND HAS_PERMS_BY_NAME(N'dbo.cars',N'OBJECT',N'SELECT')=1
              AND HAS_PERMS_BY_NAME(N'dbo.access_lists',N'OBJECT',N'SELECT')=1
            """ + (generated ? " AND " + SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate : "") + " THEN 1 ELSE 0 END;",
            ("@permission",permission));
        return Equals(cmd.ExecuteScalar(),1);
    }

    internal static PeopleCar ConfirmNewCarDraft(PeopleCar draft)
    {
        if(draft.Id!=0 || !draft.Active || draft.SortOrder!=0 || draft.Model is null ||
            draft.Plate is null || draft.Note is null or { Length: > MaxPersonCreateNote })
            throw new ArgumentException("Exact new car draft required.");
        var car=NormalizeCar(draft);
        var strict=new UTF8Encoding(false,true);
        foreach(var value in new[]{car.Model,car.Plate,car.Note}) _=strict.GetByteCount(value);
        return car;
    }

    internal static SqlWriteDependencyException CarCreateChanged() =>
        new("\u0421\u043e\u0441\u0442\u0430\u0432 \u0441\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a\u0430 \u0438\u043b\u0438 \u0430\u0440\u0445\u0438\u0432 \u043f\u0440\u043e\u043f\u0443\u0441\u043a\u043e\u0432 \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0451\u043d. \u0410\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u044c \u043d\u0435 \u0434\u043e\u0431\u0430\u0432\u043b\u0435\u043d.");
}
