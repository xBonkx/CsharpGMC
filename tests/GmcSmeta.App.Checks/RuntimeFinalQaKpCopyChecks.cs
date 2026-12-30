using System.Data;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Actual Actions -> KP variant, on one reviewed, explicitly enabled disposable Pilot.
// This helper cannot enable an adapter or execute a command. Native reconciliation is read-only.
internal static class RuntimeFinalQaKpCopyChecks
{
    private sealed record Fixture(string Database, Guid DatabaseGuid, string Deployment, Guid Epoch,
        int Document, int Owner, long Company, int Systems, int Positions, bool UndoSchemaEligible, string AttemptName,int? FullId=null,int StageNo=0,bool Locked=false);
    // Coordinator-confirmed current official opt-in; explicit inverse schema was not proven.
    private static readonly Fixture ReviewedFixture=new("GmcSmetaPilot_Test_Dot_FinalQA_DemoCopy_20261227B",
        Guid.Parse("254ebb7e-ef1d-496c-aa9c-fe31c9d0eddf"),"54bfb19361d040bd873b7bc67c97d23c",
        Guid.Parse("614339a7-c015-471f-b918-dde642bc8092"),39,13,2,16,16,false,"finalQADemoCopyB-attempt.json");
    private const string FreshRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812x-kp-copy-strict-qa",FreshServer="WIN-03810OJ4GLM";
    private static readonly Fixture FreshR=new("GmcSmetaPilot_TxMeasure_20261228KpCopyStrictR",
        Guid.Parse("f692d0ba-e137-4e5b-95a6-a7e7703d5bae"),"3e2e4e258427443fa68678d7094e2efc",
        Guid.Parse("8673c7b3-09e7-4cc6-af60-64068be072d6"),39,13,2,16,16,false,"kp-copy-strict-attempt.json");
    private const string StageRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812z-stage-copy-qa";
    private static readonly Fixture FreshS=new("GmcSmetaPilot_TxMeasure_20261228StageCopyS",
        Guid.Parse("878428e9-6514-41e4-b813-ffe6c6e39567"),"d9e5c6433a1b4856a63bd04168e5e4f3",
        Guid.Parse("656ead81-2a88-4eca-8115-3688a27c0da9"),16,2,2,22,76,false,"stage-copy-attempt.json",13,3,true);
    private const string Number="FQA-20261227-KP-VARIANT", Date="27.12.2026", Name="FinalQA exact KP variant";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? F(object? obj,string name)=>obj?.GetType().GetField(name,Members)?.GetValue(obj)
        ??obj?.GetType().GetProperty(name,Members)?.GetValue(obj);
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_KP_COPY: "+why);}
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static T Wait<T>(Task<T> task,string why){Program.PumpUntil(()=>task.IsCompleted,why);return task.GetAwaiter().GetResult();}
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"unavailable actual button "+b.Name);((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private static void Click(MenuItem i){Need(i.IsEnabled&&i.IsVisible,"unavailable actual menu item "+i.Header+" hint="+i.ToolTip);((IInvokeProvider)new MenuItemAutomationPeer(i).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private static void Input(TextBox box,string value){Need(box.IsEnabled&&box.IsVisible&&!box.IsReadOnly,"unavailable actual input "+box.Name);box.Focus();box.Text=value;Need(box.Text==value,"actual text mismatch");}
    private sealed record Journal(Guid Operation,Guid Session,byte[] Hash);
    private sealed record Counts(long Contracts,long Systems,long Positions,long Objects,long Acts,long Agreements,long Audit);
    private sealed record Frame(Counts Count, string[] UntouchedHashes, long[] SourceSystems,long[] SourcePositions,
        long[] TargetSystems,long[] TargetPositions, Journal[] Journal, string SourceDigest);
    private static Frame Native(string cs,string nonce,Fixture fixture,long target=0)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==fixture.Epoch&&!cursor.IsPartial&&
            SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default).Contains(SqlKpCopyCommand.FixtureKind),"exact installed variant kind/cursor absent");
        var basis=SqlKpCopySourceSnapshot.CaptureWithinSnapshot(conn,tx,nonce,fixture.Owner,fixture.Document,cursor,default,fixture.FullId,regularStage:fixture.FullId.HasValue);
        var metaScope=!ReferenceEquals(fixture,ReviewedFixture)?" WHERE m.[key] LIKE N'gmc_kp_archived:%'":"";
        using var cmd=new SqlCommand($"""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=@source AND c.object_id=@owner AND c.company_id=@company
                    AND c.kind=N'kp' AND c.locked=@locked AND c.stage_rest=0 AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                    AND ((@full IS NULL AND c.stage_of IS NULL AND c.stage_no IS NULL) OR
                         (@full IS NOT NULL AND c.stage_of=@full AND c.stage_no=@stage)))
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@source OR base_contract_id=@source)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@source) THEN 1 ELSE 0 END),
              (SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.systems),(SELECT COUNT_BIG(*) FROM dbo.positions),
              (SELECT COUNT_BIG(*) FROM dbo.objects),(SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.agreements),(SELECT COUNT_BIG(*) FROM dbo.change_log);
            SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT c.* FROM dbo.contracts c WHERE c.id<>@target ORDER BY c.id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT s.* FROM dbo.systems s WHERE s.contract_id<>@target ORDER BY s.id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id<>@target ORDER BY p.id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT o.* FROM dbo.objects o ORDER BY o.id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT m.* FROM dbo.meta m{metaScope} ORDER BY m.[key] FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT a.* FROM dbo.agreements a ORDER BY a.id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT c.* FROM dbo.companies c ORDER BY c.id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT a.* FROM dbo.acts a ORDER BY a.id FOR JSON PATH,INCLUDE_NULL_VALUES)),2);
            SELECT id FROM dbo.systems WHERE contract_id=@source ORDER BY id;
            SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@source ORDER BY p.id;
            SELECT id FROM dbo.systems WHERE contract_id=@target ORDER BY id;
            SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@target ORDER BY p.id;
            SELECT operation_id,client_session_id,request_hash FROM dbo.gmc_write_operations;
            """,conn,tx){CommandTimeout=30};
        cmd.Parameters.AddWithValue("@db",fixture.Database);cmd.Parameters.AddWithValue("@server",Environment.MachineName);
        cmd.Parameters.AddWithValue("@guid",fixture.DatabaseGuid);cmd.Parameters.AddWithValue("@source",fixture.Document);
        cmd.Parameters.AddWithValue("@owner",fixture.Owner);cmd.Parameters.AddWithValue("@company",fixture.Company);cmd.Parameters.AddWithValue("@target",target);cmd.Parameters.Add("@full",SqlDbType.BigInt).Value=(object?)fixture.FullId??DBNull.Value;cmd.Parameters.AddWithValue("@stage",fixture.StageNo);cmd.Parameters.AddWithValue("@locked",fixture.Locked);
        using var r=cmd.ExecuteReader();Need(r.Read()&&r.GetBoolean(0),"wrong exact fixture/source or incoming dependency");
        var counts=new Counts(r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetInt64(7));
        Need(!r.Read()&&r.NextResult()&&r.Read(),"missing native unaffected fingerprints");
        var hashes=Enumerable.Range(0,8).Select(i=>r.IsDBNull(i)?"<empty>":r.GetString(i)).ToArray();Need(!r.Read(),"extra fingerprint row");
        long[] Ids(){Need(r.NextResult(),"missing native IDs");var ids=new List<long>();while(r.Read())ids.Add(SqlInteger.ReadInt64(r,0));return ids.ToArray();}
        var sourceSystems=Ids();var sourcePositions=Ids();var targetSystems=Ids();var targetPositions=Ids();
        Need(sourceSystems.Length==fixture.Systems&&sourcePositions.Length==fixture.Positions&&r.NextResult(),"wrong exact source physical rows or missing journal");
        var journal=new List<Journal>();while(r.Read())journal.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2)));
        Need(!r.NextResult(),"unexpected native result set");r.Close();tx.Commit();
        return new(counts,hashes,sourceSystems,sourcePositions,targetSystems,targetPositions,journal.ToArray(),basis.NativeDigest);
    }
    private static void SameOriginal(Frame before,Frame after,Counts expected,int journal)
    {
        Need(after.Count==expected&&after.Journal.Length==journal&&before.UntouchedHashes.SequenceEqual(after.UntouchedHashes)&&
            before.SourceSystems.SequenceEqual(after.SourceSystems)&&before.SourcePositions.SequenceEqual(after.SourcePositions)&&
            before.SourceDigest==after.SourceDigest,"original/untouched business graph or meta changed, journal/row counts differ");
    }
    private static SqlWriteExecutionResult ConfirmNative(string cs,string nonce,Guid owner,SqlKpCopyCommand command,Journal journal)
    {
        Need(journal.Operation==command.Intent.OperationId&&journal.Session==owner&&journal.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),"actual journal immutable intent differs");
        var result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,command.Intent); // inspection only, never submission
        _=SqlWriteReceipt.RequireConfirmed(owner,command.Intent,result);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,owner,command.Intent,result);tx.Commit();return result;
    }
    private static MenuItem Action(EstimateView page,string caption)
    {
        var button=Named<Button>(page,"MoreActionsButton");var menu=CostTabToolbarChecks.OpenMenu(button,()=>Click(button));
        var item=menu.Items.OfType<MenuItem>().SingleOrDefault(i=>Equals(i.Header,caption));
        Need(item is not null&&menu.IsOpen&&ReferenceEquals(menu.PlacementTarget,button)&&item.IsEnabled,
            "actual Actions route unavailable: "+caption+" hint="+item?.ToolTip);return item!;
    }
    internal static int Run()
    {
        Console.OutputEncoding=Encoding.UTF8;Application? app=null;MainWindow? main=null;string phase="preflight";var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("FINAL_QA_KP_COPY timeout phase="+phase+"; inspect exact native journal; never replay");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(150),Timeout.InfiniteTimeSpan);
        try
        {
            var stageManifest=Environment.GetEnvironmentVariable("GMC_INPUT_STAGE_COPY_FRESH_S_MANIFEST");
            var manifestPath=Environment.GetEnvironmentVariable("GMC_INPUT_KP_COPY_STRICT_R_MANIFEST");
            bool stage=!string.IsNullOrEmpty(stageManifest);Need(!stage||string.IsNullOrEmpty(manifestPath),"exactly one reviewed fixture required");
            if(stage)manifestPath=stageManifest;
            bool fresh=!string.IsNullOrEmpty(manifestPath);var fixture=stage?FreshS:fresh?FreshR:ReviewedFixture;
            var root=stage?StageRoot:FreshRoot;
            var evidence=fresh?Path.Combine(root,fixture.AttemptName):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225",fixture.AttemptName);
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&!File.Exists(evidence),"fixture attempt already recorded or approval absent; no replay");
            string cs;string? profile=null;
            if(fresh)
            {
                Need(Environment.MachineName==FreshServer&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Path.GetFullPath(manifestPath!)==Path.Combine(root,"approved-target.json"),"exact isolated R required");
                string Text(JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
                using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath!));var info=manifest.RootElement;
                Need(Text(info,"Server")==FreshServer&&Text(info,"Database")==fixture.Database&&Guid.Parse(Text(info,"DatabaseGuid"))==fixture.DatabaseGuid&&Text(info,"EvidenceDirectory")==root,"wrong R manifest");
                using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"installation-status.json")));var status=installed.RootElement;
                Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==FreshServer&&Text(status,"Database")==fixture.Database&&Guid.Parse(Text(status,"DatabaseGuid"))==fixture.DatabaseGuid&&
                    Text(status,"Deployment")==fixture.Deployment&&Guid.Parse(Text(status,"Epoch"))==fixture.Epoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong R installation");
                using var activation=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"enable-kp-copy.log")));var enabled=activation.RootElement;
                Need(Text(enabled,"Status")=="ADAPTER_ENABLED"&&Text(enabled,"Operation")=="--enable-kp-copy"&&Text(enabled,"Database")==fixture.Database&&
                    enabled.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&enabled.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean()&&!enabled.GetProperty("UndoSchemaVerifiedBeforeCommit").GetBoolean(),"wrong R native schema activation");
                cs=Text(info,"ConnectionString");profile=Path.Combine(root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
                Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            }
            else
            {
                Need(Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==fixture.DatabaseGuid&&Env("GMC_COST_DEPLOYMENT")==fixture.Deployment&&
                    Guid.Parse(Env("GMC_COST_EPOCH"))==fixture.Epoch,"wrong fixture approval binding");
                cs=Env("GMC_SMETA_SQL_CONNECTION");
            }
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,fixture.Database,fixture.DatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,fixture.Deployment,fixture.Epoch,default).GetAwaiter().GetResult();
            using var guard=fresh?SqlStrictMetaRevGuard.BeginOwned(cs,lease.Nonce):null;
            var source=lease.Documents.Single(d=>d.Id==fixture.Document);
            Need(source is {Kind:"kp",StageRest:false,IsKpArchived:false,BaseContractId:null,LegalIdentity.AgreementId:null}&&
                source.Locked==fixture.Locked&&source.IsStage==stage&&source.StageOf==fixture.FullId&&source.StageNo==fixture.StageNo&&
                source.ObjectId==fixture.Owner&&source.CompanyId==fixture.Company&&lease.Objects.Any(o=>o.Id==fixture.Owner&&!o.Archived)&&
                !lease.Documents.Any(d=>d.StageOf==fixture.Document||d.BaseContractId==fixture.Document),"exact copy source/owner preflight differs");
            if(stage)Need(SqlKpCopyCommand.IsRegularStageSource(source)&&
                lease.Documents.Where(d=>d.StageOf==fixture.FullId).Select(d=>d.Id).Order().SequenceEqual([14,15,16,17,40])&&
                lease.Documents.Single(d=>d.Id==fixture.FullId) is {Kind:"kp",Locked:false,ObjectId:2,CompanyId:2,StageOf:null},
                "exact parent and reviewed locked stage family differ");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            if(fresh)RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile!,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();Need(Wait(main.InitializeWorkspaceAsync(offerRetry:false),"actual workspace startup"),"startup failed");
            main.RetentionOpen(fixture.Document);var host=Named<ContentControl>(main,"PageHost");
            bool Idle()=>F(main,"_kpCopyBusy") is false&&F(main,"_kpCopyPending") is null;
            bool PageReady(int id)=>Idle()&&F(main,"_openDocumentId") is int open&&open==id&&host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&
                !p.HasCellRecovery&&!p.HasUnsettledCacheWrites&&!p.CacheReadOrWriteInProgress&&F(p,"_materialsPrewarmScheduled") is false&&
                F(p,"_estimate") is EstimateDocument d&&d.ContractId==id;
            phase="source_open";Program.PumpUntil(()=>PageReady(fixture.Document),phase);
            var originalPage=(EstimateView)host.Content;var session=(Guid)F(main,"_kpCopySession")!;
            var baseline=Native(cs,lease.Nonce,fixture);Need(baseline.Journal.Length==0,"fixture already used");
            SqlKpCopyCommand.Basis Capture()=>Wait(SqlKpCopyCommand.CaptureAsync(cs,lease.Nonce,fixture.Owner,fixture.Document,
                (SqlWriteFeedCursor)F(main,"ScopedShellCursor")!,expectedFullId:fixture.FullId,regularStage:stage),"exact native copy source/destination capture");
            var initial=Capture();Need(initial.Source.NativeDigest==baseline.SourceDigest&&initial.SourceCompanyId==fixture.Company&&initial.SourceDocument.Id==fixture.Document&&initial.Source.FullId==fixture.FullId&&initial.Source.RegularStage==stage,"native basis differs");
            void Mark(){using var marker=new FileStream(evidence,FileMode.CreateNew,FileAccess.Write,FileShare.None);JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,fixture.Document,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            if(!fresh)Mark();
            var draft=new SqlServerWorkspace.NewContractData("kp",Number,Date,Name,fixture.Company,null);
            void CopyModal(bool save)
            {
                var item=Action(originalPage,"Создать копию КП (вариант)…");bool handled=false;Exception? failure=null;
                CostTabToolbarChecks.OpenModal<ContractDialog>(()=>Click(item),dialog=>
                {
                    try
                    {
                        Need(dialog.Owner==main&&dialog.Title==(stage?"Создать самостоятельное КП из этапа":"Создать копию КП (вариант)")&&Named<RadioButton>(dialog,"CopyRadio").IsChecked==true&&
                            !Named<RadioButton>(dialog,"CopyRadio").IsEnabled&&!Named<RadioButton>(dialog,"EmptyRadio").IsEnabled&&
                            !Named<ComboBox>(dialog,"SourceCombo").IsEnabled&&dialog.SelectedCompanyId==fixture.Company,"wrong actual fixed-source copy form");
                        Input(Named<TextBox>(dialog,"NumberBox"),Number);Input(Named<TextBox>(dialog,"DateBox"),Date);Input(Named<TextBox>(dialog,"NameBox"),Name);
                        handled=true;
                        // The automation peer queues Button.OnClick asynchronously. For the
                        // immediate Result assertion use the same synchronous routed Click as
                        // the existing actual empty-KP UI test; never close the form first.
                        if(save)
                        {
                            var ok=Named<Button>(dialog,"OkButton");Need(ok.IsEnabled&&ok.IsVisible,"actual Save unavailable");
                            if(fresh)Mark();
                            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        else Click(CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel));
                        if(save)Need(dialog.Result is {Kind:"kp",BaseContractId:null,AgreementId:null,AnnexNumber:""} result&&result.CopyFrom==fixture.Document&&
                            result.Number==Number&&result.Date==Date&&result.Name==Name&&result.CompanyId==fixture.Company&&!dialog.ImportExcelRequested,"actual saved draft differs");
                    }
                    catch(Exception ex){failure=ex;if(dialog.Owner==main&&dialog.IsVisible)dialog.Close();}
                });
                Need(handled&&failure is null,"copy modal failed: "+failure);
            }
            phase="cancel_copy";CopyModal(false);Program.PumpUntil(()=>PageReady(fixture.Document),phase);
            SameOriginal(baseline,Native(cs,lease.Nonce,fixture),baseline.Count,0);if(fresh)Need(!File.Exists(evidence),"Cancel consumed R marker");
            var reviewed=Capture();Need(reviewed.Source.NativeDigest==initial.Source.NativeDigest&&reviewed.Destination.Members.SequenceEqual(initial.Destination.Members),"Cancel changed native source/folder");
            Console.WriteLine("FINAL_QA_KP_COPY_CANCEL actual=true journal_delta=0 original_exact=true");
            phase="save_copy";CopyModal(true);
            Program.PumpUntil(()=>Idle()&&F(main,"_openDocumentId") is int id&&id!=fixture.Document&&PageReady(id),phase);
            int created=(int)F(main,"_openDocumentId")!;var after=Native(cs,lease.Nonce,fixture,created);
            var copyCounts=baseline.Count with {Contracts=baseline.Count.Contracts+1,Systems=baseline.Count.Systems+fixture.Systems,Positions=baseline.Count.Positions+fixture.Positions,Audit=baseline.Count.Audit+2};
            SameOriginal(baseline,after,copyCounts,1);
            var actualJournal=after.Journal.Single();var expected=new SqlKpCopyCommand(lease.Nonce,reviewed,draft,actualJournal.Operation,session);
            var result=ConfirmNative(cs,lease.Nonce,session,expected,actualJournal);
            byte[] payload;SqlKpCopyReceiptMap map;
            using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
            {payload=SqlKpCopyReceiptMap.ReadStored(c,tx,expected.Intent,default);map=SqlKpCopyReceiptMap.Decode(payload,expected.Intent,lease.Nonce,fixture.Document);tx.Commit();}
            Need(map.TargetId==created&&map.SourceId==fixture.Document&&map.DestinationDigest is not null&&
                map.Sections.Select(e=>e.Source).SequenceEqual(baseline.SourceSystems)&&map.Positions.Select(e=>e.Source).SequenceEqual(baseline.SourcePositions)&&
                map.Sections.Select(e=>e.Target).Order().SequenceEqual(after.TargetSystems)&&map.Positions.Select(e=>e.Target).Order().SequenceEqual(after.TargetPositions),"native receipt map does not equal actual source/destination tree");
            using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))using(var tx=c.BeginTransaction(IsolationLevel.Serializable))
            {Need(SqlKpCopyDestinationProof.Read(c,tx,fixture.Owner,map)==map.DestinationDigest,"native destination postimage differs");tx.Commit();}
            var published=Wait(expected.ReadConfirmedAsync(cs,session,result),"native confirmed copy readback");
            var undoSchema=Wait(expected.ReadUndoSchemaEligibilityAsync(cs,session,result,published.Cursor),"native separate Undo schema");
            var doc=published.Navigation?.Documents.SingleOrDefault(d=>d.Id==created);var page=(EstimateView)host.Content;
            Need(!published.Superseded&&published.Id==created&&undoSchema==fixture.UndoSchemaEligible&&doc is { Kind:"kp",Locked:false,StageOf:null,IsStage:false,StageRest:false,BaseContractId:null,LegalIdentity.AgreementId:null }&&
                doc.ObjectId==fixture.Owner&&doc.CompanyId==fixture.Company&&doc.Number==Number&&doc.Date==Date&&doc.Name==Name&&
                F(page,"_estimate") is EstimateDocument shown&&shown.ContractId==created&&shown.Systems==fixture.Systems&&shown.Positions==fixture.Positions,
                "actual opened copy or confirmed navigation/Undo schema differs");
            Console.WriteLine($"FINAL_QA_KP_COPY_CONFIRMED source={fixture.Document} target={created} systems={map.Sections.Count} positions={map.Positions.Count} op={actualJournal.Operation:D} journal=1 source_exact=true native_map=true undo_schema={undoSchema}");
            phase="unsupported_undo_negative";
            Program.PumpUntil(()=>F(main,"_kpCopyUndo") is null,phase);
            Need(!fixture.UndoSchemaEligible&&F(main,"_kpCopyUndo") is null&&!main.CanOfferOwnedKpCopyUndo(doc!),"incompatible inverse offered");
            var button=Named<Button>(page,"MoreActionsButton");var menu=CostTabToolbarChecks.OpenMenu(button,()=>Click(button));
            Need(!menu.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"Отменить создание этой копии КП…")&&item.IsEnabled),"actual menu offered an incompatible inverse");menu.IsOpen=false;
            var final=Native(cs,lease.Nonce,fixture,created);SameOriginal(baseline,final,copyCounts,1);
            Need(final.Journal.Single().Operation==actualJournal.Operation&&final.Journal.Single().Hash.SequenceEqual(actualJournal.Hash),"negative Undo inspection changed receipt");
            if(fresh)
            {
                Need(guard is not null&&!File.Exists(guard.ReportPath),"forbidden meta.rev/dynamic SQL");
                main.Close();Need(!main.IsVisible,"clean shell close refused");main=null;
                Console.WriteLine(stage?"FINAL_QA_STAGE_COPY_STRICT_S PASS actual_cancel=true locked_stage_unchanged=true parent_siblings_acts_unchanged=true detached_ordinary_target=true same_native_map=true journal=1 clean_close=true meta_rev=0 undo_disabled_by_schema=true":"FINAL_QA_KP_COPY_STRICT_R PASS actual_cancel=true same_native_map=true journal=1 clean_close=true meta_rev=0 undo_disabled_by_schema=true");
            }
            Console.WriteLine("FINAL_QA_KP_COPY PASS: actual Cancel and forward exact receipt/map/full postimage; own Undo NOT RUN, actual menu unavailable per unproven admin/native inverse schema; isolated copy retained");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_KP_COPY FAIL phase="+phase+" "+ex);Console.Error.Flush();if(main is not null&&(F(main,"_kpCopyPending") is not null||F(main,"_kpCopyBusy") is true))Environment.Exit(1);return 1;}
        finally{watchdog.Change(Timeout.Infinite,Timeout.Infinite);main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
