using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaRateTransferChecks
{
    // Explicit, freshly isolated identity + physical pair, never reuse the
    // original hard-coded sale fixture or accept arbitrary connection input.
    internal const string RetainedManifestFlag="GMC_INPUT_RATE_RETAINED_MANIFEST";
    private sealed record RetainedFixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,
        int Source,int Target,int SourceObject,int TargetObject,int SourcePositions,int TargetPositions,
        int Donor,int Recipient,long SourceSystem,long TargetSystem,double SourceQuantity,double TargetQuantity,
        double SourcePrice,string Name,string Unit,long SourceProcurement,long? TargetProcurement,
        long SourceSupplier,long? TargetSupplier,string SourceSupplierName,string? TargetSupplierName,
        double? TargetFact,long TargetMovements,double? TargetPrice=null,bool PreserveSuppliers=false,bool TargetProcurementAbsent=false);
    private static RetainedFixture? _retained;

    private static void RequireRetainedTarget(string path,string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(Path.IsPathFullyQualified(path)&&!path.StartsWith("\\\\",StringComparison.Ordinal)&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1",
            "absolute local manifest and isolated desktop required");
        var f=JsonSerializer.Deserialize<RetainedFixture>(File.ReadAllText(path))??throw new InvalidDataException("Missing retained rate manifest");
        Need(!NaturalTransfer&&Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_RateRetained_[0-9a-f]{12}\z")&&
            f.Database==catalog&&f.DatabaseGuid==guid&&guid!=Guid.Empty&&f.Epoch==epoch&&epoch!=Guid.Empty&&
            f.Deployment==deployment&&Guid.TryParseExact(deployment,"N",out var deployed)&&deployed!=Guid.Empty&&
            deployed.ToString("N")==deployment&&document==f.Target&&(_retained is null||_retained==f)&&
            f.Source!=f.Target&&f.SourceObject!=f.TargetObject&&f.Donor!=f.Recipient&&f.SourceSystem!=f.TargetSystem&&
            f.SourceProcurement!=f.TargetProcurement&&f.SourceSupplier!=f.TargetSupplier&&
            new long[]{f.Source,f.Target,f.SourceObject,f.TargetObject,f.Donor,f.Recipient,f.SourceSystem,f.TargetSystem,
                f.SourceProcurement,f.SourceSupplier,f.SourcePositions,f.TargetPositions}.Min()>0&&
            (long)f.SourcePositions+f.TargetPositions<=5000&&double.IsFinite(f.SourcePrice)&&f.SourcePrice>0&&
            (double)Money.FromDouble(f.SourcePrice)==f.SourcePrice&&
            (f.PreserveSuppliers?f.TargetPrice is double old&&double.IsFinite(old)&&old>=0&&old!=f.SourcePrice&&
                (double)Money.FromDouble(old)==old:f.TargetPrice is null)&&
            double.IsFinite(f.SourceQuantity)&&double.IsFinite(f.TargetQuantity)&&f.SourceQuantity>0&&f.TargetQuantity>0&&
            !string.IsNullOrWhiteSpace(f.Name)&&!string.IsNullOrWhiteSpace(f.Unit)&&
            !string.IsNullOrWhiteSpace(f.SourceSupplierName)&&
            (f.TargetProcurementAbsent?f.PreserveSuppliers&&f.TargetProcurement is null&&f.TargetSupplier is null&&
                f.TargetSupplierName is null&&f.TargetFact is null&&f.TargetMovements==0:
                f.TargetProcurement is >0&&f.TargetSupplier is >0&&!string.IsNullOrWhiteSpace(f.TargetSupplierName)&&
                f.SourceSupplierName!=f.TargetSupplierName&&f.TargetFact is double fact&&double.IsFinite(fact)&&fact>=0&&f.TargetMovements>0),
            "fresh reviewed supplier-retaining scenario required");
        _retained=f;
    }

    private static void RequireRetainedOriginal(SqlLinkedFinancialGraph.Snapshot source,SqlLinkedFinancialGraph.Snapshot target)
    {
        var f=_retained!;
        void Row(SqlLinkedFinancialGraph.Snapshot graph,int id,long system,double qty,double? plan)
        {
            SqlWriteValue Cell(string field)=>graph.Cells[new(SqlWriteEntity.Position,id,field)];
            Need(Cell("name").MatchesNative(f.Name)&&Cell("unit").MatchesNative(f.Unit)&&Cell("system_id").MatchesNative(system)&&
                Cell("qty").MatchesNative(qty)&&Cell("purchase_price").MatchesNative(plan)&&
                Cell("formulas").Value is (null or "")&&Cell("parent_id").MatchesNative(null)&&Cell("stage_src").MatchesNative(null)&&
                Cell("out_of_kp").MatchesNative(false),"manifest physical row or original native price differs");
        }
        Row(source,f.Donor,f.SourceSystem,f.SourceQuantity,f.SourcePrice);Row(target,f.Recipient,f.TargetSystem,f.TargetQuantity,f.TargetPrice);
    }

    private const string RawCollateralSql="""
            DECLARE @positions TABLE(id bigint PRIMARY KEY);
            INSERT @positions SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id IN (@source,@target);
            SELECT c.* FROM dbo.contracts c WHERE c.id IN (@source,@target) ORDER BY c.id;
            SELECT s.* FROM dbo.systems s WHERE s.contract_id IN (@source,@target) ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN @positions x ON x.id=p.id ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN @positions x ON x.id=pr.position_id ORDER BY pr.id;
            SELECT m.* FROM dbo.movements m JOIN @positions x ON x.id=m.position_id ORDER BY m.id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN @positions x ON x.id=sl.position_id ORDER BY sl.id;
            SELECT v.* FROM dbo.suppliers v WHERE EXISTS(SELECT 1 FROM dbo.procurement pr JOIN @positions x ON x.id=pr.position_id WHERE pr.supplier_id=v.id) ORDER BY v.id;
            """;

    // One canonical raw native witness for both transfer paths. All rows and
    // fields are attested except the explicitly transferred recipient cells.
    private static string ReadRawCollateral(SqlDataReader r,int recipient,params string[] changedFields)=>
        SqlWriteFingerprint.ComputeEvidence(w=>
        {
            for(int set=0;set<7;set++)
            {
                w.Write(set);w.Write(r.FieldCount);
                while(r.Read())
                {
                    w.Write(true);
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        w.Write(r.GetName(i));
                        if(set==2&&SqlInteger.ReadInt64(r,r.GetOrdinal("id"))==recipient&&changedFields.Contains(r.GetName(i)))continue;
                        SqlNativeValueWitness.WriteEvidence(w,r,i);
                    }
                }
                w.Write(false);
                if(set<6)Need(r.NextResult(),"missing exact raw collateral result set");
            }
        });

    // All raw values outside the single price cell must survive, including
    // purchase identity/timestamp/fact/notes and all linked movement/issue rows.
    // Use the canonical native witness encoder (not rounded DTOs or JSON FLOAT).
    private static string ReadRetainedProof(SqlConnection conn,SqlTransaction tx)
    {
        var f=_retained!;
        using var cmd=new SqlCommand(RawCollateralSql+"""

            SELECT pr.position_id,pr.id,pr.supplier_id,v.name,pr.cost_price,(SELECT COUNT_BIG(*) FROM dbo.movements m WHERE m.position_id=pr.position_id)
              FROM dbo.procurement pr LEFT JOIN dbo.suppliers v ON v.id=pr.supplier_id WHERE pr.position_id IN (@donor,@recipient) ORDER BY pr.position_id;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id=@recipient),
                (SELECT COUNT_BIG(*) FROM dbo.movements WHERE position_id=@recipient),
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE position_id=@recipient);
            """,conn,tx);
        foreach(var (name,id) in new[]{("@source",f.Source),("@target",f.Target),("@donor",f.Donor),("@recipient",f.Recipient)})
            cmd.Parameters.AddWithValue(name,id);
        using var r=cmd.ExecuteReader();
        var proof=ReadRawCollateral(r,f.Recipient,"purchase_price");
        Need(r.NextResult(),"missing exact retained supplier proof");
        var seen=new HashSet<long>();
        while(r.Read())
        {
            long id=SqlInteger.ReadInt64(r,0);bool donor=id==f.Donor;
            Need((donor||!f.TargetProcurementAbsent&&id==f.Recipient)&&seen.Add(id)&&SqlInteger.ReadInt64(r,1)==(donor?f.SourceProcurement:f.TargetProcurement)&&
                SqlInteger.ReadInt64(r,2)==(donor?f.SourceSupplier:f.TargetSupplier)&&r.GetString(3)==(donor?f.SourceSupplierName:f.TargetSupplierName)&&
                (donor||!r.IsDBNull(4)&&SqlWriteValue.From(r.GetValue(4)).MatchesNative(f.TargetFact)&&r.GetInt64(5)==f.TargetMovements),
                "exact native supplier/fact/movement identity differs");
        }
        Need(seen.SetEquals(f.TargetProcurementAbsent?new long[]{f.Donor}:new long[]{f.Donor,f.Recipient})&&r.NextResult()&&r.Read()&&
            r.GetInt64(0)==(f.TargetProcurementAbsent?0L:1L)&&r.GetInt64(1)==f.TargetMovements&&
            (!f.TargetProcurementAbsent||r.GetInt64(2)==0)&&!r.Read()&&!r.NextResult(),"exact retained purchase or native procurement/movement/issue absence required");
        return proof;
    }
}
