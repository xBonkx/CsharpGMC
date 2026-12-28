using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // One ordinary reviewed envelope, possibly a whole object containing
    // many standalone estimates. A directory/company ID is not a retired ID.
    internal sealed record RetiredTrashRows(long? Object, long[] Documents, long[] Systems, long[] Positions)
    {
        internal long[] Procurement { get; init; } = [];
    }

    internal static RetiredTrashRows ReadOrdinaryForgetRows(JsonElement root, string kind, long shownRows)
    {
        TrashRestoreSafety.ValidateForget(root,kind);
        return ReadRetiredRows(root,kind,shownRows);
    }

    private static RetiredTrashRows ReadRetiredRows(JsonElement root, string kind, long shownRows,
        bool withProcurement = false)
    {
        static void RequireSections(JsonElement value, params string[] names)
        {
            foreach(var name in names)
                if(!value.TryGetProperty(name,out var section) || section.ValueKind!=JsonValueKind.Array)
                    throw new SqlWriteDependencyException("В старом снимке отсутствует обязательный раздел: " + name + ". Снимок оставлен в корзине.");
        }
        // Empty is evidence; an omitted table in an older format is not.
        RequireSections(root,"contracts","systems","positions","acts","act_lines","procurement","movements",
            "shipment_lines","smr_costs","attachments","spec_revisions","contract_links","price_links");
        if(kind=="object")
            RequireSections(root,"objects","agreements","agreement_files","access_lists","shipments","metal_links");
        long[] Keys(string table)=>root.GetProperty(table).EnumerateArray().Select(row=>row.GetProperty("id").GetInt64()).Order().ToArray();
        var rows=new RetiredTrashRows(kind=="object"?Keys("objects").Single():null,Keys("contracts"),Keys("systems"),Keys("positions"))
        { Procurement = withProcurement ? Keys("procurement") : [] };
        if(rows.Positions.LongLength!=shownRows || rows.Documents.LongLength+rows.Systems.LongLength+
            rows.Positions.LongLength+rows.Procurement.LongLength>SqlWriteGeneratedIds.MaxCount)
            throw new SqlWriteDependencyException("Состав снимка не соответствует проверяемому объёму. Снимок оставлен в корзине.");
        return rows;
    }

    internal static void RequireOrdinaryForgetColumns(SqlConnection conn,SqlTransaction tx,JsonElement root,
        bool withProcurement = false)
    {
        ValidateCurrentKpSourceLinks(conn,tx,root,restoring:false);
        var tables=withProcurement ? new[]{"objects","contracts","systems","positions","procurement"} :
            new[]{"objects","contracts","systems","positions"};
        var columns=LoadColumns(conn,tx,tables);
        foreach(var table in tables)
            RequireCompleteSnapshotColumns(columns[table], SnapshotRows(root,table,columns[table]));
    }

    internal static void VerifyOrdinaryForgetExternal(SqlConnection conn,SqlTransaction tx,JsonElement envelope)
    {
        ValidateCurrentKpSourceLinks(conn,tx,envelope,restoring:false);
        _=RequireNoExternalDependencies(conn,tx,envelope);
    }

    internal static string RetiredRootsSql(bool forWrite)
    {
        var hold=forWrite?" WITH(HOLDLOCK,FORCESEEK)":"";
        // Never issue per-document SQL. Match the entire key set in one
        // statement using the same physical incoming paths as empty KP trash.
        return "SELECT CONVERT(bit,CASE WHEN "+
            SqlServerWorkspace.SqlEmptyKpTrashCommand.SafeIncomingSchemaPredicate+
            " AND (@object IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.objects"+hold+" WHERE id=@object))"+
            " AND NOT EXISTS(SELECT 1 FROM OPENJSON(@docs) WITH(id bigint '$') r WHERE NOT ("+
            " NOT EXISTS(SELECT 1 FROM dbo.contracts"+hold+" WHERE id=r.id)"+
            " AND NOT EXISTS(SELECT 1 FROM dbo.meta"+hold+" WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),r.id) AND [value] IS NOT NULL)"+
            SqlServerWorkspace.SqlEmptyKpTrashCommand.NoIncomingRanges(hold,"r.id")+
            ")) THEN 1 ELSE 0 END);";
    }

    internal static void RequireOrdinaryRowsRetired(SqlConnection conn,SqlTransaction tx,RetiredTrashRows rows,bool forWrite,CancellationToken token)
    {
        using var cmd=new SqlCommand(RetiredRootsSql(forWrite),conn,tx);
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=(object?)rows.Object??DBNull.Value;
        cmd.Parameters.Add("@docs",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(rows.Documents);
        if(SqlReadCancellation.Scalar(cmd,token) is not true)
            throw new SqlWriteDependencyException("Старый объект или КП существует либо используется. Снимок оставлен в корзине.");
        if(rows.Systems.Length==0) return;
        // Physical IDs are globally unique per table. This is one batch
        // across all documents; with zero allowed local links the semantic
        // probe checks the entire retained graph, not just the first root.
        var doc=rows.Documents[0];
        SqlKpCopyUndoSql.RequireRemovedStageRows(conn,tx,doc,rows.Systems,rows.Positions,token);
        if(forWrite) SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,doc,rows.Positions,rows.Systems,
            allowOwnedAreaOrigins:false,requireSchema:false,token:token);
    }
}
