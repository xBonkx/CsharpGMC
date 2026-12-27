using System.Data;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static class OwnedMixedLinkedQuantityChecks
{
    internal sealed record Target(Guid Epoch,int Document,int FixedStage,int RestStage,int CopiedRoot,int PlainRoot,int RestCopy);
    internal static int Run(string path,Func<EstimateView,string,string,int>? addressedPurchase=null)
    {
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));
        var m=manifest.RootElement;
        string S(string key)=>m.GetProperty(key).GetString()??"";
        var section=m.GetProperty("MixedQuantity");
        int I(string name)=>section.GetProperty(name).GetInt32();
        var nonce=S("Nonce");var epoch=S("Epoch");var instance=S("Instance");var server=S("ServerIdentity");var database=S("Database");
        if(S("FixtureProfile")!=(addressedPurchase is null?"strict-mixed-linked-quantity-v1":"strict-linked-addressed-purchase-v1")||S("Status")!="PASS"||
            !Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z")||!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||
            database!="GmcSmetaPilot_SqlConcur_"+nonce[..12]||string.IsNullOrWhiteSpace(server)||
            !Guid.TryParseExact(epoch,"N",out var eg)||eg==Guid.Empty||eg.ToString("N")!=epoch||
            !Guid.TryParse(S("DatabaseGuid"),out var dg)||dg==Guid.Empty)
            throw new InvalidDataException("A fresh strict mixed linked quantity LocalDB manifest is required.");
        var t=new Target(eg,I("Document"),I("FixedStage"),I("RestStage"),I("CopiedRoot"),I("PlainRoot"),I("RestCopy"));
        if(new[]{t.Document,t.FixedStage,t.RestStage}.Distinct().Count()!=3||
            new[]{t.CopiedRoot,t.PlainRoot,t.RestCopy}.Distinct().Count()!=3||
            new[]{t.Document,t.FixedStage,t.RestStage,t.CopiedRoot,t.PlainRoot,t.RestCopy}.Min()<=0)
            throw new InvalidDataException("Invalid mixed fixture identity.");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\"+instance,InitialCatalog=database,
            IntegratedSecurity=true,Encrypt=false,Pooling=false,ConnectRetryCount=0,Enlist=false}.ConnectionString;
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var kinds=SqlWriteProtocolAdmission.Fixture32Kinds.Append(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind)
                .Append(SqlSectionCreateCommand.FixtureKind);
            if(cp.Cursor.ProtocolEpoch!=eg||cp.Cursor.IsPartial||cp.HistoryLost||!cp.EnabledKinds.SetEquals(kinds)||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default))
                throw new InvalidOperationException("Unexpected guard/checkpoint for mixed native run.");
            using(var guards=new SqlCommand("SELECT CASE WHEN ("+SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+") THEN 1 ELSE 0 END",conn,tx))
                if(!Equals(guards.ExecuteScalar(),1))throw new InvalidOperationException("Incomplete native strict guard coverage.");
            using var check=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts p
                JOIN dbo.systems s ON s.contract_id=p.id
                JOIN dbo.positions a ON a.id=@a AND a.system_id=s.id AND a.name=N'Row 1' AND a.[order]=1 AND a.qty=2 AND a.price=17.5
                JOIN dbo.positions b ON b.id=@b AND b.system_id=s.id AND b.name=N'Row 2' AND b.[order]=2 AND b.qty=2 AND b.price=17.5
                JOIN dbo.contracts f ON f.id=@fixed AND f.stage_of=p.id AND f.stage_rest=0 AND f.locked=1 AND f.stage_sum=100
                JOIN dbo.contracts r ON r.id=@rest AND r.stage_of=p.id AND r.stage_rest=1 AND r.locked=0 AND r.stage_sum IS NULL AND r.smr_mode=N'systems'
                JOIN dbo.systems rs ON rs.contract_id=r.id AND rs.stage_sys_src=s.id
                JOIN dbo.positions c ON c.id=@copy AND c.stage_src=a.id AND c.system_id=rs.id AND c.qty=2 AND c.price=17.5
                WHERE p.id=@parent AND p.number=N'R66 isolated draft 0' AND p.kind=N'kp' AND p.locked=0 AND p.stage_of IS NULL
                    AND p.company_id=f.company_id AND p.company_id=r.company_id AND s.stage_sys_src IS NULL
                    AND (SELECT COUNT(*) FROM dbo.positions WHERE stage_src IN (@a,@b,@copy))=1
                    AND NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations)
                    AND @@SERVERNAME=@server AND (SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())=@guid;
                """,conn,tx);
            foreach(var (key,id) in new[]{("@a",t.CopiedRoot),("@b",t.PlainRoot),("@copy",t.RestCopy),("@fixed",t.FixedStage),("@rest",t.RestStage),("@parent",t.Document)})
                check.Parameters.Add(key,SqlDbType.BigInt).Value=id;
            check.Parameters.Add("@server",SqlDbType.NVarChar,128).Value=server;check.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=dg;
            if(!Equals(check.ExecuteScalar(),1L))throw new InvalidOperationException("Manifest/physical DB identity or topology mismatch.");
            if(addressedPurchase is not null)
            {
                if(!SqlCatalogPurchaseSource.CanSeek(conn,tx,default))
                    throw new InvalidOperationException("Reviewed native position ranges required; no writes.");
                using var price=new SqlCommand("""
                    SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                    WHERE s.contract_id=@doc AND p.[order]=31 AND p.name=N'Row 31' AND p.purchase_price=7.25
                        AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.catalog_item_id IS NULL
                        AND NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id OR c.stage_src=p.id)
                        AND NOT EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id)
                        AND (SELECT COUNT(*) FROM dbo.positions z WHERE z.system_id=s.id)=2500
                        AND (SELECT COUNT(*) FROM dbo.positions z WHERE z.system_id=s.id AND z.purchase_price IS NOT NULL)=1;
                    """,conn,tx);
                price.Parameters.Add("@doc",SqlDbType.BigInt).Value=t.Document;
                if(!Equals(price.ExecuteScalar(),1L))throw new InvalidOperationException("Missing pristine addressed fixture price.");
            }
            tx.Commit();
        }
        var dir=Path.GetDirectoryName(Path.GetFullPath(path))!;
        using var marker=new FileStream(Path.Combine(dir,(addressedPurchase is null?"mixed-qty-":"addressed-purchase-")+nonce+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        marker.Flush(true); // even an unknown outcome is never replayed
        var output=Directory.CreateDirectory(Path.Combine(dir,(addressedPurchase is null?"mixed-qty-wpf-":"addressed-purchase-wpf-")+Guid.NewGuid().ToString("N"))).FullName;
        void Set(string key,string value)=>Environment.SetEnvironmentVariable(key,value);
        Set("GMC_SMETA_SQL_CONNECTION",cs);Set("GMC_S01_TAB_NONCE",nonce);Set("GMC_S01_TAB_EPOCH",epoch);
        Set("GMC_S01_TAB_OUTPUT",output);Set("GMC_S01_TAB_ONLY","Estimate");Set("GMC_S01_TAB_DOCUMENT_INDEX","0");
        Set("GMC_S01_STRICT_META_REV","1");Set("GMC_SMETA_NO_UPDATE","1");Set("GMC_SMETA_AUTO_RESTART","0");
        Set("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
        var prior=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            EstimateUiSettings.CheckProfileDirectory=output;
            return OwnedS01TabChecks.Run(page=>{
                GridEditInteraction.Install();
                // The shared tab harness intentionally shows an inactive read-only shell.
                // Activate its own isolated window before checking real editor keyboard focus.
                var window=Window.GetWindow(page)??throw new InvalidOperationException("Mounted WPF owner missing.");
                window.Activate();window.UpdateLayout();
                if(addressedPurchase is not null)
                {
                    if(addressedPurchase(page,cs,nonce)!=0)throw new InvalidOperationException("Native addressed purchase run incomplete.");
                }
                else if(RuntimeLinkedHeldInputChecks.RunQuantities(page,cs,nonce,t.Document,true,true,t)!=0)
                    throw new InvalidOperationException("Native mixed held input refused.");
            });
        }
        finally{EstimateUiSettings.CheckProfileDirectory=prior;}
    }
}
