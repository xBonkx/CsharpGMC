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
    // Naturally matching independent KP rows from the reviewed local test
    // backup, no rate/formula/identity seed required. Explicit fresh deployment.
    private sealed record NaturalFixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,
        int Source,int Target,int SourceObject,int TargetObject,int SourcePositions,int TargetPositions,
        int Donor,int Recipient,long SourceSystem,long TargetSystem,double SourceQuantity,double TargetQuantity,
        double SourceCost,double SourceSell,double TargetCost,double TargetSell,string Name,string Unit,
        string SourceFormulas,string TargetFormulas,string Mode="work",double? SourcePrice=null,double? TargetPrice=null);
    private static NaturalFixture? _natural;
    private static bool NaturalTransfer=>_natural is not null;
    private static bool WorkTransfer=>_natural?.Mode=="work";
    private static bool SaleTransfer=>_natural?.Mode=="sale";

    private static void RequireNaturalTarget(string path,string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(!Retained&&Path.IsPathFullyQualified(path)&&!path.StartsWith("\\\\",StringComparison.Ordinal)&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1",
            "absolute local natural rate manifest and isolated desktop required");
        var f=JsonSerializer.Deserialize<NaturalFixture>(File.ReadAllText(path))??throw new InvalidDataException("Missing natural rate manifest");
        Need((f.Mode=="work"&&Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_RateWork_[0-9a-f]{12}\z")||
            f is {Mode:"sale",SourcePrice:399,TargetPrice:450}&&Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_RateSale_[0-9a-f]{12}\z"))&&
            f.Database==catalog&&f.DatabaseGuid==guid&&guid!=Guid.Empty&&f.Epoch==epoch&&epoch!=Guid.Empty&&
            f.Deployment==deployment&&Guid.TryParseExact(deployment,"N",out var deployed)&&deployed!=Guid.Empty&&
            deployed.ToString("N")==deployment&&document==f.Target&&(_natural is null||_natural==f)&&
            f is {Source:6,Target:20070,SourceObject:3,TargetObject:10020,SourcePositions:30,TargetPositions:13,
                Donor:3241,Recipient:58653,SourceSystem:307,TargetSystem:32769,SourceQuantity:35,TargetQuantity:25,
                SourceCost:600,SourceSell:798,TargetCost:500,TargetSell:650,SourceFormulas:"",TargetFormulas:"{}"}&&
            !string.IsNullOrWhiteSpace(f.Name)&&!string.IsNullOrWhiteSpace(f.Unit),"fresh exact reviewed natural rate transfer required");
        _natural=f;
    }

    private static void RequireNaturalOriginal(SqlLinkedFinancialGraph.Snapshot source,SqlLinkedFinancialGraph.Snapshot target,EstimateDocument dto)
    {
        var f=_natural!;
        void Row(SqlLinkedFinancialGraph.Snapshot graph,int id,long system,double qty,string formulas,double workCost,double workSell,double? price)
        {
            SqlWriteValue Cell(string field)=>graph.Cells[new(SqlWriteEntity.Position,id,field)];
            Need(Cell("name").MatchesNative(f.Name)&&Cell("unit").MatchesNative(f.Unit)&&Cell("system_id").MatchesNative(system)&&
                Cell("qty").MatchesNative(qty)&&Cell("formulas").MatchesNative(formulas)&&Cell("parent_id").MatchesNative(null)&&
                Cell("stage_src").MatchesNative(null)&&Cell("out_of_kp").MatchesNative(false)&&
                Cell("work_cost").MatchesNative(workCost)&&Cell("work_sell").MatchesNative(workSell)&&
                (!SaleTransfer||Cell("price").MatchesNative(price)),"natural pair native identity or collateral rate differs");
        }
        Row(source,f.Donor,f.SourceSystem,f.SourceQuantity,f.SourceFormulas,f.SourceCost,f.SourceSell,f.SourcePrice);
        Row(target,f.Recipient,f.TargetSystem,f.TargetQuantity,f.TargetFormulas,f.TargetCost,f.TargetSell,f.TargetPrice);
        // Sum-mode document total does not change just because two separate
        // per-position work rates change. Existing footer is part of the proof.
        Need(dto.SmrMode=="sum"&&source.Cells[new(SqlWriteEntity.Contract,f.Source,"smr_mode")].MatchesNative("sum"),
            "natural pair must remain independent sum-mode documents");
        if(SaleTransfer)Need(!dto.VatTop&&dto.Form==""&&dto.VatRate==22m&&dto.Totals.DiscountPercent==0m&&dto.Totals.DiscountAmount==0m,
            "natural sale fixture must retain included VAT and no discount");
    }

    private static bool NaturalOriginalPreview(SqlServerRateTransfer.OwnedOriginal original)
    {
        var f=_natural!;
        return original.Rows[f.Donor] is { } donor&&original.Rows[f.Recipient] is { } target&&
            donor.WorkCost==f.SourceCost&&donor.WorkSell==f.SourceSell&&donor.Formulas==f.SourceFormulas&&
            target.WorkCost==f.TargetCost&&target.WorkSell==f.TargetSell&&target.Formulas==f.TargetFormulas&&
            (!SaleTransfer||original.HasOwnedCustomerPriceFormulaPair(f.Donor,f.Recipient)&&!original.HasTargetRateFormula(f.Recipient,RateFields.Price)&&
                donor.Price==f.SourcePrice&&target.Price==f.TargetPrice);
    }

    private static string ReadNaturalProof(SqlConnection conn,SqlTransaction tx)
    {
        var f=_natural!;
        using var cmd=new SqlCommand(RawCollateralSql,conn,tx);
        cmd.Parameters.AddWithValue("@source",f.Source);cmd.Parameters.AddWithValue("@target",f.Target);
        using var reader=cmd.ExecuteReader();
        var proof=ReadRawCollateral(reader,f.Recipient,WorkTransfer ? ["work_cost","work_sell"] : ["price"]);
        Need(!reader.NextResult(),"unexpected natural rate collateral proof set");
        return proof;
    }

    private static bool SaleTotalsMatch(EstimateDocument baseline,EstimateDocument current,bool applied)
    {
        var f=_natural!;
        var before=baseline.Totals;
        // Both actual quantities and prices are exact integers in this
        // fixture; the existing included-VAT rule applies to the new total.
        decimal delta=applied?(decimal)f.TargetQuantity*((decimal)f.SourcePrice!.Value-(decimal)f.TargetPrice!.Value):0m;
        decimal total=before.Total+delta;
        return current.Totals==(before with {Materials=before.Materials+delta,Net=before.Net+delta,Total=total,
            Vat=Money.VatIncluded(total,before.VatRate)});
    }
}
