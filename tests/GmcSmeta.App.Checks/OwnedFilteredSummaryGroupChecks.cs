using System.Data;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The ordinary runtime installer intentionally forbids LocalDB. Use the
// existing strict owned startup and the deliberately distinct fresh Pilot
// fixture instead; no runtime installation, provenance or guard override.
internal static class OwnedFilteredSummaryGroupChecks
{
    internal static int Run(string manifestPath)
    {
        using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
        string Get(string name)=>manifest.RootElement.GetProperty(name).GetString()??"";
        var nonce=Get("Nonce");var epoch=Get("Epoch");var instance=Get("Instance");var server=Get("ServerIdentity");
        if(Get("FixtureProfile")!="strict-filtered-summary-work-v3"||Get("Status")!="PASS"||
            !Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z")||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||
            !Guid.TryParseExact(epoch,"N",out var eg)||eg==Guid.Empty||eg.ToString("N")!=epoch||
            Get("Database")!="GmcSmetaPilot_SqlConcur_"+nonce[..12]||string.IsNullOrWhiteSpace(server)||
            !Guid.TryParse(Get("DatabaseGuid"),out var dg)||dg==Guid.Empty)
            throw new InvalidDataException("A fresh exact strict filtered work LocalDB manifest is required.");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\"+instance,InitialCatalog=Get("Database"),
            IntegratedSecurity=true,Encrypt=false,Pooling=false,ConnectRetryCount=0,Enlist=false}.ConnectionString;
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);

        var directory=Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        // Reserve this manifest's one write trial before opening the WPF owner.
        // Leave the marker even after failure or timeout; create a fresh
        // fixture for another trial, never replay a possibly committed edit.
        using var attempt=new FileStream(Path.Combine(directory,"filtered-work-attempt-"+nonce+".marker"),
            FileMode.CreateNew,FileAccess.Write,FileShare.None);
        attempt.Flush(flushToDisk:true);
        var output=Directory.CreateDirectory(Path.Combine(directory,
            "filtered-work-wpf-"+Guid.NewGuid().ToString("N"))).FullName;
        void Set(string key,string value)=>Environment.SetEnvironmentVariable(key,value);
        Set("GMC_SMETA_SQL_CONNECTION",cs);Set("GMC_S01_TAB_NONCE",nonce);Set("GMC_S01_TAB_EPOCH",epoch);
        Set("GMC_S01_TAB_OUTPUT",output);Set("GMC_S01_TAB_ONLY","Estimate");Set("GMC_S01_TAB_DOCUMENT_INDEX","0");
        Set("GMC_S01_STRICT_META_REV","1");Set("GMC_SMETA_NO_UPDATE","1");Set("GMC_SMETA_AUTO_RESTART","0");
        Set("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
        var old=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            EstimateUiSettings.CheckProfileDirectory=output;
            return OwnedS01TabChecks.Run(page=>
            {
                // Verify the exact installed/enabled extension set in an
                // authoritative Snapshot, under the retained owned launch.
                // Neither a manifest label nor an empty witness dictionary
                // may substitute for native procurement-absence capability.
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                    var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
                    var expected=SqlWriteProtocolAdmission.Fixture32Kinds
                        .Append(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind)
                        .Append(SqlSectionCreateCommand.FixtureKind)
                        .Append(SqlMaterialSupplierCreateCommand.FixtureKind);
                    if(checkpoint.Cursor.ProtocolEpoch!=eg || checkpoint.Cursor.IsPartial || checkpoint.HistoryLost ||
                        !checkpoint.EnabledKinds.SetEquals(expected) ||
                        !checkpoint.EnabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind) ||
                        !checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind))
                        throw new InvalidOperationException("Strict filtered work fixture lacks the exact native adapter manifest.");
                    Console.WriteLine($"FILTERED_GROUP_ADAPTERS exact=true supplier_create=true count={checkpoint.EnabledKinds.Count}");
                    tx.Commit();
                }
                GridEditInteraction.Install();
                if(RuntimeFilteredSummaryGroupHeldChecks.RunOwned(page,cs,nonce,eg,dg,server)!=0)
                    throw new InvalidOperationException("Filtered Summary owned FIFO check refused.");
            });
        }
        finally{EstimateUiSettings.CheckProfileDirectory=old;}
    }
}
