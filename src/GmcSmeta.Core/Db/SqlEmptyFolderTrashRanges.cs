using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Only empty, active, untagged folders on an explicitly enabled test runtime.
// Preparing these exact three ranges never authorizes a deletion or a restore.
internal static class SqlEmptyFolderTrashRanges
{
    internal static readonly IReadOnlyList<(string Table,string Key)> Preparable=Array.AsReadOnly(
        new (string,string)[]{("access_lists","object_id"),("shipments","object_id"),("metal_entries","object_id")});
    private static readonly string PreparationProof=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(Preparable);
    // List issue and folder trash share exactly the existing access_lists
    // owner index. Issuance prepares only slot 1, not the unrelated shipment
    // and metal ranges required for deleting a folder.
    internal const int AccessListOwnerSlot = 1;
    internal static readonly string AccessListOwnerRangeProofSql =
        SqlCatalogFillWorkRanges.BuildLeadingRangeProof([Preparable[AccessListOwnerSlot - 1]]);
    internal static bool EnsureAccessListOwnerRange(SqlConnection conn, SqlTransaction tx) =>
        SqlAdministrativeLeadingRanges.Ensure(conn, tx, 1, AccessListOwnerRangeProofSql, CreateAccessListOwnerRangeSql);
    internal static string CreateAccessListOwnerRangeSql(int slot) => slot == 1
        ? SqlCatalogPurchaseIndexes.CreateEmptyFolderReferenceRangeSql(AccessListOwnerSlot)
        : throw new ArgumentOutOfRangeException(nameof(slot));
    internal static int[] ReadMissing(SqlConnection conn,SqlTransaction tx,CancellationToken token=default) =>
        SqlAdministrativeLeadingRanges.ReadMissing(conn,tx,Preparable.Count,PreparationProof,token);
    internal static bool Ensure(SqlConnection conn,SqlTransaction tx)=>
        SqlAdministrativeLeadingRanges.Ensure(conn,tx,Preparable.Count,PreparationProof,
            SqlCatalogPurchaseIndexes.CreateEmptyFolderReferenceRangeSql);

    private static readonly string[] Owners=["contracts","agreements","access_lists","shipments","metal_entries"];
    private static readonly string NativeKeys=SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
        Owners.Select(t=>(t,"object_id",127,false)).Concat([("objects","id",127,true),("meta","key",231,true),
            ("trash","id",127,true)]).ToArray());
    private static readonly string MetalKey=SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
        [("gmc_metal_movements","object_id",127,false)]);
    private static readonly string ExpectedEdges=string.Join(",",Owners.Select(n=>$"(OBJECT_ID(N'dbo.{n}',N'U'))"));

    // Require each and only these five edges: hidden, disabled, duplicate, non-native,
    // composite, cascade or external incoming FKs cannot be silently ignored.
    internal static string SchemaSql => "SELECT CONVERT(bit,CASE WHEN "+
        SqlWriteProtocolAdmission.MetadataVisiblePredicate+" AND "+
        SqlServerWorkspace.SqlEmptyKpTrashCommand.IncomingMetadataVisiblePredicate+"""
         AND NOT EXISTS(SELECT 1 FROM sys.tables t JOIN sys.columns c ON t.object_id=c.object_id
           WHERE t.is_ms_shipped=0 AND c.name COLLATE Latin1_General_100_CI_AS=N'object_id'
             AND (t.schema_id<>SCHEMA_ID(N'dbo') OR t.name NOT IN(
               N'contracts',N'agreements',N'access_lists',N'shipments',N'metal_entries',
               N'change_log',N'gmc_metal_movements',
        """+SqlServerTrash.ExternalObjectTableSql+"""
             )))
         AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.objects',N'U'))
         AND (SELECT COUNT(*) FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.objects',N'U'))=5
         AND NOT EXISTS( SELECT 1 FROM (VALUES
        """+ExpectedEdges+"""
        ) w(t) WHERE (SELECT COUNT(*) FROM sys.foreign_keys f
            JOIN sys.foreign_key_columns n ON n.constraint_object_id=f.object_id AND n.constraint_column_id=1
            JOIN sys.columns p ON p.object_id=n.parent_object_id AND p.column_id=n.parent_column_id
            JOIN sys.columns r ON r.object_id=n.referenced_object_id AND r.column_id=n.referenced_column_id
            WHERE f.parent_object_id=w.t AND f.referenced_object_id=OBJECT_ID(N'dbo.objects',N'U')
              AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0
              AND f.delete_referential_action=0 AND f.update_referential_action=0
              AND p.name=N'object_id' AND r.name=N'id' AND p.system_type_id=TYPE_ID(N'bigint')
              AND r.system_type_id=p.system_type_id AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns other
                  WHERE other.constraint_object_id=f.object_id AND other.constraint_column_id>1))<>1)
         THEN 1 ELSE 0 END);
        """;

    internal static void Require(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        using var shape=new SqlCommand(SchemaSql,conn,tx);
        if(SqlReadCancellation.Scalar(shape,token) is not true) throw Changed();
        SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireRestorableNativeColumns(conn,tx,includeTree:false,folderOnly:true,token:token);
        _=HasMetalTable(conn,tx,false,token);
        using var ranges=new SqlCommand(NativeKeys,conn,tx);
        if(SqlReadCancellation.Scalar(ranges,token) is not null) throw Changed();
    }

    internal static string ReferenceSql(bool locked,bool present)
    {
        var hint=locked?" WITH(HOLDLOCK,FORCESEEK)":"";
        var root=locked?" WITH(UPDLOCK,HOLDLOCK,FORCESEEK)":"";
        var owner=present?$"EXISTS(SELECT 1 FROM dbo.objects{root} WHERE id=@id AND archived=0 AND archived_on IS NULL AND (form IS NULL OR DATALENGTH(form)=0))":
            $"NOT EXISTS(SELECT 1 FROM dbo.objects{hint} WHERE id=@id)";
        // The domain reader ReadMeta uses the same canonical OpeningKey and native SQL
        // equality. On BIN2 noncanonical case is not a resolved key; on CI the native
        // range includes collation aliases. Never impose a second collation/whole-meta scan.
        return "SELECT CONVERT(bit,CASE WHEN "+owner+string.Concat(Owners.Select(t=>
            $" AND NOT EXISTS(SELECT 1 FROM dbo.[{t}]{hint} WHERE object_id=@id)"))+
            $" AND NOT EXISTS(SELECT 1 FROM dbo.meta{hint} WHERE [key] LIKE @opening ESCAPE N'~') THEN 1 ELSE 0 END);";
    }

    internal static void RequireState(SqlConnection conn,SqlTransaction tx,long id,bool locked,bool present,CancellationToken token)
    {
        if(id<=0) throw Changed();
        if(HasMetalTable(conn,tx,true,token))
        {
            using var movement=new SqlCommand("SELECT TOP(1) 1 FROM dbo.gmc_metal_movements"+
                (locked?" WITH(HOLDLOCK,FORCESEEK)":"")+" WHERE object_id=@id",conn,tx);
            movement.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            if(SqlReadCancellation.Scalar(movement,token) is not null) throw Changed();
        }
        using var cmd=new SqlCommand(ReferenceSql(locked,present),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        cmd.Parameters.Add("@opening",SqlDbType.NVarChar,96).Value=SqlServerKsContractScope.OpeningKey(id,"").Replace("_","~_",StringComparison.Ordinal)+"%";
        if(SqlReadCancellation.Scalar(cmd,token) is not true) throw Changed();
    }

    private static bool HasMetalTable(SqlConnection conn,SqlTransaction tx,bool lockSchema,CancellationToken token)
    {
        // The metadata-only status must not take an application lock.
        using var metal=new SqlCommand((lockSchema?"""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource=N'GMC.Metal.Schema',@LockMode='Shared',
                @LockOwner='Transaction',@LockTimeout=15000;
            IF @result<0 THROW 51007,'Metal schema is busy',1;
            """ : "") + """
            SELECT CASE WHEN OBJECT_ID(N'dbo.gmc_metal_movements') IS NULL THEN 0
                WHEN OBJECT_ID(N'dbo.gmc_metal_movements',N'U') IS NOT NULL AND EXISTS(
                 SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.gmc_metal_movements',N'U')
                 AND name=N'object_id' AND is_nullable=1 AND is_computed=0 AND user_type_id=system_type_id
                 AND system_type_id=TYPE_ID(N'bigint') AND max_length=8) THEN 1 ELSE -1 END;
            """,conn,tx);
        long state=SqlInteger.RequireInt64(SqlReadCancellation.Scalar(metal,token));
        if(state==1)
        {
            using var index=new SqlCommand(MetalKey,conn,tx);
            if(SqlReadCancellation.Scalar(index,token) is not null) throw Changed();
        }
        else if(state!=0) throw Changed();
        return state==1;
    }

    private static SqlWriteDependencyException Changed()=>new("Состав или зависимости пустой папки не подтверждены.");
}
