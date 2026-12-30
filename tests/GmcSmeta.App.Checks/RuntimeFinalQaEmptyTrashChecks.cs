using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.App.Checks;

// A1968: one freshly installed optional empty-KP move/restore on the supplied
// backup. The empty document is created only by the actual protected New KP
// button, never by raw fixture DML. Never forget a trash record or replay.
internal static partial class RuntimeFinalQaEmptyTrashChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_EMPTY_TRASH_ONLY";
    private const string FreshRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812r-empty-kp-trash-qa",FreshDatabase="GmcSmetaPilot_TxMeasure_20261228EmptyKpTrashN",FreshDeployment="60ae766d1d8c4f1d929af4a821383fa0";
    private const string FreshServer="WIN-03810OJ4GLM";
    private static readonly Guid FreshDatabaseGuid=Guid.Parse("9e1c9fc0-6320-4fe2-a4db-a21aa0812c88"),FreshEpoch=Guid.Parse("a4c78888-3c40-49f2-bfdc-317b8fae72ae");
    private static bool freshNApproved;
    private static bool FreshN=>freshNApproved&&Environment.GetEnvironmentVariable(Flag)=="6";
    private static bool MixedAreaRequested=>Environment.GetEnvironmentVariable(Flag)=="3";
    private static bool WholeRectAreaRequested=>Environment.GetEnvironmentVariable(Flag)=="5";
    private static bool RectAreaRequested=>Environment.GetEnvironmentVariable(Flag)=="4"||WholeRectAreaRequested;
    private static bool LegacyAreaRequested=>Environment.GetEnvironmentVariable(Flag)=="2"||MixedAreaRequested||RectAreaRequested;
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1"||LegacyAreaRequested||FreshN;
    private static string Database=>FreshN?FreshDatabase:WholeRectAreaRequested?"GmcSmetaPilot_Test_Dot_LegacyAreaAllRect_20261228F":RectAreaRequested?"GmcSmetaPilot_Test_Dot_LegacyAreaRect_20261228E":MixedAreaRequested?"GmcSmetaPilot_Test_Dot_LegacyAreaMixed_20261228D":
        LegacyAreaRequested?"GmcSmetaPilot_Test_Dot_LegacyAreaTrash_20261228C":"GmcSmetaPilot_Test_Dot_FinalQA_EmptyTrash_20261227B";
    private static string Deployment=>FreshN?FreshDeployment:WholeRectAreaRequested?"5c2296ff085e4326a4cbd131001bbaf6":RectAreaRequested?"968042520ffc4897a3e0a10ff965a4cc":MixedAreaRequested?"f06b2f96fb4d45f887288d40ee770ae3":
        LegacyAreaRequested?"92927b88b6a048c0aae7c131c335dfaa":"37f13da9880f4055971070796c0c9cf0";
    private static Guid DatabaseGuid=>FreshN?FreshDatabaseGuid:Guid.Parse(WholeRectAreaRequested?"5a39c68c-766b-4d1b-a4d4-ababdea7a199":RectAreaRequested?"762a54c7-8e52-4a97-9f9a-1d5c5cbdd90a":MixedAreaRequested?"7d3ea273-7dcb-459a-9bef-73c6affe2b67":
        LegacyAreaRequested?"62f332bb-30c6-46b3-85a6-448a1d235e4a":"cd39f9f5-b505-4a05-bd70-ba8925703116");
    private static Guid Epoch=>FreshN?FreshEpoch:Guid.Parse(WholeRectAreaRequested?"bbeb4b22-f042-48f7-bf4d-16f751294c96":RectAreaRequested?"489cb300-d692-45f9-9936-e64576832ca8":MixedAreaRequested?"636c6523-7926-4c7a-b0bd-f34823ad4946":
        LegacyAreaRequested?"600cf486-481b-407a-a2f8-2c53d86f02d4":"b8e57c52-74cb-4f96-bdc3-8e275fbb6e4b");
    private static int Source=>LegacyAreaRequested?30072:39;
    private static int ObjectId=>LegacyAreaRequested?1:13;
    private const long Company=2;
    private const string Number="QA-EMPTY-TRASH-27B",Date="27.12.2026",Name="Final QA empty KP trash B";
    private static string AttemptPath=>FreshN?Path.Combine(FreshRoot,"empty-kp-trash-attempt.json"):WholeRectAreaRequested?@"D:\GMC-S01-Dot-Cache-20261226\legacy-area-allrect-db-20261228F\legacy-area-allrect-attempt.json":RectAreaRequested?@"D:\GMC-S01-Dot-Cache-20261226\legacy-area-rect-db-20261228E\legacy-area-rect-attempt.json":MixedAreaRequested?@"D:\GMC-S01-Dot-Cache-20261226\legacy-area-mixed-db-20261228D\legacy-area-mixed-attempt.json":
        LegacyAreaRequested?@"D:\GMC-S01-Dot-Cache-20261226\legacy-area-trash-db-20261228C\legacy-area-trash-attempt.json":
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQAEmptyTrashB-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_EMPTY_TRASH: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&
            guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Source&&!File.Exists(AttemptPath),
            "exact fresh reviewed optional empty-KP move fixture required; never replay");
    }
    internal static int RunFreshN(string manifestPath)
    {
        Application? app=null;MainWindow? main=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
                Environment.MachineName==FreshServer&&Path.GetFullPath(manifestPath)==Path.Combine(FreshRoot,"approved-target.json")&&
                !File.Exists(Path.Combine(FreshRoot,"empty-kp-trash-attempt.json"))&&string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Flag)),"exact pristine isolated N required");
            string Text(JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var targetInfo=manifest.RootElement;
            Need(Text(targetInfo,"Server")==FreshServer&&Text(targetInfo,"Database")==FreshDatabase&&Guid.Parse(Text(targetInfo,"DatabaseGuid"))==FreshDatabaseGuid&&Text(targetInfo,"EvidenceDirectory")==FreshRoot,"wrong N approved manifest");
            using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(FreshRoot,"installation-status.json")));var status=install.RootElement;
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==FreshServer&&Text(status,"Database")==FreshDatabase&&Guid.Parse(Text(status,"DatabaseGuid"))==FreshDatabaseGuid&&
                Text(status,"Deployment")==FreshDeployment&&Guid.Parse(Text(status,"Epoch"))==FreshEpoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong N runtime installation");
            var cs=Text(targetInfo,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,FreshServer,FreshDatabase,FreshDatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,FreshDeployment,FreshEpoch,default).GetAwaiter().GetResult();
            using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,lease.Nonce);
            Need(lease.Nonce==FreshDeployment&&lease.Cursor.ProtocolEpoch==FreshEpoch&&!lease.Cursor.IsPartial,"owned N startup mismatch");
            freshNApproved=true;
            Environment.SetEnvironmentVariable(Flag,"6");Environment.SetEnvironmentVariable("GMC_INPUT_DATABASE_GUID",FreshDatabaseGuid.ToString());
            Environment.SetEnvironmentVariable("GMC_COST_DEPLOYMENT",FreshDeployment);Environment.SetEnvironmentVariable("GMC_COST_EPOCH",FreshEpoch.ToString());
            var preflight=Read(cs,lease.Nonce);Need(preflight.Anchor.Journal==0&&preflight.Contracts.Count==53&&preflight.Trash.Count==39&&preflight.Counts[2]==20979&&preflight.Kinds.Count==73,"exact N pristine fixture and installed pair differ");
            var directory=FreshDirectory(cs,lease.Nonce);
            var profile=Path.Combine(FreshRoot,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();Need(Wait(main.InitializeWorkspaceAsync(offerRetry:false),"N workspace"),"startup failed");
            main.RetentionOpen(Source);var host=Named<ContentControl>(main,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView editor&&editor.IsLoaded&&editor.CanTransferDocument&&F(editor,"_estimate") is EstimateDocument d&&d.ContractId==Source,"actual N anchor estimate");
            var result=Run((EstimateView)host.Content,cs,lease.Nonce,Source);
            Need(result==0&&!File.Exists(meta.ReportPath)&&File.Exists(AttemptPath),"N real lifecycle/strict guard incomplete");
            Need(SameFreshDirectory(directory,FreshDirectory(cs,lease.Nonce)),"original N objects/legal/company/tag native values changed");
            main.Close();Need(!main.IsVisible,"clean actual shell close refused");main=null;
            Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,lease.Nonce)==3,"closing repeated or changed native writes");
            Console.WriteLine("FINAL_QA_EMPTY_TRASH_N exact_original_directory=true clean_close=true meta_rev=0 one_shot=true isolated=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();if(File.Exists(Path.Combine(FreshRoot,"empty-kp-trash-attempt.json")))Environment.Exit(1);return 1;}
        finally{main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;freshNApproved=false;}
    }

    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual control "+name);
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual button inaccessible "+b.Name+" "+b.Content);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private static void Click(MenuItem item)
    {
        Need(item.IsEnabled,"actual menu item inaccessible "+item.Header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
    }
    private static T Wait<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static void Input(TextBox t,string text)
    {Need(t.IsEnabled&&t.IsVisible&&!t.IsReadOnly,"actual input inaccessible "+t.Name);t.Focus();t.Text=text;Need(t.Text==text,"input mismatch");}
    private static string Body(Window w)=>string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(w).Select(t=>t.Text));
    private static Button Choice(Window w,string text)=>CostTabToolbarChecks.Walk<Button>(w).Single(b=>Equals(b.Content,text));
    private static void Question(Window w,Window owner,string title,string docTitle,string objectName,bool yes)
    {
        Need(w.GetType()==typeof(Window)&&ReferenceEquals(w.Owner,owner)&&w.Title==title&&Body(w).Contains(docTitle,StringComparison.Ordinal)&&
            Body(w).Contains(objectName,StringComparison.Ordinal),"unexpected owned confirmation; never answer");
        var no=Choice(w,"Нет");var approve=Choice(w,"Да");
        Need(no.IsDefault&&!approve.IsDefault,"confirmation default must be No");
        Click(yes?approve:no);
    }
    private static bool Owned(Window w,MainWindow main)
    {
        for(var owner=w.Owner;owner is not null;owner=owner.Owner)if(ReferenceEquals(owner,main))return true;
        return false;
    }
    // Same process, exact owner chain only. Unknown alerts are observed and
    // left untouched; bounded watchdog terminates only this test process.
    private static void Drive(MainWindow main,string phase,Action open,Func<bool> done,Action<Window> handle)
    {
        var before=Application.Current.Windows.Cast<Window>().ToHashSet();
        using var watchdog=new System.Threading.Timer(_=>
        {
            Console.Error.WriteLine("FINAL_QA_EMPTY_TRASH timeout "+phase+"; inspect native journal; never replay");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            try
            {
                var dialogs=Application.Current.Windows.Cast<Window>().Where(w=>!before.Contains(w)&&w.IsLoaded&&w.IsVisible&&Owned(w,main)).ToArray();
                var top=dialogs.SingleOrDefault(w=>!dialogs.Any(other=>ReferenceEquals(other.Owner,w)));
                if(top is not null)handle(top);
            }
            catch(Exception ex)
            {
                timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);
            }
        };
        Console.WriteLine("FINAL_QA_EMPTY_TRASH_PHASE "+phase);Console.Out.Flush();
        timer.Start();
        try{open();Program.PumpUntil(done,phase);}
        finally{timer.Stop();}
        Need(done(),phase+" failed");
    }

    private static object[][] FreshDirectory(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("SELECT * FROM dbo.objects ORDER BY id; SELECT * FROM dbo.agreements ORDER BY id; SELECT * FROM dbo.companies ORDER BY id; SELECT * FROM dbo.tags ORDER BY id;",conn,tx);
        using var rd=cmd.ExecuteReader();var rows=new List<object[]>();int tables=0;
        do{tables++;while(rd.Read()){var row=new object[rd.FieldCount];Need(rd.GetValues(row)==row.Length,"short N directory original");rows.Add(row);}}while(rd.NextResult());
        Need(tables==4&&rows.Count==42,"wrong N directory/legals count");rd.Close();tx.Commit();return rows.ToArray();
    }
    private static bool SameFreshDirectory(object[][] a,object[][] b)=>a.Length==b.Length&&a.Zip(b).All(pair=>pair.First.Length==pair.Second.Length&&
        pair.First.Zip(pair.Second).All(fields=>(fields.First,fields.Second) switch
        {
            (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
            (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
            (Array x,Array y)=>System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
            _=>Equals(fields.First,fields.Second)
        }));

    private sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Receipt,byte[] Generated);
    // Read immutable committed evidence only. No Lookup/reconciliation, fence,
    // manual writes, guessed IDs, or execution of the reconstructed oracle.
    private static Journal ReadJournal(string cs,string nonce,Guid session)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations WHERE client_session_id=@session;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@session",session);
        using var reader=cmd.ExecuteReader();
        Need(reader.Read()&&reader.GetGuid(1)==session&&reader.GetInt32(3)==SqlWriteReceiptCodec.Version&&
            reader.GetByte(4)==1&&!reader.IsDBNull(5)&&!reader.IsDBNull(6),"missing own exact applied durable journal");
        var result=new Journal(reader.GetGuid(0),reader.GetGuid(1),(byte[])reader.GetValue(2),(byte[])reader.GetValue(5),(byte[])reader.GetValue(6));
        Need(result.Operation!=Guid.Empty&&!reader.Read()&&!reader.NextResult(),"ambiguous native operation");
        reader.Close();tx.Commit();return result;
    }
    private static SqlWriteExecutionResult Confirmed(Journal native,SqlWriteIntent intent,Guid? exactEpoch=null)
    {
        Need(native.Operation==intent.OperationId&&native.Session==intent.ClientSessionId&&intent.ProtocolEpoch==(exactEpoch??Epoch)&&
            native.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),
            "durable journal does not prove exact typed intent");
        var decoded=SqlWriteReceiptCodec.Decode(native.Receipt,intent);
        return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,decoded.Changes){GeneratedIdentity=native.Generated});
    }

    private sealed record Snapshot(RuntimeKpPhaseMenuChecks.Native Anchor,
        Dictionary<long,Dictionary<string,SqlWriteValue>> Contracts,long[] Counts,
        IReadOnlyList<SqlServerTrash.TrashEntry> Trash, IReadOnlySet<string> Kinds);
    private static Snapshot Read(string cs,string nonce)
    {
        var anchor=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
            document:Source,objectId:ObjectId,positions:16);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.IsSameCompletedCheckpoint(anchor.Cursor)&&SqlEmptyKpFolderIndex.Ready(conn,tx)&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default)&&
            kinds.Contains(SqlEmptyKpCreateCommand.FixtureKind)&&kinds.Contains(TrashCommand.FixtureKind)&&
            kinds.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind)&&!kinds.Contains("fixture32_kp_copy")&&
            !kinds.Contains("fixture32_area_by_system")&&!kinds.Contains("fixture32_kp_rate_transfer"),
            "exact native read checkpoint/capability mismatch");
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.contracts ORDER BY id;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.objects),(SELECT COUNT_BIG(*) FROM dbo.systems),
              (SELECT COUNT_BIG(*) FROM dbo.positions),(SELECT COUNT_BIG(*) FROM dbo.acts),
              (SELECT COUNT_BIG(*) FROM dbo.agreements),(SELECT COUNT_BIG(*) FROM dbo.attachments),
              (SELECT COUNT_BIG(*) FROM dbo.smr_costs),(SELECT COUNT_BIG(*) FROM dbo.spec_revisions),
              (SELECT COUNT_BIG(*) FROM dbo.price_history),(SELECT COUNT_BIG(*) FROM dbo.agreement_migration_links);
            """,conn,tx);
        var contracts=new Dictionary<long,Dictionary<string,SqlWriteValue>>();
        using(var reader=cmd.ExecuteReader())
        {
            while(reader.Read())
            {
                long id=Convert.ToInt64(reader["id"]);var row=new Dictionary<string,SqlWriteValue>(StringComparer.Ordinal);
                for(int i=0;i<reader.FieldCount;i++)
                    if(reader.GetName(i)!="id")row.Add(reader.GetName(i),SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i)));
                contracts.Add(id,row);
            }
            Need(reader.NextResult()&&reader.Read(),"missing frozen native business counts");
            var counts=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();
            Need(!reader.Read()&&!reader.NextResult(),"ambiguous native business counts");
            reader.Close();tx.Commit();
            var trash=Wait(SqlServerTrash.ReadOwnedStageListAsync(cs,nonce,0,Epoch,default,includeStandalone:true,displayed:cursor),
                "exact native trash list");
            Need(trash.Cursor.IsSameCompletedCheckpoint(cursor),"trash and native graph checkpoints differ");
            return new(anchor,contracts,counts,trash.Entries,kinds);
        }
    }
    private static bool SameRow(Dictionary<string,SqlWriteValue> a,Dictionary<string,SqlWriteValue> b)=>
        a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var value)&&x.Value.Equals(value));
    private static void CheckFrame(Snapshot before,Snapshot now,long journal,long? extraId=null,long? trashId=null)
    {
        Need(now.Anchor.Journal==journal&&now.Anchor.Basis.Identity.SameNative(before.Anchor.Basis.Identity)&&
            now.Anchor.Basis.Controls==before.Anchor.Basis.Controls&&now.Anchor.Metadata==before.Anchor.Metadata&&
            SqlLinkedFinancialGraph.Same(before.Anchor.Graph,now.Anchor.Graph)&&now.Kinds.SetEquals(before.Kinds)&&now.Counts.SequenceEqual(before.Counts)&&
            now.Contracts.Count==before.Contracts.Count+(extraId is null?0:1)&&before.Contracts.All(kv=>
            now.Contracts.TryGetValue(kv.Key,out var row)&&SameRow(kv.Value,row))&&
            (extraId is null||!before.Contracts.ContainsKey(extraId.Value)&&now.Contracts.ContainsKey(extraId.Value))&&
            now.Trash.Count==before.Trash.Count+(trashId is null?0:1)&&before.Trash.All(e=>now.Trash.Contains(e))&&
            (trashId is null||!before.Trash.Any(e=>e.Id==trashId)&&now.Trash.Any(e=>e.Id==trashId)),
            "native untouched original headers/anchor/relations/trash or expected journal count differs");
        Console.WriteLine($"FINAL_QA_EMPTY_TRASH_FRAME journal={journal} original_headers={before.Contracts.Count} anchor_cells={before.Anchor.Graph.Cells.Count} extra={extraId} trash={trashId}");
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        if(LegacyAreaRequested)return RunLegacyArea(page,cs,nonce);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        var host=Named<ContentControl>(main,"PageHost");
        SqlWriteFeedCursor Floor()=>F(main,"ScopedShellCursor") as SqlWriteFeedCursor??throw new InvalidOperationException("native displayed cursor absent");
        IEnumerable<DocRow> Documents()=>F(main,"_docs") as IEnumerable<DocRow>??throw new InvalidOperationException("native navigation absent");
        bool Shell()=>Equals(F(main,"ScopedShellNonce"),nonce)&&Equals(F(main,"CurrentMode"),NavigationMode.Kp)&&
            Floor().ProtocolEpoch==Epoch&&!Floor().IsPartial;
        bool Settled(long id)=>Shell()&&Equals(F(main,"_openDocumentId"),checked((int)id))&&host.Content is EstimateView editor&&
            editor.IsLoaded&&editor.CanTransferDocument&&F(editor,"_materialsPrewarmScheduled") is false&&
            F(editor,"_estimate") is EstimateDocument dto&&dto.ContractId==id&&main.IsCurrentEstimatePage(checked((int)id),ObjectId,editor);
        void WaitFor(string label,Func<bool> ready)
        {
            try{Program.PumpUntil(ready,label);}
            finally{if(!ready())Console.WriteLine($"FINAL_QA_EMPTY_TRASH_WAIT phase={label} shell={Shell()} opened={F(main,"_openDocumentId")} status=<{Named<TextBlock>(main,"StatusText").Text}>");}
        }
        WaitFor("initial exact source",()=>Settled(Source));
        var baseline=Read(cs,nonce);
        Need(baseline.Anchor.Journal==0&&baseline.Contracts.Count==53&&baseline.Counts[2]==20979&&!baseline.Contracts.Values.Any(r=>r["number"].MatchesNative(Number))&&
            baseline.Anchor.Metadata is {Kind:"kp",CompanyId:Company,Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null},
            "exact pristine source and supplied dataset differ");
        var basis=Wait(SqlEmptyKpCreateCommand.CaptureAsync(cs,nonce,ObjectId,Floor()),"exact native folder");
        Need(basis.ObjectId==ObjectId&&basis.Form==""&&basis.Members.SequenceEqual([new SqlEmptyKpCreateCommand.Member(Source,1,Company)])&&
            basis.NativeCompanies.Single(c=>c.Display.Id==Company).VatBits==BitConverter.DoubleToInt64Bits(22d),"exact original folder/company differs");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Source,ObjectId,StartedUtc=DateTime.UtcNow});marker.Flush(true);
        }

        // Actual setup, distinct durable operation. No empty KP exists in the
        // seed, so the real New KP UI is the only setup permitted.
        var button=Named<Button>(main,"NewObjectButton");
        Need(Equals(button.Content,"Новое КП"),"wrong actual New KP button");
        var selected=F(main,"_selectedObject");
        Need(selected is null||selected is ObjectRow obj&&obj.Id==ObjectId,"wrong actual selected object");
        var activeObjects=F(main,"_objects") as IEnumerable<ObjectRow>??throw new InvalidOperationException("actual native object list missing");
        var targetObject=activeObjects.Single(o=>o.Id==ObjectId&&!o.Archived);
        bool pickerRequired=selected is null||!ReferenceEquals(selected,targetObject),picked=false,accepted=false;
        var input=new SqlServerWorkspace.NewContractData("kp",Number,Date,Name,Company,null);
        var createSession=(Guid)F(main,"_emptyKpSession")!;
        Drive(main,"actual New KP empty setup",()=>Click(button),
            ()=>accepted&&F(main,"_emptyKpBusy") is false&&F(main,"_emptyKpPending") is null&&F(main,"_openDocumentId") is int id&&id!=Source&&Settled(id),
            window=>
            {
                if(window is SectionPickerDialog picker&&!picked)
                {
                    Need(pickerRequired&&ReferenceEquals(picker.Owner,main)&&picker.Title=="Новое КП","unexpected object picker");
                    var combo=CostTabToolbarChecks.Walk<ComboBox>(picker).Single();
                    combo.SelectedItem=combo.Items.Cast<object>().Single(o=>F(o,"Id") is long id&&id==ObjectId);
                    Need(picker.SelectedSectionId==ObjectId,"wrong actual picked owner");
                    picked=true;Click(CostTabToolbarChecks.Walk<Button>(picker).Single(b=>Equals(b.Content,"Продолжить")));
                }
                else if(window is ContractDialog form&&!accepted)
                {
                    // Current product caption is "Добавить документ"; the
                    // older title in attempt A was a stale driver oracle.
                    bool chosen=!pickerRequired||picked,owner=ReferenceEquals(form.Owner,main),sourceCurrent=Shell()&&
                        ReferenceEquals(host.Content,page)&&main.IsCurrentEstimatePage(Source,ObjectId,page),
                        title=form.Title=="Добавить документ"&&Named<TextBlock>(form,"CaptionText").Text==form.Title,
                        objectMatch=Named<TextBlock>(form,"ObjectText").Text==basis.Name,
                        newForm=F(form,"_isNew") is true,
                        fixedKind=!Named<ComboBox>(form,"KindCombo").IsEnabled,
                        kp=Equals(F(Named<ComboBox>(form,"KindCombo").SelectedItem,"Key"),"kp"),
                        empty=Named<RadioButton>(form,"EmptyRadio").IsChecked==true,
                        copyDisabled=!Named<RadioButton>(form,"CopyRadio").IsEnabled&&Named<RadioButton>(form,"CopyRadio").IsChecked!=true,
                        baseDisabled=!Named<ComboBox>(form,"BaseCombo").IsEnabled;
                    Console.WriteLine($"FINAL_QA_EMPTY_TRASH_FORM chosen={chosen} owner={owner} source={sourceCurrent} title={title} " +
                        $"actual_title=<{form.Title}> object={objectMatch} new={newForm} kind_fixed={fixedKind} kp={kp} empty={empty} " +
                        $"copy_disabled={copyDisabled} base_disabled={baseDisabled} import={Named<Button>(form,"ImportExcelButton").Visibility}");
                    Console.Out.Flush();
                    Need(chosen&&owner&&sourceCurrent&&title&&objectMatch&&newForm&&fixedKind&&kp&&empty&&copyDisabled&&baseDisabled,
                        "not actual protected empty New KP form");
                    Input(Named<TextBox>(form,"NumberBox"),Number);Input(Named<TextBox>(form,"DateBox"),Date);Input(Named<TextBox>(form,"NameBox"),Name);
                    var companies=Named<ComboBox>(form,"CompanyCombo");
                    companies.SelectedItem=companies.Items.Cast<object>().Single(c=>F(c,"Id") is long id&&id==Company);
                    Need(form.SelectedCompanyId==Company,"wrong actual company");
                    var create=Named<Button>(form,"OkButton");Need(Equals(create.Content,"Создать"),"wrong actual creation action");
                    accepted=true;Click(create);
                    Need(form.Result is {Kind:"kp",CopyFrom:null,BaseContractId:null,AgreementId:null,AnnexNumber:""} r&&
                        r.Number==Number&&r.Date==Date&&r.Name==Name&&r.CompanyId==Company&&!form.ImportExcelRequested,"actual proposal differs");
                }
                else throw new InvalidOperationException("unapproved setup dialog "+window.Title+" / "+Body(window));
            });
        var createJournal=ReadJournal(cs,nonce,createSession);
        var createOracle=new SqlEmptyKpCreateCommand(nonce,basis,input,createJournal.Operation,createSession);
        var createResult=Confirmed(createJournal,createOracle.Intent);
        var publication=Wait(createOracle.ReadConfirmedAsync(cs,createSession,createResult),"native exact created ID and folder");
        long created=publication.Id;
        if(FreshN)Need(created==40075,"wrong exact N generated creation identity");
        Need(created>0&&!publication.Superseded&&publication.Navigation?.RestoredDocumentId==created&&Settled(created),
            "actual new document is not the native generated identity");
        var createdRow=Documents().Single(d=>d.Id==created);
        Need(MainWindow.IsKpTrashCandidate(createdRow)&&createdRow.Positions==0&&createdRow.ObjectId==ObjectId&&createdRow.CompanyId==Company&&
            createdRow.Number==Number&&createdRow.Date==Date&&createdRow.Name==Name&&createdRow.Total==0,"actual new empty navigation differs");
        string digest;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            digest=SqlServerTrash.EmptyKpPayloadDigest(SqlServerTrash.CaptureEmptyKpPayload(conn,tx,created,ObjectId));tx.Commit();
        }
        var afterCreate=Read(cs,nonce);CheckFrame(baseline,afterCreate,1,created);
        Need(afterCreate.Contracts[created]["number"].MatchesNative(Number)&&afterCreate.Contracts[created]["name"].MatchesNative(Name)&&
            afterCreate.Contracts[created]["date"].MatchesNative(Date)&&afterCreate.Contracts[created]["vat_rate"].MatchesNative(22d)&&
            Convert.ToInt64(afterCreate.Contracts[created]["order"].Value)==2,"native created header/order differs");
        Console.WriteLine($"FINAL_QA_EMPTY_TRASH_CREATED doc={created} operation={createJournal.Operation} receipt=true journal=1");

        // Current ordinary KP menus are immediate, with the native capture
        // only after the actual click. Independently read the exact preimage
        // as a test oracle, never prepare or submit a reconstructed command.
        var editor=(EstimateView)host.Content;
        var actions=Named<Button>(editor,"MoreActionsButton");
        Guid moveSession=(Guid)F(main,"_emptyKpTrashSession")!;
        TrashCommand.Original NativeMoveOriginal()
        {
            var exact=Wait(TrashCommand.CaptureOfferedAsync(cs,nonce,Floor(),created,ObjectId),"exact native move original oracle");
            Need(exact.Id==created&&exact.ObjectId==ObjectId&&exact.Digest==digest&&exact.Sections==0&&exact.Positions==0&&
                exact.ProcurementCount==0&&!exact.HasLegacyArea&&exact.Cursor.IsCompletedContinuationOf(Floor()),"exact ordinary move preimage differs");
            return exact;
        }
        MenuItem OpenMove()
        {
            WaitFor("current empty document before menu",()=>Settled(created));
            var menu=CostTabToolbarChecks.OpenMenu(actions,()=>Click(actions));
            var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Перенести пустое КП в корзину…"));
            Need(menu.IsOpen&&ReferenceEquals(menu.PlacementTarget,actions)&&item.IsEnabled&&item.Tag is null,
                "actual immediate ordinary move menu unexpectedly pre-probed or unavailable");
            return item;
        }
        var canceled=NativeMoveOriginal();var noItem=OpenMove();bool declined=false;
        Drive(main,"actual move default No",()=>Click(noItem),
            ()=>declined&&F(main,"_emptyKpTrashBusy") is false&&F(main,"_emptyKpTrashPending") is null,
            window=>
            {
                Need(!declined,"duplicate move confirmation");declined=true;
                Question(window,main,"Перенос КП в корзину",WorkspaceDeletePresentation.TargetLabel(canceled.Title,canceled.Id),
                    WorkspaceDeletePresentation.TargetLabel(basis.Name,canceled.ObjectId),yes:false);
            });
        var afterCancel=Read(cs,nonce);CheckFrame(baseline,afterCancel,1,created);
        Need(Settled(created)&&SameRow(afterCreate.Contracts[created],afterCancel.Contracts[created]),"no-op move changed actual owner/header");
        var moveOriginal=NativeMoveOriginal();var yesItem=OpenMove();bool approved=false,info=false;long trashId=0;Guid moveOperation=Guid.Empty;
        Drive(main,"actual move Yes and own native readback",()=>Click(yesItem),
            ()=>info&&F(main,"_emptyKpTrashBusy") is false&&F(main,"_emptyKpTrashPending") is null&&!Documents().Any(d=>d.Id==created),
            window=>
            {
                if(!approved)
                {
                    approved=true;Question(window,main,"Перенос КП в корзину",WorkspaceDeletePresentation.TargetLabel(moveOriginal.Title,moveOriginal.Id),
                    WorkspaceDeletePresentation.TargetLabel(basis.Name,moveOriginal.ObjectId),yes:true);
                }
                else
                {
                    Need(!info&&window.GetType()==typeof(Window)&&ReferenceEquals(window.Owner,main)&&window.Title=="КП в корзине",
                        "unexpected move settlement dialog "+window.Title);
                    var journal=ReadJournal(cs,nonce,moveSession);
                    var move=new TrashCommand(nonce,moveOriginal,journal.Operation,moveSession);
                    var result=Confirmed(journal,move.Intent);
                    Need(move.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,created,"exists")&&change.Expected.MatchesNative(true)&&change.Desired.MatchesNative(false),"wrong actual durable move intent");
                    using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                    using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                    {
                        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,move.Basis.Cursor);
                        trashId=move.ReadConfirmedEntry(conn,tx,moveSession,result,cursor,default);tx.Commit();
                    }
                    moveOperation=journal.Operation;
                    if(FreshN)Need(trashId==54,"wrong exact N trash generated identity");
                    Need(trashId>0&&Body(window).Contains("Запись №"+trashId,StringComparison.Ordinal)&&Body(window).Contains(moveOriginal.Title,StringComparison.Ordinal)&&
                        Body(window).Contains(basis.Name,StringComparison.Ordinal),"move success information does not match exact protected receipt");
                    info=true;Click(Choice(window,"ОК"));
                }
            });
        var moved=Read(cs,nonce);CheckFrame(baseline,moved,2,trashId:trashId);
        var trashEntry=moved.Trash.Single(e=>e.Id==trashId);
        Need(trashEntry is {Kind:"contract",Rows:0,StageOf:null}&&trashEntry.Title==moveOriginal.Title&&trashEntry.ObjectName==basis.Name&&
            !ReferenceEquals(host.Content,editor),"actual removed document/trash entry differs");
        Console.WriteLine($"FINAL_QA_EMPTY_TRASH_MOVED doc={created} trash={trashId} operation={moveOperation} cancel_noop=true receipt=true journal=2");

        // Actual top menu opens the owned read-only trash list; only the exact
        // generated entry is selected. Never click Forget or an unrelated modal.
        var top=Named<MenuItem>(main,"MainMenuItem");top.IsSubmenuOpen=true;
        var trashItem=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Корзина (удалённые карточки и документы)…"));
        TrashWindow? trashWindow=null;bool restoreClicked=false,restoreApproved=false;
        Guid restoreSession=(Guid)F(main,"_shellTrashSession")!;
        Drive(main,"actual trash list and restore Yes",()=>Click(trashItem),
            ()=>restoreApproved&&trashWindow is {IsVisible:false,ScopedStandaloneSelection:not null}&&
                F(main,"_shellTrashBusy") is false&&F(main,"_shellTrashPending") is null&&
                F(main,"_openDocumentId") is int opened&&opened!=Source&&opened!=created&&Settled(opened),
            window=>
            {
                if(window is TrashWindow dialog)
                {
                    Need(ReferenceEquals(dialog.Owner,main)&&(trashWindow is null||ReferenceEquals(dialog,trashWindow)),"unexpected trash window");
                    trashWindow=dialog;
                    if(restoreClicked)return;
                    var grid=Named<DataGrid>(dialog,"TrashGrid");
                    if(F(dialog,"_loadCancellation") is not null||!grid.IsEnabled)return;
                    var row=grid.Items.Cast<object>().Single(r=>F(r,"Id") is long id&&id==trashId);
                    Need(F(row,"Entry") is SqlServerTrash.TrashEntry actual&&actual==trashEntry,"actual list entry differs");
                    grid.SelectedItem=row;
                    var restore=Named<Button>(dialog,"RestoreButton");
                    Need(restore.IsEnabled&&Equals(restore.Content,"Вернуть"),"actual exact restoration unavailable");
                    restoreClicked=true;
                    // Queue this actual routed click after the current timer
                    // tick, so its nested confirmation can be inspected.
                    dialog.Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>Click(restore)));
                }
                else
                {
                    Need(restoreClicked&&!restoreApproved&&trashWindow is not null&&Body(window).Contains("Запись №"+trashId,StringComparison.Ordinal)&&
                        Body(window).Contains("Записи получат новые ID",StringComparison.Ordinal),"unexpected restore confirmation");
                    restoreApproved=true;Question(window,trashWindow!,"Восстановление из корзины",moveOriginal.Title,basis.Name,yes:true);
                }
            });
        var original=trashWindow?.ScopedStandaloneSelection??
            throw new InvalidOperationException("actual selected immutable restore original missing");
        Need(original.Entry==trashEntry&&original.RootId==created&&original.ObjectId==ObjectId&&original.DestinationExists&&
            original.Contracts.SequenceEqual([created])&&original.Agreements.Length==0&&original.LinkedContracts.Length==0&&
            original.RequiresProtectedIdentity&&original.Epoch==Epoch,"actual restore selection lacks exact protected identity");
        var restoreJournal=ReadJournal(cs,nonce,restoreSession);
        var restoreOracle=SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce,original,restoreJournal.Operation,restoreSession);
        var restoreResult=Confirmed(restoreJournal,restoreOracle.Intent);
        long restored=Wait(restoreOracle.ReadConfirmedRestoredIdAsync(cs,restoreSession,restoreResult),"native exact restored generated ID");
        if(FreshN)Need(restored==40076,"wrong exact N restored generated identity");
        Need(restored>0&&restored!=created&&!baseline.Contracts.ContainsKey(restored)&&Settled(restored),"actual restored document not native new ID");
        var afterRestore=Read(cs,nonce);CheckFrame(baseline,afterRestore,3,restored);
        Need(SameRow(afterCreate.Contracts[created],afterRestore.Contracts[restored])&&
            !afterRestore.Contracts.ContainsKey(created)&&!afterRestore.Trash.Any(e=>e.Id==trashId)&&
            Documents().Single(d=>d.Id==restored) is {Kind:"kp",CompanyId:Company,Positions:0,Locked:false,IsStage:false,StageRest:false} restoredDoc&&
            restoredDoc.ObjectId==ObjectId&&restoredDoc.Name==Name&&restoredDoc.Number==Number&&restoredDoc.Date==Date,
            "restored raw native header/active folder/empty graph differs");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            _=SqlServerTrash.CaptureEmptyKpPayload(conn,tx,restored,ObjectId);tx.Commit();
        }
        Need(new[]{createJournal.Operation,moveOperation,restoreJournal.Operation}.Distinct().Count()==3,
            "setup/move/restore receipt identities not distinct");
        Console.WriteLine($"FINAL_QA_EMPTY_TRASH_RESULT source={Source} created={created} trash={trashId} restored={restored} restore_operation={restoreJournal.Operation} actual_create=true actual_cancel=true actual_move=true actual_restore=true new_id=true raw_fields={afterRestore.Contracts[restored].Count} journal=3 distinct=3 original_headers=53 anchor_cells={baseline.Anchor.Graph.Cells.Count} permanent_delete=false");
        return 0;
    }
}
