using System.Collections;
using System.Data;
using System.Diagnostics;
using System.IO;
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
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// One pinned disposable copy; no direct business DML. All new rows and
// refusals are exercised through the actual shell menu and existing dialogs.
internal static class RuntimeFinalQaPeopleCreateChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\people-create-fixture-3012a";
    private const string Server="WIN-03810OJ4GLM",Database="GmcSmetaPilot_Test_Dot_PeopleCreate_20261230A";
    private const long InactiveId=13;
    private const string MenuCaption="\u041b\u044e\u0434\u0438 \u0438 \u0430\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u0438 (\u0434\u043b\u044f \u0434\u043e\u043f\u0443\u0441\u043a\u0430)\u2026";
    private const string PersonCaption="\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u0447\u0435\u043b\u043e\u0432\u0435\u043a\u0430",CarCaption="\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u0430\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u044c";
    private const string Save="\u0421\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c",Cancel="\u041e\u0442\u043c\u0435\u043d\u0430",Close="\u0417\u0430\u043a\u0440\u044b\u0442\u044c",Ok="\u041e\u041a";
    private const string PersonDuplicate="\u0421\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a \u0441 \u0442\u0430\u043a\u0438\u043c \u0424\u0418\u041e \u0443\u0436\u0435 \u0441\u0443\u0449\u0435\u0441\u0442\u0432\u0443\u0435\u0442.";
    private const string CarDuplicate="\u0410\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u044c \u0441 \u0442\u0430\u043a\u0438\u043c \u0433\u043e\u0441\u043d\u043e\u043c\u0435\u0440\u043e\u043c \u0443\u0436\u0435 \u0441\u0443\u0449\u0435\u0441\u0442\u0432\u0443\u0435\u0442.";
    private const string SqlRejected="SQL Server \u043e\u0442\u043a\u043b\u043e\u043d\u0438\u043b \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u044e.";
    private static readonly string Manifest=Path.Combine(Root,"approved-target.json"),Evidence=Path.Combine(Root,"runtime-evidence"),Marker=Path.Combine(Root,"people-create-wpf-attempt.json");
    private static readonly string[] PersonFields=["  QA Department Employee 20261230 A  ","  QA   post ","1.2.2000","  QA   note  "," QA employee gen "," QA post gen "];
    private static readonly string[] CarFields=["  QA Vehicle 20261230 A  "," a741bc 126 "," QA  car note "];
    private static readonly PeoplePerson DesiredPerson=new(0,"QA Department Employee 20261230 A","QA post","01.02.2000","QA note","QA employee gen","QA post gen",true,0);
    private static readonly PeopleCar DesiredCar=new(0,"QA Vehicle 20261230 A","A741BC 126","QA car note",true,0);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_PEOPLE_CREATE: "+why);}
    private static T F<T>(object target,string field)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,field);
    private static T Named<T>(PeopleView view,string name) where T:FrameworkElement=>(T)view.FindName(name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();
    internal sealed record Table(string[] Columns,string[] Types,object[][] Rows);
    internal sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Receipt,byte[] Notification,byte[]? Generated);
    internal sealed record Frame(SqlCarActiveCommand.Snapshot Snapshot,Table People,Table Cars,Table History,Journal[] Journal,long AuditCount,string AuditDigest);

    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
        _=>Equals(a,b)
    };
    internal static bool SameTable(Table a,Table b)=>a.Columns.SequenceEqual(b.Columns)&&a.Types.SequenceEqual(b.Types)&&
        a.Rows.Length==b.Rows.Length&&a.Rows.Zip(b.Rows).All(pair=>pair.First.Length==pair.Second.Length&&
            pair.First.Zip(pair.Second).All(fields=>SameValue(fields.First,fields.Second)));
    private static long Id(Table table,object[] row)=>Convert.ToInt64(row[Array.IndexOf(table.Columns,"id")]);
    private static Table Without(Table table,long id)=>table with {Rows=table.Rows.Where(row=>Id(table,row)!=id).ToArray()};
    private static bool SameJournal(Journal a,Journal b)=>a.Operation==b.Operation&&a.Session==b.Session&&a.Hash.SequenceEqual(b.Hash)&&
        a.Receipt.SequenceEqual(b.Receipt)&&a.Notification.SequenceEqual(b.Notification)&&(a.Generated is null?b.Generated is null:b.Generated is not null&&a.Generated.SequenceEqual(b.Generated));
    internal static bool JournalsRetained(Frame a,Frame b)=>a.Journal.All(old=>b.Journal.Any(current=>SameJournal(old,current)));
    internal static bool SameFrame(Frame a,Frame b)=>a.Snapshot.Cursor.IsSameCompletedCheckpoint(b.Snapshot.Cursor)&&
        SameTable(a.People,b.People)&&SameTable(a.Cars,b.Cars)&&SameTable(a.History,b.History)&&a.AuditCount==b.AuditCount&&a.AuditDigest==b.AuditDigest&&
        a.Journal.Length==b.Journal.Length&&JournalsRetained(a,b);

    internal static Frame Native(string cs,string nonce,SqlWriteFeedCursor floor,Func<SqlCarActiveCommand.Snapshot,bool>? admitted=null,bool allowNonGenerated=false)=>Await(
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            var snapshot=SqlCarActiveCommand.ReadSnapshot(conn,tx,cursor,true,ct);
            Need(admitted?.Invoke(snapshot)??(snapshot.PersonCreateReady&&snapshot.CarCreateReady),"exact optional directory capabilities unavailable");
            using var cmd=new SqlCommand("""
                SELECT * FROM dbo.people ORDER BY id;
                SELECT * FROM dbo.cars ORDER BY id;
                SELECT * FROM dbo.access_lists ORDER BY id;
                SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification,generated_identity
                  FROM dbo.gmc_write_operations ORDER BY operation_id;
                SELECT COUNT_BIG(*),CONVERT(varchar(64),HASHBYTES('SHA2_256',
                  (SELECT id,ts,[user],entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) FROM dbo.change_log;
                """,conn,tx);
            using var registration=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            Table Read(int maximum)
            {
                var names=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
                var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetDataTypeName).ToArray();
                var rows=new List<object[]>();
                while(reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    Need(rows.Count<maximum,"unexpected native fixture row count");
                    var values=new object[reader.FieldCount];Need(reader.GetValues(values)==values.Length,"native row incomplete");
                    rows.Add(values);
                }
                return new Table(names,types,rows.ToArray());
            }
            var people=Read(40);Need(reader.NextResult(),"native cars missing");var cars=Read(20);
            Need(reader.NextResult(),"history rows missing");var history=Read(30);
            // Apply the exact reviewed historical ID parser to EVERY native
            // row before any gesture, including legacy empty order groups.
            var kind=Array.IndexOf(history.Columns,"kind");var data=Array.IndexOf(history.Columns,"data");
            Need(kind>=0&&data>=0,"history native columns missing");
            foreach(var row in history.Rows)
            {
                _=SqlServerPeopleAccess.PersonHistoryReferences((string)row[kind],(string)row[data]);
                _=SqlServerPeopleAccess.CarHistoryReferences((string)row[kind],(string)row[data]);
            }
            Need(reader.NextResult(),"durable journal missing");var journal=new List<Journal>();
            while(reader.Read())
            {
                Need(journal.Count<3&&reader.GetInt32(3)==SqlWriteReceiptCodec.Version&&reader.GetByte(4)==1&&
                    !reader.IsDBNull(5)&&!reader.IsDBNull(6)&&(allowNonGenerated||!reader.IsDBNull(7)),"invalid durable receipt evidence");
                journal.Add(new(reader.GetGuid(0),reader.GetGuid(1),(byte[])reader.GetValue(2),(byte[])reader.GetValue(5),(byte[])reader.GetValue(6),reader.IsDBNull(7)?null:(byte[])reader.GetValue(7)));
            }
            Need(reader.NextResult()&&reader.Read(),"native audit count missing");var audit=reader.GetInt64(0);var auditDigest=reader.GetString(1);
            Need(auditDigest.Length==64&&!reader.Read()&&!reader.NextResult(),"ambiguous native snapshot");
            return new Frame(snapshot,people,cars,history,journal.ToArray(),audit,auditDigest);
        },CancellationToken.None));

    internal static long CheckCreated(Frame before,Frame after,Guid session,string nonce,bool person)
    {
        Need(after.Snapshot.Cursor.IsCompletedContinuationOf(before.Snapshot.Cursor)&&after.Snapshot.Cursor.Version>before.Snapshot.Cursor.Version&&
            SameTable(before.History,after.History)&&after.AuditCount==before.AuditCount&&after.AuditDigest==before.AuditDigest&&
            after.Journal.Length==before.Journal.Length+1&&JournalsRetained(before,after),"creation touched historical/audit rows or wrong receipt count");
        var oldTable=person?before.People:before.Cars;var nowTable=person?after.People:after.Cars;
        var generated=nowTable.Rows.Select(row=>Id(nowTable,row)).Except(oldTable.Rows.Select(row=>Id(oldTable,row))).Single();
        Need(generated>0&&SameTable(oldTable,Without(nowTable,generated))&&
            (person?SameTable(before.Cars,after.Cars):SameTable(before.People,after.People)),"preexisting native row changed or unexpected new IDs");
        var j=after.Journal.Single(row=>!before.Journal.Any(old=>old.Operation==row.Operation));
        Need(j.Session==session&&j.Operation!=Guid.Empty,"receipt not from actual directory session");
        SqlWriteIntent intent;long confirmed;
        if(person)
        {
            Need(after.Snapshot.People.Single(row=>row.Id==generated)==(DesiredPerson with {Id=generated}),"new employee native fields differ");
            var command=new SqlPersonCreateCommand(nonce,before.Snapshot,DesiredPerson,j.Operation,j.Session);
            intent=command.Intent;confirmed=command.DecodeConfirmedId(j.Generated,j.Generated);
        }
        else
        {
            Need(after.Snapshot.Cars.Single(row=>row.Id==generated)==(DesiredCar with {Id=generated}),"new car native fields differ");
            var command=new SqlCarCreateCommand(nonce,before.Snapshot,DesiredCar,j.Operation,j.Session);
            intent=command.Intent;confirmed=command.DecodeConfirmedId(j.Generated,j.Generated);
        }
        Need(confirmed==generated&&j.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"generated identity or durable request fingerprint differs");
        var receipt=SqlWriteReceiptCodec.Decode(j.Receipt,intent);
        var change=receipt.Changes.Single();
        Need(change.Target==intent.Changes.Single().Target&&change.Before.Value is null&&change.After.Equals(intent.Changes.Single().Desired)&&
            j.Notification.SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,before.Snapshot.Cursor.ProtocolEpoch)),"exact receipt and notification do not match creation");
        var kindAt=Array.IndexOf(after.History.Columns,"kind");var dataAt=Array.IndexOf(after.History.Columns,"data");
        Need(!after.History.Rows.Any(row=>(person?SqlServerPeopleAccess.PersonHistoryReferences((string)row[kindAt],(string)row[dataAt]):
            SqlServerPeopleAccess.CarHistoryReferences((string)row[kindAt],(string)row[dataAt])).Contains(generated)),"generated ID was associated to historical list or order");
        return generated;
    }

    private static bool Ready(PeopleView view)=>view.IsLoaded&&view.IsVisible&&view.ScopedAdmissionCurrent&&view.Content is UIElement {IsEnabled:true}&&
        !view.HasPendingMutation&&!F<bool>(view,"_loading")&&F<object?>(view,"_initialCancellation") is null&&F<object?>(view,"_reloadCancellation") is null&&
        F<SqlCarActiveCommand.Snapshot?>(view,"_scopedBasis") is {PersonCreateReady:true,CarCreateReady:true};
    internal static void Click(Button button)
    {
        button.BringIntoView();Need(button.IsLoaded&&button.IsVisible&&button.IsEnabled&&PresentationSource.FromVisual(button) is not null,"actual button unavailable");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Type(TextBox editor,string value)
    {
        Need(editor.IsLoaded&&editor.IsVisible&&editor.IsEnabled&&!editor.IsReadOnly,"actual form editor unavailable");
        ((IValueProvider)new TextBoxAutomationPeer(editor).GetPattern(PatternInterface.Value)!).SetValue(value);
        Need(editor.Text==value,"actual editor did not retain typed input");
    }
    internal static PeopleView Open(MainWindow shell,Func<PeopleView,bool>? ready=null)
    {
        ready??=Ready;
        var top=(MenuItem)shell.FindName("MainMenuItem");top.IsSubmenuOpen=true;
        var entry=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MenuCaption));
        Need(shell.IsLoaded&&shell.IsVisible&&top.IsEnabled&&entry.IsEnabled,"actual directory menu unavailable");
        try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}finally{top.IsSubmenuOpen=false;}
        Program.PumpUntil(()=>F<PeopleView?>(shell,"_peopleWorkspace") is { } view&&ready(view),"actual directory menu and reviewed native capability");
        var opened=F<PeopleView>(shell,"_peopleWorkspace");
        Need(ReferenceEquals(((ContentControl)shell.FindName("PeopleWorkspaceHost")).Content,opened)&&!Named<CheckBox>(opened,"ShowInactive").IsChecked.GetValueOrDefault(),"wrong opening/current inactive filter");
        return opened;
    }
    internal static void CloseDirectory(MainWindow shell,PeopleView view,Func<PeopleView,bool>? ready=null)
    {
        ready??=Ready;
        Need(ready(view),"do not close unknown or pending write");
        Click(RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(view).Single(b=>Equals(b.Content,Close)));
        Program.PumpUntil(()=>F<PeopleView?>(shell,"_peopleWorkspace") is null&&((ContentControl)shell.FindName("PeopleWorkspaceHost")).Content is null,"actual directory close");
    }
    private static void AssertVisible(PeopleView view,Frame frame,long? selected=null,bool person=false)
    {
        var snapshot=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");
        Need(Ready(view)&&snapshot.Cursor.IsSameCompletedCheckpoint(frame.Snapshot.Cursor)&&
            Named<DataGrid>(view,"PeopleGrid").Items.OfType<PeoplePerson>().Select(p=>p with {Selected=false}).SequenceEqual(frame.Snapshot.People.Where(p=>p.Active))&&
            Named<DataGrid>(view,"CarsGrid").Items.OfType<PeopleCar>().Select(c=>c with {Selected=false}).SequenceEqual(frame.Snapshot.Cars.Where(c=>c.Active))&&
            Named<Button>(view,"PersonAddButton").IsEnabled&&Named<Button>(view,"CarAddButton").IsEnabled,"actual visible directory differs from native rows");
        Need(F<ICollection>(view,"_scopedUndo").Count==0&&F<ICollection>(view,"_scopedRedo").Count==0&&
            F<HashSet<long>>(view,"_checkedPeople").Count==0&&F<HashSet<long>>(view,"_checkedCars").Count==0,"creation fabricated own undo or selected access assignment");
        if(selected is long id)
            Need(person?(Named<DataGrid>(view,"PeopleGrid").SelectedItem as PeoplePerson)?.Id==id:
                (Named<DataGrid>(view,"CarsGrid").SelectedItem as PeopleCar)?.Id==id,"actual generated row not selected");
    }

    // One timer follows form -> optional owned validation popup. Do not nest
    // another dispatcher pump while the existing modal form is closing.
    private static void Edit(MainWindow shell,PeopleView view,bool person,string[] fields,bool cancel,string? expectedPrompt=null,string? duplicateMessage=null,Func<PeopleView,bool>? ready=null)
    {
        ready??=Ready;
        Need(ready(view),"actual directory before Add not ready");
        var formTitle=person?PersonCaption:CarCaption;
        var formHandled=false;var promptHandled=expectedPrompt is null;var duplicate=0;
        var clock=Stopwatch.StartNew();Exception? failure=null;
        void Observe(object? _,FirstChanceExceptionEventArgs args)
        {
            if(duplicateMessage is not null&&args.Exception is SqlWriteDependencyException&&args.Exception.Message==duplicateMessage)
                Interlocked.Increment(ref duplicate);
        }
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            try
            {
                if(clock.Elapsed>TimeSpan.FromSeconds(30))throw new TimeoutException("actual form/prompt not settled");
                var windows=Application.Current.Windows.OfType<Window>().Where(w=>ReferenceEquals(w.Owner,shell)&&w.IsLoaded&&w.IsVisible).ToArray();
                if(windows.Length==0)return;
                Need(windows.Length==1&&windows[0].GetType()==typeof(Window),"unreviewed or ambiguous owned dialog; no response");
                var window=windows[0];
                var buttons=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(window).ToArray();
                if(!formHandled)
                {
                    Need(window.Title==formTitle,"expected actual Add dialog");
                    var boxes=RuntimeArchivedAttachmentMenuChecks.Descendants<TextBox>(window).OrderBy(box=>box.TabIndex).ToArray();
                    Need(boxes.Length==fields.Length&&boxes.Select(b=>b.TabIndex).SequenceEqual(Enumerable.Range(0,fields.Length))&&
                        buttons.Count(b=>Equals(b.Content,Save))==1&&buttons.Count(b=>Equals(b.Content,Cancel))==1,"exact actual Add fields/actions differ");
                    for(var i=0;i<fields.Length;i++)Type(boxes[i],fields[i]);
                    formHandled=true;if(promptHandled)timer.Stop();
                    Click(buttons.Single(b=>Equals(b.Content,cancel?Cancel:Save)));
                }
                else
                {
                    Need(!promptHandled&&window.Title==view.Title,"unexpected owned validation dialog; no response");
                    var texts=RuntimeArchivedAttachmentMenuChecks.Descendants<TextBlock>(window).ToArray();
                    Need(texts.Any(t=>t.Text==view.Title)&&texts.Any(t=>t.Text==expectedPrompt)&&buttons.Length==1&&Equals(buttons[0].Content,Ok),"exact refusal prompt differs; no response");
                    promptHandled=true;timer.Stop();Click(buttons[0]);
                }
            }
            catch(Exception ex){failure=ex;timer.Stop();Console.Error.WriteLine("PEOPLE_CREATE_DIALOG_RED "+ex.Message);Console.Error.Flush();Environment.Exit(1);}
        };
        AppDomain.CurrentDomain.FirstChanceException+=Observe;
        try
        {
            timer.Start();Click(Named<Button>(view,person?"PersonAddButton":"CarAddButton"));
            Program.PumpUntil(()=>formHandled&&promptHandled&&ready(view),"actual Add terminal readback or exact refusal");
            Need(failure is null&&formHandled&&promptHandled&&clock.Elapsed<TimeSpan.FromSeconds(30),"actual Add did not settle");
            if(duplicateMessage is not null)Need(Volatile.Read(ref duplicate)>0,"wrong refusal reason");
        }
        finally{timer.Stop();AppDomain.CurrentDomain.FirstChanceException-=Observe;}
    }

    internal static void AddSyntheticEmployee(MainWindow shell,PeopleView view,bool cancel,Func<PeopleView,bool> ready)=>
        Edit(shell,view,true,PersonFields,cancel,ready:ready);

    internal static void AddSyntheticCar(MainWindow shell,PeopleView view,bool cancel,Func<PeopleView,bool> ready)=>
        Edit(shell,view,false,CarFields,cancel,ready:ready);

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;Application? app=null;MainWindow? shell=null;
        var phase="preflight";
        using var watch=new System.Threading.Timer(_=>{Console.Error.WriteLine("PEOPLE_CREATE TIMEOUT phase="+phase+"; inspect exact SQL; never replay.");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(165),Timeout.InfiniteTimeSpan);
        try
        {
            var pinGuid=Environment.GetEnvironmentVariable("GMC_FINALQA_PEOPLE_CREATE_GUID");
            var pinDeployment=Environment.GetEnvironmentVariable("GMC_FINALQA_PEOPLE_CREATE_DEPLOYMENT");
            var pinEpoch=Environment.GetEnvironmentVariable("GMC_FINALQA_PEOPLE_CREATE_EPOCH");
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_FINAL_QA_PEOPLE_CREATE")=="1"&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==Server&&Path.GetFullPath(manifestPath)==Manifest&&!File.Exists(Marker)&&
                Guid.TryParseExact(pinGuid,"N",out _)&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(pinDeployment!)&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(pinEpoch!),"fresh independently pinned people fixture required");
            var guid=Guid.ParseExact(pinGuid!,"N");var epoch=Guid.ParseExact(pinEpoch!,"N");
            using var manifest=JsonDocument.Parse(File.ReadAllText(Manifest));var m=manifest.RootElement;
            string S(JsonElement e,string k)=>e.GetProperty(k).GetString()??"";
            Need(guid==Guid.Parse("10303BE6-BC60-4FD4-81F2-5B63A407807F")&&epoch!=Guid.Empty&&S(m,"Server")==Server&&S(m,"Database")==Database&&Guid.Parse(S(m,"DatabaseGuid"))==guid&&S(m,"EvidenceDirectory")==Evidence,"exact approved fixture mismatch");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(Evidence,"installation-status.json")));var st=installed.RootElement;
            Need(S(st,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&S(st,"Server")==Server&&S(st,"Database")==Database&&Guid.Parse(S(st,"DatabaseGuid"))==guid&&
                S(st,"Deployment")==pinDeployment&&Guid.Parse(S(st,"Epoch"))==epoch&&st.GetProperty("ContractVersion").GetInt32() is (1 or 2)&&st.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"invalid installation evidence");
            var cs=S(m,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Server,Database,guid);
            using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,pinDeployment!,epoch,default));var nonce=lease.Nonce;
            using var strict=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(nonce==pinDeployment&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial,"owned runtime mismatch");
            var original=Native(cs,nonce,lease.Cursor);
            Need(original.Journal.Length==0&&original.Snapshot.Cursor.IsSameCompletedCheckpoint(lease.Cursor)&&original.People.Rows.Length==24&&original.Cars.Rows.Length==5&&original.History.Rows.Length==13&&
                original.Snapshot.People.Count(p=>!p.Active)==1&&original.Snapshot.People.Any(p=>p.Id==InactiveId&&!p.Active)&&original.Snapshot.Cars.All(c=>c.Active)&&
                original.Snapshot.People.All(p=>PeopleRules.PersonKey(p.Fio)!=PeopleRules.PersonKey(DesiredPerson.Fio))&&original.Snapshot.Cars.All(c=>PeopleRules.PlateKey(c.Plate)!=PeopleRules.PlateKey(DesiredCar.Plate)),"fixture counts or proposed key absence differ");
            var inactive=original.Snapshot.People.Single(p=>p.Id==InactiveId);
            Need(original.Snapshot.People.Count(p=>PeopleRules.PersonKey(p.Fio)==PeopleRules.PersonKey(inactive.Fio))==1,"inactive duplicate target ambiguous");
            using(var marker=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(marker,new{databaseGuid=guid,epoch,deployment=nonce,started=DateTime.UtcNow});
            var profile=Path.Combine(Root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=900};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"people actual workspace startup");Need(init.GetAwaiter().GetResult(),"actual workspace not initialized");shell.Activate();
            var view=Open(shell);AssertVisible(view,original);var firstSession=F<Guid>(view,"_scopedSession");
            phase="person/car Add Cancel";
            Edit(shell,view,true,["QA Cancel Employee 20261230 A","Post","","","",""],true);
            Edit(shell,view,false,["QA Cancel Vehicle 20261230 A","B999XX199",""],true);
            Need(SameFrame(original,Native(cs,nonce,original.Snapshot.Cursor)),"actual Cancel altered J0 or native frame");
            Console.WriteLine("PEOPLE_CREATE_CANCEL_PASS two real forms J0");
            phase="employee Add Save";Edit(shell,view,true,PersonFields,false);
            var afterPerson=Native(cs,nonce,original.Snapshot.Cursor);var personId=CheckCreated(original,afterPerson,firstSession,nonce,true);
            AssertVisible(view,afterPerson,personId,true);Console.WriteLine($"PEOPLE_CREATE_PERSON_PASS J1 id={personId} selected=true no_assignment=true");
            CloseDirectory(shell,view);view=Open(shell);var secondSession=F<Guid>(view,"_scopedSession");
            Need(secondSession!=firstSession&&Named<DataGrid>(view,"PeopleGrid").Items.OfType<PeoplePerson>().Any(p=>p.Id==personId)&&
                !Named<DataGrid>(view,"PeopleGrid").Items.OfType<PeoplePerson>().Any(p=>p.Id==InactiveId),"actual reopen missing new person or inactive filter");
            AssertVisible(view,afterPerson);
            // Fresh active-only basis does not contain inactive ID13; this is
            // a real SQL key-range duplicate refusal, not just local validation.
            Need(F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis").People.All(p=>p.Id!=InactiveId),"duplicate test must reach SQL");
            phase="inactive employee duplicate";
            Edit(shell,view,true,[inactive.Fio,"QA duplicate post","","","",""],false,SqlRejected,PersonDuplicate);
            Need(SameFrame(afterPerson,Native(cs,nonce,afterPerson.Snapshot.Cursor)),"duplicate inactive employee changed native J1");
            Console.WriteLine("PEOPLE_CREATE_INACTIVE_DUPLICATE_PASS J1 hidden original untouched");
            phase="active employee duplicate";
            Edit(shell,view,true,[DesiredPerson.Fio.ToUpperInvariant(),"QA duplicate active","","","",""],false,PersonDuplicate,PersonDuplicate);
            Need(SameFrame(afterPerson,Native(cs,nonce,afterPerson.Snapshot.Cursor)),"duplicate active employee changed native J1");
            Console.WriteLine("PEOPLE_CREATE_ACTIVE_DUPLICATE_PASS J1 visible canonical name refused");
            phase="car Add Save";Edit(shell,view,false,CarFields,false);
            var afterCar=Native(cs,nonce,afterPerson.Snapshot.Cursor);var carId=CheckCreated(afterPerson,afterCar,secondSession,nonce,false);
            AssertVisible(view,afterCar,carId,false);Console.WriteLine($"PEOPLE_CREATE_CAR_PASS J2 id={carId} selected=true no_assignment=true");
            phase="normalized duplicate plate";
            Edit(shell,view,false,["QA duplicate car","\u0410741\u0412\u0421126",""],false,CarDuplicate,CarDuplicate);
            Need(SameFrame(afterCar,Native(cs,nonce,afterCar.Snapshot.Cursor)),"normalized duplicate car changed native J2");
            Console.WriteLine("PEOPLE_CREATE_PLATE_DUPLICATE_PASS J2 Latin/Cyrillic and whitespace equivalence");
            phase="terminal reopen";CloseDirectory(shell,view);view=Open(shell);
            Need(F<Guid>(view,"_scopedSession")!=secondSession&&Named<DataGrid>(view,"PeopleGrid").Items.OfType<PeoplePerson>().Any(p=>p.Id==personId)&&Named<DataGrid>(view,"CarsGrid").Items.OfType<PeopleCar>().Any(c=>c.Id==carId),"actual reopened generated IDs missing");
            AssertVisible(view,afterCar);CloseDirectory(shell,view);
            Need(SameFrame(afterCar,Native(cs,nonce,afterCar.Snapshot.Cursor))&&!File.Exists(strict.ReportPath),"terminal native or strict meta guard differs");
            shell.Close();Need(!shell.IsVisible&&!File.Exists(strict.ReportPath),"actual clean shell close failed");shell=null;
            Console.WriteLine($"PEOPLE_CREATE_PASS person_id={personId} car_id={carId} J0->J1->J2 exact_previous_people=24 cars=5 history=13 meta_rev_accesses=0 no_assignment=true no_fabricated_undo=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("PEOPLE_CREATE_RED phase="+phase+" "+ex.Message);Console.Error.Flush();if(File.Exists(Marker))Environment.Exit(1);return 1;}
        finally{shell?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;}
    }
}
