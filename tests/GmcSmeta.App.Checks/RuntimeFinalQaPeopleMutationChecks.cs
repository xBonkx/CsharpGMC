using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native one-use QA: actual People workspace and typed Car/Person active Button.Click.
// A separately installed fresh Person fixture also exercises its routed row popup.
// Own inverse is dispatched by the existing keyboard receiver; no global
// keyboard modifier/input injection. Verify immutable journal + complete raw
// directory image, never print names, plates, notes or other people fields.
internal static class RuntimeFinalQaPeopleMutationChecks
{
    private const long CarId=1;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_People_20261227A",
        Server="WIN-PJILKU9M5U1",Deployment="3e4644567fd840cf93908bf66628770c";
    private static readonly Guid DatabaseGuid=Guid.Parse("c82afcb2-fc1f-4640-98f4-d689c52bc911"),
        Epoch=Guid.Parse("ebce8dab-fe3e-4077-8750-219d4472af1d");
    private const string PersonRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812d-person-active-qa",
        PersonDatabase="GmcSmetaPilot_TxMeasure_20261228PersonActiveD",
        PersonServer="WIN-03810OJ4GLM",PersonDeployment="57cf262a579e4d13a3074fa35037e241",
        PersonDigest="4AB0ED06E067B22A83AA1BF431188A847117D901C889629ADAD012C58D5A09FB";
    private static readonly Guid PersonDatabaseGuid=Guid.Parse("608f9b90-c4a1-438b-b12c-f24f04dc8ae8"),
        PersonEpoch=Guid.Parse("1b1ee1e5-d73e-4b7c-9c54-d9ea7f3b22b6");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_PEOPLE_MUTATION: "+why);
    }

    private static T F<T>(object target,string field)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,field);
    private static T P<T>(object target,string property)=>(T)target.GetType().GetProperty(property,Members)!.GetValue(target)!;
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private sealed record Table(string[] Columns,object[][] Rows);
    private sealed record Frame(SqlWriteFeedCursor Cursor,IReadOnlyList<PeoplePerson> People,
        IReadOnlyList<PeopleCar> Cars,Table PhysicalPeople,Table PhysicalCars);

    private static Frame Native(string cs,string nonce,SqlWriteFeedCursor floor)=>Await(
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            var directory=SqlServerPeopleAccess.ReadDirectory(conn,tx,true,ct);
            using var cmd=new SqlCommand("""
                SELECT * FROM dbo.people ORDER BY id;
                SELECT * FROM dbo.cars ORDER BY id;
                """,conn,tx);
            using var registration=SqlReadCancellation.Register(cmd,ct);
            using var r=SqlReadCancellation.ExecuteReader(cmd,ct);
            Table Read()
            {
                var names=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
                var rows=new List<object[]>();
                while(r.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    var values=new object[r.FieldCount];
                    Need(r.GetValues(values)==values.Length,"native directory row incomplete");
                    rows.Add(values);
                }
                return new Table(names,rows.ToArray());
            }
            var people=Read();
            Need(r.NextResult(),"native cars result missing");
            var cars=Read();
            Need(!r.NextResult(),"unexpected native result");
            return new Frame(cursor,directory.People,directory.Cars,people,cars);
        },CancellationToken.None));

    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
        _=>Equals(a,b)
    };

    private static bool SameRows(Table a,Table b)=>a.Columns.SequenceEqual(b.Columns) &&
        a.Rows.Length==b.Rows.Length && a.Rows.Zip(b.Rows).All(pair=>
            pair.First.Length==pair.Second.Length &&
            pair.First.Zip(pair.Second).All(fields=>SameValue(fields.First,fields.Second)));

    private static void CheckNative(Frame baseline,Frame current,bool expectedActive,bool person)
    {
        Need(current.Cursor.IsCompletedContinuationOf(baseline.Cursor) &&
            (person?SameRows(baseline.PhysicalCars,current.PhysicalCars):
                SameRows(baseline.PhysicalPeople,current.PhysicalPeople)),"other native directory changed");
        Need(current.People.Select(p=>p with {Selected=false}).SequenceEqual(
                baseline.People.Select(p=>person&&p.Id==CarId?p with {Active=expectedActive,Selected=false}:p with {Selected=false})) &&
            current.Cars.Select(c=>c with {Selected=false}).SequenceEqual(
                baseline.Cars.Select(c=>!person&&c.Id==CarId?c with {Active=expectedActive,Selected=false}:c with {Selected=false})),
            "native typed directory postimage differs");
        var table=person?baseline.PhysicalPeople:baseline.PhysicalCars;
        var currentTable=person?current.PhysicalPeople:current.PhysicalCars;
        var id=Array.IndexOf(table.Columns,"id");
        var active=Array.IndexOf(table.Columns,"active");
        Need(id>=0 && active>=0 && table.Columns.SequenceEqual(currentTable.Columns),
            "native directory columns unavailable");
        var rows=table.Rows.Select(row=>(object[])row.Clone()).ToArray();
        var original=rows.Single(row=>Convert.ToInt64(row[id])==CarId);
        Need(original[active] is bool value && value,"exact originally active record missing");
        original[active]=expectedActive;
        Need(SameRows(new Table(table.Columns,rows),currentTable),
            "raw physical directory after-image changed outside active field");
    }

    private static SqlWriteReceipt ReadReceipt(string cs,string nonce,SqlWriteIntent intent)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations WHERE operation_id=@operation;
            """,conn,tx);
        cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==intent.OperationId&&r.GetGuid(1)==intent.ClientSessionId&&
            ((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6),
            "exact own car receipt missing");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),intent);
        Need(!r.Read()&&!r.NextResult(),"ambiguous durable car operation");
        r.Close();tx.Commit();
        return receipt;
    }

    private static List<(SqlCarActiveCommand Command,SqlWriteExecutionResult Result)> History(PeopleView view,bool undo)=>
        F<List<(SqlCarActiveCommand Command,SqlWriteExecutionResult Result)>>(view,undo?"_scopedUndo":"_scopedRedo");

    private static bool Ready(PeopleView view)=>
        view.IsLoaded && view.IsVisible && view.ScopedAdmissionCurrent &&
        view.Content is UIElement {IsEnabled:true} &&
        !view.HasPendingMutation && !F<bool>(view,"_loading") &&
        F<object?>(view,"_initialCancellation") is null &&
        F<object?>(view,"_reloadCancellation") is null &&
        F<SqlCarActiveCommand.Snapshot?>(view,"_scopedBasis") is not null;

    private static SqlWriteIntent Captured(PeopleView view,bool before,bool undoHistory,
        Guid session,Guid epoch,bool person)
    {
        var pending=F<object?>(view,"_pendingCarActive");
        var command=pending is not null?P<SqlCarActiveCommand>(pending,"Command"):
            History(view,undo:undoHistory).Last().Command;
        var intent=command.Intent;
        var entity=person?SqlWriteEntity.Person:SqlWriteEntity.Car;
        Need(intent.ClientSessionId==session && intent.ProtocolEpoch==epoch &&
            intent.Kind==(person?SqlCarActiveCommand.PersonFixtureKind:SqlCarActiveCommand.FixtureKind) &&
            command.IsPerson==person && intent.Changes.Count==1,
            "actual directory intent/session/owner mismatch");
        var change=intent.Changes.Single();
        Need(change.Target.Entity==entity && change.Target.Id==CarId &&
            change.Target.Field==SqlCarActiveCommand.ActiveField &&
            change.Expected.Value is bool expected && expected==before &&
            change.Desired.Value is bool desired && desired!=before,
            "actual directory exact changed field mismatch");
        if(person)Need(intent.Expectations.Any(x=>x.Target==new SqlWriteTarget(entity,CarId,
            SqlCarActiveCommand.PersonIdentityField)&&x.Expected.MatchesNative(PersonDigest)),
            "exact pinned employee identity not retained");
        return intent;
    }

    private static void SettleReceipt(PeopleView view,bool before,bool undoHistory,
        SqlWriteIntent intent,string cs,string nonce,bool person)
    {
        var own=History(view,undo:undoHistory).Last();
        Need(ReferenceEquals(own.Command.Intent,intent),"own directory history changed intent");
        var ack=SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId,intent,own.Result);
        var durable=ReadReceipt(cs,nonce,intent);
        Need(durable.Changes.Count==1 && durable.Changes.SequenceEqual(ack.Changes),
            "actual acknowledgement/durable receipt mismatch");
        var change=durable.Changes.Single();
        Need(change.Target.Entity==(person?SqlWriteEntity.Person:SqlWriteEntity.Car) && change.Target.Id==CarId &&
            change.Target.Field==SqlCarActiveCommand.ActiveField &&
            change.Before.MatchesNative(before)&&change.After.MatchesNative(!before),
            "durable exact native active receipt mismatch");
    }

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? shell=null;
        DispatcherTimer? watchdog=null;
        var attempted=false;
        var terminal=false;
        try
        {
            var evidence=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "GMC_S01_Dot_20261225");
            bool person=Path.GetFullPath(manifestPath)==Path.Combine(PersonRoot,"approved-target.json");
            var exactManifest=person?Path.Combine(PersonRoot,"approved-target.json"):Path.Combine(evidence,"finalQAPeopleA-target.json");
            var exactInstall=person?PersonRoot:Path.Combine(evidence,"finalQAPeopleA-install");
            var marker=person?Path.Combine(PersonRoot,"person-active-attempt.json"):Path.Combine(evidence,"finalQAPeopleA-attempt.json");
            var server=person?PersonServer:Server;
            var database=person?PersonDatabase:Database;
            var databaseGuid=person?PersonDatabaseGuid:DatabaseGuid;
            var deployment=person?PersonDeployment:Deployment;
            var epoch=person?PersonEpoch:Epoch;
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
                Environment.MachineName==server && Path.GetFullPath(manifestPath)==exactManifest &&
                !File.Exists(marker),"exact unused supplied PeopleA / isolated desktop required");
            using var manifest=JsonDocument.Parse(File.ReadAllText(exactManifest));
            var targetInfo=manifest.RootElement;
            string Read(JsonElement json,string name)=>json.GetProperty(name).GetString()??"";
            Need(Read(targetInfo,"Database")==database && Read(targetInfo,"Server")==server &&
                Guid.Parse(Read(targetInfo,"DatabaseGuid"))==databaseGuid &&
                Read(targetInfo,"EvidenceDirectory")==exactInstall,"wrong supplied PeopleA manifest");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(exactInstall,"installation-status.json")));
            var status=installed.RootElement;
            Need(Read(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED" &&
                Read(status,"Database")==database && Read(status,"Server")==server &&
                Guid.Parse(Read(status,"DatabaseGuid"))==databaseGuid &&
                Read(status,"Deployment")==deployment && Guid.Parse(Read(status,"Epoch"))==epoch &&
                status.GetProperty("ContractVersion").GetInt32()==1 &&
                status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),
                "wrong supplied-copy runtime installation evidence");
            if(person)
            {
                using var registered=JsonDocument.Parse(File.ReadAllText(Path.Combine(PersonRoot,"enable-person-active.log")));
                Need(Read(registered.RootElement,"Status")=="ADAPTER_ENABLED" &&
                    Read(registered.RootElement,"Operation")=="--enable-person-active" &&
                    Read(registered.RootElement,"Database")==database &&
                    registered.RootElement.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean(),
                    "official employee adapter registration evidence absent");
            }
            var cs=Read(targetInfo,"ConnectionString");
            var target=new SqlRuntimeInstallTarget(cs,server,database,databaseGuid);
            using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                cs,deployment,epoch,timeout.Token));
            Need(lease.Nonce==deployment && lease.Cursor.ProtocolEpoch==epoch && !lease.Cursor.IsPartial,
                "exact supplied PeopleA lease mismatch");
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var baseline=Native(cs,nonce,lease.Cursor);
            Need(baseline.People.Count==24 && baseline.Cars.Count==5 &&
                baseline.Cars.All(c=>c.Active) && baseline.Cars.Single(c=>c.Id==CarId).Active &&
                baseline.PhysicalPeople.Rows.Length==24 && baseline.PhysicalCars.Rows.Length==5 &&
                RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,
                "exact fresh native directory/journal unavailable");
            CheckNative(baseline,baseline,true,person);
            if(person)Need(baseline.People.Count(p=>p.Active)==23 &&
                SqlCarActiveCommand.PersonIdentity(baseline.People.Single(p=>p.Id==CarId))==PersonDigest,
                "exact fresh employee native signature differs");

            var profile=Path.Combine(person?PersonRoot:Path.GetTempPath(),"gmc-finalqa-people-write-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,
                ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();
            shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"PeopleA native shell");
            Need(init.GetAwaiter().GetResult(),"PeopleA native shell unavailable");
            watchdog=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(90)};
            watchdog.Tick+=(_,_) =>
            {
                watchdog.Stop();
                Console.Error.WriteLine("FINAL_QA_PEOPLE_MUTATION timeout; isolated process only, no retry");
                Console.Error.Flush();
                Environment.Exit(2);
            };
            watchdog.Start();

            var top=(MenuItem)shell.FindName("MainMenuItem");
            top.IsSubmenuOpen=true;
            var entry=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,
                "\u041b\u044e\u0434\u0438 \u0438 \u0430\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u0438 (\u0434\u043b\u044f \u0434\u043e\u043f\u0443\u0441\u043a\u0430)\u2026"));
            Need(top.IsEnabled && entry.IsEnabled && top.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),
                "actual PeopleA menu unavailable");
            try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,entry));}
            finally{top.IsSubmenuOpen=false;}
            Program.PumpUntil(()=>F<PeopleView?>(shell,"_peopleWorkspace") is { } v && Ready(v),
                "PeopleA actual native directory");
            var view=F<PeopleView>(shell,"_peopleWorkspace");
            var cars=(DataGrid)view.FindName("CarsGrid");
            var people=(DataGrid)view.FindName("PeopleGrid");
            var inactive=(CheckBox)view.FindName("ShowInactive");
            var toggle=(Button)view.FindName(person?"PersonActiveButton":"CarActiveButton");
            var basis=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");
            if(inactive.IsChecked!=true)
            {
                inactive.IsChecked=true;
                Program.PumpUntil(()=>Ready(view)&&!ReferenceEquals(basis,F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis")),
                    "PeopleA show inactive native refresh");
            }
            var session=F<Guid>(view,"_scopedSession");
            Need(session!=Guid.Empty && History(view,true).Count==0 && History(view,false).Count==0 &&
                cars.IsReadOnly && people.IsReadOnly && inactive.IsChecked==true,
                "actual existing directory/session not clean");

            SqlWriteFeedCursor CheckDisplay(Frame expected,bool active)
            {
                var snapshot=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");
                Need(Ready(view)&&ReferenceEquals(F<object>(view,"_scopedCarsSource"),F<List<PeopleCar>>(view,"_cars")) &&
                    ReferenceEquals(F<object>(view,"_scopedPeopleSource"),F<List<PeoplePerson>>(view,"_people")) &&
                    (!person||snapshot.PersonActiveReady) && snapshot.Cursor.IsCompletedContinuationOf(expected.Cursor),
                    "actual PeopleA complete current owner unavailable");
                Need(people.Items.OfType<PeoplePerson>().Select(p=>p with {Selected=false}).SequenceEqual(
                        expected.People.Select(p=>p with {Selected=false})) &&
                    cars.Items.OfType<PeopleCar>().Select(c=>c with {Selected=false}).SequenceEqual(
                        expected.Cars.Select(c=>c with {Selected=false})) &&
                    (person?people.Items.OfType<PeoplePerson>().Single(p=>p.Id==CarId).Active:
                        cars.Items.OfType<PeopleCar>().Single(c=>c.Id==CarId).Active)==active,
                    "actual PeopleA displayed rows differ");
                return snapshot.Cursor;
            }

            var floor=CheckDisplay(baseline,true);
            var grid=person?people:cars;
            object SelectCurrent(bool active)
            {
                object selected=person?people.Items.OfType<PeoplePerson>().Single(p=>p.Id==CarId):
                    cars.Items.OfType<PeopleCar>().Single(c=>c.Id==CarId);
                grid.SelectedItem=selected;
                Need(grid.SelectedItems.Count==1 && ReferenceEquals(grid.SelectedItem,selected) &&
                    (selected is PeoplePerson p?p.Active:((PeopleCar)selected).Active)==active &&
                    toggle.IsEnabled,"actual exact current selected directory toolbar unavailable");
                return selected;
            }
            SelectCurrent(true);
            using(var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var bytes=Encoding.UTF8.GetBytes($"person={person} id={CarId} database={database} guid={databaseGuid:D} session={session:D} epoch={epoch:D}");
                attempt.Write(bytes);attempt.Flush(true);
            }
            attempted=true;
            if(person)
            {
                // Model a retained old employee identity, not a live database edit.
                // Execute the production typed adapter with this exact stale display
                // witness; its dependency check must reject without active DML/journal.
                var displayed=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");
                var stale=displayed with {People=displayed.People.Select(p=>p.Id==CarId?
                    p with{Note=p.Note+" QA stale witness"}:p).ToArray()};
                var refused=SqlCarActiveCommand.Create(nonce,stale,[CarId],false,
                    Guid.NewGuid(),Guid.NewGuid(),person:true);
                Need(refused.Intent.Expectations.Any(x=>x.Target.Field==SqlCarActiveCommand.PersonIdentityField &&
                    !x.Expected.MatchesNative(PersonDigest)),"stale identity was not represented");
                var rejected=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(refused.Intent,refused));
                Need(rejected.State==SqlWriteExecutionState.Rejected &&
                    rejected.ErrorType==nameof(SqlWriteDependencyException) &&
                    SqlWriteReceipt.IsConfirmedNonApplication(refused.Intent.ClientSessionId,refused.Intent,rejected,journalOnly:false) &&
                    RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,
                    "stale employee identity was not authoritatively refused before any journal");
                CheckNative(baseline,Native(cs,nonce,floor),true,true);
                Need(History(view,true).Count==0&&History(view,false).Count==0,
                    "foreign refused command entered WPF own history");
                Console.WriteLine("FINAL_QA_PEOPLE_MUTATION_STALE native_typed_refusal=true journal=0 raw_unchanged=true");
            }

            var operations=new HashSet<Guid>();
            int journal=0;
            SqlWriteIntent Perform(string phase,bool before,int undoCount,int redoCount,
                bool undoHistory,Action invoke,SqlWriteIntent? predecessor=null)
            {
                invoke();
                var intent=Captured(view,before,undoHistory,session,epoch,person);
                Need(operations.Add(intent.OperationId) &&
                    (predecessor is null||intent.AtomicGroupId==predecessor.AtomicGroupId),
                    "operation reused or inverse group changed");
                Console.WriteLine($"FINAL_QA_PEOPLE_MUTATION_SUBMITTED phase={phase} id={CarId} operation={intent.OperationId:D}");
                Program.PumpUntil(()=>Ready(view)&&History(view,true).Count==undoCount&&
                    History(view,false).Count==redoCount,"actual directory "+phase+" receipt");
                SettleReceipt(view,before,undoHistory,intent,cs,nonce,person);
                var actual=Native(cs,nonce,floor);
                CheckNative(baseline,actual,!before,person);
                floor=CheckDisplay(actual,!before);
                ++journal;
                Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal &&
                    !File.Exists(guard.ReportPath),"exact durable directory journal or meta.rev guard differs");
                Console.WriteLine($"FINAL_QA_PEOPLE_MUTATION_PHASE phase={phase} raw_active={!before} own_receipt=true journal={journal}");
                return intent;
            }

            var forward=Perform("toolbar",true,1,0,true,
                ()=>toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,toggle)));
            // Exact Ctrl+Z/Y receivers without global keyboard modifier injection.
            var inverse=Perform("undo",false,0,1,false,
                ()=>typeof(PeopleView).GetMethod("BeginUndoScopedCarActive",Members)!.Invoke(view,null),forward);
            if(person)
            {
                var redo=Perform("redo",true,1,0,true,
                    ()=>typeof(PeopleView).GetMethod("BeginRedoScopedCarActive",Members)!.Invoke(view,null),inverse);
                Perform("restore",false,0,1,false,
                    ()=>typeof(PeopleView).GetMethod("BeginUndoScopedCarActive",Members)!.Invoke(view,null),redo);

                // Reuse the production context menu event on the loaded/focused
                // row (keyboard invocation of the same ПКМ menu, no global input).
                ContextMenu? opened=null;bool watching=false;
                EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                    new RoutedEventHandler((sender,_)=>{
                        if(watching&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,grid))opened=menu;
                    }));
                void MenuToggle(bool before)
                {
                    var item=SelectCurrent(before);shell.Activate();
                    var column=grid.Columns.First(c=>c.Visibility==Visibility.Visible);
                    grid.ScrollIntoView(item,column);grid.UpdateLayout();
                    grid.CurrentCell=new DataGridCellInfo(item,column);
                    Need(grid.Focus() && ReferenceEquals(ContextMenuTarget.KeyboardRow<PeoplePerson>(grid),item),
                        "exact keyboard row focus for context menu unavailable");
                    opened=null;watching=true;
                    try
                    {
                        var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,
                            null,[grid,true,-1d,-1d],null)!;
                        grid.RaiseEvent(args);Need(args.Handled,"actual employee context menu route not handled");
                        Program.PumpUntil(()=>opened is {IsOpen:true},"actual employee row popup");
                        var choices=opened!.Items.OfType<MenuItem>().ToArray();
                        Need(choices.Length==2&&choices[0].IsEnabled==before&&choices[1].IsEnabled!=before,
                            "employee context menu missing exact inactive/reactivate controls");
                        var choose=choices[before?0:1];
                        choose.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,choose));
                    }
                    finally{watching=false;if(opened is {IsOpen:true})opened.IsOpen=false;}
                }
                Perform("context-inactive",true,1,0,true,()=>MenuToggle(true));
                Perform("context-active",false,2,0,true,()=>MenuToggle(false));
            }
            terminal=true;
            var close=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(view)
                .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c"));
            Need(close.IsEnabled,"actual clean directory Close unavailable");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,close));
            Program.PumpUntil(()=>F<PeopleView?>(shell,"_peopleWorkspace") is null,
                "PeopleA actual close");
            var final=Native(cs,nonce,floor);
            CheckNative(baseline,final,true,person);
            Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal &&
                !File.Exists(guard.ReportPath),"final native directory changed");
            Console.WriteLine(person?
                "FINAL_QA_PEOPLE_MUTATION_RESULT person=true actual_menu=true selected_id=1 actual_toolbar=true actual_row_context_menu=true physical_right_click=false own_undo_redo_receivers=true physical_ctrl_zy=false durable_receipts=6 journal=0->1->2->3->4->5->6 stale_identity_refused=true all_raw_original_restored=true clean_close=true meta_rev=0 no_replay=true":
                "FINAL_QA_PEOPLE_MUTATION_RESULT actual_menu=true selected_id=1 actual_toggle=true own_undo_receiver=true physical_ctrl_z=false durable_receipts=2 journal=0->1->2 all_raw_original_restored=true clean_close=true meta_rev=0 no_replay=true");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);Console.Error.Flush();
            if(attempted&&!terminal)Environment.Exit(1); // never close/replay an unknown native attempt.
            return 1;
        }
        finally
        {
            watchdog?.Stop();
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
