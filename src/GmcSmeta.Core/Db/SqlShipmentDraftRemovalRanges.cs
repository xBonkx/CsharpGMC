using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Explicit opt-in only: prove native seek ranges for one draft and the
// empty attached movement range. Missing/Incompatible indexes never scan.
internal static class SqlShipmentDraftRemovalRanges
{
    internal static readonly IReadOnlyList<(string Table,string Key)> Ranges=Array.AsReadOnly(
        new (string,string)[]{("shipment_lines","shipment_id"),("movements","shipment_id")});
    internal static readonly string RangeProofSql=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(Ranges);
    private static readonly string PrimaryProofSql=SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
        new (string,string,int,bool)[]{
            ("shipments","id",127,true),("objects","id",127,true),("positions","id",127,true),
            ("systems","id",127,true),("contracts","id",127,true),("shipment_lines","id",127,true)});
    internal sealed record Indexes(string Lines,string Movements);
    internal static string CreateSql(int slot)=>SqlCatalogPurchaseIndexes.CreateShipmentDraftRemovalRangeSql(slot);
    internal static bool Ensure(SqlConnection conn,SqlTransaction tx)=>
        SqlAdministrativeLeadingRanges.Ensure(conn,tx,Ranges.Count,RangeProofSql,CreateSql);

    internal static Indexes Require(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        var ranges=SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeProofSql,token);
        if(!ranges.TryGetValue(1,out var lines)||!ranges.TryGetValue(2,out var movements))
            throw new SqlWriteDependencyException("Нет проверенных индексов состава и движений ведомости.");
        using var primary=new SqlCommand(PrimaryProofSql,conn,tx);
        using var registration=SqlReadCancellation.Register(primary,token);
        if(primary.ExecuteScalar() is not null)
            throw new SqlWriteDependencyException("Нет проверенных ключей владельцев строк ведомости.");
        // No incoming cascade or SET NULL/DEFAULT may turn a draft-line
        // removal into an unreviewed mutation outside this shipment.
        using var cascade=new SqlCommand("""
            SELECT TOP(1) 1 FROM sys.foreign_keys
            WHERE referenced_object_id=OBJECT_ID(N'dbo.shipment_lines',N'U')
                AND delete_referential_action<>0;
            """,conn,tx);
        using var cancel=SqlReadCancellation.Register(cascade,token);
        if(cascade.ExecuteScalar() is not null)
            throw new SqlWriteDependencyException("У строк ведомости есть неподтверждённое каскадное удаление.");
        return new(lines,movements);
    }

    internal static bool RequiredAdaptersEnabled(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
                AND ((DATALENGTH(kind)=DATALENGTH(@header) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@header)) OR
                    (DATALENGTH(kind)=DATALENGTH(@delete) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@delete)));
            """,conn,tx);
        cmd.Parameters.Add("@header",SqlDbType.NVarChar,64).Value=SqlServerShipments.OwnedShipmentHeader.FixtureKind;
        cmd.Parameters.Add("@delete",SqlDbType.NVarChar,64).Value=SqlServerShipments.OwnedShipmentDelete.FixtureKind;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar())==2;
    }

    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)
    {
        try { _=Require(conn,tx); return true; }
        catch(SqlWriteDependencyException) { return false; }
    }
}
