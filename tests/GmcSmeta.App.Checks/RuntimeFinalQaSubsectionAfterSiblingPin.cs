using System.IO;
using System.Text.Json;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaPositionTransferChecks
{
    private const string AfterSiblingRoot=@"D:\GMC-S01-Dot-Cache-20261226\subsection-after-sibling-fixture-604c8f19a2be";
    private const string AfterSiblingDatabase="GmcSmetaPilot_Test_Dot_SubsectionAfterSibling_604c8f19a2be";
    private static readonly Guid AfterSiblingGuid=Guid.Parse("02bbab78-df60-4dcc-8ee6-876382eaaaef");
    private const string AfterSiblingBackup="77037B2893060389DDC8CAEB0C584305150EB3DEBB5D7835DB281369E6EC6EFA";
    private static MoveFixture? afterSiblingFixture;
    private static MoveFixture AfterSiblingTarget=>afterSiblingFixture??throw new InvalidOperationException("Exact after-sibling fixture not admitted");
    private static string AfterSiblingAttempt=>Path.Combine(AfterSiblingRoot,"after-sibling-attempt.json");

    private static void RequireAfterSiblingTarget(string path,string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            Path.IsPathFullyQualified(path)&&Path.GetFullPath(path)==Path.Combine(AfterSiblingRoot,"approved-target.json")&&
            Environment.MachineName=="WIN-03810OJ4GLM"&&!File.Exists(AfterSiblingAttempt),"exact fresh after-sibling copy required");
        static string Text(JsonElement e,string key)=>e.GetProperty(key).GetString()??"";
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));var m=manifest.RootElement;
        Need(Text(m,"Database")==AfterSiblingDatabase&&Guid.Parse(Text(m,"DatabaseGuid"))==AfterSiblingGuid&&
            Text(m,"Server")==Environment.MachineName&&Text(m,"EvidenceDirectory")==Path.Combine(AfterSiblingRoot,"runtime-evidence"),"wrong after-sibling manifest");
        using var restore=JsonDocument.Parse(File.ReadAllText(Path.Combine(AfterSiblingRoot,"restore-proof.json")));var r=restore.RootElement;
        Need(Text(r,"Database")==AfterSiblingDatabase&&Guid.Parse(Text(r,"DatabaseGuid"))==AfterSiblingGuid&&
            Text(r,"BackupSha256")==AfterSiblingBackup&&r.GetProperty("Pristine").GetBoolean()&&r.GetProperty("NoReplace").GetBoolean(),"wrong exact after-sibling restore");
        using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(AfterSiblingRoot,"runtime-evidence","installation-status.json")));var i=installed.RootElement;
        Need(Text(i,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(i,"Database")==AfterSiblingDatabase&&
            Guid.Parse(Text(i,"DatabaseGuid"))==AfterSiblingGuid&&i.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong after-sibling runtime");
        var target=new MoveFixture(AfterSiblingDatabase,AfterSiblingGuid,Text(i,"Deployment"),Guid.Parse(Text(i,"Epoch")));
        Need(target.Epoch!=Guid.Empty&&Guid.TryParseExact(target.Deployment,"N",out var owner)&&owner!=Guid.Empty&&
            owner.ToString("N")==target.Deployment&&catalog==target.Database&&guid==target.DatabaseGuid&&
            deployment==target.Deployment&&epoch==target.Epoch&&document==30072&&(afterSiblingFixture is null||afterSiblingFixture==target),
            "wrong exact native after-sibling runtime identity");
        using var post=JsonDocument.Parse(File.ReadAllText(Path.Combine(AfterSiblingRoot,"native-whole-graph-post-activation-J0.json")));var p=post.RootElement;
        Need(Guid.Parse(Text(p,"DatabaseGuid"))==guid&&Text(p,"Deployment")==deployment&&Guid.Parse(Text(p,"Epoch"))==epoch&&
            p.GetProperty("Journal").GetInt64()==0&&p.GetProperty("Matched").GetInt32()==40&&p.GetProperty("TableCount").GetInt32()==40&&
            p.GetProperty("Rows").GetDecimal()==72711m,"missing independent exact native J0 proof");
        afterSiblingFixture=target;
    }
}
