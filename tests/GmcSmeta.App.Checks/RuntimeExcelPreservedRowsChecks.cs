using System.Data;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// R45.03/R45.05 synthetic functional acceptance, never a historical or
// performance claim. The actual existing quantity-only writer deliberately
// requires no procurement on B. A/C and an independent peer retain actual
// native uncommitted supplier plans, proven bytewise after every receipt.
internal static partial class RuntimeExcelQuantityReviewChecks
{
    private const string PreservedRoot=@"D:\GMC-S01-Dot-Cache-20261226\excel-preserved-fixture-3012a";
    private const string PreservedDatabase="GmcSmetaPilot_Test_Dot_ExcelPreserved_20261230A",PreservedServer="WIN-03810OJ4GLM";
    private const int PreservedOwner=30022,PreservedDocument=40076,PreservedSystem=52992,PreservedPeerOwner=30023,PreservedPeerDocument=40077;
    private const long PreservedA=81366,PreservedB=81367,PreservedC=81368,PreservedP=81369;
    private const string PreservedAName="S01 QA R45 item A 3012A",PreservedBName="S01 QA R45 item B 3012A",PreservedCName="S01 QA R45 item C 3012A",PreservedSection="S01 QA R45 section 3012A",PreservedUnit="\u0448\u0442";
    private const string PreservedSourceSha="396ACAB1453574D079CECE59886445A829EA9E915A90E2D3AE18BF82C0EFBA8E";
    private const string PreservedPName="S01 QA R45 item P 3012A";
    private const long PreservedBCatalog=65282,PreservedPCatalog=65284;
    private const string SubstituteRoot=@"D:\GMC-S01-Dot-Cache-20261226\excel-peer-substitution-fixture-3012c";
    private const string SubstituteDatabase="GmcSmetaPilot_Test_Dot_ExcelPeerSubstitution_20261230C";
    private static readonly Guid SubstituteGuid=Guid.Parse("4B13909F-699C-421B-AE0D-FB47F1783145");
    private static readonly Guid PreservedGuid=Guid.Parse("C54A3181-D13E-4586-AF02-65F2EC65754B");
    private sealed record PreservedCollateral(string ProcHash,string SupplierHash,string CatalogHash,string OldAuditHash,long AuditCount,long OwnAuditCount);
    private static bool ImagesEqual(IReadOnlyDictionary<(string Table,long Id,string Field),SqlWriteValue> a,IReadOnlyDictionary<(string Table,long Id,string Field),SqlWriteValue> b)=>
        a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var value)&&value.Equals(x.Value));
    private static PreservedCollateral ReadPreservedCollateral(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.procurement ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.suppliers ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.catalog_items ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.change_log WHERE contract_id<>@doc OR contract_id IS NULL ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              (SELECT COUNT_BIG(*) FROM dbo.change_log),
              (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@doc AND object_id=@obj AND entity=N'position' AND entity_id=@b AND action=N'excel_qty_scoped'),
              CONVERT(bit,CASE WHEN (SELECT COUNT(*) FROM dbo.procurement WHERE position_id IN(81366,81367,81368,81369))=3 AND
                  EXISTS(SELECT 1 FROM dbo.procurement WHERE id=4661 AND position_id=81366 AND supplier_id=59 AND note=N'QA procurement A') AND
                  EXISTS(SELECT 1 FROM dbo.procurement WHERE id=4662 AND position_id=81368 AND supplier_id=59 AND note=N'QA procurement C') AND
                  EXISTS(SELECT 1 FROM dbo.procurement WHERE id=4663 AND position_id=81369 AND supplier_id=60 AND note=N'QA procurement P') AND
                  NOT EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=81367) AND
                  NOT EXISTS(SELECT 1 FROM dbo.procurement WHERE id IN(4661,4662,4663) AND (source<>N'buy' OR stage<>N'plan' OR order_ref<>N'' OR invoice_ref<>N'' OR paid_date IS NOT NULL OR due_date IS NOT NULL OR cost_price IS NOT NULL OR direct_to_site<>0 OR replacement<>N'')) AND
                  EXISTS(SELECT 1 FROM dbo.suppliers WHERE id=59 AND name=N'S01 QA R45 supplier 3012A') AND
                  EXISTS(SELECT 1 FROM dbo.suppliers WHERE id=60 AND name=N'S01 QA R45 peer supplier 3012A') THEN 1 ELSE 0 END);
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",PreservedDocument);cmd.Parameters.AddWithValue("@obj",PreservedOwner);cmd.Parameters.AddWithValue("@b",PreservedB);
        using var rd=cmd.ExecuteReader();Need(rd.Read()&&rd.GetBoolean(6),"native synthetic supplier/plan shape or selected B changed");
        var result=new PreservedCollateral(rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetString(3),rd.GetInt64(4),rd.GetInt64(5));Need(!rd.Read(),"ambiguous native collateral frame");rd.Close();tx.Commit();return result;
    }
    internal static int RunPreservedRows(string manifestPath,bool peerDelete=false,bool peerSubstitution=false)
    {
        Need(!(peerDelete&&peerSubstitution),"one distinct stale peer scenario required");
        bool peerConflict=peerDelete||peerSubstitution;
        Application? app=null;MainWindow? window=null;string phase="preflight";string? marker=null;var priorProfile=EstimateUiSettings.CheckProfileDirectory;
        using var watch=new System.Threading.Timer(_=>{Console.Error.WriteLine("R45_PRESERVED TIMEOUT phase="+phase+"; inspect exact native journal; never replay");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(180),Timeout.InfiniteTimeSpan);
        try
        {
            string root=peerSubstitution?SubstituteRoot:peerDelete?@"D:\GMC-S01-Dot-Cache-20261226\excel-peer-delete-fixture-3012b":PreservedRoot;
            string database=peerSubstitution?SubstituteDatabase:peerDelete?"GmcSmetaPilot_Test_Dot_ExcelPeerDelete_20261230B":PreservedDatabase;
            string scenario=peerSubstitution?"EXCEL_PEER_SUBSTITUTION":peerDelete?"EXCEL_PEER_DELETE":"EXCEL_PRESERVED";
            var guidPin=Env("GMC_FINALQA_"+scenario+"_GUID");var depPin=Env("GMC_FINALQA_"+scenario+"_DEPLOYMENT");var epochPin=Env("GMC_FINALQA_"+scenario+"_EPOCH");
            // The independently restored C target now has its own exact
            // server-generated GUID; no dynamic or already consumed fixture.
            var deletedGuid=Guid.Parse("6D8443FF-416C-400C-8B42-5BC25D7C9460");
            Guid databaseGuid=peerSubstitution?SubstituteGuid:peerDelete?deletedGuid:PreservedGuid;
            Need(Env("GMC_INPUT_FINAL_QA_"+scenario)=="1"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==PreservedServer&&
                Path.GetFullPath(manifestPath)==Path.Combine(root,"approved-target.json")&&Guid.TryParseExact(guidPin,"N",out var guid)&&guid==databaseGuid&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(depPin)&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(epochPin),"exact isolated synthetic retained Excel copy required");
            marker=Path.Combine(root,peerSubstitution?"excel-peer-substitution-wpf-attempt.json":peerDelete?"excel-peer-delete-wpf-attempt.json":"excel-preserved-wpf-attempt.json");Need(!File.Exists(marker),"consumed Excel retained-row fixture; never replay");
            string Text(JsonElement e,string k)=>e.GetProperty(k).GetString()??"";
            if(peerSubstitution)
            {
                using var restored=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"restore-attempt.json")));
                var r=restored.RootElement;
                Need(Text(r,"Database")==database&&Text(r,"BackupSha256")=="9323CDB0E4A25D1DD2EFC483CD407DE3DD1C26302B2C9BF4E25C6292845B9FAA"&&
                    !r.GetProperty("UseReplace").GetBoolean()&&File.Exists(Path.Combine(root,"native-postseed-proof.log"))&&
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(manifestPath)))=="E2C9F8F9365DC9426B62342B542752F63A9CE1A5837F9422B1335A7B84D46119"&&
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root,"fresh-substitution-pin.json"))))=="E67A691774C2A89F7F4887AA70C80ECD6CDD263DB5AD741FB6709EBDB9202A59",
                    "reviewed original synthetic preinstall restore required; no new seed or reused fixture");
            }
            using var approval=JsonDocument.Parse(File.ReadAllText(manifestPath));var m=approval.RootElement;var cs=Text(m,"ConnectionString");string evidence=Path.Combine(root,"runtime-evidence");
            Need(Text(m,"Server")==PreservedServer&&Text(m,"Database")==database&&Guid.Parse(Text(m,"DatabaseGuid"))==databaseGuid&&Text(m,"EvidenceDirectory")==evidence,"wrong approved fixture target");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence,"installation-status.json")));var st=installed.RootElement;var epoch=Guid.ParseExact(epochPin,"N");
            Need(Text(st,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(st,"Server")==PreservedServer&&Text(st,"Database")==database&&Guid.Parse(Text(st,"DatabaseGuid"))==databaseGuid&&Text(st,"Deployment")==depPin&&Guid.Parse(Text(st,"Epoch"))==epoch&&st.GetProperty("ContractVersion").GetInt32() is (1 or 2)&&st.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong official installation evidence");
            var target=new SqlRuntimeInstallTarget(cs,PreservedServer,database,databaseGuid);using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            using var book=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"workbook-manifest.json")));var b=book.RootElement;var path=Path.Combine(root,"repeat-preserved.xlsx");
            Need(Text(b,"Scenario")== (peerSubstitution?"SYNTHETIC_PEER_SUBSTITUTION_CONFLICT_NOT_HISTORICAL_OR_LATENCY":peerDelete?"SYNTHETIC_PEER_DELETE_CONFLICT_NOT_HISTORICAL_OR_LATENCY":"SYNTHETIC_FUNCTIONAL_ACCEPTANCE_NOT_HISTORICAL_OR_LATENCY")&&Guid.Parse(Text(b,"DatabaseGuid"))==databaseGuid&&Text(b,"File")==path&&Text(b,"Sha256")==PreservedSourceSha&&new FileInfo(path).Length==b.GetProperty("Length").GetInt64()&&
                b.GetProperty("Document").GetInt32()==PreservedDocument&&b.GetProperty("Owner").GetInt32()==PreservedOwner&&b.GetProperty("System").GetInt32()==PreservedSystem&&b.GetProperty("PeerDocument").GetInt32()==PreservedPeerDocument&&b.GetProperty("PeerOwner").GetInt32()==PreservedPeerOwner,"exact frozen workbook binding differs");
            var (fingerprint,parsed)=ExcelWorkbookReader.ReadWithFingerprint(path,default);var block=parsed.Blocks.Single();var sources=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
            Need(fingerprint.Equals(PreservedSourceSha,StringComparison.OrdinalIgnoreCase)&&block is {Sheet:"R45-preserved",Ok:true,HasUnusableFormulaCache:false,HasWork:false,PositionCount:2,MaterialSum:278m}&&block.Warnings.Count==0&&block.Sections.Single().Name==PreservedSection&&sources.Length==2&&
                sources[0] is {SourceRow:3,Name:PreservedAName,Quantity:2m,Price:99m,PurchasePrice:91m,Note:"QA incoming A mismatch",ParentOrdinal:null}&&sources[1] is {SourceRow:4,Name:PreservedBName,Quantity:4m,Price:20m,PurchasePrice:3m,Note:"QA retained B",ParentOrdinal:null}&&sources.All(s=>s.Unit==PreservedUnit&&s.SectionPath==PreservedSection),"frozen workbook parser output not exact A/B, absent C");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,depPin,epoch,default).GetAwaiter().GetResult();var nonce=lease.Nonce;using var strict=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var doc=lease.Documents.Single(d=>d.Id==PreservedDocument);var peer=lease.Documents.Single(d=>d.Id==PreservedPeerDocument);
            Need(nonce==depPin&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial&&JournalCount(cs,nonce)==0&&doc is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null}&&doc.ObjectId==PreservedOwner&&doc.LegalIdentity?.AgreementId is null&&peer.ObjectId==PreservedPeerOwner,"exact ordinary synthetic graph or pristine journal differs");
            var initial=ReadImage(cs,nonce,PreservedDocument,PreservedOwner);var peerInitial=ReadImage(cs,nonce,PreservedPeerDocument,PreservedPeerOwner);var collateral=ReadPreservedCollateral(cs,nonce);
            object? P(long id,string field)=>initial[("p",id,field)].Value;
            Need(initial.Keys.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Order().SequenceEqual(new[]{PreservedA,PreservedB,PreservedC})&&initial.Keys.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().Single()==PreservedSystem&&peerInitial.Keys.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Single()==PreservedP&&
                collateral.AuditCount==27657&&collateral.OwnAuditCount==0&&Equals(P(PreservedA,"qty"),2d)&&Equals(P(PreservedA,"price"),10d)&&Equals(P(PreservedA,"purchase_price"),4d)&&Equals(P(PreservedA,"note"),"QA retained A")&&Equals(P(PreservedB,"qty"),3d)&&Equals(P(PreservedB,"price"),20d)&&Equals(P(PreservedB,"purchase_price"),3d)&&Equals(P(PreservedC,"qty"),5d)&&Equals(P(PreservedC,"price"),7d)&&Equals(P(PreservedC,"note"),"QA omitted C")&&
                new[]{PreservedA,PreservedB,PreservedC}.All(id=>P(id,"parent_id") is null&&P(id,"stage_src") is null&&P(id,"area_manual") is null&&P(id,"work_price") is null&&Equals(P(id,"unit"),PreservedUnit))&&
                Convert.ToInt64(P(PreservedA,"qa_proc"))==1&&Convert.ToInt64(P(PreservedB,"qa_proc"))==0&&Convert.ToInt64(P(PreservedC,"qa_proc"))==1,"exact synthetic native owner values not proven");
            if(peerSubstitution)
            {
                Need(Equals(P(PreservedB,"name"),PreservedBName)&&Convert.ToInt64(P(PreservedB,"catalog_item_id"))==PreservedBCatalog&&
                    peerInitial[("p",PreservedP,"name")].MatchesNative(PreservedPName)&&peerInitial[("p",PreservedP,"unit")].MatchesNative(PreservedUnit)&&
                    peerInitial[("p",PreservedP,"catalog_item_id")].MatchesNative(PreservedPCatalog),"exact old/new independent catalog identity absent");
                using var catalogConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var catalogTx=catalogConn.BeginTransaction(IsolationLevel.Snapshot);
                using var catalog=new SqlCommand("""
                    SELECT id,name,unit,[key] FROM dbo.catalog_items WHERE id IN (65282,65284) ORDER BY id;
                    """,catalogConn,catalogTx);
                using(var rd=catalog.ExecuteReader())
                {
                    Need(rd.Read()&&SqlInteger.ReadInt64(rd,0)==PreservedBCatalog&&rd.GetString(1)==PreservedBName&&rd.GetString(2)==PreservedUnit&&
                        rd.GetString(3)==Catalog.Key(PreservedBName,PreservedUnit)&&rd.Read()&&SqlInteger.ReadInt64(rd,0)==PreservedPCatalog&&
                        rd.GetString(1)==PreservedPName&&rd.GetString(2)==PreservedUnit&&rd.GetString(3)==Catalog.Key(PreservedPName,PreservedUnit)&&!rd.Read(),
                        "existing catalog B/P exact keys absent; no peer substitution");
                }
                catalogTx.Commit();
            }
            string oldExtra=(string)P(PreservedB,"extra_json")!,newExtra=ExcelSourceIdentity.Applied(oldExtra,PreservedBName,4m);
            var json=JsonNode.Parse(oldExtra)!.AsObject();Need(json["src"]!.GetValue<string>()==PreservedBName&&json["excel_source_name"]!.GetValue<string>()==PreservedBName&&json["excel_imported_qty"]!.GetValue<string>()=="3","expected imported quantity baseline absent");
            json["excel_imported_qty"]="4";Need(JsonNode.DeepEquals(json,JsonNode.Parse(newExtra)),"unexpected provenance delta");
            using(var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(attempt,new{databaseGuid, deployment=nonce,epoch,workbook=PreservedSourceSha,started=DateTime.UtcNow});
            var profile=Path.Combine(root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(window,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"synthetic existing KP workspace"),"workspace startup failed");
            window.RetentionOpen(PreservedDocument);var host=Named<ContentControl>(window,"PageHost");Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==PreservedDocument,"actual synthetic existing ordinary KP ready");
            var page=(EstimateView)host.Content;var session=Field<Guid>(page,"_scopedSession");uint thread=GetCurrentThreadId();
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Member(page,name)!).ToArray();
            bool Idle()=>page.CanTransferDocument&&!page.HasUnsettledCacheWrites&&!page.HasCellRecovery&&Member(page,"_serverConflict") is false&&window.IsCurrentEstimatePage(PreservedDocument,PreservedOwner,page);
            bool Visible(bool changed)=>Member(page,"_estimate") is EstimateDocument d&&d.Positions==3&&d.Systems==1&&d.PositionsInOrder.Single(p=>p.Id==PreservedB).Qty==(changed?4m:3m)&&d.PositionsInOrder.Single(p=>p.Id==PreservedA) is {Qty:2m,Price:10m,PurchasePrice:4m,Note:"QA retained A"}&&d.PositionsInOrder.Single(p=>p.Id==PreservedC) is {Qty:5m,Price:7m,PurchasePrice:2m,Note:"QA omitted C"}&&d.Totals.Materials==(changed?135m:115m);
            Need(Idle()&&Visible(false)&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&Member(page,"_scopedFeedKinds") is IReadOnlySet<string> kinds&&kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind),"actual existing native quantity route unavailable");
            // The independent writer prepares the existing typed Del or one-slot
            // Excel replacement against the complete displayed snapshot, not injected SQL.
            SqlWritePreparedCommand? peerPrepared=null;SqlWriteExecutionResult? peerReceipt=null;
            SqlEstimateIdentityOriginal? peerIdentity=null;SqlFinancialGraphOriginal? peerFinancial=null;
            Guid peerSession=Guid.NewGuid();var held=Field<EstimateDocument>(page,"_estimate");var heldCursor=Field<SqlWriteFeedCursor>(page,"_scopedCursor");
            bool ActualComparisonReady()=>typeof(EstimateView).GetMethod("CanOpenSpecificationUpdate",Members)!.Invoke(page,[false]) is true;
            string CommandState()=>"transfer="+page.CanTransferDocument+" idle="+Idle()+" compare="+ActualComparisonReady()+
                " structure="+(Member(page,"_scopedStructureIdentity") is not null)+" identity="+(Member(page,"_scopedEstimateIdentity") is not null)+
                " mode="+Member(page,"_visibleEstimateMode")+" estimateVisible="+Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible+
                " enabled="+page.IsEnabled+" visible="+page.IsVisible+" refresh="+Member(page,"_refreshing")+" cache="+Member(page,"CacheReadOrWriteInProgress")+
                " nested="+Member(page,"NestedCacheAsyncInProgress")+" sameHeld="+ReferenceEquals(held,Member(page,"_estimate"))+" sameCursor="+ReferenceEquals(heldCursor,Member(page,"_scopedCursor"));
            if(peerConflict)
            {
                phase="actual specification and independent typed peer readiness";
                // The native Del projection does not prove that the real Excel
                // action has admitted its separate structure/settlement gate.
                // Observe that actual gate before freezing the owner image.
                try{Program.PumpUntil(()=>Idle()&&ActualComparisonReady()&&Member(page,"_scopedEstimateIdentity") is SqlEstimateIdentityOriginal&&
                    Member(Member(page,"_scopedEstimateFinancial"),"Original") is SqlFinancialGraphOriginal,"exact actual comparison and native peer identity basis");}
                catch(Exception ex){throw new InvalidOperationException("Actual comparison readiness did not settle: "+CommandState(),ex);}
                held=Field<EstimateDocument>(page,"_estimate");heldCursor=Field<SqlWriteFeedCursor>(page,"_scopedCursor");
                peerIdentity=Field<SqlEstimateIdentityOriginal>(page,"_scopedEstimateIdentity");
                peerFinancial=Field<SqlFinancialGraphOriginal>(Member(page,"_scopedEstimateFinancial")!,"Original");
                Need(peerSession!=session&&Visible(false)&&!heldCursor.IsPartial&&Field<IReadOnlySet<string>>(page,"_scopedFeedKinds").Contains(SqlSchema32NoteCommand.CommandKind)&&
                    (peerSubstitution?SqlEstimateIdentityCommand.SupportsExcelReplacement(peerIdentity,[PreservedB])&&
                        SqlEstimateIdentityCommand.SupportsExcelReplacementFinancial(peerIdentity,peerFinancial):
                        SqlEstimateIdentityCommand.SupportsPositionRemoval(peerIdentity,peerFinancial,[PreservedB],held)),
                    "existing typed peer route lacks exact independent synthetic B proof; no peer write");
                Console.WriteLine((peerSubstitution?"R45_PEER_SUBSTITUTION":"R45_PEER_DELETE")+" actual menu readiness "+CommandState());
            }
            // Exact peer-only native after-image. Delete compacts C's rank;
            // substitution retains B's physical ID, qty, price, provenance and
            // note while binding its name to the already-existing catalog P.
            var peerExpected=initial.ToDictionary(x=>x.Key,x=>x.Value);
            if(peerDelete)
            {
                peerExpected=initial.Where(x=>x.Key.Table!="p"||x.Key.Id!=PreservedB).ToDictionary(x=>x.Key,x=>x.Value);
                peerExpected[("p",PreservedC,"order")]=SqlWriteValue.From(P(PreservedC,"order") switch {int => (object)1,long => 1L,_=>throw new InvalidOperationException("unexpected native rank representation")});
            }
            if(peerSubstitution)
            {
                peerExpected[("p",PreservedB,"name")]=SqlWriteValue.From(PreservedPName);
                peerExpected[("p",PreservedB,"catalog_item_id")]=peerInitial[("p",PreservedP,"catalog_item_id")];
            }
            bool ExactSubstitution(SqlWriteIntent intent)=>intent.Changes.Count==2&&
                intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,PreservedB,"name")&&
                    c.Expected.MatchesNative(PreservedBName)&&c.Desired.MatchesNative(PreservedPName))&&
                intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,PreservedB,"catalog_item_id")&&
                    c.Expected.MatchesNative(PreservedBCatalog)&&c.Desired.MatchesNative(PreservedPCatalog));
            void VerifyPeerOnly()
            {
                Need(peerPrepared is not null&&peerReceipt is not null&&peerPrepared.Adapter is SqlEstimateIdentityCommand,
                    "peer typed identity operation not confirmed");
                var adapter=(SqlEstimateIdentityCommand)peerPrepared!.Adapter;
                var intent=peerPrepared.Intent;var receipt=peerReceipt!.Receipt!;
                Need(SqlWriteReceipt.IsConfirmed(peerSession,intent,peerReceipt)&&!peerReceipt.AlreadyRecorded&&JournalCount(cs,nonce)==1,
                    "not exact sole peer receipt");
                var shape=receipt.GeneratedIdentity!;string auditAction,auditDetails;
                if(peerSubstitution)
                {
                    Need(adapter.IsExcelReplacementHistory&&!adapter.IsPositionRemoval&&ExactSubstitution(intent)&&
                        receipt.Changes.Count==2&&receipt.Changes.All(ch=>intent.Changes.Any(i=>i.Target==ch.Target&&i.Expected.Equals(ch.Before)&&i.Desired.Equals(ch.After))),
                        "peer replacement must only rebind ordinary B name/catalog ID");
                    var decoded=adapter.DecodeProof(shape,new(intent));
                    Need(decoded.Count==1&&decoded.TryGetValue(PreservedB,out var delta)&&
                        delta==new SqlEstimateIdentityCommand.CatalogDelta(PreservedBCatalog,PreservedPCatalog),
                        "peer typed artifact lacks exact old/new existing catalog binding");
                    auditAction="update";
                    auditDetails="Замена из Excel: "+string.Join("; ",intent.Changes.Select(c=>c.Target.Field+": «"+
                        Convert.ToString(c.Expected.Value,System.Globalization.CultureInfo.InvariantCulture)+"» → «"+
                        Convert.ToString(c.Desired.Value,System.Globalization.CultureInfo.InvariantCulture)+"»"));
                }
                else
                {
                    var change=receipt.Changes.Single();Need(adapter.IsPositionRemoval&&change.Target==new SqlWriteTarget(SqlWriteEntity.Position,PreservedB,"position_deletion")&&change.After.MatchesNative("absent"),"wrong sole peer deletion receipt");
                    var bytes=SqlWriteGeneratedIds.PayloadBytes(1);Need(shape.Length==bytes+33&&shape[^1]==0&&SqlWriteGeneratedIds.Decode(shape[..bytes],new SqlWriteGeneratedIds.RequestIdentity(intent),nonce,1).SequenceEqual(new[]{PreservedB}),"deletion artifact does not prove exact retired B identity");
                    auditAction="delete";auditDetails=SqlActLifecycleCommand.CreationMarker(intent.OperationId);
                }
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    var values=adapter.ReadReceiptValues(conn,tx,PreservedDocument,default);
                    Need(values is not null&&values.Count==receipt.Changes.Count&&receipt.Changes.All(ch=>values.TryGetValue(ch.Target,out var value)&&value.Equals(ch.After)),"peer exact typed native readback refused");
                    using var cmd=new SqlCommand("""
                        SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification,generated_identity,
                            (SELECT COUNT(*) FROM dbo.change_log WHERE contract_id=40076 AND object_id=30022 AND entity_id=81367 AND entity=N'position' AND action=@action AND details=@marker)
                        FROM dbo.gmc_write_operations;
                        """,conn,tx);cmd.Parameters.AddWithValue("@action",auditAction);cmd.Parameters.AddWithValue("@marker",auditDetails);using var rd=cmd.ExecuteReader();
                    Need(rd.Read()&&rd.GetGuid(0)==intent.OperationId&&rd.GetGuid(1)==peerSession&&rd.GetGuid(1)!=session&&((byte[])rd.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&rd.GetInt32(3)==SqlWriteReceiptCodec.Version&&rd.GetByte(4)==1&&
                        SqlWriteReceiptCodec.Decode((byte[])rd.GetValue(5),intent).Changes.SequenceEqual(receipt.Changes)&&((byte[])rd.GetValue(6)).SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,epoch))&&((byte[])rd.GetValue(7)).SequenceEqual(shape)&&rd.GetInt32(8)==1&&!rd.Read(),"native journal contains other/owner evidence or incorrect peer artifact/audit");rd.Close();tx.Commit();
                }
                Need(ImagesEqual(peerExpected,ReadImage(cs,nonce,PreservedDocument,PreservedOwner))&&ImagesEqual(peerInitial,ReadImage(cs,nonce,PreservedPeerDocument,PreservedPeerOwner))&&ReadPreservedCollateral(cs,nonce)==(collateral with {AuditCount=collateral.AuditCount+1}),"native peer changed more than reviewed B fields/Del closure, or owner wrote quantity");
                Need(SqlServerExcelExistingUpdate.FileFingerprint(path).Equals(PreservedSourceSha,StringComparison.OrdinalIgnoreCase),"frozen workbook changed during held confirmation");
            }
            SqlServerExcelExistingUpdate.ScopedSpecificationPreview? heldComparison=null;
            ExcelExistingUpdatePreviewWindow.ScopedComparison? heldGate=null;
            void CommitPeerBeforeYes()
            {
                phase="held actual comparison independent peer commit";
                Need(peerPrepared is null&&peerReceipt is null&&peerIdentity is not null&&peerFinancial is not null&&heldComparison is not null&&heldGate is not null&&heldGate.Current(heldComparison.Cursor)&&ReferenceEquals(held,Member(page,"_estimate"))&&ReferenceEquals(heldCursor,Member(page,"_scopedCursor"))&&
                    heldComparison.Cursor.IsSameCompletedCheckpoint(heldCursor)&&JournalCount(cs,nonce)==0,"actual stale confirmation not frozen at exact peer preimage; no peer submission");
                // Prepare the actual independent typed route only after the real
                // confirmation is held. No dispatcher pumping during either
                // independent preparation or execution; no synthetic SQL peer.
                var row=held.PositionsInOrder.Single(p=>p.Id==PreservedB);
                if(peerSubstitution)
                {
                    Need(row.Name==PreservedBName&&row.Qty==3m,"held owner B is not the selected old catalog identity");
                    var replacement=new SqlEstimateIdentityCommand.ExcelReplacement(
                        new(PreservedB,PreservedPName,null,null,null,null),Convert.ToInt32(P(PreservedB,"order")));
                    peerPrepared=Task.Run(()=>SqlEstimateIdentityCommand.PrepareExcelReplacementAsync(cs,peerIdentity!,peerFinancial!,
                        [replacement],heldCursor,peerSession)).GetAwaiter().GetResult();
                }
                else peerPrepared=Task.Run(()=>SqlEstimateIdentityCommand.PreparePositionRemovalAsync(cs,peerIdentity!,peerFinancial!,held,[row],heldCursor,peerSession)).GetAwaiter().GetResult();
                Need(peerPrepared.Adapter is SqlEstimateIdentityCommand typed&&peerPrepared.Intent.ClientSessionId==peerSession&&
                    (peerSubstitution?typed.IsExcelReplacementHistory&&!typed.IsPositionRemoval&&ExactSubstitution(peerPrepared.Intent):
                        typed.IsPositionRemoval&&peerPrepared.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Position,PreservedB,"position_deletion")&&change.Desired.MatchesNative("absent"))&&JournalCount(cs,nonce)==0&&
                    ReferenceEquals(held,Member(page,"_estimate"))&&ReferenceEquals(heldCursor,Member(page,"_scopedCursor"))&&heldGate.Current(heldComparison.Cursor),"prepared peer identity scope or held display differs; no submission");
                // ApproveText clicks the real already-visible Yes only after exact J1 proof.
                peerReceipt=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,peerPrepared!)).GetAwaiter().GetResult();
                VerifyPeerOnly();
                Need(ReferenceEquals(held,Member(page,"_estimate"))&&ReferenceEquals(heldCursor,Member(page,"_scopedCursor"))&&heldGate.Current(heldComparison.Cursor),"owner display was not held while peer committed");
                Console.WriteLine(peerSubstitution?$"R45_PEER_SUBSTITUTION J1 peer={peerSession:N} operation={peerPrepared.Intent.OperationId:N} preserved={PreservedB} catalog={PreservedBCatalog}->{PreservedPCatalog} original_confirmation_still_open=true":
                    $"R45_PEER_DELETE J1 peer={peerSession:N} operation={peerPrepared.Intent.OperationId:N} removed={PreservedB} C_rank=2->1 original_confirmation_still_open=true");
            }
            void VerifyStaleRefusal(string reason)
            {
                phase="actual original Yes refused";VerifyPeerOnly();
                Need(History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&!File.Exists(strict.ReportPath)&&Member(page,"_estimate") is EstimateDocument visible&&
                    (peerSubstitution?Visible(false)&&(visible.PositionsInOrder.Single(p=>p.Id==PreservedB).Name is PreservedBName or PreservedPName):
                        Visible(false)||visible.Positions==2&&visible.Systems==1&&visible.PositionsInOrder.All(p=>p.Id!=PreservedB)&&
                        visible.PositionsInOrder.Single(p=>p.Id==PreservedA).Qty==2m&&visible.PositionsInOrder.Single(p=>p.Id==PreservedC).Qty==5m&&visible.Totals.Materials==55m),"owner published unconfirmed quantity or unexpected history/native state");
                Console.WriteLine(peerSubstitution?$"R45.06_PEER_SUBSTITUTION_PASS peer-only J1 own={session:N} peer={peerSession:N} B_physical_retained=true catalog={PreservedBCatalog}->{PreservedPCatalog} original_yes_submitted=true refusal=<{reason}> owner_no_partial=true no_meta_rev=true":
                    $"R45.06_PEER_DELETE_PASS peer-only J1 own={session:N} peer={peerSession:N} B_deleted=true C_rank_only=true original_yes_submitted=true refusal=<{reason}> owner_no_partial=true no_meta_rev=true");
                Console.Out.Flush();Environment.Exit(0);
            }
            Click(Named<Button>(page,"MoreActionsButton"));var menu=Field<ContextMenu>(page,"_documentActionsMenu");var entry=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u0421\u0440\u0430\u0432\u043d\u0438\u0442\u044c \u041a\u041f \u0441\u043e \u0441\u043f\u0435\u0446\u0438\u0444\u0438\u043a\u0430\u0446\u0438\u0435\u0439 Excel\u2026"));
            if(peerConflict)
            {
                phase="actual menu enabled at retained checkpoint";
                try{Program.PumpUntil(()=>!menu.IsOpen||!ReferenceEquals(held,Member(page,"_estimate"))||!ReferenceEquals(heldCursor,Member(page,"_scopedCursor"))||entry.IsEnabled,"actual specification menu command readiness");}
                catch(Exception ex){throw new InvalidOperationException("Menu readiness did not settle: "+CommandState()+" menuOpen="+menu.IsOpen+" enabled="+entry.IsEnabled+" reason="+entry.ToolTip,ex);}
                Need(ReferenceEquals(held,Member(page,"_estimate"))&&ReferenceEquals(heldCursor,Member(page,"_scopedCursor")),"actual menu owner/checkpoint changed before the click; no write: "+CommandState());
            }
            Need(menu.IsOpen&&entry.IsEnabled,"actual specification command unavailable: "+CommandState()+" menuOpen="+menu.IsOpen+" enabled="+entry.IsEnabled+" reason="+entry.ToolTip);phase="actual file picker and preview";
            int stage=0;Exception? failure=null;ExcelExistingUpdatePreviewWindow? preview=null;var reported=new HashSet<string>();bool menuReturned=false;
            int staleException=0;
            const string SnapshotChanged="\u0421\u043d\u0438\u043c\u043e\u043a \u0438\u043b\u0438 \u0434\u043e\u043f\u0443\u0441\u043a S-01 \u0438\u0437\u043c\u0435\u043d\u0438\u043b\u0441\u044f \u043f\u043e\u0441\u043b\u0435 \u0441\u0440\u0430\u0432\u043d\u0435\u043d\u0438\u044f. \u0421\u0440\u0430\u0432\u043d\u0438\u0442\u0435 \u0437\u0430\u043d\u043e\u0432\u043e.";
            const string SelectionChanged="\u0421\u0440\u0430\u0432\u043d\u0435\u043d\u0438\u0435 \u0438\u043b\u0438 \u0432\u044b\u0431\u043e\u0440 \u0438\u0437\u043c\u0435\u043d\u0438\u043b\u0438\u0441\u044c. \u041f\u043e\u0434\u0442\u0432\u0435\u0440\u0434\u0438\u0442\u0435 \u0437\u0430\u043d\u043e\u0432\u043e.";
            void Observe(object? _,FirstChanceExceptionEventArgs args){if(peerConflict&&args.Exception is SqlWriteDependencyException&&args.Exception.Message==SnapshotChanged)Interlocked.Increment(ref staleException);}
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                try
                {
                    if(stage==0)
                    {
                        if(Member(page,"_specificationUpdateOpening") is true&&ChooseFile(thread,window,path,reported)){stage=1;return;}
                        if(menuReturned&&Member(page,"_specificationUpdateOpening") is false)throw new InvalidOperationException("actual file picker not opened");return;
                    }
                    if(stage==1)
                    {
                        preview=Application.Current.Windows.OfType<ExcelExistingUpdatePreviewWindow>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,window));if(preview is null)return;stage=2;Click(Field<Button>(preview,"_compare"));return;
                    }
                    if(stage==2&&preview is not null)
                    {
                        if(Field<bool>(preview,"_busy"))return;
                        var result=Member(preview,"_scopedResult") as SqlServerExcelExistingUpdate.ScopedSpecificationPreview;
                        Need(result is {ApplyEvidence:not null,NewSection:null,Mapping:null}&&result.Differences.Count==3,"native retained rows block exact B-only quantity review; no DML: "+result?.ApplyUnavailableReason);
                        var a=result!.Differences.Single(d=>d.Existing?.Id==PreservedA);var editDiff=result.Differences.Single(d=>d.Existing?.Id==PreservedB);var c=result.Differences.Single(d=>d.Existing?.Id==PreservedC);
                        Need(a is {Kind:ExcelExistingChangeKind.Conflict,ReferenceOnlyPriceNoteDifference:true,ScopedApplyAllowed:false,Apply:false,Source:{SourceRow:3,Quantity:2m,Price:99m,PurchasePrice:91m,Note:"QA incoming A mismatch"},Existing:{Quantity:2m,Price:10m,PurchasePrice:4m,Note:"QA retained A"}}&&
                            editDiff is {Kind:ExcelExistingChangeKind.Changed,ScopedApplyAllowed:true,Apply:false,Source:{SourceRow:4,Quantity:4m},Existing:{Quantity:3m}}&&
                            c is {Kind:ExcelExistingChangeKind.DeletedInSource,Source:null,ScopedApplyAllowed:false,Apply:false}&&result.Differences.Count(d=>d.ScopedApplyAllowed)==1&&result.ApplyEvidence!.Edits is [var edit]&&edit.Existing.Id==PreservedB&&edit.NextQuantity.MatchesNative(4d)&&edit.NextProvenance.MatchesNative(newExtra)&&JournalCount(cs,nonce)==0,"preview not exact reference-only A, B-only qty, omitted C");
                        var grid=Field<DataGrid>(preview,"_grid");Need(grid.IsLoaded&&!Field<Button>(preview,"_confirm").IsEnabled,"apply unexpectedly enabled before individual approval");
                        CheckBox[] Boxes(ExcelExistingDifference difference){grid.ScrollIntoView(difference,grid.Columns[1]);grid.UpdateLayout();var container=grid.ItemContainerGenerator.ContainerFromItem(difference) as DataGridRow;Need(container is not null,"actual approval row not realized");return Visuals<CheckBox>(container!).ToArray();}
                        foreach(var readOnly in new[]{a,c})Need(Boxes(readOnly).All(box=>!box.IsEnabled&&box.IsChecked!=true),"retained A or omitted C has actual selectable checkbox");
                        var box=Boxes(editDiff).Single();Need(box.IsEnabled&&box.IsChecked==false,"actual B-only checkbox not independently selectable");box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Need(editDiff.Apply&&!a.Apply&&!c.Apply&&Field<Button>(preview,"_confirm").IsEnabled,"actual B checkbox did not exclusively enable Apply");
                        Console.WriteLine("R45_PRESERVED_PREVIEW_PASS A reference-only qty2 price/note differs; B qty3->4 only selectable; C absent retained; supplier plans exist");
                        if(peerConflict){heldComparison=result;heldGate=Field<ExcelExistingUpdatePreviewWindow.ScopedComparison>(preview,"_scopedComparison");Need(heldGate.Current(result.Cursor)&&result.Cursor.IsSameCompletedCheckpoint(heldCursor),"actual retained comparison differs from independently prepared peer checkpoint");}
                        stage=3;preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(preview,"_confirm"))));return;
                    }
                    if(stage==3&&preview is not null&&Approve(thread,preview,null,peerConflict?CommitPeerBeforeYes:null)){stage=4;return;}
                    if(stage==4&&peerConflict)
                    {
                        string? warning=ActualPostApprovalWarning(thread,window);bool opening=Member(page,"_specificationUpdateOpening") is true;
                        bool settled=Member(page,"_scopedWritePending") is false&&Field<int>(page,"_pendingWrites")==0&&Member(page,"_scopedUnresolved") is null&&!page.HasCellRecovery&&!page.HasUnsettledCacheWrites;
                        if(warning is not null)
                        {
                            Need(warning.Contains(SnapshotChanged,StringComparison.Ordinal),"unexpected original stale-comparison warning: "+warning);
                            if(settled)VerifyStaleRefusal(warning);
                        }
                        else if(settled&&preview is {IsVisible:true,ApprovedScopedRows:null}&&heldGate is not null&&heldComparison is not null&&!heldGate.Current(heldComparison.Cursor)&&
                            Field<TextBlock>(preview,"_summary").Text==SelectionChanged&&!Field<Button>(preview,"_confirm").IsEnabled)VerifyStaleRefusal(SelectionChanged);
                        else if(settled&&!opening&&heldGate is not null&&heldComparison is not null&&
                            (!heldGate.Current(heldComparison.Cursor)||Volatile.Read(ref staleException)>0))VerifyStaleRefusal("actual Yes closed stale comparison without admitted owner write");
                    }
                    else if(stage==4&&ActualPostApprovalWarning(thread,window) is { } warning){Console.Error.WriteLine("R45_PRESERVED actual post-approval warning: "+warning+"; no replay");Environment.Exit(1);}
                }
                catch(Exception ex){failure=ex;timer.Stop();if(peerConflict&&stage>=3){Console.Error.WriteLine(scenario+"_RED held phase="+phase+"; inspect exact native journal; never replay: "+ex);Console.Error.Flush();Environment.Exit(1);}if(stage<3&&preview is {IsVisible:true})preview.Close();}
            };
            AppDomain.CurrentDomain.FirstChanceException+=Observe;
            timer.Start();try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menuReturned=true;Program.PumpUntil(()=>failure is not null||!peerConflict&&stage==4&&Member(page,"_specificationUpdateOpening") is false&&Idle()&&History("_scopedUndo").Length==1,"actual B-only compare checkbox confirmation and receipt");}finally{timer.Stop();AppDomain.CurrentDomain.FirstChanceException-=Observe;}
            if(failure is not null)throw new InvalidOperationException("actual preserved-row comparison failed",failure);
            Need(!peerConflict,"held stale peer scenario did not reach explicit refusal; no replay");
            Need(stage==4&&History("_scopedUndo").Length==1,"missing own confirmed comparison receipt; no replay");
            var receipts=new HashSet<Guid>();
            void Confirm(bool changed,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int count)
            {
                var op=step.Command.Intent.OperationId;Need(receipts.Add(op),"reused own operation ID");VerifyJournal(cs,nonce,session,step.Command,step.Result,count,mixed:false,family:false);
                var expected=new Dictionary<(string Table,long Id,string Field),SqlWriteValue>(initial){[("p",PreservedB,"qty")]=SqlWriteValue.From(changed?4d:3d),[("p",PreservedB,"extra_json")]=SqlWriteValue.From(changed?newExtra:oldExtra)};
                Need(ImagesEqual(expected,ReadImage(cs,nonce,PreservedDocument,PreservedOwner))&&ImagesEqual(peerInitial,ReadImage(cs,nonce,PreservedPeerDocument,PreservedPeerOwner)),"native field outside B qty/provenance or independent peer changed");
                var actual=ReadPreservedCollateral(cs,nonce);Need(actual==(collateral with {AuditCount=collateral.AuditCount+count,OwnAuditCount=count}),"native suppliers/procurement/catalog/original audit collateral changed");
                var receipt=step.Result.Receipt!;var changes=receipt.Changes;Need(changes.Count==2&&changes.All(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==PreservedB)&&
                    changes.Any(c=>c.Target.Field=="qty"&&c.Before.MatchesNative(changed?3d:4d)&&c.After.MatchesNative(changed?4d:3d))&&changes.Any(c=>c.Target.Field=="extra_json"&&c.Before.MatchesNative(changed?oldExtra:newExtra)&&c.After.MatchesNative(changed?newExtra:oldExtra))&&Visible(changed),"exact B-only receipt or displayed totals differs");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("""SELECT notification,generated_identity,(SELECT COUNT(*) FROM dbo.change_log WHERE contract_id=40076 AND object_id=30022 AND entity_id=81367 AND entity=N'position' AND action=N'excel_qty_scoped' AND details=@optext) FROM dbo.gmc_write_operations WHERE operation_id=@op;""",conn);
                cmd.Parameters.AddWithValue("@op",op);cmd.Parameters.AddWithValue("@optext",op.ToString("N"));using var rd=cmd.ExecuteReader();Need(rd.Read()&&!rd.IsDBNull(0)&&!rd.IsDBNull(1)&&receipt.GeneratedIdentity is {Length:>0} identity&&((byte[])rd.GetValue(1)).SequenceEqual(identity)&&((byte[])rd.GetValue(0)).SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,epoch))&&rd.GetInt32(2)==1&&!rd.Read(),"native exact notification/identity/audit proof differs");
                Need(SqlServerExcelExistingUpdate.FileFingerprint(path).Equals(PreservedSourceSha,StringComparison.OrdinalIgnoreCase),"frozen workbook changed during acceptance");
                Console.WriteLine($"R45_PRESERVED_NATIVE_PASS J{count} Bqty={(changed?4:3)} A/C original exact; supplier/peer exact; every receipt only B qty+extra_json");
            }
            phase="own Apply exact";Confirm(true,History("_scopedUndo")[^1],1);
            void Move(bool undo,int count)
            {
                phase=undo?"own Undo":"own Redo";string from=undo?"_scopedUndo":"_scopedRedo",to=undo?"_scopedRedo":"_scopedUndo";
                Need(History(from).Length==1&&History(to).Length==0&&Idle(),"previous genuine Excel history not settled");Click(Named<Button>(page,undo?"UndoButton":"RedoButton"));
                Program.PumpUntil(()=>Idle()&&History(from).Length==0&&History(to).Length==1,"actual own Excel "+(undo?"Undo":"Redo"));Confirm(!undo,History(to)[^1],count);
            }
            Move(true,2);Move(false,3);Move(true,4);
            Need(!File.Exists(strict.ReportPath)&&Visible(false),"strict meta.rev or terminal restored values failed");window.Close();Need(!window.IsVisible&&!File.Exists(strict.ReportPath),"actual clean shell close failed");window=null;
            Console.WriteLine("R45.03_R45.05_PASS synthetic actual existing KP file picker/preview/one checkbox/confirmation, B 3->4->3->4->3, A price/note and supplier untouched, absent C retained with supplier, independent peer exact, four own receipts and raw meta.rev guard; no changed row procurement claim");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("R45_PRESERVED_RED phase="+phase+"; no replay: "+ex);Console.Error.Flush();if(marker is not null&&File.Exists(marker))Environment.Exit(1);return 1;}
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=priorProfile;}
    }
}
