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
    private sealed record WorkFixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,
        int Source,int Target,int SourceObject,int TargetObject,int SourcePositions,int TargetPositions,
        int Donor,int Recipient,long SourceSystem,long TargetSystem,double SourceQuantity,double TargetQuantity,
        double SourceCost,double SourceSell,double TargetCost,double TargetSell,string Name,string Unit,
        string SourceFormulas,string TargetFormulas);
    private static WorkFixture? _work;
    private static bool WorkTransfer=>_work is not null;

    private static void RequireWorkTarget(string path,string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(!Retained&&Path.IsPathFullyQualified(path)&&!path.StartsWith("\\\\",StringComparison.Ordinal)&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1",
            "absolute local work manifest and isolated desktop required");
        var f=JsonSerializer.Deserialize<WorkFixture>(File.ReadAllText(path))??throw new InvalidDataException("Missing work rate manifest");
        Need(Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_RateWork_[0-9a-f]{12}\z")&&
            f.Database==catalog&&f.DatabaseGuid==guid&&guid!=Guid.Empty&&f.Epoch==epoch&&epoch!=Guid.Empty&&
            f.Deployment==deployment&&Guid.TryParseExact(deployment,"N",out var deployed)&&deployed!=Guid.Empty&&
            deployed.ToString("N")==deployment&&document==f.Target&&(_work is null||_work==f)&&
            f is {Source:6,Target:20070,SourceObject:3,TargetObject:10020,SourcePositions:30,TargetPositions:13,
                Donor:3241,Recipient:58653,SourceSystem:307,TargetSystem:32769,SourceQuantity:35,TargetQuantity:25,
                SourceCost:600,SourceSell:798,TargetCost:500,TargetSell:650,SourceFormulas:"",TargetFormulas:"{}"}&&
            !string.IsNullOrWhiteSpace(f.Name)&&!string.IsNullOrWhiteSpace(f.Unit),"fresh exact reviewed paired work transfer required");
        _work=f;
    }

    private static void RequireWorkOriginal(SqlLinkedFinancialGraph.Snapshot source,SqlLinkedFinancialGraph.Snapshot target,EstimateDocument dto)
    {
        var f=_work!;
        void Row(SqlLinkedFinancialGraph.Snapshot graph,int id,long system,double qty,string formulas)
        {
            SqlWriteValue Cell(string field)=>graph.Cells[new(SqlWriteEntity.Position,id,field)];
            Need(Cell("name").MatchesNative(f.Name)&&Cell("unit").MatchesNative(f.Unit)&&Cell("system_id").MatchesNative(system)&&
                Cell("qty").MatchesNative(qty)&&Cell("formulas").MatchesNative(formulas)&&Cell("parent_id").MatchesNative(null)&&
                Cell("stage_src").MatchesNative(null)&&Cell("out_of_kp").MatchesNative(false),"work pair native identity differs");
        }
        Row(source,f.Donor,f.SourceSystem,f.SourceQuantity,f.SourceFormulas);
        Row(target,f.Recipient,f.TargetSystem,f.TargetQuantity,f.TargetFormulas);
        // Sum-mode document total does not change just because two separate
        // per-position work rates change. Existing footer is part of the proof.
        Need(dto.SmrMode=="sum"&&source.Cells[new(SqlWriteEntity.Contract,f.Source,"smr_mode")].MatchesNative("sum"),
            "work pair must remain independent sum-mode documents");
    }

    private static bool WorkOriginalPreview(SqlServerRateTransfer.OwnedOriginal original)
    {
        var f=_work!;
        return original.Rows[f.Donor] is { } donor&&original.Rows[f.Recipient] is { } target&&
            donor.WorkCost==f.SourceCost&&donor.WorkSell==f.SourceSell&&donor.Formulas==f.SourceFormulas&&
            target.WorkCost==f.TargetCost&&target.WorkSell==f.TargetSell&&target.Formulas==f.TargetFormulas;
    }

    private static string ReadWorkProof(SqlConnection conn,SqlTransaction tx)
    {
        var f=_work!;
        using var cmd=new SqlCommand(RawCollateralSql,conn,tx);
        cmd.Parameters.AddWithValue("@source",f.Source);cmd.Parameters.AddWithValue("@target",f.Target);
        using var reader=cmd.ExecuteReader();
        var proof=ReadRawCollateral(reader,f.Recipient,"work_cost","work_sell");
        Need(!reader.NextResult(),"unexpected work collateral proof set");
        return proof;
    }
}
