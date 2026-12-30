using System.Collections;
using System.Data;
using System.IO;
using System.Runtime.ExceptionServices;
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

// Fresh natural directory fixture with all initial ranks zero. Actual menu,
// four toolbar buttons, filters and selection. One independent typed peer is
// deliberately committed while the actual original view cannot pump UI.
internal static class RuntimeFinalQaDirectoryReorderChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\people-reorder-fixture-3012a";
    private const string Server="WIN-03810OJ4GLM",Database="GmcSmetaPilot_Test_Dot_PeopleReorder_20261230A";
    private const string SqlRejected="SQL Server \u043e\u0442\u043a\u043b\u043e\u043d\u0438\u043b \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u044e.";
    private const string Ok="\u041e\u041a";
    private static readonly string Manifest=Path.Combine(Root,"approved-target.json"),Evidence=Path.Combine(Root,"runtime-evidence"),Marker=Path.Combine(Root,"people-reorder-wpf-attempt.json");
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_DIRECTORY_REORDER: "+why);}
    private static T F<T>(object target,string field)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,field);
    private static T Named<T>(PeopleView view,string name) where T:FrameworkElement=>(T)view.FindName(name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();
    private sealed record Table(string[] Columns,string[] Types,object[][] Rows);
    private sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Receipt,byte[] Notification);
    private sealed record Frame(SqlCarActiveCommand.Snapshot Snapshot,Table People,Table Cars,Table History,Journal[] Journal,long AuditCount,string AuditDigest);

    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),_=>Equals(a,b)
    };
    private static bool SameTable(Table a,Table b)=>a.Columns.SequenceEqual(b.Columns)&&a.Types.SequenceEqual(b.Types)&&
        a.Rows.Length==b.Rows.Length&&a.Rows.Zip(b.Rows).All(pair=>pair.First.Length==pair.Second.Length&&
            pair.First.Zip(pair.Second).All(fields=>SameValue(fields.First,fields.Second)));
    private static bool SameJournal(Journal a,Journal b)=>a.Operation==b.Operation&&a.Session==b.Session&&a.Hash.SequenceEqual(b.Hash)&&
        a.Receipt.SequenceEqual(b.Receipt)&&a.Notification.SequenceEqual(b.Notification);
    private static bool Retained(Frame a,Frame b)=>a.Journal.All(old=>b.Journal.Any(current=>SameJournal(old,current)));
    private static bool SameFrame(Frame a,Frame b)=>a.Snapshot.Cursor.IsSameCompletedCheckpoint(b.Snapshot.Cursor)&&SameTable(a.People,b.People)&&
        SameTable(a.Cars,b.Cars)&&SameTable(a.History,b.History)&&a.AuditCount==b.AuditCount&&a.AuditDigest==b.AuditDigest&&a.Journal.Length==b.Journal.Length&&Retained(a,b);

    private static Frame Native(string cs,string nonce,SqlWriteFeedCursor floor)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
    {
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
        var snapshot=SqlCarActiveCommand.ReadSnapshot(conn,tx,cursor,true,ct);
        Need(snapshot.PersonReorderReady&&snapshot.CarReorderReady&&!snapshot.PersonCreateReady&&!snapshot.CarCreateReady,"independent reorder-only capabilities unavailable");
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.people ORDER BY id;
            SELECT * FROM dbo.cars ORDER BY id;
            SELECT * FROM dbo.access_lists ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification,generated_identity
              FROM dbo.gmc_write_operations ORDER BY operation_id;
            SELECT COUNT_BIG(*),CONVERT(varchar(64),HASHBYTES('SHA2_256',
              (SELECT id,ts,[user],entity,entity_id,action,details,contract_id,object_id
               FROM dbo.change_log ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) FROM dbo.change_log;
            """,conn,tx);
        using var registration=SqlReadCancellation.Register(cmd,ct);using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
        Table Read(int maximum)
        {
            var names=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetDataTypeName).ToArray();
            var rows=new List<object[]>();while(reader.Read())
            {
                ct.ThrowIfCancellationRequested();Need(rows.Count<maximum,"unexpected native fixture row count");
                var values=new object[reader.FieldCount];Need(reader.GetValues(values)==values.Length,"native row incomplete");rows.Add(values);
            }
            return new(names,types,rows.ToArray());
        }
        var people=Read(40);Need(reader.NextResult(),"cars missing");var cars=Read(20);
        Need(reader.NextResult(),"history missing");var history=Read(30);
        var kindAt=Array.IndexOf(history.Columns,"kind");var dataAt=Array.IndexOf(history.Columns,"data");
        Need(kindAt>=0&&dataAt>=0,"exact history fields missing");
        foreach(var row in history.Rows)
        {
            _=SqlServerPeopleAccess.PersonHistoryReferences((string)row[kindAt],(string)row[dataAt]);
            _=SqlServerPeopleAccess.CarHistoryReferences((string)row[kindAt],(string)row[dataAt]);
        }
        Need(reader.NextResult(),"journal missing");var journal=new List<Journal>();while(reader.Read())
        {
            Need(journal.Count<12&&reader.GetInt32(3)==SqlWriteReceiptCodec.Version&&reader.GetByte(4)==1&&
                !reader.IsDBNull(5)&&!reader.IsDBNull(6)&&reader.IsDBNull(7),"wrong non-generated receipt evidence");
            journal.Add(new(reader.GetGuid(0),reader.GetGuid(1),(byte[])reader.GetValue(2),(byte[])reader.GetValue(5),(byte[])reader.GetValue(6)));
        }
        Need(reader.NextResult()&&reader.Read(),"audit count missing");var audit=reader.GetInt64(0);var auditDigest=reader.GetString(1);
        Need(auditDigest.Length==64&&!reader.Read()&&!reader.NextResult(),"ambiguous native snapshot");return new Frame(snapshot,people,cars,history,journal.ToArray(),audit,auditDigest);
    },CancellationToken.None));

    private static long[] Loaded(Frame frame,bool person,bool showInactive)=>person?
        frame.Snapshot.People.Where(p=>showInactive||p.Active).Select(p=>p.Id).ToArray():
        frame.Snapshot.Cars.Where(c=>showInactive||c.Active).Select(c=>c.Id).ToArray();
    private static long[] Loaded(PeopleView view,bool person)=>person?F<List<PeoplePerson>>(view,"_people").Select(p=>p.Id).ToArray():F<List<PeopleCar>>(view,"_cars").Select(c=>c.Id).ToArray();
    private static long Selected(PeopleView view,bool person)=>person?(Named<DataGrid>(view,"PeopleGrid").SelectedItem as PeoplePerson)?.Id??0:
        (Named<DataGrid>(view,"CarsGrid").SelectedItem as PeopleCar)?.Id??0;
    private static Button MoveButton(PeopleView view,bool person,int delta)=>Named<Button>(view,(person?"Person":"Car")+(delta<0?"UpButton":"DownButton"));
    private static bool ShowInactive(PeopleView view)=>Named<CheckBox>(view,"ShowInactive").IsChecked==true;
    private static bool Ready(PeopleView view)=>view.IsLoaded&&view.IsVisible&&view.ScopedAdmissionCurrent&&view.Content is UIElement {IsEnabled:true}&&
        !view.HasPendingMutation&&!F<bool>(view,"_loading")&&F<object?>(view,"_initialCancellation") is null&&F<object?>(view,"_reloadCancellation") is null&&
        F<SqlCarActiveCommand.Snapshot?>(view,"_scopedBasis") is {PersonReorderReady:true,CarReorderReady:true};
    private static void AssertVisible(PeopleView view,Frame frame)
    {
        var basis=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");var show=ShowInactive(view);
        Need(Ready(view)&&basis.Cursor.IsSameCompletedCheckpoint(frame.Snapshot.Cursor)&&Loaded(view,true).SequenceEqual(Loaded(frame,true,show))&&Loaded(view,false).SequenceEqual(Loaded(frame,false,show)),"actual loaded directory differs from native order");
        Need(F<ICollection>(view,"_scopedUndo").Count==0&&F<ICollection>(view,"_scopedRedo").Count==0&&
            F<HashSet<long>>(view,"_checkedPeople").Count==0&&F<HashSet<long>>(view,"_checkedCars").Count==0,"movement fabricated active-toggle Undo or assignment");
        if(Named<TextBox>(view,"SearchBox").Text.Length==0)
        {
            Need(Named<DataGrid>(view,"PeopleGrid").Items.OfType<PeoplePerson>().Select(p=>p with {Selected=false}).SequenceEqual(frame.Snapshot.People.Where(p=>show||p.Active))&&
                Named<DataGrid>(view,"CarsGrid").Items.OfType<PeopleCar>().Select(c=>c with {Selected=false}).SequenceEqual(frame.Snapshot.Cars.Where(c=>show||c.Active)),"actual rendered order or row differs");
        }
    }

    private static void CheckMove(Frame before,Frame after,Guid session,string nonce,bool person,bool show,long selected,int delta)
    {
        Need(after.Snapshot.Cursor.IsCompletedContinuationOf(before.Snapshot.Cursor)&&after.Snapshot.Cursor.Version>before.Snapshot.Cursor.Version&&
            SameTable(before.History,after.History)&&before.AuditCount==after.AuditCount&&before.AuditDigest==after.AuditDigest&&after.Journal.Length==before.Journal.Length+1&&Retained(before,after),"wrong native journal count/history/audit");
        var order=Loaded(before,person,show);var index=Array.IndexOf(order,selected);var adjacent=index+delta;
        Need(index>=0&&adjacent>=0&&adjacent<order.Length,"invalid original selected anchor");
        // Independent expected old toolbar rule, not inferred from the receipt.
        var expected=(long[])order.Clone();(expected[index],expected[adjacent])=(expected[adjacent],expected[index]);
        Need(Loaded(after,person,show).SequenceEqual(expected),"actual persisted display permutation differs from single-anchor neighbor swap");
        var ranks=expected.Select((id,i)=>(id,rank:i+1)).ToDictionary(x=>x.id,x=>x.rank);
        var original=person?before.People:before.Cars;var current=person?after.People:after.Cars;
        int idAt=Array.IndexOf(original.Columns,"id"),rankAt=Array.IndexOf(original.Columns,"sort_order");Need(idAt>=0&&rankAt>=0,"native ranks absent");
        var changed=new Dictionary<long,(int Old,int New)>();
        var rows=original.Rows.Select(row=>
        {
            var copy=(object[])row.Clone();var id=Convert.ToInt64(row[idAt]);
            if(ranks.TryGetValue(id,out var rank))
            {
                var old=Convert.ToInt32(row[rankAt]);
                if(old!=rank){changed.Add(id,(old,rank));copy[rankAt]=row[rankAt] is long?(object)(long)rank:rank;}
            }
            return copy;
        }).ToArray();
        Need(SameTable(original with {Rows=rows},current)&&(person?SameTable(before.Cars,after.Cars):SameTable(before.People,after.People)),"preexisting native non-rank fields/inactive/other directory changed");
        var j=after.Journal.Single(row=>!before.Journal.Any(old=>old.Operation==row.Operation));
        Need(j.Session==session&&j.Operation!=Guid.Empty,"receipt not from exact actual/peer session");
        var command=new SqlDirectoryReorderCommand(nonce,before.Snapshot,person,show,order,selected,delta,j.Operation,j.Session);
        Need(j.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),"durable request fingerprint differs");
        var receipt=SqlWriteReceiptCodec.Decode(j.Receipt,command.Intent);
        Need(receipt.Changes.Count==changed.Count&&receipt.Changes.All(c=>c.Target.Entity==(person?SqlWriteEntity.Person:SqlWriteEntity.Car)&&
            c.Target.Field==SqlDirectoryReorderCommand.RankField&&changed.TryGetValue(c.Target.Id,out var ranksPair)&&c.Before.MatchesNative(ranksPair.Old)&&c.After.MatchesNative(ranksPair.New))&&
            j.Notification.SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,before.Snapshot.Cursor.ProtocolEpoch)),"exact changed rank receipt or notification differs");
        Console.WriteLine($"DIRECTORY_REORDER_NATIVE_PASS J{after.Journal.Length} person={person} active_only={!show} moved={selected} changed_ranks={changed.Count} old_peers_history_exact=true");
    }

    private static void SetFilter(PeopleView view,bool show,Frame frame)
    {
        if(ShowInactive(view)==show)return;
        var prior=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");
        var toggle=(IToggleProvider)new CheckBoxAutomationPeer(Named<CheckBox>(view,"ShowInactive")).GetPattern(PatternInterface.Toggle)!;
        toggle.Toggle();Program.PumpUntil(()=>Ready(view)&&ShowInactive(view)==show&&!ReferenceEquals(F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis"),prior),"actual ShowInactive fresh snapshot");
        AssertVisible(view,frame);
    }
    private static void Select(PeopleView view,bool person,long id,long? other=null)
    {
        var grid=Named<DataGrid>(view,person?"PeopleGrid":"CarsGrid");grid.UnselectAll();
        object Row(long wanted)=>person?grid.Items.OfType<PeoplePerson>().Single(row=>row.Id==wanted):grid.Items.OfType<PeopleCar>().Single(row=>row.Id==wanted);
        grid.SelectedItem=Row(id);if(other is long extra)grid.SelectedItems.Add(Row(extra));
        Need(grid.SelectedItems.Count==(other.HasValue?2:1)&&Selected(view,person)>0,"actual Extended selection missing");
    }
    private static Frame Move(PeopleView view,Frame before,string cs,string nonce,bool person,int delta,long? anchor=null,long? extra=null)
    {
        AssertVisible(view,before);if(anchor is long id)Select(view,person,id,extra);
        var actual=Selected(view,person);var show=ShowInactive(view);var order=Loaded(view,person);
        Need(actual>0&&order.Contains(actual)&&MoveButton(view,person,delta).IsEnabled,"actual selected Up/Down unavailable");
        var session=F<Guid>(view,"_scopedSession");RuntimeFinalQaPeopleCreateChecks.Click(MoveButton(view,person,delta));
        Program.PumpUntil(()=>Ready(view),"actual directory move own receipt/readback");
        var after=Native(cs,nonce,before.Snapshot.Cursor);CheckMove(before,after,session,nonce,person,show,actual,delta);
        AssertVisible(view,after);Need(Selected(view,person)==actual,"actual selected anchor not retained");return after;
    }
    private static void Edge(PeopleView view,Frame frame,bool person)
    {
        var ids=Loaded(view,person);Select(view,person,ids[0]);Need(!MoveButton(view,person,-1).IsEnabled,"first row Up incorrectly enabled");
        Select(view,person,ids[^1]);Need(!MoveButton(view,person,+1).IsEnabled,"last row Down incorrectly enabled");
    }

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;Application? app=null;MainWindow? shell=null;var phase="preflight";
        using var watch=new System.Threading.Timer(_=>{Console.Error.WriteLine("DIRECTORY_REORDER TIMEOUT phase="+phase+"; inspect exact SQL; never replay.");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(210),Timeout.InfiniteTimeSpan);
        try
        {
            var pinGuid=Environment.GetEnvironmentVariable("GMC_FINALQA_DIRECTORY_REORDER_GUID");var pinDeployment=Environment.GetEnvironmentVariable("GMC_FINALQA_DIRECTORY_REORDER_DEPLOYMENT");var pinEpoch=Environment.GetEnvironmentVariable("GMC_FINALQA_DIRECTORY_REORDER_EPOCH");
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_FINAL_QA_DIRECTORY_REORDER")=="1"&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
                Environment.MachineName==Server&&Path.GetFullPath(manifestPath)==Manifest&&!File.Exists(Marker)&&Guid.TryParseExact(pinGuid,"N",out _)&&
                SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(pinDeployment!)&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(pinEpoch!),"fresh independently pinned reorder fixture required");
            var guid=Guid.ParseExact(pinGuid!,"N");var epoch=Guid.ParseExact(pinEpoch!,"N");
            using var manifest=JsonDocument.Parse(File.ReadAllText(Manifest));var m=manifest.RootElement;string S(JsonElement e,string k)=>e.GetProperty(k).GetString()??"";
            Need(guid==Guid.Parse("BECE7D5D-D016-4E76-82A9-2E241E5EF353")&&epoch!=Guid.Empty&&S(m,"Server")==Server&&S(m,"Database")==Database&&Guid.Parse(S(m,"DatabaseGuid"))==guid&&S(m,"EvidenceDirectory")==Evidence,"wrong fixture identity");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(Evidence,"installation-status.json")));var st=installed.RootElement;
            Need(S(st,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&S(st,"Server")==Server&&S(st,"Database")==Database&&Guid.Parse(S(st,"DatabaseGuid"))==guid&&S(st,"Deployment")==pinDeployment&&Guid.Parse(S(st,"Epoch"))==epoch&&st.GetProperty("ContractVersion").GetInt32() is (1 or 2)&&st.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"invalid installation evidence");
            var cs=S(m,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Server,Database,guid);using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,pinDeployment!,epoch,default));var nonce=lease.Nonce;using var strict=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(nonce==pinDeployment&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial,"owned runtime mismatch");var frame=Native(cs,nonce,lease.Cursor);
            Need(frame.Journal.Length==0&&frame.Snapshot.Cursor.IsSameCompletedCheckpoint(lease.Cursor)&&frame.People.Rows.Length==24&&frame.Cars.Rows.Length==5&&frame.History.Rows.Length==13&&
                frame.Snapshot.People.Count(p=>!p.Active)==1&&frame.Snapshot.People.Any(p=>p.Id==13&&!p.Active)&&frame.Snapshot.People.All(p=>p.SortOrder==0)&&frame.Snapshot.Cars.All(c=>c.Active&&c.SortOrder==0),"natural exact J0 rank fixture required");
            using(var marker=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(marker,new{databaseGuid=guid,epoch,deployment=nonce,started=DateTime.UtcNow});
            var profile=Path.Combine(Root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=900};RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();var init=shell.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"actual directory workspace startup");Need(init.GetAwaiter().GetResult(),"actual workspace not initialized");shell.Activate();
            var view=RuntimeFinalQaPeopleCreateChecks.Open(shell,Ready);var userSession=F<Guid>(view,"_scopedSession");AssertVisible(view,frame);
            phase="active-only person noncontiguous selection up/down";var people=Loaded(view,true);frame=Move(view,frame,cs,nonce,true,-1,people[2],people[5]);
            var anchor=Selected(view,true);frame=Move(view,frame,cs,nonce,true,+1,anchor);
            Edge(view,frame,true);Need(SameFrame(frame,Native(cs,nonce,frame.Snapshot.Cursor)),"disabled edge changed journal");
            phase="show inactive person up/down";SetFilter(view,true,frame);people=Loaded(view,true);var inactiveAt=Array.IndexOf(people,13L);Need(inactiveAt>=0&&people.Length==24,"actual inactive original not visible");var direction=inactiveAt==0?1:-1;
            frame=Move(view,frame,cs,nonce,true,direction,13);frame=Move(view,frame,cs,nonce,true,-direction,13);Edge(view,frame,true);
            SetFilter(view,false,frame);Need(!Loaded(view,true).Contains(13),"inactive filter not restored");
            phase="active-only car contiguous selection down/up";var cars=Loaded(view,false);frame=Move(view,frame,cs,nonce,false,+1,cars[1],cars[2]);anchor=Selected(view,false);frame=Move(view,frame,cs,nonce,false,-1,anchor);
            Edge(view,frame,false);Need(SameFrame(frame,Native(cs,nonce,frame.Snapshot.Cursor)),"disabled car edge changed journal");
            phase="actual search keeps loaded neighbor";var candidate=frame.Snapshot.Cars.Skip(1).First(c=>c.Plate.Length>0&&frame.Snapshot.Cars.Count(other=>(other.Model+" "+other.Plate+" "+other.Note).Contains(c.Plate,StringComparison.OrdinalIgnoreCase))==1);
            var search=Named<TextBox>(view,"SearchBox");var provider=(IValueProvider)new TextBoxAutomationPeer(search).GetPattern(PatternInterface.Value)!;
            provider.SetValue(candidate.Plate);Program.PumpUntil(()=>Named<DataGrid>(view,"CarsGrid").Items.OfType<PeopleCar>().Select(c=>c.Id).SequenceEqual(new[]{candidate.Id}),"real search one visible car");
            frame=Move(view,frame,cs,nonce,false,-1,candidate.Id);provider.SetValue("");Program.PumpUntil(()=>Named<DataGrid>(view,"CarsGrid").Items.Count==5,"actual clear search");AssertVisible(view,frame);
            phase="stale actual owner after independent typed peer";cars=Loaded(view,false);Select(view,false,cars[2]);var staleAnchor=Selected(view,false);Need(MoveButton(view,false,+1).IsEnabled,"stale anchor cannot move");
            var retained=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");var peerSession=Guid.NewGuid();var peerAnchor=cars[0];
            var peer=new SqlDirectoryReorderCommand(nonce,frame.Snapshot,false,false,cars,peerAnchor,+1,Guid.NewGuid(),peerSession);
            var peerPrepared=SqlWriteExecutor.Prepare(peer.Intent,peer);
            // Block dispatcher pumping while the independent typed peer writes;
            // original displayed snapshot remains frozen at the old exact CAS.
            var peerResult=Await(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,peerPrepared)));SqlWriteReceipt.RequireConfirmed(peerSession,peer.Intent,peerResult);
            var afterPeer=Native(cs,nonce,frame.Snapshot.Cursor);CheckMove(frame,afterPeer,peerSession,nonce,false,false,peerAnchor,+1);
            Need(ReferenceEquals(retained,F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis"))&&Selected(view,false)==staleAnchor&&MoveButton(view,false,+1).IsEnabled,"actual stale display no longer safely held");
            var expectedFailure=SqlServerPeopleAccess.DirectoryReorderChanged().Message;int staleRefusal=0;
            void Observe(object? _,FirstChanceExceptionEventArgs args){if(args.Exception is SqlWriteDependencyException&&args.Exception.Message==expectedFailure)Interlocked.Increment(ref staleRefusal);}
            AppDomain.CurrentDomain.FirstChanceException+=Observe;
            try
            {
                RuntimeFinalQaBlankTagSaveChecks.ActWithPrompt(shell,()=>RuntimeFinalQaPeopleCreateChecks.Click(MoveButton(view,false,+1)),view.Title,SqlRejected,Ok);
                Program.PumpUntil(()=>Ready(view),"actual stale refusal and authoritative reload");
            }
            finally{AppDomain.CurrentDomain.FirstChanceException-=Observe;}
            Need(Volatile.Read(ref staleRefusal)>0&&SameFrame(afterPeer,Native(cs,nonce,afterPeer.Snapshot.Cursor)),"actual stale original not refused or wrote another receipt");
            frame=afterPeer;AssertVisible(view,frame);Console.WriteLine($"DIRECTORY_REORDER_STALE_REFUSAL_PASS J{frame.Journal.Length} peer_only=true");
            phase="terminal reopen";RuntimeFinalQaPeopleCreateChecks.CloseDirectory(shell,view,Ready);view=RuntimeFinalQaPeopleCreateChecks.Open(shell,Ready);Need(F<Guid>(view,"_scopedSession")!=userSession,"actual reopen session not replaced");AssertVisible(view,frame);
            RuntimeFinalQaPeopleCreateChecks.CloseDirectory(shell,view,Ready);Need(frame.Journal.Length==8&&SameFrame(frame,Native(cs,nonce,frame.Snapshot.Cursor))&&!File.Exists(strict.ReportPath),"terminal original rows/history/receipt/strict guard differs");
            shell.Close();Need(!shell.IsVisible&&!File.Exists(strict.ReportPath),"actual clean shell close failed");shell=null;
            Console.WriteLine("DIRECTORY_REORDER_PASS J0->J8 seven actual toolbar operations + one typed peer, stale owner refused, active/inactive/extended/search/edges/reopen all exact, no fake Undo, meta_rev_accesses=0");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("DIRECTORY_REORDER_RED phase="+phase+" "+ex.Message);Console.Error.Flush();if(File.Exists(Marker))Environment.Exit(1);return 1;}
        finally{shell?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;}
    }
}
