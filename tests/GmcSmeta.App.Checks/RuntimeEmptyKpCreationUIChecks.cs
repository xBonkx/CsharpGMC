using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real primary sidebar New KP, on ONE reviewed installed disposable copy.
// A read-only native object lock holds the actual writer just long enough
// to observe its immutable pending command. No direct write, replay, DDL,
// legacy route, private admission injection or compensating deletion.
internal static class RuntimeEmptyKpCreationUIChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_KpEmptyCreate_20261225";
    private static readonly Guid DatabaseId=Guid.Parse("7cee5351-8964-4e5f-9088-d17588968c9e");
    private const string Deployment="ed37184c9cc247a988999ad152c4a514";
    private static readonly Guid Epoch=Guid.Parse("1810dd67-1391-4541-b89a-e124445f9fe4");
    private const int SourceDocument=30072,Owner=1;
    private static readonly SqlEmptyKpCreateCommand.Member[] OriginalFolder=[new(1,1,2),new(24,2,2),new(30072,3,null)];
    private const string CompanyDatabase="GmcSmetaPilot_Test_Dot_KpCompanyCreate_20261226";
    private static readonly Guid CompanyDatabaseId=Guid.Parse("34ccfbb4-29e2-400b-8d9d-4c45ccdb36dd");
    private const string CompanyDeployment="0df6bffa3dc54183b18cdb172ff372e3";
    private static readonly Guid CompanyEpoch=Guid.Parse("b972a486-f450-4627-bb75-202f2434e47f");
    private const int CompanySourceDocument=37,CompanyOwner=12;
    private static readonly SqlEmptyKpCreateCommand.Member[] CompanyOriginalFolder=[new(36,1,2),new(37,2,2),new(38,3,2)];
    private const string FreshRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812o-empty-kp-create-qa";
    private const string FreshDatabase="GmcSmetaPilot_TxMeasure_20261228EmptyKpCreateL",FreshServer="WIN-03810OJ4GLM",FreshDeployment="08c3a7e67bd9474baa77d089093ca93f";
    private static readonly Guid FreshDatabaseId=Guid.Parse("e104a900-31cc-4d5e-b2a3-13864d731340"),FreshEpoch=Guid.Parse("c2c029c3-05f4-4f3a-9789-511fb8feff5a");
    private const int FreshGeneratedId=40075;
    private static string FreshMarker=>Path.Combine(FreshRoot,"empty-kp-create-attempt.json");
    private static string FreshConnection(string manifestPath)
    {
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.MachineName==FreshServer&&Path.GetFullPath(manifestPath)==Path.Combine(FreshRoot,"approved-target.json")&&!File.Exists(FreshMarker),"exact pristine isolated L required");
        string Text(System.Text.Json.JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
        using var manifest=System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));var target=manifest.RootElement;
        Need(Text(target,"Server")==FreshServer&&Text(target,"Database")==FreshDatabase&&Guid.Parse(Text(target,"DatabaseGuid"))==FreshDatabaseId&&Text(target,"EvidenceDirectory")==FreshRoot,"wrong L manifest");
        using var install=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(FreshRoot,"installation-status.json")));var status=install.RootElement;
        Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==FreshServer&&Text(status,"Database")==FreshDatabase&&Guid.Parse(Text(status,"DatabaseGuid"))==FreshDatabaseId&&
            Text(status,"Deployment")==FreshDeployment&&Guid.Parse(Text(status,"Epoch"))==FreshEpoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong L runtime installation");
        return Text(target,"ConnectionString");
    }
    private const long Company=2;
    private const double Vat=22d;
    private const string Number="S01-QA-EMPTY-KP-25122026",Date="25.12.2026",Name="S01 QA exact empty KP";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("EMPTY_KP_UI: "+why);}
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T
        ??throw new InvalidOperationException("Missing actual control "+name);
    private static T Wait<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible,"unavailable actual button "+b.Name+" "+b.Content);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static void Input(TextBox t,string text)
    {Need(t.IsEnabled&&t.IsVisible&&!t.IsReadOnly,"unavailable actual text input "+t.Name);t.Focus();t.Text=text;Need(t.Text==text,"actual field not set");}
    private static long Int(SqlDataReader reader,int ordinal)=>Convert.ToInt64(reader.GetValue(ordinal),CultureInfo.InvariantCulture);
    private sealed record PageActivity(int Version,bool Strict,bool Relaxed,bool Loading,bool Prewarm,bool RequestPending,bool ExactReader,bool PassiveOnly);
    private static PageActivity ReportPageActivity(EstimateView page,string phase)
    {
        object? S(string key)=>Member(page,key);
        bool InvokeBool(string method,params object[] args)=>typeof(EstimateView).GetMethod(method,Members)?.Invoke(page,args) is true;
        int version=(int)(S("_materialsLoadVersion")??-1),visit=(int)(S("_materialsFeedVisit")??-1);
        bool strict=page.CanTransferDocument,relaxed=InvokeBool("IsSettledForRead",true),loading=S("_materialsLoading") is true,
            prewarmLoading=S("_materialsLoadingAsPrewarm") is true,request=Member(S("_materialsLoadRequest"),"IsPending") is true;
        var witness=S("_materialsAcceptedPrewarm");
        bool exact=witness is not null&&Equals(Member(witness,"Version"),version)&&Equals(Member(witness,"Visit"),visit)&&
            ReferenceEquals(Member(witness,"Owner"),S("_scopedCursor"))&&ReferenceEquals(Member(witness,"Document"),S("_estimate"))&&
            Equals(Member(witness,"Contract"),S("_contractId"))&&Equals(Member(witness,"Session"),S("_scopedSession"))&&
            Equals(Member(witness,"Revision"),S("_serverRevision"))&&Equals(Member(witness,"Nonce"),S("_scopedReadNonce"))&&
            Equals(Member(witness,"Connection"),S("_sqlConnectionString"))&&Member(witness,"AcceptedFormatterOwner") is null&&
            Member(witness,"Kinds") is IReadOnlySet<string> expectedKinds&&S("_scopedFeedKinds") is IReadOnlySet<string> currentKinds&&expectedKinds.SetEquals(currentKinds);
        bool hidden=Equals(S("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible&&
            !Named<FrameworkElement>(page,"MaterialsPanel").IsVisible;
        bool passive=!strict&&relaxed&&!page.HasCellRecovery&&loading&&prewarmLoading&&request&&exact&&hidden;
        var identity=Member(S("_scopedEstimateIdentity"),"Owner");var financial=Member(S("_scopedEstimateFinancial"),"Original");
        var graph=Member(financial,"Graph");
        Console.WriteLine($"EMPTY_KP_UI_ACTIVITY phase={phase} contract={S("_contractId")} strict={strict} relaxed_hidden={relaxed} " +
            $"cache_rw={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} " +
            $"nested={page.HasNestedCacheActivity} nested_async={page.NestedCacheAsyncInProgress} estimate_edit={InvokeBool("HasActiveEstimateEdit")} " +
            $"cost_edit={InvokeBool("HasActiveCostGridEdit")} hidden_estimate={hidden} material_loading={loading} material_prewarm={prewarmLoading} " +
            $"scheduled={S("_materialsPrewarmScheduled")} load_version={version} visit={visit} pending_request={request} exact_reader={exact} passive_only={passive} " +
            $"native_task={(Member(witness,"Read") as Task)?.Status} material_busy={S("_materialsBusy")} material_data={S("_materialsData") is not null} " +
            $"material_grid_source={(Member(page,"MaterialsGrid") as DataGrid)?.ItemsSource is not null} material_supplier={S("_materialsSupplierPublication") is not null} " +
            $"material_order={S("_materialsPendingOrder") is not null} material_export={S("_materialsExcelCancellation") is not null} " +
            $"material_view_pending={Member(S("_materialsViewProjection"),"IsPending")} summary_loading={S("_summaryLoading")} totals_loading={S("_totalsLoading")} " +
            $"inline_loading={S("_inlineStagesLoading")} refreshing={S("_refreshing")} scoped_write={S("_scopedWritePending")} " +
            $"unresolved={S("_scopedUnresolved") is not null} confirmed_readback={S("_scopedConfirmedReadback") is not null} conflict={S("_serverConflict")} " +
            $"native_company={Member(identity,"CompanyId")} native_identity_current={ReferenceEquals(S("_scopedIdentityCursor"),S("_scopedCursor"))} " +
            $"native_financial_same_owner={Equals(Member(financial,"Identity"),identity)} native_graph_complete={Member(graph,"HasCompleteNativeSnapshot")} " +
            $"native_graph_linked={Member(graph,"HasOtherContract")} native_graph_linked_terms={Member(graph,"HasLinkedWarmTerms")}");
        Console.Out.Flush();return new(version,strict,relaxed,loading,prewarmLoading,request,exact,passive);
    }
    private sealed record Counts(long Contracts,long Objects,long Systems,long Positions,long Acts,long Agreements,long Audit,long Indexes,long Journal);
    private static Counts ReadCounts(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.objects),
              (SELECT COUNT_BIG(*) FROM dbo.systems),(SELECT COUNT_BIG(*) FROM dbo.positions),
              (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.agreements),
              (SELECT COUNT_BIG(*) FROM dbo.change_log),
              (SELECT COUNT_BIG(*) FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts')),
              (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations);
            """,conn,tx);
        using var reader=cmd.ExecuteReader();Need(reader.Read(),"missing baseline counts");
        var result=new Counts(Int(reader,0),Int(reader,1),Int(reader,2),Int(reader,3),Int(reader,4),Int(reader,5),Int(reader,6),Int(reader,7),Int(reader,8));
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous baseline counts");reader.Close();tx.Commit();return result;
    }
    // Compare exact raw existing directory, document and legal rows on the
    // two isolated snapshots; the one generated ID is verified separately.
    private static object[][] FreshOriginals(string cs,string nonce,long excluded=FreshGeneratedId)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects ORDER BY id;
            SELECT * FROM dbo.contracts WHERE id<>@generated ORDER BY id;
            SELECT * FROM dbo.agreements ORDER BY id;
            SELECT * FROM dbo.companies ORDER BY id;
            SELECT * FROM dbo.tags ORDER BY id;
            """,conn,tx);cmd.Parameters.Add("@generated",SqlDbType.BigInt).Value=excluded;
        using var reader=cmd.ExecuteReader();var rows=new List<object[]>();int tables=0;
        do{tables++;while(reader.Read()){var row=new object[reader.FieldCount];Need(reader.GetValues(row)==row.Length,"short L raw original");rows.Add(row);}}while(reader.NextResult());
        Need(tables==5&&rows.Count==95,"unexpected L original record counts");reader.Close();tx.Commit();return rows.ToArray();
    }
    private static bool SameFreshOriginals(object[][] a,object[][] b)=>a.Length==b.Length&&a.Zip(b).All(pair=>pair.First.Length==pair.Second.Length&&
        pair.First.Zip(pair.Second).All(fields=>(fields.First,fields.Second) switch
        {
            (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
            (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
            (Array x,Array y)=>System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
            _=>Equals(fields.First,fields.Second)
        }));
    private static bool NativeFolderReady(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        bool ready=SqlEmptyKpFolderIndex.Ready(conn,tx)&&SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default)&&
            SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default).Contains(SqlEmptyKpCreateCommand.FixtureKind);
        tx.Commit();return ready;
    }
    private static long ReadGeneratedId(string cs,string nonce,SqlWriteIntent intent,Guid owner)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var sql=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations;
            """,conn);
        using var r=sql.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==intent.OperationId&&r.GetGuid(1)==owner&&
            ((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&r.GetInt32(3)==SqlWriteReceiptCodec.Version&&
            r.GetByte(4)==1&&!r.IsDBNull(5)&&!r.IsDBNull(6),"exact actual confirmed native creation journal missing");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),intent);
        Need(receipt.Changes is [var change]&&change.Target==intent.Changes.Single().Target&&
            change.Before.MatchesNative(null)&&change.After.MatchesNative(intent.OperationId.ToString("N")),"exact empty KP native receipt mismatch");
        var generated=(byte[])r.GetValue(6);Need(!r.Read()&&!r.NextResult(),"more than one native operation");
        return SqlWriteGeneratedIds.Decode(generated,intent,nonce,1).Single();
    }
    private static long VerifyNative(string cs,string nonce,SqlEmptyKpCreateCommand.Basis before,
        SqlWriteFeedCursor floor,long id,SqlServerWorkspace.NewContractData input)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,floor);
        var after=SqlEmptyKpCreateCommand.Read(conn,tx,before.ObjectId,cursor,locked:false,default);
        long order=checked((before.Members.Max(m=>m.Order)??0L)+1);
        Need(cursor.IsCompletedContinuationOf(floor)&&SqlEmptyKpCreateCommand.MatchesMembership(before,after,new(id,order,Company)),
            "created native ID/order is not in the exact original object folder");
        using var sql=new SqlCommand("""
            SELECT c.id,c.object_id,c.kind,c.name,c.number,c.[date],c.vat_rate,c.company_id,c.[order],
                c.base_contract_id,c.agreement_id,c.annex_number,c.stage_of,c.stage_no,c.stage_rest,c.locked,
                c.kp_phase,c.form,c.smr_mode,c.smr_percent,c.smr_amount,c.transport_amount,c.pnr_amount,c.created_at,
                (SELECT COUNT_BIG(*) FROM dbo.systems s WHERE s.contract_id=c.id),
                (SELECT COUNT_BIG(*) FROM dbo.acts a WHERE a.contract_id=c.id),
                (SELECT COUNT_BIG(*) FROM dbo.contracts n WHERE n.stage_of=c.id OR n.base_contract_id=c.id)
            FROM dbo.contracts c WHERE c.id=@id;
            SELECT id,ts,entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log
            WHERE entity=N'contract' AND entity_id=@id AND action=N'create';
            """,conn,tx);
        sql.Parameters.AddWithValue("@id",id);
        using var r=sql.ExecuteReader();
        Need(r.Read()&&Int(r,0)==id&&Int(r,1)==before.ObjectId&&r.GetString(2)=="kp"&&
            r.GetString(3)==input.Name&&r.GetString(4)==input.Number&&r.GetString(5)==input.Date&&r.GetDouble(6)==Vat&&
            Int(r,7)==Company&&Int(r,8)==order&&r.IsDBNull(9)&&r.IsDBNull(10)&&r.GetString(11)==""&&r.IsDBNull(12)&&r.IsDBNull(13)&&
            !Convert.ToBoolean(r.GetValue(14))&&!Convert.ToBoolean(r.GetValue(15))&&r.GetString(16)=="volumes"&&r.GetString(17)==""&&
            r.GetString(18)=="sum"&&Convert.ToDouble(r.GetValue(19))==0d&&Convert.ToDouble(r.GetValue(20))==0d&&
            Convert.ToDouble(r.GetValue(21))==0d&&Convert.ToDouble(r.GetValue(22))==0d&&!r.IsDBNull(23)&&
            Int(r,24)==0&&Int(r,25)==0&&Int(r,26)==0&&!r.Read()&&r.NextResult(),"native empty KP header/dependencies mismatch");
        Need(r.Read()&&Int(r,0)>0&&!r.IsDBNull(1)&&r.GetString(2)=="contract"&&Int(r,3)==id&&r.GetString(4)=="create"&&
            r.GetString(5)==before.Name+": "+Documents.ContractTitleText("kp",input.Number,input.Date,input.Name)&&Int(r,6)==id&&Int(r,7)==before.ObjectId,
            "exact native creation audit mismatch");
        long audit=Int(r,0);Need(!r.Read()&&!r.NextResult(),"duplicate creation audit");r.Close();tx.Commit();return audit;
    }

    private const string DopRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812p-empty-dop-qa",DopDatabase="GmcSmetaPilot_TxMeasure_20261228EmptyDopCreateM",DopDeployment="967e8e187b184a008ae6e3a530c62fb0";
    private static readonly Guid DopDatabaseId=Guid.Parse("a62b7531-15b4-4998-bcc9-bbbb53c2c355"),DopEpoch=Guid.Parse("8b220ad2-e791-48b5-af15-60c9942242fc");
    private const int DopOwner=20020,DopParent=30074,DopPeer=30075;
    private const long DopLegal=12,DopCompany=1;
    private static string DopMarker=>Path.Combine(DopRoot,"empty-dop-create-attempt.json");
    private static int RunFreshDop(string manifestPath)
    {
        Application? app=null;MainWindow? window=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        string phase="preflight";
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("EMPTY_DOP_UI timeout phase="+phase+"; never replay consumed fixture");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_INPUT_EMPTY_KP_FRESH_L_MANIFEST"))&&Environment.MachineName==FreshServer&&
                Path.GetFullPath(manifestPath)==Path.Combine(DopRoot,"approved-target.json")&&!File.Exists(DopMarker),"exact pristine isolated M required");
            string Text(System.Text.Json.JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
            using var manifest=System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));var targetInfo=manifest.RootElement;
            Need(Text(targetInfo,"Server")==FreshServer&&Text(targetInfo,"Database")==DopDatabase&&Guid.Parse(Text(targetInfo,"DatabaseGuid"))==DopDatabaseId&&Text(targetInfo,"EvidenceDirectory")==DopRoot,"wrong M manifest");
            using var install=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(DopRoot,"installation-status.json")));var status=install.RootElement;
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==FreshServer&&Text(status,"Database")==DopDatabase&&Guid.Parse(Text(status,"DatabaseGuid"))==DopDatabaseId&&
                Text(status,"Deployment")==DopDeployment&&Guid.Parse(Text(status,"Epoch"))==DopEpoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong M install");
            var cs=Text(targetInfo,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,FreshServer,DopDatabase,DopDatabaseId);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,DopDeployment,DopEpoch,default).GetAwaiter().GetResult();
            var nonce=lease.Nonce;using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(nonce==DopDeployment&&lease.Cursor.ProtocolEpoch==DopEpoch&&!lease.Cursor.IsPartial,"owned M startup mismatch");
            var parent=lease.Documents.Single(d=>d.Id==DopParent);var folder=lease.Objects.Single(x=>x.Id==DopOwner);
            Need(SqlEmptyDopCreateCommand.SupportsParent(parent)&&parent.ObjectId==DopOwner&&parent.CompanyId==DopCompany&&parent.LegalIdentity?.AgreementId==DopLegal&&parent.Positions==6&&!folder.Archived&&
                !lease.Documents.Any(d=>d.BaseContractId==DopParent||d.StageOf==DopParent),"exact active first DS parent differs");
            var basis=SqlEmptyDopCreateCommand.CaptureAsync(cs,nonce,parent,lease.Cursor).GetAwaiter().GetResult();
            Need(basis.Folder.ObjectId==DopOwner&&basis.Folder.Form==""&&basis.Folder.Members.SequenceEqual([new SqlEmptyKpCreateCommand.Member(DopParent,1,DopCompany),new(DopPeer,2,DopCompany)])&&
                basis.Card.Target.Id==DopLegal&&basis.Card.Company.Id==DopCompany&&basis.Card.Company.VatRate==5m&&basis.LegalMembers.SequenceEqual(new long[]{DopParent,DopPeer}),"exact M native parent/legal/member basis differs");
            var counts=ReadCounts(cs,nonce);Need(counts is {Contracts:53,Objects:24,Agreements:13,Audit:27657,Journal:0},"wrong pristine native M counts");
            var originals=FreshOriginals(cs,nonce);
            Console.WriteLine("EMPTY_DOP_UI_BASELINE parent=30074 peer=30075 object=20020 legal=12 company=1 original_positions=6 journal=0");
            var profile=Path.Combine(DopRoot,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(window,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"M actual workspace"),"startup failed");
            window.RetentionOpen(DopParent);var host=Named<ContentControl>(window,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==DopParent,"actual M parent estimate");
            var page=(EstimateView)host.Content;Need(Member(window,"CurrentMode") is NavigationMode.Contracts&&Member(window,"ScopedShellCursor") is SqlWriteFeedCursor floorCursor&&floorCursor.ProtocolEpoch==DopEpoch,"actual M shell owner differs");
            var floor=(SqlWriteFeedCursor)Member(window,"ScopedShellCursor")!;var own=(Guid)Member(window,"_emptyDopSession")!;Need(own!=Guid.Empty,"actual first DS own session absent");
            var current=Wait(SqlEmptyDopCreateCommand.CaptureAsync(cs,nonce,parent,floor),"M exact current parent/legal capture");
            const string number="S01-QA-EMPTY-DS-28122026",date="28.12.2026",name="S01 QA exact first empty DS";
            var input=new SqlServerWorkspace.NewContractData("dop",number,date,name,DopCompany,DopParent);
            var more=Named<Button>(page,"MoreActionsButton");var menu=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
            var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Создать допсоглашение к этому приложению…"));
            Program.PumpUntil(()=>item.IsEnabled&&menu.IsOpen&&page.CanTransferDocument,"actual admitted first DS Actions command");
            Need(ReferenceEquals(menu.PlacementTarget,more),"wrong actual first DS command owner");
            SqlConnection? heldConn=null;SqlTransaction? heldTx=null;SqlEmptyDopCreateCommand? actual=null;
            try
            {
                phase="actual_first_ds_form";
                CostTabToolbarChecks.OpenModal<ContractDialog>(()=>((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke(),form=>
                {
                    Need(ReferenceEquals(form.Owner,window)&&Named<TextBlock>(form,"ObjectText").Text==folder.Name&&
                        !Named<ComboBox>(form,"KindCombo").IsEnabled&&Equals(Member(Named<ComboBox>(form,"KindCombo").SelectedItem,"Key"),"dop")&&
                        !Named<ComboBox>(form,"BaseCombo").IsEnabled&&!Named<ComboBox>(form,"CompanyCombo").IsEnabled&&form.SelectedCompanyId==DopCompany&&
                        Named<RadioButton>(form,"EmptyRadio").IsChecked==true&&!Named<RadioButton>(form,"CopyRadio").IsEnabled&&Named<Button>(form,"ImportExcelButton").Visibility==Visibility.Collapsed,
                        "actual guarded DS form/owner controls differ");
                    Input(Named<TextBox>(form,"NumberBox"),number);Input(Named<TextBox>(form,"DateBox"),date);Input(Named<TextBox>(form,"NameBox"),name);
                    // Read-only exact row hold to witness the real pending intent;
                    // not a latency test, no artificial wait in production.
                    heldConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);heldTx=heldConn.BeginTransaction(IsolationLevel.Serializable);
                    using(var hold=new SqlCommand("SELECT id FROM dbo.contracts WITH(XLOCK,HOLDLOCK) WHERE id=@id AND object_id=@owner AND locked=0 AND kind=N'main';",heldConn,heldTx))
                    {
                        hold.Parameters.AddWithValue("@id",(long)DopParent);hold.Parameters.AddWithValue("@owner",(long)DopOwner);hold.CommandTimeout=5;
                        Need(SqlInteger.RequireInt64(hold.ExecuteScalar())==DopParent,"could not hold exact M parent");
                    }
                    using(var marker=new FileStream(DopMarker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){var bytes=System.Text.Encoding.UTF8.GetBytes($"parent={DopParent} legal={DopLegal} session={own:D} epoch={DopEpoch:D}");marker.Write(bytes);marker.Flush(true);}
                    phase="actual_ds_save";Click(Named<Button>(form,"OkButton"));
                    Need(form.Result is {Kind:"dop",CopyFrom:null,AgreementId:null,AnnexNumber:""} result&&result.BaseContractId==DopParent&&result.CompanyId==DopCompany&&
                        result.Name==name&&result.Number==number&&result.Date==date&&!form.ImportExcelRequested,"actual DS form accepted wrong intent");
                });
                Program.PumpUntil(()=>Member(Member(window,"_emptyDopPending"),"Command") is SqlEmptyDopCreateCommand,"actual DS pending before ACK");
                actual=(SqlEmptyDopCreateCommand)Member(Member(window,"_emptyDopPending"),"Command")!;
                var intent=actual.Intent;var oracle=new SqlEmptyDopCreateCommand(nonce,current,input,intent.OperationId,own).Intent;
                Need(heldTx is not null&&intent.ClientSessionId==own&&intent.ProtocolEpoch==DopEpoch&&intent.Kind==SqlEmptyDopCreateCommand.FixtureKind&&
                    intent.RequestFingerprint==oracle.RequestFingerprint&&intent.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.Contract,DopParent,"empty_dop_create")&&
                    Member(Member(window,"_emptyDopPending"),"Confirmed") is null&&ReadCounts(cs,nonce)==counts,"wrong actual or premature receipt");
                Console.WriteLine($"EMPTY_DOP_UI_SUBMITTED operation={intent.OperationId:D} exact_intent=true");
            }
            finally{try{heldTx?.Rollback();}finally{heldTx?.Dispose();heldConn?.Dispose();}}
            phase="confirmed_ds_publication";
            Program.PumpUntil(()=>Member(window,"_emptyDopPending") is null&&Member(window,"_emptyDopBusy") is false&&Member(window,"_openDocumentId") is int opened&&opened==FreshGeneratedId&&
                host.Content is EstimateView p&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==opened,"actual confirmed new DS opens");
            Need(actual is not null&&ReadGeneratedId(cs,nonce,actual.Intent,own)==FreshGeneratedId,"wrong durable generated DS identity");
            var rows=(IEnumerable<DocRow>)Member(window,"_docs")!;var created=rows.Single(x=>x.Id==FreshGeneratedId);
            Need(created is {Kind:"dop",Locked:false,IsStage:false,Positions:0,Total:0m}&&created.ObjectId==DopOwner&&created.BaseContractId==DopParent&&created.LegalIdentity?.AgreementId==DopLegal&&created.CompanyId==DopCompany&&
                created.Name==name&&created.Number==number&&created.Date==date&&host.Content is EstimateView editor&&Member(editor,"_estimate") is EstimateDocument doc&&doc.Positions==0&&doc.Systems==0&&doc.VatRate==5m&&doc.Totals.Total==0m&&
                !Named<Button>(editor,"UndoButton").IsEnabled&&!Named<Button>(editor,"RedoButton").IsEnabled,"generated DS actual native-empty display differs");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var checkpoint=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,floor);
                var after=SqlEmptyKpCreateCommand.Read(conn,tx,DopOwner,checkpoint,locked:false,default);
                Need(SqlEmptyKpCreateCommand.MatchesMembership(current.Folder,after,new(FreshGeneratedId,3,DopCompany))&&
                    SqlExcelCreateCommand.ReadLegalMembers(conn,tx,DopOwner,DopLegal,false,FreshGeneratedId,default).SequenceEqual(current.LegalMembers),"native new DS membership/old legal peers differ");
                using var sql=new SqlCommand("""
                    SELECT c.kind,c.object_id,c.base_contract_id,c.agreement_id,c.company_id,c.[order],c.name,c.number,c.[date],c.vat_rate,c.locked,c.stage_of,c.stage_no,c.stage_rest,c.annex_number,
                        (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=c.id),(SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=c.id)
                    FROM dbo.contracts c WHERE c.id=@id;
                    """,conn,tx);sql.Parameters.AddWithValue("@id",(long)FreshGeneratedId);using var rd=sql.ExecuteReader();
                Need(rd.Read()&&rd.GetString(0)=="dop"&&Int(rd,1)==DopOwner&&Int(rd,2)==DopParent&&Int(rd,3)==DopLegal&&Int(rd,4)==DopCompany&&Int(rd,5)==3&&
                    rd.GetString(6)==name&&rd.GetString(7)==number&&rd.GetString(8)==date&&rd.GetDouble(9)==5d&&!rd.GetBoolean(10)&&rd.IsDBNull(11)&&rd.IsDBNull(12)&&!rd.GetBoolean(13)&&rd.GetString(14)==""&&Int(rd,15)==0&&Int(rd,16)==0&&!rd.Read()&&!rd.NextResult(),"actual SQL new empty DS header/relations differ");
                rd.Close();tx.Commit();
            }
            var expected=counts with{Contracts=counts.Contracts+1,Audit=counts.Audit+1,Journal=1};
            Need(ReadCounts(cs,nonce)==expected&&SameFreshOriginals(originals,FreshOriginals(cs,nonce)),"old documents/legal/directory changed");
            window.Close();Need(!window.IsVisible,"clean actual shell close refused");window=null;
            Need(ReadCounts(cs,nonce)==expected&&!File.Exists(meta.ReportPath)&&File.Exists(DopMarker),"normal close repeated action or global revision access");
            Console.WriteLine("EMPTY_DOP_UI_RESULT parent=30074 created=40075 legal=12 company=1 exact_generated_receipt=true actual_actions=true actual_empty_open=true exact_old_objects_contracts_agreements_companies_tags=true journal=1 clean_close=true meta_rev=0 no_invented_undo=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();if(File.Exists(DopMarker)||window is not null&&(Member(window,"_emptyDopPending") is not null||Member(window,"_emptyDopBusy") is true))Environment.Exit(1);return 1;}
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }

    internal static int Run()
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_HEADER_FRESH_Q_MANIFEST") is {Length:>0} linkedManifest)
            return RuntimeHeaderNumberDateActualChecks.Run(linkedManifest,linked:true);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_HEADER_NUMBER_DATE_FRESH_P_MANIFEST") is {Length:>0} headerManifest)
            return RuntimeHeaderNumberDateActualChecks.Run(headerManifest);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_KP_APPLICATION_FRESH_O_MANIFEST") is {Length:>0} applicationManifest)
            return RuntimeKpApplicationActualChecks.Run(applicationManifest);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_EMPTY_KP_TRASH_FRESH_N_MANIFEST") is {Length:>0} trashManifest)
            return RuntimeFinalQaEmptyTrashChecks.RunFreshN(trashManifest);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_EMPTY_DOP_TRASH_AG_MANIFEST") is {Length:>0} staleDopTrashManifest)
            return RuntimeFinalQaEmptyTrashChecks.RunFreshDopTrash(staleDopTrashManifest,stale:true);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_EMPTY_DOP_TRASH_AF_MANIFEST") is {Length:>0} dopTrashManifest)
            return RuntimeFinalQaEmptyTrashChecks.RunFreshDopTrash(dopTrashManifest);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_EMPTY_DOP_FRESH_M_MANIFEST") is {Length:>0} dopManifest)
            return RunFreshDop(dopManifest);
        Application? app=null;MainWindow? window=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        var freshPath=Environment.GetEnvironmentVariable("GMC_INPUT_EMPTY_KP_FRESH_L_MANIFEST");bool freshL=!string.IsNullOrEmpty(freshPath);
        var firstPath=Environment.GetEnvironmentVariable(RuntimeFinalQaCatalogOffersChecks.FirstManifestFlag);
        bool firstCatalog=!string.IsNullOrEmpty(firstPath),freshRuntime=freshL||firstCatalog;
        string? firstMarker=null;
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        try
        {
            Need(!freshL||!firstCatalog,"ambiguous fresh empty KP manifests");
            var first=firstCatalog?RuntimeFinalQaCatalogOffersChecks.RequireFirstTarget(firstPath!):null;
            firstMarker=first?.Marker;
            bool companySource=freshRuntime||Environment.GetEnvironmentVariable("GMC_INPUT_EMPTY_KP_COMPANY_SOURCE")=="1";
            string database=first?.Database??(freshL?FreshDatabase:companySource?CompanyDatabase:Database),
                deployment=first?.Deployment??(freshL?FreshDeployment:companySource?CompanyDeployment:Deployment);
            Guid databaseId=first?.DatabaseGuid??(freshL?FreshDatabaseId:companySource?CompanyDatabaseId:DatabaseId),
                epoch=first?.Epoch??(freshL?FreshEpoch:companySource?CompanyEpoch:Epoch);
            int sourceDocument=companySource?CompanySourceDocument:SourceDocument,sourceOwner=companySource?CompanyOwner:Owner;
            long? sourceCompany=companySource?Company:null;
            var originalFolder=companySource?CompanyOriginalFolder:OriginalFolder;
            if(!freshRuntime)Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==databaseId&&
                Env("GMC_COST_DEPLOYMENT")==deployment&&Guid.Parse(Env("GMC_COST_EPOCH"))==epoch,"only the exact installed synthetic KP fixture");
            string cs=first?.ConnectionString??(freshL?FreshConnection(freshPath!):Env("GMC_SMETA_SQL_CONNECTION"));var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,database,databaseId);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            using var meta=freshRuntime?SqlStrictMetaRevGuard.BeginOwned(cs,lease.Nonce):null;
            var source=lease.Documents.Single(d=>d.Id==sourceDocument);
            var obj=lease.Objects.Single(o=>o.Id==source.ObjectId&&!o.Archived);
            Need(source is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null}&&
                source.ObjectId==sourceOwner&&obj.Id==sourceOwner&&source.CompanyId==sourceCompany&&source.LegalIdentity?.AgreementId is null&&
                (!companySource||!lease.Documents.Any(d=>d.BaseContractId==sourceDocument||d.StageOf==sourceDocument))&&
                lease.Cursor.ProtocolEpoch==epoch&&NativeFolderReady(cs,lease.Nonce),
                "exact active ordinary source or administrative folder index/typed kind missing (never prepare from button)");
            var nativeCounts=ReadCounts(cs,lease.Nonce);Need(nativeCounts.Journal==0,"fixture already used; no replay");
            string? profile=null;
            object[][]? freshOriginals=null;
            if(freshRuntime)
            {
                Need(nativeCounts is {Contracts:53,Objects:24,Agreements:13,Audit:27657},"wrong pristine native empty KP baseline counts");
                if(firstCatalog)Need(nativeCounts.Systems==2051&&nativeCounts.Positions==20979,"wrong reviewed first-catalog original counts");
                freshOriginals=FreshOriginals(cs,lease.Nonce,firstCatalog?0:FreshGeneratedId);
                profile=Path.Combine(first?.EvidenceDirectory??FreshRoot,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
                Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            }
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            if(profile is not null)RuntimeArchivedAttachmentMenuChecks.Set(window,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            window.InitializeWorkspaceNavigation();window.Show();
            Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"actual runtime workspace"),"workspace startup failed");
            window.RetentionOpen(sourceDocument);var host=Named<ContentControl>(window,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView page&&page.IsLoaded&&page.CanTransferDocument&&
                Member(page,"_estimate") is EstimateDocument openedSource&&openedSource.ContractId==sourceDocument,"actual existing KP on selected folder");
            Need(Member(window,"CurrentMode") is NavigationMode.Kp&&Member(window,"ScopedShellNonce") is string nonce&&nonce==lease.Nonce&&
                Member(window,"ScopedShellCursor") is SqlWriteFeedCursor sealedCursor&&!sealedCursor.IsPartial&&sealedCursor.ProtocolEpoch==epoch&&
                Member(window,"_emptyKpPending") is null&&Member(window,"_emptyKpBusy") is false,"actual current scoped KP shell required");
            var sourcePage=(EstimateView)host.Content;
            PageActivity? passiveBeforePicker=null;bool passiveRetired=false;
            PageActivity Observe(string phase)
            {
                var activity=ReportPageActivity(sourcePage,phase);
                if(activity.PassiveOnly)passiveBeforePicker??=activity;
                if(passiveBeforePicker is {} passive&&activity.Strict&&activity.Version==passive.Version+1&&
                    !activity.Loading&&!activity.RequestPending&&!activity.ExactReader)passiveRetired=true;
                return activity;
            }
            Observe("source_open");
            var floor=(SqlWriteFeedCursor)Member(window,"ScopedShellCursor")!;
            var basis=Wait(SqlEmptyKpCreateCommand.CaptureAsync(cs,lease.Nonce,obj.Id,floor),"read-only exact native folder basis");
            Need(basis.ObjectId==sourceOwner&&basis.Name==obj.Name&&basis.Form==""&&basis.Members.SequenceEqual(originalFolder)&&
                basis.NativeCompanies.Single(c=>c.Display.Id==Company).VatBits==BitConverter.DoubleToInt64Bits(Vat)&&
                basis.Cursor.IsCompletedContinuationOf(floor),"native selected folder/company mismatch");
            var button=Named<Button>(window,"NewObjectButton");Need(Equals(button.Content,"Новое КП"),"actual sidebar KP caption not current");
            var selected=Member(window,"_selectedObject");Need(selected is null||selected is ObjectRow current&&current.Id==obj.Id,"wrong visible folder");
            bool pickerRequired=selected is null,picked=false,formAccepted=false;
            var input=new SqlServerWorkspace.NewContractData("kp",Number,Date,Name,Company,null);
            SqlEmptyKpCreateCommand? actual=null;Guid ownSession=(Guid)Member(window,"_emptyKpSession")!;
            Need(ownSession!=Guid.Empty,"actual UI session missing");
            // Bound the *test process only*. Never answer unrelated modal
            // warnings or invoke a second click on an unknown result.
            int stopped=0;string phase="before_sidebar";
            void Phase(string current){phase=current;Console.WriteLine("EMPTY_KP_UI_PHASE "+current);Console.Out.Flush();}
            var seen=new HashSet<Window>();
            // Capture and parent picker must run without an artificial row
            // hold. Acquire only when the exact protected form is ready to
            // submit, then observe the actual pending command before ACK.
            SqlConnection? heldConn=null;SqlTransaction? heldTx=null;
            void HoldExactParent()
            {
                Need(heldConn is null&&heldTx is null,"duplicate synthetic writer hold");
                Phase("before_exact_writer_hold");
                heldConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                heldTx=heldConn.BeginTransaction(IsolationLevel.Serializable);
                using var hold=new SqlCommand("SELECT id,name FROM dbo.objects WITH(XLOCK,HOLDLOCK) WHERE id=@object AND archived=0 AND (form IS NULL OR form=N'');",heldConn,heldTx);
                hold.Parameters.AddWithValue("@object",obj.Id);hold.CommandTimeout=5;
                using var r=hold.ExecuteReader();Need(r.Read()&&Int(r,0)==obj.Id&&r.GetString(1)==obj.Name&&!r.Read(),"could not hold exact synthetic parent row");
                Phase("exact_writer_held");
            }
            void ReleaseHold()
            {
                try{heldTx?.Rollback();}
                finally{heldTx?.Dispose();heldConn?.Dispose();heldTx=null;heldConn=null;}
            }
            bool Owned(Window w)
            {
                for(var owner=w.Owner;owner is not null;owner=owner.Owner)if(ReferenceEquals(owner,window))return true;
                return false;
            }
            using var watchdog=new System.Threading.Timer(_=>
            {
                if(Interlocked.CompareExchange(ref stopped,1,0)!=0)return;
                Console.Error.WriteLine("EMPTY_KP_UI timed out phase="+phase+"; inspect exact native journal; no retry or unrelated modal dismissal");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                try
                {
                    var owned=Application.Current.Windows.Cast<Window>().Where(w=>w.IsVisible&&w.IsLoaded&&Owned(w)).ToArray();
                    foreach(var dialog in owned.Where(seen.Add))
                    {
                        Console.WriteLine($"EMPTY_KP_UI_MODAL type={dialog.GetType().Name} owner={dialog.Owner?.GetType().Name} title={dialog.Title}");
                        // Log only a visible warning owned by this test shell
                        // or its actual new-KP form; never dismiss it.
                        if(dialog.GetType()==typeof(Window))
                        {
                            string message=string.Join(" | ",Visuals<TextBlock>(dialog).Select(t=>t.Text).Where(t=>!string.IsNullOrWhiteSpace(t)).Distinct());
                            Console.WriteLine("EMPTY_KP_UI_OWNED_WARNING "+message[..Math.Min(message.Length,500)]);
                            if(ReferenceEquals(host.Content,sourcePage))Observe("owned_warning");
                        }
                        Console.Out.Flush();
                    }
                    if(owned.Length!=1)return;
                    if(owned[0] is SectionPickerDialog picker&&!picked)
                    {
                        Need(pickerRequired&&picker.Title=="Новое КП","unexpected actual parent picker");
                        Need(Visuals<Button>(picker).Single(b=>Equals(b.Content,"+ Новый объект")).IsEnabled,
                            "new object action unavailable in KP picker");
                        var combo=Visuals<ComboBox>(picker).Single();
                        combo.SelectedItem=combo.Items.Cast<object>().Single(x=>Member(x,"Id") is long id&&id==obj.Id);
                        Need(picker.SelectedSectionId==obj.Id,"object picker did not select exact native ID");
                        picked=true;
                        Observe("before_picker_continue");
                        Phase("exact_parent_picker_selected");Click(Visuals<Button>(picker).Single(b=>Equals(b.Content,"Продолжить")));
                        if(ReferenceEquals(host.Content,sourcePage))Observe("after_picker_continue");
                    }
                    else if(owned[0] is ContractDialog form&&!formAccepted)
                    {
                        Observe("actual_form_visible");
                        Console.WriteLine($"EMPTY_KP_UI_FORM title={form.Title} exact_owner={Named<TextBlock>(form,"ObjectText").Text==obj.Name} " +
                            $"kind={Member(Named<ComboBox>(form,"KindCombo").SelectedItem,"Key")} kind_enabled={Named<ComboBox>(form,"KindCombo").IsEnabled} " +
                            $"empty={Named<RadioButton>(form,"EmptyRadio").IsChecked} copy_enabled={Named<RadioButton>(form,"CopyRadio").IsEnabled} " +
                            $"import={Named<Button>(form,"ImportExcelButton").Visibility} passive_block_observed={passiveBeforePicker is not null} exact_reader_retired={passiveRetired}");
                        // A fully installed L has the separately supported Excel adapter.
                        // Keep the old empty-only fixture's hidden-button assertion, but
                        // prove the exact existing admission before accepting a visible
                        // import option. It is never invoked by this ordinary empty test.
                        if(freshRuntime)Need(basis.CanImportExcel&&Member(window,"CanOpenExcelImport") is true&&
                            Member(window,"_shellTrashBusy") is false&&Member(window,"_excelCreatePending") is null,
                            "fresh L separately admitted Excel capability differs");
                        Need((!pickerRequired||picked)&&form.Title=="Добавить документ"&&Named<TextBlock>(form,"ObjectText").Text==obj.Name&&
                            !Named<ComboBox>(form,"KindCombo").IsEnabled&&Member(Named<ComboBox>(form,"KindCombo").SelectedItem,"Key") is string kind&&kind=="kp"&&
                            Named<RadioButton>(form,"EmptyRadio").IsChecked==true&&!Named<RadioButton>(form,"CopyRadio").IsEnabled&&
                            Named<Button>(form,"ImportExcelButton").Visibility==(freshRuntime?Visibility.Visible:Visibility.Collapsed),"actual new KP form is not the protected empty route");
                        Input(Named<TextBox>(form,"NumberBox"),Number);Input(Named<TextBox>(form,"DateBox"),Date);Input(Named<TextBox>(form,"NameBox"),Name);
                        var companies=Named<ComboBox>(form,"CompanyCombo");companies.SelectedItem=companies.Items.Cast<object>().Single(c=>Member(c,"Id") is long id&&id==Company);
                        Need(form.SelectedCompanyId==Company,"actual company selection mismatch");
                        var create=Named<Button>(form,"OkButton");Need(Equals(create.Content,"Создать"),"wrong actual form action");
                        var activity=Observe("actual_form_ready");
                        Console.WriteLine($"EMPTY_KP_UI_PREWARM passive_block_observed={passiveBeforePicker is not null} exact_reader_retired={passiveRetired} strict_form_ready={activity.Strict}");
                        Phase("exact_empty_form_ready");HoldExactParent();
                        if(freshRuntime)
                        {
                            using var marker=new FileStream(firstMarker??FreshMarker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                            var bytes=System.Text.Encoding.UTF8.GetBytes($"object={obj.Id} source={sourceDocument} session={ownSession:D} epoch={epoch:D}");
                            marker.Write(bytes);marker.Flush(true);
                        }
                        formAccepted=true;Click(create);Phase("actual_create_click_returned");
                        Need(form.Result is {Kind:"kp",CopyFrom:null,BaseContractId:null,AgreementId:null,AnnexNumber:""} result&&
                            result.Number==Number&&result.Date==Date&&result.Name==Name&&result.CompanyId==Company&&!form.ImportExcelRequested,"actual form accepted another proposal");
                    }
                }
                catch(Exception ex)
                {
                    timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);
                }
            };
            try
            {
                try
                {
                    Observe("before_sidebar_click");
                    Phase("actual_sidebar_click picker_required="+pickerRequired);timer.Start();Click(button);
                    Phase("actual_sidebar_click_returned");
                    Program.PumpUntil(()=>formAccepted&&Member(Member(window,"_emptyKpPending"),"Command") is SqlEmptyKpCreateCommand,"actual native command admitted before ACK");
                    Need(heldTx is not null,"actual typed command escaped before the exact writer hold");
                    actual=(SqlEmptyKpCreateCommand)Member(Member(window,"_emptyKpPending"),"Command")!;
                    var intent=actual.Intent;Phase("actual_pending_intent operation="+intent.OperationId);
                    Observe("after_native_admission");
                    var expected=new SqlEmptyKpCreateCommand(lease.Nonce,basis,input,intent.OperationId,ownSession).Intent;
                    Need(intent.ClientSessionId==ownSession&&intent.Kind==SqlEmptyKpCreateCommand.FixtureKind&&intent.ProtocolEpoch==epoch&&
                        intent.RequestFingerprint==expected.RequestFingerprint&&intent.Changes is [var change]&&
                        change.Target==new SqlWriteTarget(SqlWriteEntity.Object,obj.Id,"empty_kp_create")&&change.Expected.MatchesNative(null)&&
                        change.Desired.MatchesNative(intent.OperationId.ToString("N"))&&Member(Member(window,"_emptyKpPending"),"Confirmed") is null&&
                        ReadCounts(cs,lease.Nonce)==nativeCounts,"wrong actual immutable command or native ACK escaped before release");
                    Console.WriteLine($"EMPTY_KP_UI submitted owner={obj.Id} source={sourceDocument} source_company={sourceCompany} operation={intent.OperationId} picker={picked} no_ack=true exact_intent=true");
                }
                finally{ReleaseHold();Phase("writer_hold_released");}
                Program.PumpUntil(()=>Member(window,"_emptyKpBusy") is false&&Member(window,"_emptyKpPending") is null&&
                    Member(window,"_openDocumentId") is int opened&&opened!=sourceDocument&&host.Content is EstimateView page&&page.IsLoaded&&page.CanTransferDocument&&
                    Member(page,"_estimate") is EstimateDocument doc&&doc.ContractId==opened,"native creation and actual new estimate open");
            }
            finally{timer.Stop();Interlocked.Exchange(ref stopped,1);}
            Need(actual is not null,"actual typed native command missing");
            long generated=ReadGeneratedId(cs,lease.Nonce,actual!.Intent,ownSession);
            Need(generated is >0 and <=int.MaxValue&&basis.Members.All(m=>m.Id!=generated),"native generated identity was not new");
            if(freshL)Need(generated==FreshGeneratedId&&File.Exists(FreshMarker),"fresh L generated ID/marker differs");
            if(firstCatalog)Need(firstMarker is not null&&File.Exists(firstMarker),"first-catalog creation marker missing");
            var created=Member(window,"_docs") is IEnumerable<DocRow> docs?docs.Single(d=>d.Id==generated):throw new InvalidOperationException("Actual published navigation missing");
            Need(created.ObjectId==obj.Id&&created.Kind=="kp"&&created.Number==Number&&created.Date==Date&&created.Name==Name&&created.CompanyId==Company&&
                !created.Locked&&!created.IsStage&&!created.IsKpArchived&&created.LegalIdentity?.AgreementId is null&&created.Positions==0&&created.Total==0m&&
                Member(window,"_openDocumentId") is int openedId&&openedId==generated&&host.Content is EstimateView editor&&
                Member(editor,"_estimate") is EstimateDocument document&&document.ContractId==generated&&document.Positions==0&&document.Systems==0&&
                document.Totals.Total==0m&&document.VatRate==(decimal)Vat&&!document.Locked&&!editor.HasUnsettledCacheWrites&&
                Member(window,"ScopedShellCursor") is SqlWriteFeedCursor currentCursor&&currentCursor.IsCompletedContinuationOf(floor),"actual new empty estimate/navigation disagreed with native generated identity");
            long audit=VerifyNative(cs,lease.Nonce,basis,floor,generated,input);
            var expectedCounts=nativeCounts with{Contracts=nativeCounts.Contracts+1,Audit=nativeCounts.Audit+1,Journal=1};
            Need(ReadCounts(cs,lease.Nonce)==expectedCounts&&NativeFolderReady(cs,lease.Nonce),"creation changed unrelated native objects or folder index");
            var createdPage=(EstimateView)host.Content;
            Need(!Named<Button>(createdPage,"UndoButton").IsEnabled&&!Named<Button>(createdPage,"RedoButton").IsEnabled,
                "new document must not pretend its empty row history supports deleting creation");
            if(first is not null)
            {
                Need(meta is not null&&!File.Exists(meta.ReportPath)&&freshOriginals is not null&&
                    SameFreshOriginals(freshOriginals,FreshOriginals(cs,lease.Nonce,generated)),"actual New KP changed unrelated original records");
                Console.WriteLine($"CATALOG_FIRST_SETUP actual_new_kp=true source={sourceDocument} generated={generated} exact_creation_receipt=true journal=1");
                RuntimeFinalQaCatalogOffersChecks.RunFirstSection(createdPage,window,cs,lease.Nonce,first,checked((int)generated),sourceOwner);
                var afterCatalog=ReadCounts(cs,lease.Nonce);var expectedJournal=first.PeerStaleOffer?2:first.SingleWithTransport?6:5;
                Need(afterCatalog==(expectedCounts with{Audit=afterCatalog.Audit,Journal=expectedJournal})&&
                    !File.Exists(meta.ReportPath)&&SameFreshOriginals(freshOriginals,FreshOriginals(cs,lease.Nonce,generated)),
                    "catalogue history did not restore original directory/native counts");
                window.Close();window=null;
                Need(ReadCounts(cs,lease.Nonce)==afterCatalog,"normal close repeated catalog creation/history");
                Console.WriteLine($"CATALOG_FIRST_RESULT actual_new_kp=true exact_creation_receipt=true created={generated} first_section_undo_restored_empty={!first.PeerStaleOffer} stale_offer_refused={first.PeerStaleOffer} journal={expectedJournal} no_meta_rev=true");
                return 0;
            }
            window.Close();window=null;
            Need(ReadCounts(cs,lease.Nonce)==expectedCounts,"normal close repeated or changed native creation");
            if(freshL)
            {
                Need(meta is not null&&!File.Exists(meta.ReportPath),"forbidden global meta.rev");
                Need(freshOriginals is not null&&SameFreshOriginals(freshOriginals,FreshOriginals(cs,lease.Nonce)),"original objects/documents/legal/cards/tags changed");
                Console.WriteLine("EMPTY_KP_UI_FRESH_L exact_originals=true meta_rev=0 one_shot=true isolated=true");
            }
            Console.WriteLine($"EMPTY_KP_UI_RESULT owner={obj.Id} source={sourceDocument} source_company={sourceCompany} created={generated} audit={audit} actual_sidebar=true exact_native_receipt=true exact_generated_id=true folder_index_ready=true exact_empty_open=true journal=1 creation_undo_supported=false no_ddl=true passive_block_observed={passiveBeforePicker is not null} exact_reader_retired={passiveRetired}");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);Console.Error.Flush();
            // Never trigger the original close recovery or repeat an
            // unresolved write just to clean up a failed test process.
            if(firstMarker is not null&&File.Exists(firstMarker)||window is not null&&(Member(window,"_emptyKpPending") is not null||Member(window,"_emptyKpBusy") is true))Environment.Exit(1);
            return 1;
        }
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
