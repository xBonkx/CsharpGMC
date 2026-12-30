using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// One explicitly pinned, independently restored and activated local SQL copy.
// No setup DML, no direct writer invocation, no retry after a test submission.
internal static class RuntimeFinalQaSupplierDirectoryChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\supplier-directory-fixture-3012a";
    private const string Server="WIN-03810OJ4GLM";
    private const string Database="GmcSmetaPilot_Test_Dot_SupplierDirectory_20261230A";
    private const string FormCaption="Справочник поставщиков",MenuCaption="Справочник поставщиков…";
    private const string NewName="QA R43.20 supplier 20261230 A",CancelName="QA R43.20 cancel 20261230 A";
    private const string DuplicateFailure="A supplier with the same name already exists.";
    private const string DuplicatePrompt="SQL Server отклонил операцию.";
    private static readonly string Manifest=Path.Combine(Root,"approved-target.json");
    private static readonly string Evidence=Path.Combine(Root,"runtime-evidence");
    private static readonly string Marker=Path.Combine(Root,"supplier-directory-wpf-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_SUPPLIER_DIRECTORY: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();

    private sealed record Supplier(long Id,string Name,string Note);
    // Exact driver-native type and immutable representation (including null,
    // Float bit pattern, date and raw varbinary), not a lossy display hash.
    private sealed record Cell(string Name,string SqlType,SqlWriteValue Value);
    private sealed record NativeJournal(Guid Operation,Guid Session,byte[] Hash,byte[] Receipt,
        byte[] Notification,byte[] Generated);
    private sealed record NativeAudit(long Id,long SupplierId,DateTime Timestamp,string User,string Action,string Details,
        long? Contract,long? Object);
    private sealed record Frame(SqlWriteFeedCursor Cursor,Supplier[] Suppliers,Cell[][] Procurement,
        NativeJournal[] Journal,NativeAudit[] SupplierAudit,long AuditCount,long NewNameCount,long CancelNameCount);

    private static Cell[] Row(System.Data.Common.DbDataReader reader)
    {
        var row=new Cell[reader.FieldCount];
        for(var i=0;i<row.Length;i++)
        {
            var raw=reader.IsDBNull(i)?null:reader.GetValue(i);
            row[i]=new(reader.GetName(i),reader.GetDataTypeName(i),SqlWriteValue.From(
                raw is byte[] bytes?Convert.ToHexString(bytes):raw));
        }
        return row;
    }
    private static bool SameProcurement(Cell[][] before,Cell[][] after)=>
        before.Length==after.Length&&before.Zip(after).All(p=>p.First.SequenceEqual(p.Second));
    private static bool SameJournal(NativeJournal a,NativeJournal b)=>
        a.Operation==b.Operation&&a.Session==b.Session&&a.Hash.SequenceEqual(b.Hash)&&a.Receipt.SequenceEqual(b.Receipt)&&
        a.Notification.SequenceEqual(b.Notification)&&a.Generated.SequenceEqual(b.Generated);
    private static bool SameFrame(Frame a,Frame b)=>
        a.Cursor.IsSameCompletedCheckpoint(b.Cursor)&&a.Suppliers.SequenceEqual(b.Suppliers)&&
        SameProcurement(a.Procurement,b.Procurement)&&a.Journal.Length==b.Journal.Length&&
        a.Journal.Zip(b.Journal).All(p=>SameJournal(p.First,p.Second))&&a.SupplierAudit.SequenceEqual(b.SupplierAudit)&&
        a.AuditCount==b.AuditCount&&a.NewNameCount==b.NewNameCount&&a.CancelNameCount==b.CancelNameCount;
    private static long? Link(Cell[] row)=>row.Single(c=>c.Name=="supplier_id").Value.Value is { } raw?Convert.ToInt64(raw):null;

    private static Frame Native(string cs,string nonce,SqlWriteFeedCursor floor)=>Await(
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var (cursor,kinds,_)=SqlFeedSnapshot.CaptureSchema32ReadCursorAndKinds(conn,tx,ct,floor);
            Need(kinds.Contains(SqlSupplierDirectoryCreateCommand.FixtureKind)&&
                SqlSupplierDirectoryCreateCommand.ReviewedShape(conn,tx),"native creation capability/range/slot missing");
            var suppliers=new List<Supplier>();var procurement=new List<Cell[]>();
            var journal=new List<NativeJournal>();var audit=new List<NativeAudit>();
            // No other business payload is inspected. Native procurement peer
            // rows and prior supplier entries stay byte/type/value identical.
            using var cmd=new SqlCommand("""
                SELECT id,name,note FROM dbo.suppliers ORDER BY id;
                SELECT * FROM dbo.procurement ORDER BY id;
                SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification,generated_identity
                    FROM dbo.gmc_write_operations ORDER BY operation_id;
                SELECT id,entity_id,ts,[user],action,details,contract_id,object_id FROM dbo.change_log
                    WHERE entity=N'supplier' ORDER BY id;
                SELECT (SELECT COUNT_BIG(*) FROM dbo.change_log),
                    (SELECT COUNT_BIG(*) FROM dbo.suppliers WHERE name=@new),
                    (SELECT COUNT_BIG(*) FROM dbo.suppliers WHERE name=@cancel);
                """,conn,tx);
            cmd.Parameters.Add("@new",SqlDbType.NVarChar,SqlServerSuppliers.NameLimit).Value=NewName;
            cmd.Parameters.Add("@cancel",SqlDbType.NVarChar,SqlServerSuppliers.NameLimit).Value=CancelName;
            using var registration=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            while(reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                Need(suppliers.Count<100,"fixture must have one bounded page of supplier entries");
                suppliers.Add(new(SqlInteger.ReadInt64(reader,0),reader.GetString(1),reader.GetString(2)));
            }
            Need(reader.NextResult(),"native procurement absent");
            while(reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                Need(procurement.Count<50000,"fixture native procurement exceeds explicit test budget");
                procurement.Add(Row(reader));
            }
            Need(reader.NextResult(),"native journal absent");
            while(reader.Read())
            {
                Need(journal.Count<2&&reader.GetInt32(3)==SqlWriteReceiptCodec.Version&&reader.GetByte(4)==1&&
                    !reader.IsDBNull(5)&&!reader.IsDBNull(6)&&!reader.IsDBNull(7),"invalid/extra durable operation");
                journal.Add(new(reader.GetGuid(0),reader.GetGuid(1),(byte[])reader.GetValue(2),(byte[])reader.GetValue(5),
                    (byte[])reader.GetValue(6),(byte[])reader.GetValue(7)));
            }
            Need(reader.NextResult(),"native supplier audit absent");
            while(reader.Read())
            {
                Need(audit.Count<1000&&!reader.IsDBNull(1),"unexpected supplier audit shape/budget");
                audit.Add(new(SqlInteger.ReadInt64(reader,0),SqlInteger.ReadInt64(reader,1),reader.GetDateTime(2),
                    reader.GetString(3),reader.GetString(4),reader.GetString(5),
                    reader.IsDBNull(6)?null:SqlInteger.ReadInt64(reader,6),reader.IsDBNull(7)?null:SqlInteger.ReadInt64(reader,7)));
            }
            Need(reader.NextResult()&&reader.Read(),"native comparison counts absent");
            var auditCount=reader.GetInt64(0);var newCount=reader.GetInt64(1);var cancelCount=reader.GetInt64(2);
            Need(!reader.Read()&&!reader.NextResult(),"ambiguous native snapshot");
            return new Frame(cursor,suppliers.ToArray(),procurement.ToArray(),journal.ToArray(),audit.ToArray(),auditCount,newCount,cancelCount);
        },CancellationToken.None));

    private static long CheckCreation(Frame before,Frame after,Guid session,string nonce)
    {
        Need(after.Cursor.IsCompletedContinuationOf(before.Cursor)&&after.Cursor.Version>before.Cursor.Version&&
            after.Suppliers.Length==before.Suppliers.Length+1&&after.NewNameCount==1&&after.CancelNameCount==0&&
            SameProcurement(before.Procurement,after.Procurement)&&after.AuditCount==before.AuditCount+1&&
            after.SupplierAudit.Length==before.SupplierAudit.Length+1&&
            before.SupplierAudit.SequenceEqual(after.SupplierAudit.Take(before.SupplierAudit.Length))&&
            after.Journal.Length==1,"native creation did not preserve supplier/procurement/audit peers");
        var added=after.Suppliers.Except(before.Suppliers).Single();
        Need(before.Suppliers.All(s=>after.Suppliers.Contains(s))&&!before.Suppliers.Any(s=>s.Id==added.Id)&&
            added.Name==NewName&&added.Note==""&&after.Procurement.All(p=>Link(p)!=added.Id),"unexpected native supplier or procurement assignment");
        var audit=after.SupplierAudit.Last();
        Need(audit.SupplierId==added.Id&&audit.Action=="create"&&audit.Details==NewName&&audit.Contract is null&&audit.Object is null,
            "supplier audit belongs to another operation/owner");
        var j=after.Journal.Single();
        Need(j.Session==session&&j.Operation!=Guid.Empty,"durable receipt did not belong to actual window");
        var command=new SqlSupplierDirectoryCreateCommand(nonce,before.Cursor,NewName,j.Operation,j.Session);
        Need(j.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),
            "wrong exact durable request hash");
        var receipt=SqlWriteReceiptCodec.Decode(j.Receipt,command.Intent);
        var change=receipt.Changes.Single();
        Need(change.Target==new SqlWriteTarget(SqlWriteEntity.Supplier,1,"supplier_creation")&&change.Before.Value is null&&
            Equals(change.After.Value,NewName)&&command.DecodeConfirmedId(j.Generated,j.Generated)==added.Id&&
            j.Notification.SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,before.Cursor.ProtocolEpoch)),
            "wrong native generated supplier identity or receipt/notification");
        return added.Id;
    }

    private static bool Idle(SupplierDirectoryWindow window)=>!F<ReferenceWindowOperation>(window,"_operation").IsBusy&&
        F<object?>(window,"_pending") is null;
    private static SqlSupplierDirectoryCreateCommand.DirectorySnapshot Snapshot(SupplierDirectoryWindow window)=>
        F<SqlSupplierDirectoryCreateCommand.DirectorySnapshot>(window,"_snapshot");
    private static void Click(Button button)
    {
        button.BringIntoView();
        Need(button.IsLoaded&&button.IsVisible&&button.IsEnabled&&PresentationSource.FromVisual(button) is not null,
            "actual current supplier button unavailable");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Type(TextBox editor,string value)
    {
        Need(editor.IsLoaded&&editor.IsVisible&&editor.IsEnabled&&!editor.IsReadOnly,
            "actual supplier name editor unavailable");
        ((IValueProvider)new TextBoxAutomationPeer(editor).GetPattern(PatternInterface.Value)!).SetValue(value);
        Need(editor.Text==value,"actual editor did not accept exact local text");
    }
    private static void EnterName(SupplierDirectoryWindow window,string value)
    {
        Need(Idle(window)&&Snapshot(window).CreateReady,"actual creation capability unavailable");
        Click(F<Button>(window,"_add"));
        Need(F<bool>(window,"_creating")&&!F<Button>(window,"_save").IsEnabled,"initial name draft not empty");
        Type(F<TextBox>(window,"_name"),value);
        Need(F<Button>(window,"_save").IsEnabled,"actual Save not enabled");
    }
    private static void AssertVisiblePage(SupplierDirectoryWindow window,Frame native,long after=0)
    {
        var snapshot=Snapshot(window);
        Need(snapshot is not null&&snapshot.Cursor.IsSameCompletedCheckpoint(native.Cursor)&&snapshot.CreateReady,
            "actual directory snapshot checkpoint or capability differs");
        var list=F<ListBox>(window,"_list");
        var actual=list.Items.Cast<object>().Select(e=>P<SqlSupplierChoice>(e,"Choice")).ToArray();
        var expected=native.Suppliers.Where(s=>s.Id>after&&!string.IsNullOrWhiteSpace(s.Name)).Select(s=>(s.Id,s.Name)).ToArray();
        Need(actual.Select(c=>(c.Id,c.Name)).SequenceEqual(expected)&&
            actual.All(c=>c.ProtocolEpoch==native.Cursor.ProtocolEpoch)&&
            snapshot.Page.Choices.SequenceEqual(actual),"actual rendered supplier directory differs from native rows");
    }

    private static void Modal(MainWindow shell,Action<SupplierDirectoryWindow> exercise)
    {
        var top=(MenuItem)shell.FindName("MainMenuItem");
        top.IsSubmenuOpen=true;
        var entry=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MenuCaption));
        Need(shell.IsLoaded&&shell.IsVisible&&top.IsEnabled&&entry.IsEnabled&&
            top.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),"actual supplier menu unavailable");
        SupplierDirectoryWindow? opened=null;
        Exception? failure=null;
        bool completed=false;
        var clock=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            try
            {
                if(clock.Elapsed>TimeSpan.FromSeconds(35))throw new TimeoutException("exact native supplier modal not ready");
                var window=Application.Current.Windows.OfType<SupplierDirectoryWindow>().SingleOrDefault(w=>w.Owner==shell);
                if(window is null||!window.IsLoaded)return;
                Need(opened is null||ReferenceEquals(opened,window),"actual supplier modal replaced");
                opened=window;
                if(!Idle(window)||F<object?>(window,"_snapshot") is null)return;
                Need(window.Title==FormCaption&&window.IsVisible&&window.Owner==shell,"exact supplier form mismatch");
                timer.Stop();
                exercise(window);
                Need(Idle(window),"modal retained pending/unknown receipt");
                Click(F<Button>(window,"_close"));
                completed=true;
            }
            catch(Exception ex)
            {
                failure=ex;
                timer.Stop();
                // Do not click/close an unknown pending modal. The consumed
                // marker and watchdog preserve one-shot forensic readback.
                Console.Error.WriteLine("FINAL_QA_SUPPLIER_DIRECTORY_MODAL_RED: "+ex);
                Console.Error.Flush();
                Environment.Exit(1);
            }
        };
        timer.Start();
        try { entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
        finally { timer.Stop();top.IsSubmenuOpen=false; }
        if(failure is not null)throw failure;
        Need(completed&&opened is not null&&F<bool>(opened,"_closed")&&
            !Application.Current.Windows.OfType<SupplierDirectoryWindow>().Any(w=>w.Owner==shell),
            "actual supplier modal did not close");
    }

    internal static int Run(string manifestPath)
    {
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        var phase="preflight";
        using var watch=new System.Threading.Timer(_=>
        {
            Console.Error.WriteLine("FINAL_QA_SUPPLIER_DIRECTORY TIMEOUT phase="+phase+"; inspect SQL, never replay.");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(150),Timeout.InfiniteTimeSpan);
        try
        {
            // The coordinator independently pins GUID/deployment/epoch after
            // the sanctioned restore. The supplied manifest cannot itself
            // select another database or authorize an old attempt.
            var pinGuid=Environment.GetEnvironmentVariable("GMC_FINALQA_SUPPLIER_DIRECTORY_GUID");
            var pinDeployment=Environment.GetEnvironmentVariable("GMC_FINALQA_SUPPLIER_DIRECTORY_DEPLOYMENT");
            var pinEpoch=Environment.GetEnvironmentVariable("GMC_FINALQA_SUPPLIER_DIRECTORY_EPOCH");
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_FINAL_QA_SUPPLIER_DIRECTORY")=="1"&&
                Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==Server&&
                Path.GetFullPath(manifestPath)==Manifest&&!File.Exists(Marker)&&
                Guid.TryParseExact(pinGuid,"N",out _)&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(pinDeployment!)&&
                SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(pinEpoch!),"explicit fresh pinned supplier fixture required");
            var guid=Guid.ParseExact(pinGuid!,"N");
            var epoch=Guid.ParseExact(pinEpoch!,"N");
            using var manifest=JsonDocument.Parse(File.ReadAllText(Manifest));
            var m=manifest.RootElement;
            string S(JsonElement e,string k)=>e.GetProperty(k).GetString()??"";
            Need(guid!=Guid.Empty&&epoch!=Guid.Empty&&S(m,"Server")==Server&&S(m,"Database")==Database&&
                Guid.Parse(S(m,"DatabaseGuid"))==guid&&S(m,"EvidenceDirectory")==Evidence,"wrong approved supplier fixture");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(Evidence,"installation-status.json")));
            var st=installed.RootElement;
            Need(S(st,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&S(st,"Server")==Server&&S(st,"Database")==Database&&
                Guid.Parse(S(st,"DatabaseGuid"))==guid&&S(st,"Deployment")==pinDeployment&&Guid.Parse(S(st,"Epoch"))==epoch&&
                st.GetProperty("ContractVersion").GetInt32() is (1 or 2)&&st.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),
                "invalid supplier runtime installation evidence");
            var cs=S(m,"ConnectionString");
            var target=new SqlRuntimeInstallTarget(cs,Server,Database,guid);
            using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,pinDeployment!,epoch,default));
            var nonce=lease.Nonce;
            using var strict=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(nonce==pinDeployment&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial,"owned runtime mismatch");
            var original=Native(cs,nonce,lease.Cursor);
            Need(original.Journal.Length==0&&original.NewNameCount==0&&original.CancelNameCount==0&&
                original.Suppliers.Length is >0 and <100&&original.Procurement.Any(p=>Link(p) is long id&&original.Suppliers.Any(s=>s.Id==id))&&
                original.Cursor.IsSameCompletedCheckpoint(lease.Cursor),"not a pristine one-page directory with linked procurement peer");
            // Marker before any actual window gesture, never overwritten.
            using(var marker=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(marker,new{databaseGuid=guid,epoch,deployment=nonce,started=DateTime.UtcNow});
            var profile=Path.Combine(Root,"profile-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();
            shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"supplier workspace actual startup");
            Need(init.GetAwaiter().GetResult(),"actual workspace not initialized");
            shell.Activate();

            Frame? created=null;long createdId=0;Guid owner=Guid.Empty;
            Modal(shell,window=>
            {
                phase="actual local Add/Cancel";
                AssertVisiblePage(window,original);
                EnterName(window,CancelName);
                Click(F<Button>(window,"_cancel"));
                Need(!F<bool>(window,"_creating")&&F<TextBox>(window,"_name").Text==""&&
                    !F<Button>(window,"_save").IsEnabled&&Idle(window)&&SameFrame(original,Native(cs,nonce,original.Cursor)),
                    "Cancel acquired native mutation or left a draft");
                Console.WriteLine("SUPPLIER_DIRECTORY_CANCEL_PASS J0 exact native rows unchanged");
                phase="actual Add/Save";
                owner=F<Guid>(window,"_session");
                EnterName(window,NewName);
                Click(F<Button>(window,"_save"));
                Program.PumpUntil(()=>Idle(window)&&F<object?>(window,"_snapshot") is not null&&Snapshot(window).CreatedId.HasValue,
                    "actual supplier own receipt/readback");
                created=Native(cs,nonce,original.Cursor);
                createdId=CheckCreation(original,created,owner,nonce);
                var snapshot=Snapshot(window);
                var selected=F<ListBox>(window,"_list").SelectedItem;
                Need(snapshot.CreatedMatches&&snapshot.CreatedId==createdId&&snapshot.Cursor.IsSameCompletedCheckpoint(created.Cursor)&&
                    selected is not null&&P<SqlSupplierChoice>(selected,"Choice").Id==createdId&&
                    F<TextBlock>(window,"_hint").Text==$"Поставщик создан: #{createdId}.","actual selected generated supplier mismatch");
                AssertVisiblePage(window,created,createdId-1);
                Console.WriteLine($"SUPPLIER_DIRECTORY_CREATE_PASS J1 generated_id={createdId} no_assignment=true exact_native_peer=true");
            });
            Need(created is not null&&createdId>0&&owner!=Guid.Empty,"first supplier modal did not settle");
            var retained=created!;
            Modal(shell,window=>
            {
                phase="actual reopen";
                Need(F<Guid>(window,"_session")!=owner,"reopen must have a separate window/session");
                AssertVisiblePage(window,retained);
                Need(F<ListBox>(window,"_list").Items.Cast<object>()
                    .Any(e=>P<SqlSupplierChoice>(e,"Choice").Id==createdId&&P<SqlSupplierChoice>(e,"Choice").Name==NewName)&&
                    SameFrame(retained,Native(cs,nonce,retained.Cursor)),"reopened supplier missing or native data changed");
                phase="actual duplicate refusal";
                int duplicate=0;
                void Observe(object? _,FirstChanceExceptionEventArgs args)
                {
                    if(args.Exception is SqlWriteDependencyException&&args.Exception.Message==DuplicateFailure)
                        Interlocked.Increment(ref duplicate);
                }
                EnterName(window,NewName);
                AppDomain.CurrentDomain.FirstChanceException+=Observe;
                try
                {
                    RuntimeFinalQaBlankTagSaveChecks.ActWithPrompt(window,()=>Click(F<Button>(window,"_save")),
                        FormCaption,DuplicatePrompt,"ОК");
                    Program.PumpUntil(()=>Idle(window)&&F<object?>(window,"_snapshot") is not null,"actual duplicate terminal refusal");
                }
                finally{AppDomain.CurrentDomain.FirstChanceException-=Observe;}
                Need(Volatile.Read(ref duplicate)>0&&Snapshot(window).CreateReady&&
                    SameFrame(retained,Native(cs,nonce,retained.Cursor)),"duplicate did not refuse at reviewed unique key or changed J1");
                AssertVisiblePage(window,retained);
                Console.WriteLine("SUPPLIER_DIRECTORY_DUPLICATE_PASS actual unique-name refusal; J1 native unchanged");
            });
            phase="final native readback";
            Need(SameFrame(retained,Native(cs,nonce,retained.Cursor))&&!File.Exists(strict.ReportPath),"terminal peer/receipt/strict guard differs");
            shell.Close();Need(!shell.IsVisible&&!File.Exists(strict.ReportPath),"actual supplier workspace did not close cleanly");shell=null;
            Console.WriteLine($"SUPPLIER_DIRECTORY_PASS id={createdId} J0->J1->J1 reopened=true suppliers={original.Suppliers.Length}+1 procurement={original.Procurement.Length} no_assignment=true one_shot=true");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("FINAL_QA_SUPPLIER_DIRECTORY_RED phase="+phase+" "+ex);
            Console.Error.Flush();
            if(File.Exists(Marker))Environment.Exit(1);
            return 1;
        }
        finally{shell?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
