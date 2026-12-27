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

// Native one-use QA: actual People workspace and CarActive Button.Click.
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

    private static void CheckNative(Frame baseline,Frame current,bool expectedActive)
    {
        Need(current.Cursor.IsCompletedContinuationOf(baseline.Cursor) &&
            SameRows(baseline.PhysicalPeople,current.PhysicalPeople),"native people changed");
        Need(current.People.Select(p=>p with {Selected=false}).SequenceEqual(
                baseline.People.Select(p=>p with {Selected=false})) &&
            current.Cars.Select(c=>c with {Selected=false}).SequenceEqual(
                baseline.Cars.Select(c=>c.Id==CarId?c with {Active=expectedActive,Selected=false}:c with {Selected=false})),
            "native typed directory postimage differs");
        var id=Array.IndexOf(baseline.PhysicalCars.Columns,"id");
        var active=Array.IndexOf(baseline.PhysicalCars.Columns,"active");
        Need(id>=0 && active>=0 && baseline.PhysicalCars.Columns.SequenceEqual(current.PhysicalCars.Columns),
            "native car columns unavailable");
        var rows=baseline.PhysicalCars.Rows.Select(row=>(object[])row.Clone()).ToArray();
        var original=rows.Single(row=>Convert.ToInt64(row[id])==CarId);
        Need(original[active] is bool value && value,"exact originally active car missing");
        original[active]=expectedActive;
        Need(SameRows(new Table(baseline.PhysicalCars.Columns,rows),current.PhysicalCars),
            "raw physical car after-image changed outside active field");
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

    private static SqlWriteIntent Captured(PeopleView view,bool forward,Guid session)
    {
        var pending=F<object?>(view,"_pendingCarActive");
        var command=pending is not null?P<SqlCarActiveCommand>(pending,"Command"):
            History(view,undo:forward).Single().Command;
        var intent=command.Intent;
        Need(intent.ClientSessionId==session && intent.ProtocolEpoch==Epoch &&
            intent.Kind==SqlCarActiveCommand.FixtureKind && intent.Changes.Count==1,
            "actual car intent/session/owner mismatch");
        var change=intent.Changes.Single();
        Need(change.Target.Entity==SqlWriteEntity.Car && change.Target.Id==CarId &&
            change.Target.Field==SqlCarActiveCommand.ActiveField &&
            change.Expected.Value is bool expected && expected==forward &&
            change.Desired.Value is bool desired && desired!=forward,
            "actual car exact changed field mismatch");
        return intent;
    }

    private static void SettleReceipt(PeopleView view,bool forward,SqlWriteIntent intent,string cs,string nonce)
    {
        var own=History(view,undo:forward).Single();
        Need(ReferenceEquals(own.Command.Intent,intent),"own car history changed intent");
        var ack=SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId,intent,own.Result);
        var durable=ReadReceipt(cs,nonce,intent);
        Need(durable.Changes.Count==1 && durable.Changes.SequenceEqual(ack.Changes),
            "actual acknowledgement/durable receipt mismatch");
        var change=durable.Changes.Single();
        Need(change.Target.Entity==SqlWriteEntity.Car && change.Target.Id==CarId &&
            change.Target.Field==SqlCarActiveCommand.ActiveField &&
            change.Before.MatchesNative(forward)&&change.After.MatchesNative(!forward),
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
            var exactManifest=Path.Combine(evidence,"finalQAPeopleA-target.json");
            var exactInstall=Path.Combine(evidence,"finalQAPeopleA-install");
            var marker=Path.Combine(evidence,"finalQAPeopleA-attempt.json");
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
                Environment.MachineName==Server && Path.GetFullPath(manifestPath)==exactManifest &&
                !File.Exists(marker),"exact unused supplied PeopleA / isolated desktop required");
            using var manifest=JsonDocument.Parse(File.ReadAllText(exactManifest));
            var targetInfo=manifest.RootElement;
            string Read(JsonElement json,string name)=>json.GetProperty(name).GetString()??"";
            Need(Read(targetInfo,"Database")==Database && Read(targetInfo,"Server")==Server &&
                Guid.Parse(Read(targetInfo,"DatabaseGuid"))==DatabaseGuid &&
                Read(targetInfo,"EvidenceDirectory")==exactInstall,"wrong supplied PeopleA manifest");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(exactInstall,"installation-status.json")));
            var status=installed.RootElement;
            Need(Read(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED" &&
                Read(status,"Database")==Database && Read(status,"Server")==Server &&
                Guid.Parse(Read(status,"DatabaseGuid"))==DatabaseGuid &&
                Read(status,"Deployment")==Deployment && Guid.Parse(Read(status,"Epoch"))==Epoch &&
                status.GetProperty("ContractVersion").GetInt32()==1 &&
                status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),
                "wrong supplied-copy runtime installation evidence");
            var cs=Read(targetInfo,"ConnectionString");
            var target=new SqlRuntimeInstallTarget(cs,Server,Database,DatabaseGuid);
            using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                cs,Deployment,Epoch,timeout.Token));
            Need(lease.Nonce==Deployment && lease.Cursor.ProtocolEpoch==Epoch && !lease.Cursor.IsPartial,
                "exact supplied PeopleA lease mismatch");
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var baseline=Native(cs,nonce,lease.Cursor);
            Need(baseline.People.Count==24 && baseline.Cars.Count==5 &&
                baseline.Cars.All(c=>c.Active) && baseline.Cars.Single(c=>c.Id==CarId).Active &&
                baseline.PhysicalPeople.Rows.Length==24 && baseline.PhysicalCars.Rows.Length==5 &&
                RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,
                "exact fresh native directory/journal unavailable");
            CheckNative(baseline,baseline,true);

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-people-write-"+Guid.NewGuid().ToString("N"));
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
            var toggle=(Button)view.FindName("CarActiveButton");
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
                    snapshot.Cursor.IsCompletedContinuationOf(expected.Cursor),
                    "actual PeopleA complete current owner unavailable");
                Need(people.Items.OfType<PeoplePerson>().Select(p=>p with {Selected=false}).SequenceEqual(
                        expected.People.Select(p=>p with {Selected=false})) &&
                    cars.Items.OfType<PeopleCar>().Select(c=>c with {Selected=false}).SequenceEqual(
                        expected.Cars.Select(c=>c with {Selected=false})) &&
                    cars.Items.OfType<PeopleCar>().Single(c=>c.Id==CarId).Active==active,
                    "actual PeopleA displayed rows differ");
                return snapshot.Cursor;
            }

            var floor=CheckDisplay(baseline,true);
            cars.SelectedItem=cars.Items.OfType<PeopleCar>().Single(c=>c.Id==CarId);
            Need(cars.SelectedItems.Count==1 && cars.SelectedItem is PeopleCar {Id:CarId,Active:true} &&
                toggle.IsEnabled,"actual exact current selected car toolbar unavailable");
            using(var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var bytes=Encoding.UTF8.GetBytes($"car={CarId} session={session:D} epoch={Epoch:D}");
                attempt.Write(bytes);attempt.Flush(true);
            }
            attempted=true;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,toggle));
            var forward=Captured(view,true,session);
            Console.WriteLine($"FINAL_QA_PEOPLE_MUTATION_SUBMITTED phase=forward id={CarId} operation={forward.OperationId:D} session={session:D}");
            Program.PumpUntil(()=>Ready(view)&&History(view,true).Count==1&&History(view,false).Count==0,
                "PeopleA actual car forward receipt");
            SettleReceipt(view,true,forward,cs,nonce);
            var changed=Native(cs,nonce,floor);
            CheckNative(baseline,changed,false);
            floor=CheckDisplay(changed,false);
            Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==1,"car forward expected one durable journal entry");
            Console.WriteLine("FINAL_QA_PEOPLE_MUTATION_FORWARD actual_button=true one_raw_active_change=true own_receipt=true journal=1");

            // This is the exact receiver reached by scoped Ctrl+Z, without
            // injecting external keyboard state or invoking a writer directly.
            typeof(PeopleView).GetMethod("BeginUndoScopedCarActive",Members)!.Invoke(view,null);
            var inverse=Captured(view,false,session);
            Need(inverse.OperationId!=forward.OperationId && inverse.AtomicGroupId==forward.AtomicGroupId,
                "own inverse reused operation or changed atomic group");
            Console.WriteLine($"FINAL_QA_PEOPLE_MUTATION_SUBMITTED phase=undo operation={inverse.OperationId:D}");
            Program.PumpUntil(()=>Ready(view)&&History(view,true).Count==0&&History(view,false).Count==1,
                "PeopleA own car inverse receipt");
            SettleReceipt(view,false,inverse,cs,nonce);
            var restored=Native(cs,nonce,floor);
            CheckNative(baseline,restored,true);
            floor=CheckDisplay(restored,true);
            Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==2 &&
                !File.Exists(guard.ReportPath),"car own inverse native journal or meta.rev guard differs");
            terminal=true;
            var close=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(view)
                .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c"));
            Need(close.IsEnabled,"actual clean directory Close unavailable");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,close));
            Program.PumpUntil(()=>F<PeopleView?>(shell,"_peopleWorkspace") is null,
                "PeopleA actual close");
            var final=Native(cs,nonce,floor);
            CheckNative(baseline,final,true);
            Need(RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==2 &&
                !File.Exists(guard.ReportPath),"final native directory changed");
            Console.WriteLine("FINAL_QA_PEOPLE_MUTATION_RESULT actual_menu=true selected_id=1 actual_toggle=true own_undo_receiver=true physical_ctrl_z=false durable_receipts=2 journal=0->1->2 all_raw_original_restored=true clean_close=true meta_rev=0 no_replay=true");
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
