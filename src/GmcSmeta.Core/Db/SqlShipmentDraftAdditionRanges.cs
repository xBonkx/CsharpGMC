using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Draft additions need the same membership/empty shipment movement ranges as
// removal, and a complete movement range for each explicitly selected material.
internal static class SqlShipmentDraftAdditionRanges
{
    private static readonly IReadOnlyList<(string Table,string Key)> Ranges =
        Array.AsReadOnly(new (string,string)[]{("movements","position_id")});
    internal static readonly string RangeProofSql = SqlCatalogFillWorkRanges.BuildLeadingRangeProof(Ranges);
    private static readonly string MovementIdProofSql = SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
        new (string,string,int,bool)[]{("movements","id",127,true)});

    internal sealed record Indexes(SqlShipmentDraftRemovalRanges.Indexes Draft, string PositionMovements);

    internal static bool Ensure(SqlConnection conn, SqlTransaction tx) =>
        SqlAdministrativeLeadingRanges.Ensure(conn,tx,Ranges.Count,RangeProofSql,slot =>
            slot == 1 ? SqlRuntimeObjectCreateUpgrade.FirstReceiptPositionIndexDdl(movements:true)
                : throw new ArgumentOutOfRangeException(nameof(slot)));

    // Refuse an unreviewed line layout instead of inferring generated columns,
    // defaults, or coercions from OUTPUT. Existing line NULL/empty notes are
    // retained; the new ordinary draft line has an explicit empty note.
    internal const string NativeShapeSql = """
        SELECT CASE WHEN
            (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.shipment_lines',N'U'))=5
            AND (SELECT COUNT(*) FROM sys.columns c
                WHERE c.object_id=OBJECT_ID(N'dbo.shipment_lines',N'U')
                    AND c.user_type_id=c.system_type_id AND c.is_computed=0
                    AND c.is_hidden=0 AND c.generated_always_type=0
                    AND ((c.name=N'id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.max_length=8
                            AND c.is_identity=1 AND c.is_nullable=0)
                         OR (c.name IN(N'shipment_id',N'position_id') AND c.system_type_id=TYPE_ID(N'bigint')
                            AND c.max_length=8 AND c.is_identity=0 AND c.is_nullable=0)
                         OR (c.name=N'qty' AND c.system_type_id=TYPE_ID(N'float') AND c.max_length=8
                            AND c.precision=53 AND c.is_nullable=0 AND c.is_identity=0)
                         OR (c.name=N'note' AND c.system_type_id=TYPE_ID(N'nvarchar')
                            AND (c.max_length=-1 OR c.max_length>=2) AND c.is_identity=0)))=5
            AND (SELECT COUNT(*) FROM sys.columns c
                WHERE c.object_id=OBJECT_ID(N'dbo.movements',N'U')
                    AND c.user_type_id=c.system_type_id AND c.is_computed=0
                    AND ((c.name IN(N'id',N'position_id') AND c.system_type_id=TYPE_ID(N'bigint')
                          AND c.max_length=8 AND c.is_nullable=0)
                        OR (c.name=N'shipment_id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.max_length=8)
                        OR (c.name=N'qty' AND c.system_type_id=TYPE_ID(N'float') AND c.max_length=8 AND c.precision=53)
                        OR (c.name=N'kind' AND c.system_type_id=TYPE_ID(N'nvarchar'))))=5
        """ + " AND (" + SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate + ") THEN 1 ELSE 0 END;";

    internal static Indexes Require(SqlConnection conn, SqlTransaction tx, CancellationToken token=default)
    {
        var draft=SqlShipmentDraftRemovalRanges.Require(conn,tx,token);
        var ranges=SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeProofSql,token);
        if(!ranges.TryGetValue(1,out var movements))
            throw new SqlWriteDependencyException("No reviewed movement range for selected shipment positions.");
        using(var id=new SqlCommand(MovementIdProofSql,conn,tx))
        using(var cancel=SqlReadCancellation.Register(id,token))
            if(id.ExecuteScalar() is not null)
                throw new SqlWriteDependencyException("No exact native movement identity.");
        using(var shape=new SqlCommand(NativeShapeSql,conn,tx))
        using(var cancel=SqlReadCancellation.Register(shape,token))
            if(!Equals(shape.ExecuteScalar(),1))
                throw new SqlWriteDependencyException("The native shipment line shape or its generated receipt is not reviewed.");
        return new(draft,movements);
    }

    internal static bool RequiredAdaptersEnabled(SqlConnection conn,SqlTransaction tx)
    {
        // Adding a draft row must not strand it in an otherwise uneditable draft.
        if(!SqlShipmentDraftRemovalRanges.RequiredAdaptersEnabled(conn,tx))return false;
        using var cmd=new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
              AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
            """,conn,tx);
        cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar())==1;
    }

    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)
    {
        try{_=Require(conn,tx);return true;}
        catch(SqlWriteDependencyException){return false;}
    }
}
