using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The reviewed actual copies are consumed exactly once, never against a normal
// profile/server. No employee, vehicle, native payload or source path appears
// in logs, not even when an assertion fails.
internal static class RuntimeFinalQaAccessListIssueChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_ACCESS_LIST_ISSUE";
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226";
    private const string Server="WIN-03810OJ4GLM";
    private const long OwnerId=4,CompanyId=2,PeerPersonId=3;
    private static readonly long[] PeopleIds=[1,3], CarIds=[1], HistoryIds=[7,4,3,2,1];
    private const string MetaRevHash="0B984AB6D80923274049C4A38E4DD6DDDFB5177D4792C387E82A38EF79298014";
    private const string Title="Список на допуск", PickerTitle="Сохранить список на допуск";
    private const string Intro="  S-01 QA list issue\r\nexact selected rows  ";
    private const BindingFlags StaticNonPublic=BindingFlags.Static|BindingFlags.NonPublic;
    private sealed record Pin(string Folder,string Database,Guid Guid,bool Stale);
    private static readonly Pin A=new(Path.Combine(Root,"access-list-issue-fixture-2912a"),
        "GmcSmetaPilot_Test_Dot_AccessListIssue_20261229A",Guid.Parse("6D111557-AB1E-4B57-B8DB-66E107A5A963"),false);
    private static readonly Pin B=new(Path.Combine(Root,"access-list-issue-fixture-2912b"),
        "GmcSmetaPilot_Test_Dot_AccessListIssue_20261229B",Guid.Parse("BC433A83-5388-44ED-922C-5C00974152A0"),true);
    private static readonly Pin C=new(Path.Combine(Root,"access-list-issue-fixture-2912c"),
        "GmcSmetaPilot_Test_Dot_AccessListIssue_20261229C",Guid.Parse("6BF15440-D4AC-4106-AF33-105A4F0EC387"),false);
    private static readonly Pin D=new(Path.Combine(Root,"access-list-issue-fixture-3012d"),
        "GmcSmetaPilot_Test_Dot_AccessListIssue_20261230D",Guid.Parse("9094A19D-18F6-4E13-938D-C789E4E753E6"),false);
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_LIST_ISSUE: "+why);
    }
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("FINAL_QA_LIST_ISSUE: exact mounted control missing "+name);
    private static string Text(JsonElement json,string key)=>json.GetProperty(key).GetString()??"";
    private static string Number(long id)=>id.ToString(CultureInfo.InvariantCulture);
    private static string Hash(string path)
    {
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual action disabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }

    private sealed record Table(string[] Columns,object[][] Rows);
    private sealed record Native(SqlWriteFeedCursor Cursor,Table People,Table Cars,Table Companies,Table Objects,
        Table Agreements,Table Contracts,Table Lists,long Journal,long Audit);
    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
        _=>Equals(a,b)
    };
    private static bool Same(Table a,Table b)=>a.Columns.SequenceEqual(b.Columns)&&a.Rows.Length==b.Rows.Length&&
        a.Rows.Zip(b.Rows).All(pair=>pair.First.Length==pair.Second.Length&&pair.First.Zip(pair.Second).All(c=>SameValue(c.First,c.Second)));
    private static Table PeerChanged(Table people)
    {
        var id=Array.IndexOf(people.Columns,"id");var active=Array.IndexOf(people.Columns,"active");
        Need(id>=0&&active>=0,"native active shape");
        var rows=people.Rows.Select(r=>r.ToArray()).ToArray();
        var affected=rows.Single(r=>Convert.ToInt64(r[id],CultureInfo.InvariantCulture)==PeerPersonId);
        Need(affected[active] is true,"peer originally active");affected[active]=false;
        return new(people.Columns,rows);
    }
    private static Native Read(string cs,string nonce,SqlWriteFeedCursor floor)=>Await(
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            using var cmd=new SqlCommand("""
                SELECT * FROM dbo.people ORDER BY id;
                SELECT * FROM dbo.cars ORDER BY id;
                SELECT * FROM dbo.companies ORDER BY id;
                SELECT * FROM dbo.objects ORDER BY id;
                SELECT * FROM dbo.agreements ORDER BY id;
                SELECT * FROM dbo.contracts ORDER BY id;
                SELECT * FROM dbo.access_lists ORDER BY id;
                SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                       (SELECT COUNT_BIG(*) FROM dbo.change_log);
                """,conn,tx);
            using var registration=SqlReadCancellation.Register(cmd,ct);
            using var r=SqlReadCancellation.ExecuteReader(cmd,ct);
            Table Next()
            {
                var columns=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
                var rows=new List<object[]>();
                while(r.Read()){ct.ThrowIfCancellationRequested();var row=new object[r.FieldCount];Need(r.GetValues(row)==row.Length,"native row shape");rows.Add(row);}
                Need(r.NextResult(),"native snapshot incomplete");
                return new(columns,rows.ToArray());
            }
            var people=Next();var cars=Next();var companies=Next();var objects=Next();
            var agreements=Next();var contracts=Next();var lists=Next();
            Need(r.Read(),"native count result missing");var journal=r.GetInt64(0);var audit=r.GetInt64(1);
            Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");
            return new Native(cursor,people,cars,companies,objects,agreements,contracts,lists,journal,audit);
        },CancellationToken.None));

    // Only the test preflight/postflight (outside the process-local strict
    // application tripwire) reads raw meta. Preserve bytes, null and padding.
    private static (string Digest,string Rev) Meta(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT CONVERT(varbinary(max),[key]),CONVERT(varbinary(max),[value]) FROM dbo.meta ORDER BY [key] COLLATE Latin1_General_100_BIN2;
            SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),[value])),2) FROM dbo.meta WHERE [key]=N'rev';
            """,conn,tx);
        using var r=cmd.ExecuteReader();
        using var bytes=new MemoryStream();using(var writer=new BinaryWriter(bytes,Encoding.UTF8,true))
        {
            while(r.Read())for(var c=0;c<2;c++)
            {
                var value=r.IsDBNull(c)?null:(byte[])r.GetValue(c);writer.Write(value?.Length??-1);
                if(value is not null)writer.Write(value);
            }
        }
        Need(r.NextResult()&&r.Read()&&!r.IsDBNull(0),"native meta proof unavailable");
        var rev=r.GetString(0);Need(!r.Read()&&!r.NextResult(),"native meta proof ambiguous");
        r.Close();tx.Commit();
        return(Convert.ToHexString(SHA256.HashData(bytes.ToArray())),rev);
    }

    private static void SameNative(Native before,Native after,bool stale,long? newList=null)
    {
        var expectedPeople=stale?PeerChanged(before.People):before.People;
        var id=Array.IndexOf(after.Lists.Columns,"id");Need(id>=0,"native list id missing");
        var previousRows=after.Lists.Rows.Where(row=>newList is null||Convert.ToInt64(row[id],CultureInfo.InvariantCulture)!=newList).ToArray();
        Need(after.Cursor.IsCompletedContinuationOf(before.Cursor)&&Same(expectedPeople,after.People)&&Same(before.Cars,after.Cars)&&
            Same(before.Companies,after.Companies)&&Same(before.Objects,after.Objects)&&Same(before.Agreements,after.Agreements)&&
            Same(before.Contracts,after.Contracts)&&Same(before.Lists,new(after.Lists.Columns,previousRows))&&
            after.Lists.Rows.Length==before.Lists.Rows.Length+(newList is null?0:1)&&
            after.Journal==before.Journal+(stale||newList is not null?1:0)&&
            after.Audit==before.Audit,
            "native collateral/old access history/journal changed");
    }

    private static SqlAccessListIssueCommand.Snapshot Basis(PeopleView view)=>
        F<SqlAccessListIssueCommand.Snapshot>(view,"_scopedAccessBasis");
    private static bool Ready(PeopleView view)=>view.IsLoaded&&view.IsVisible&&
        !F<bool>(view,"_loading")&&!F<bool>(view,"_operationBusy")&&!view.HasPendingMutation&&
        Basis(view) is {ListIssueReady:true};
    private static long[] SelectedPeople(PeopleView view)=>F<List<PeoplePerson>>(view,"_people").Where(x=>x.Selected).Select(x=>x.Id).ToArray();
    private static long[] SelectedCars(PeopleView view)=>F<List<PeopleCar>>(view,"_cars").Where(x=>x.Selected).Select(x=>x.Id).ToArray();

    // Real DataGrid cell/editor and TogglePattern, not a direct mutation of a
    // PeoplePerson or PeopleCar object, and the normal cell/row commit.
    private static void SelectCheck(DataGrid grid,object row,Func<bool> checkedNow)
    {
        var column=grid.Columns.OfType<DataGridCheckBoxColumn>().Single();
        Need(!grid.IsReadOnly&&!column.IsReadOnly&&grid.Items.Contains(row),"scoped selection checkbox unavailable");
        grid.ScrollIntoView(row,column);grid.UpdateLayout();grid.Focus();
        grid.SelectedItem=row;grid.CurrentCell=new DataGridCellInfo(row,column);
        Need(grid.BeginEdit(),"actual checkbox editor did not open");
        Program.PumpUntil(()=>column.GetCellContent(row) is CheckBox {IsLoaded:true,IsEnabled:true},"mounted selection editor");
        var check=(CheckBox)column.GetCellContent(row);check.Focus();
        if(check.IsChecked!=true)
            ((IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)!).Toggle();
        Need(grid.CommitEdit(DataGridEditingUnit.Cell,true)&&grid.CommitEdit(DataGridEditingUnit.Row,true),"selection commit refused");
        Program.PumpUntil(checkedNow,"actual selected row confirmed");
    }

    private static void Choose(PeopleView view)
    {
        var native=Basis(view);
        Need(native.People.Count is >=2 and <=24&&native.Cars.Count is >=1 and <=5&&native.Companies.Count==2,"exact live copy directory counts");
        var p=Named<DataGrid>(view,"PeopleGrid");var c=Named<DataGrid>(view,"CarsGrid");
        Click(Named<Button>(view,"PeopleNone"));Click(Named<Button>(view,"CarsNone"));
        Need(SelectedPeople(view).Length==0&&SelectedCars(view).Length==0&&!Named<Button>(view,"ExportButton").IsEnabled,"zero selection did not disable issue");
        foreach(var id in PeopleIds.Reverse())
        {
            var row=p.Items.OfType<PeoplePerson>().Single(x=>x.Id==id&&x.Active);
            SelectCheck(p,row,()=>row.Selected);
        }
        var car=c.Items.OfType<PeopleCar>().Single(x=>x.Id==CarIds[0]&&x.Active);
        SelectCheck(c,car,()=>car.Selected);
        var company=Named<ComboBox>(view,"CompanyBox");
        company.SelectedItem=company.Items.OfType<AccessCompany>().Single(x=>x.Id==CompanyId);
        Named<TextBox>(view,"IntroBox").Text=Intro;
        var button=Named<Button>(view,"ExportButton");
        // The real CellEditEnding publishes checkmarks immediately; the
        // existing coalesced visual counter follows at DispatcherPriority.Background.
        // Wait for that observable UI state, without calling UpdateCounts or
        // changing the data model/enablement from the test.
        bool CaptionReady()=>button.IsEnabled&&SelectedPeople(view).Order().SequenceEqual(PeopleIds)&&SelectedCars(view).SequenceEqual(CarIds)&&
            !F<bool>(view,"_checkUpdateQueued")&&
            Convert.ToString(button.Content,CultureInfo.InvariantCulture)!.Contains("2 чел., 1 авто",StringComparison.Ordinal);
        var countClock=Stopwatch.StartNew();
        Program.PumpUntil(()=>CaptionReady()||countClock.Elapsed>=TimeSpan.FromSeconds(5),
            "actual 2 employees / 1 vehicle coalesced live count and issue enabled");
        if(!CaptionReady())
            Console.WriteLine($"FINAL_QA_LIST_COUNT_DIAGNOSTIC selected_people={SelectedPeople(view).Length} cars={SelectedCars(view).Length} enabled={button.IsEnabled} queued={F<bool>(view,"_checkUpdateQueued")} actual_caption={Convert.ToString(button.Content,CultureInfo.InvariantCulture)}");
        Need(CaptionReady(),"wrong live selection count after 5s coalesced dispatcher threshold");
        Console.WriteLine($"FINAL_QA_LIST_SELECTION actual_checkboxes=true selected_people=2 vehicles=1 live_caption=true caption_ms={countClock.Elapsed.TotalMilliseconds:F2}");
        Need(p.Columns.Where(x=>x is not DataGridCheckBoxColumn).All(x=>x.IsReadOnly)&&
            c.Columns.Where(x=>x is not DataGridCheckBoxColumn).All(x=>x.IsReadOnly),"directory mutations enabled in composer");
    }

    private static T PickerApi<T>(string name,params object[] args)=>
        (T)typeof(RuntimeKsFinalQaChecks).GetMethod(name,StaticNonPublic)!.Invoke(null,args)!;

    // Reuse the exact process/window/title/file-edit ownership proof of the
    // existing native SaveFileDialog test. No global click by caption.
    private static void SavePicker(PeopleWindow window,PeopleView view,string path,Action? whenHeld,bool stale)
    {
        var parent=new WindowInteropHelper(window).Handle;var thread=PickerApi<uint>("GetCurrentThreadId");
        bool acted=false,notice=false;Exception? failure=null;
        using var watchdog=new System.Threading.Timer(_=>Environment.Exit(1),null,TimeSpan.FromSeconds(115),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            try
            {
                var dialogs=PickerApi<nint[]>("OwnedDialogs",thread,parent,PickerTitle);
                Need(dialogs.Length<=1,"ambiguous private save dialog");
                if(!acted&&dialogs.Length==1)
                {
                    var dialog=dialogs[0];var edit=PickerApi<nint>("FileNameInput",dialog);
                    Need(edit!=0&&PickerApi<bool>("SetWindowText",edit,path),"actual private filename edit unavailable");
                    whenHeld?.Invoke();
                    Need(PickerApi<bool>("PostMessage",dialog,0x111u,(nint)1,nint.Zero),"actual Save action not posted");
                    acted=true;
                }
                var warnings=Application.Current.Windows.OfType<Window>().Where(w=>w.IsLoaded&&w.IsVisible&&
                    ReferenceEquals(w.Owner,window)&&w.Title==Title).ToArray();
                if(warnings.Length==1)
                {
                    var hint=Named<TextBlock>(view,"HintText").Text;
                    var warning=warnings[0];
                    var expected=hint.StartsWith("Файл сохранён, но выдача не зарегистрирована.",StringComparison.Ordinal)||
                        hint.StartsWith("Список не выдан.",StringComparison.Ordinal);
                    var ok=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(warning).Where(x=>x.IsVisible&&x.IsDefault&&x.IsEnabled).ToArray();
                    Need(ok.Length==1&&RuntimeArchivedAttachmentMenuChecks.Descendants<TextBlock>(warning).Any(x=>x.Text.StartsWith(hint,StringComparison.Ordinal)),
                        "unrecognised owned list notification");
                    notice=expected;
                    if(!stale||!expected)failure=new InvalidOperationException("FINAL_QA_LIST_ISSUE: unexpected issue warning");
                    Click(ok[0]);
                }
            }
            catch(Exception ex)
            {
                failure=ex;
                foreach(var dialog in PickerApi<nint[]>("OwnedDialogs",thread,parent,PickerTitle))
                    _=PickerApi<bool>("PostMessage",dialog,0x111u,(nint)2,nint.Zero);
                acted=true;
            }
        };
        timer.Start();
        try
        {
            Click(Named<Button>(view,"ExportButton"));
            Program.PumpUntil(()=>acted&&PickerApi<nint[]>("OwnedDialogs",thread,parent,PickerTitle).Length==0&&
                !F<bool>(view,"_operationBusy")&&(stale||failure is not null||Named<TextBlock>(view,"HintText").Text.StartsWith("Список создан и зарегистрирован",StringComparison.Ordinal)),
                "actual list issue settled");
            if(failure is not null)throw failure;
            Need(stale?notice:File.Exists(path),"expected actual issue/explicit refusal missing");
            Need(F<object?>(view,"_pendingListIssue") is null,"pending list write remains");
        }
        finally{timer.Stop();}
    }

    private static void AssertWorkbook(string path,SqlAccessListIssueCommand.Plan plan)
    {
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        using var workbook=new XLWorkbook(stream);
        var sheet=workbook.Worksheet("Список");
        var name=plan.Document.Company.Trim();
        foreach(var abbreviation in new[]{"ООО ","АО ","ИП "})
            if(name.StartsWith(abbreviation,StringComparison.OrdinalIgnoreCase)){name=name[abbreviation.Length..].Trim();break;}
        Need(sheet.Cell(3,1).GetString()==name&&sheet.Cell(4,1).GetString()==plan.Document.Requisites&&
            sheet.Cell(6,1).GetString()==("   "+plan.Document.Intro.Trim()).Replace("\r\n","\n",StringComparison.Ordinal),"printed company/requisites/intro differs");
        for(var i=0;i<plan.Document.People.Count;i++)
        {
            var person=plan.Document.People[i];var r=10+i;
            Need(sheet.Cell(r,1).GetValue<int>()==i+1&&sheet.Cell(r,2).GetString()==person.Fio&&sheet.Cell(r,3).GetString()==person.Post&&
                DateTime.TryParseExact(PeopleRules.BirthNorm(person.Birth),"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)&&
                sheet.Cell(r,4).GetDateTime()==date,"printed ordered employee/date differs");
        }
        Need(sheet.Cell(14,1).GetValue<int>()==1&&sheet.Cell(14,2).GetString()==plan.Document.Cars.Single().Model&&
            sheet.Cell(14,4).GetString()==plan.Document.Cars.Single().Plate&&sheet.Cell(18,1).GetString()==plan.Document.Signer&&
            sheet.LastRowUsed()?.RowNumber()==18,"printed vehicle/signature/unselected content differs");
    }

    private static AccessHistory VerifyIssue(string cs,string nonce,SqlAccessListIssueCommand.Snapshot basis,
        SqlServerPeopleAccess.Issue issue,Guid session,string path,long[] people,long[] cars,string intro)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var row=SqlServerPeopleAccess.ReadAccessListIssueNative(conn,tx,OwnerId,issue.Id,false,default);
        Need(row is not null&&row.Id==issue.Id&&row.ObjectId==OwnerId&&row.Kind=="list"&&row.File==path,"exact generated list row/file binding");
        var snapshot=JsonSerializer.Deserialize<AccessSnapshot>(row!.Data)!;
        var plan=SqlAccessListIssueCommand.Prepare(basis,people,cars,CompanyId,intro,snapshot.OperationId);
        Need(plan.Payload==row.Data,"exact ordered native history payload differs");
        using var cmd=new SqlCommand("""
            SELECT client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations WHERE operation_id=@operation;
            """,conn,tx);
        cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=snapshot.OperationId;
        using var reader=cmd.ExecuteReader();Need(reader.Read()&&reader.GetGuid(0)==session&&reader.GetInt32(2)==1&&reader.GetByte(3)==1,
            "exact own durable receipt missing");
        var fingerprint=Convert.ToHexString((byte[])reader.GetValue(1));
        var receipt=(byte[])reader.GetValue(4);var generated=(byte[])reader.GetValue(5);
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous durable list receipt");reader.Close();tx.Commit();
        using(var bytes=new BinaryReader(new MemoryStream(receipt,false)))
        {
            Need(SqlWriteBinaryCodec.MatchesJournalIdentity(bytes,SqlWriteReceiptCodec.Version,snapshot.OperationId,session,null,fingerprint)&&
                SqlWriteBinaryCodec.ReadJournalCount(bytes,SqlWriteBinaryCodec.MinTargetSize+2,1)==1&&
                SqlWriteBinaryCodec.Target(bytes)==new SqlWriteTarget(SqlWriteEntity.Object,OwnerId,"list_issue")&&
                SqlWriteBinaryCodec.Scalar(bytes).Value is null,"exact native list receipt request/target");
            var expected=SqlServerPeopleAccess.OrderStateDigest("list-issue",path,Number(new FileInfo(path).Length),Hash(path),row.Data,row.User);
            Need(SqlWriteBinaryCodec.Scalar(bytes).Equals(SqlWriteValue.From(expected))&&bytes.BaseStream.Position==bytes.BaseStream.Length,
                "exact native list receipt file evidence differs");
        }
        var idBytes=SqlWriteGeneratedIds.PayloadBytes(1);
        Need(generated.Length==SqlAccessListIssueCommand.GeneratedBytes&&
            SqlWriteGeneratedIds.Decode(generated[..idBytes],new SqlWriteGeneratedIds.RequestIdentity(snapshot.OperationId,session,basis.Cursor.ProtocolEpoch,fingerprint),nonce,1).Single()==row.Id&&
            Convert.ToHexString(generated[idBytes..])==SqlServerPeopleAccess.OrderStateDigest("list-native",
                Number(row.Id),Number(row.ObjectId),row.Kind,Number(row.CreatedAt.Ticks),row.File,row.User,row.Data),
            "exact generated native id and digest differ");
        AssertWorkbook(path,plan);return row;
    }

    private static void OpenComposer(MainWindow shell,Button entry,Action<PeopleWindow,PeopleView> action)
    {
        bool completed=false,closed=false,running=false;Exception? failure=null;
        using var watchdog=new System.Threading.Timer(_=>Environment.Exit(1),null,TimeSpan.FromSeconds(160),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            if(running)return;
            var windows=Application.Current.Windows.OfType<PeopleWindow>().Where(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,shell)).ToArray();
            if(windows.Length==0)return;
            Need(windows.Length==1,"unexpected duplicate composer");
            var window=windows[0];var view=window.Content as PeopleView;
            if(view is null||!Ready(view))return;
            running=true;timer.Stop();window.Closed+=(_,_)=>closed=true;
            try
            {
                action(window,view);
                Need(!view.HasPendingMutation,"composer did not settle");
                window.Close();Need(closed&&!window.IsVisible,"normal composer close refused");completed=true;
            }
            catch(Exception ex)
            {
                failure=ex;
                if(!view.HasPendingMutation)window.Close();
                completed=true;
            }
        };
        timer.Start();
        try
        {
            Click(entry);
            Program.PumpUntil(()=>completed,"actual object Допуск composer close");
            if(failure is not null)throw failure;
            Need(closed,"actual composer close event missing");
        }
        finally{timer.Stop();}
    }

    internal static int Run(string manifestPath)
    {
        Application? app=null;MainWindow? shell=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        SqlStrictMetaRevGuard? guard=null;
        try
        {
            var full=Path.GetFullPath(manifestPath);
            var pin=full==Path.Combine(A.Folder,"approved-target.json")?A:
                full==Path.Combine(B.Folder,"approved-target.json")?B:
                full==Path.Combine(C.Folder,"approved-target.json")?C:
                full==Path.Combine(D.Folder,"approved-target.json")?D:throw new InvalidOperationException("FINAL_QA_LIST_ISSUE: not an exact reviewed copy");
            Need(Environment.MachineName==Server&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
                Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
                Environment.GetEnvironmentVariable(Flag)==(pin.Stale?"2":"1"),"exact isolated fixture invocation required");
            var attempt=Path.Combine(pin.Folder,"access-list-issue-attempt.json");
            var output=Path.Combine(pin.Folder,"issued-output","list.xlsx");
            var sentinel=Path.Combine(pin.Folder,"issued-output","existing.xlsx");
            Need(!File.Exists(attempt)&&Directory.Exists(Path.GetDirectoryName(output))&&
                !Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(output)!).Any(),"fresh one-shot private output only");
            using var config=JsonDocument.Parse(File.ReadAllText(full));var targetInfo=config.RootElement;
            using var sourcePin=JsonDocument.Parse(File.ReadAllText(Path.Combine(pin.Folder,"access-list-qa-pin.json")));var source=sourcePin.RootElement;
            Need(Text(targetInfo,"Server")==Server&&Text(targetInfo,"Database")==pin.Database&&Guid.Parse(Text(targetInfo,"DatabaseGuid"))==pin.Guid&&
                Text(source,"Database")==pin.Database&&Guid.Parse(Text(source,"DatabaseGuid"))==pin.Guid&&
                source.GetProperty("Owner").GetInt64()==OwnerId&&Text(source,"ExpectedOutput")==output&&
                source.GetProperty("People").EnumerateArray().Select(x=>x.GetInt64()).SequenceEqual(PeopleIds)&&
                source.GetProperty("Cars").EnumerateArray().Select(x=>x.GetInt64()).SequenceEqual(CarIds)&&
                source.GetProperty("Company").GetInt64()==CompanyId&&Text(source,"MetaRevHash")==MetaRevHash&&
                !source.GetProperty("MarkerConsumed").GetBoolean(),"pre-reviewed source manifest changed");
            using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(pin.Folder,"runtime-evidence","installation-status.json")));var status=install.RootElement;
            var deployment=Text(status,"Deployment");var epoch=Guid.Parse(Text(status,"Epoch"));
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==Server&&
                Text(status,"Database")==pin.Database&&Guid.Parse(Text(status,"DatabaseGuid"))==pin.Guid&&
                Guid.TryParseExact(deployment,"N",out var deploymentId)&&deploymentId!=Guid.Empty&&epoch!=Guid.Empty&&
                status.GetProperty("ContractVersion").GetInt32() is 1 or 2&&
                status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"official installed identity/status mismatch");
            var cs=Text(targetInfo,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Server,pin.Database,pin.Guid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default));
            var nonce=lease.Nonce;Need(nonce==deployment&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial,"exact runtime lease missing");
            var native=Read(cs,nonce,lease.Cursor);var meta=Meta(cs,nonce);
            var directory=Await(SqlAccessListIssueCommand.CaptureOwnedSchema32Async(cs,nonce,OwnerId,false,native.Cursor));
            var history=Await(SqlServerPeopleAccess.IssuedListsAsync(cs,nonce,directory.Cursor,OwnerId,default));
            Need(native.Journal==0&&native.Lists.Rows.Length==13&&native.People.Rows.Length==24&&native.Cars.Rows.Length==5&&
                native.Companies.Rows.Length==2&&meta.Rev==MetaRevHash&&directory.ListIssueReady&&directory.Site.Id==OwnerId&&
                directory.People.Where(x=>PeopleIds.Contains(x.Id)).Select(x=>x.Id).Order().SequenceEqual(PeopleIds)&&
                directory.People.Where(x=>PeopleIds.Contains(x.Id)).All(x=>x.Active&&
                    DateTime.TryParseExact(PeopleRules.BirthNorm(x.Birth),"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))&&
                directory.Cars.Count(x=>x.Id==CarIds[0]&&x.Active)==1&&directory.Companies.Count(x=>x.Id==CompanyId)==1&&
                !history.More&&history.Items.Select(x=>x.Id).SequenceEqual(HistoryIds),"pristine native fixture / optional generated list writer not ready");
            // No executable, native picker or operation is opened before the
            // exact SQL identity, original values and one-shot case are known.
            using(var marker=new FileStream(attempt,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(marker,new{pin.Database,DatabaseGuid=pin.Guid,Deployment=deployment,Epoch=epoch,Mode=pin.Stale?"stale":"positive",StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var profile=Path.Combine(pin.Folder,"profile-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native access list issue shell");
            Need(init.GetAwaiter().GetResult(),"actual owned startup refused");
            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var node=RuntimeArchivedAttachmentMenuChecks.Expand(Named<TreeView>(shell,"NavigationTree").Items)
                .Single(n=>n.Tag is ObjectRow {Id:4,Archived:false});
            node.IsSelected=true;
            var host=Named<ContentControl>(shell,"PageHost");var page=Named<FrameworkElement>(shell,"ObjectPage");
            Program.PumpUntil(()=>ReferenceEquals(host.Content,page)&&F<ObjectRow?>(shell,"_selectedObject") is {Id:4,Archived:false}&&
                F<int?>(shell,"_displayedObjectId")==4&&!F<bool>(shell,"_objectCardTransitionPending")&&page.IsLoaded&&page.IsVisible,
                "actual object access card");
            var entry=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(page).Single(b=>Equals(b.Content,"Допуск"));
            Need(entry.IsVisible&&entry.IsEnabled&&node.IsSelected,"actual object access entry disabled");
            long? newId=null;string? fileHash=null;long[]? selectedPeople=null,selectedCars=null;string? selectedIntro=null;
            bool peerVerified=false,staleFilePresent=false;
            OpenComposer(shell,entry,(window,view)=>
            {
                var current=Basis(view);
                Need(current.Site==directory.Site&&current.People.Select(x=>x with {Selected=false}).SequenceEqual(directory.People.Select(x=>x with {Selected=false}))&&
                    current.Cars.Select(x=>x with {Selected=false}).SequenceEqual(directory.Cars.Select(x=>x with {Selected=false}))&&
                    current.Companies.SequenceEqual(directory.Companies)&&
                    Named<ComboBox>(view,"HistoryBox").Items.OfType<SqlServerPeopleAccess.Issue>().Select(x=>x.Id).SequenceEqual(HistoryIds),
                    "actual mounted basis and historical order differ");
                Choose(view);
                selectedPeople=SelectedPeople(view);selectedCars=SelectedCars(view);
                selectedIntro=Named<TextBox>(view,"IntroBox").Text;
                var session=F<Guid>(view,"_scopedSession");Need(session!=Guid.Empty,"exact issue owner session absent");
                if(!pin.Stale)
                {
                    using(var existing=new FileStream(sentinel,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {existing.Write(new byte[]{11,22,33,44});existing.Flush(true);}
                    var hash=Hash(sentinel);var canceled=Path.Combine(Path.GetDirectoryName(output)!,"cancel.xlsx");
                    // Separate actual Cancel on a fresh output name and an
                    // already-existing private sentinel which must not change.
                    RuntimeKsFinalQaChecks.CancelExactOwnedPicker(window,PickerTitle,canceled,
                        ()=>Click(Named<Button>(view,"ExportButton")),()=>!F<bool>(view,"_operationBusy"));
                    Need(!File.Exists(canceled)&&!File.Exists(output)&&Hash(sentinel)==hash,"Cancel wrote or overwrote a file");
                    SameNative(native,Read(cs,nonce,native.Cursor),false);
                    RuntimeKsFinalQaChecks.CancelExactOwnedPicker(window,PickerTitle,sentinel,
                        ()=>Click(Named<Button>(view,"ExportButton")),()=>!F<bool>(view,"_operationBusy"));
                    Need(Hash(sentinel)==hash&&!File.Exists(output),"existing private output changed after Cancel");
                    SameNative(native,Read(cs,nonce,native.Cursor),false);
                    Console.WriteLine("FINAL_QA_LIST_CANCEL actual_native_picker=true journal=0 file_created=false existing_path_unchanged=true");
                    SavePicker(window,view,output,null,false);
                    var issued=Named<ComboBox>(view,"HistoryBox").SelectedItem as SqlServerPeopleAccess.Issue;
                    Need(issued is not null&&!HistoryIds.Contains(issued.Id)&&
                        Named<ComboBox>(view,"HistoryBox").Items.OfType<SqlServerPeopleAccess.Issue>().Select(x=>x.Id)
                            .SequenceEqual(new[]{issued.Id}.Concat(HistoryIds)),"actual history did not publish generated issue");
                    var row=VerifyIssue(cs,nonce,current,issued!,session,output,selectedPeople,selectedCars,selectedIntro);
                    newId=row.Id;fileHash=Hash(output);
                    Need(Hash(sentinel)==hash&&Directory.EnumerateFiles(Path.GetDirectoryName(output)!)
                        .Where(x=>!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(x),"~$list.xlsx"))
                        .Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(new[]{sentinel,output}.Order(StringComparer.OrdinalIgnoreCase)),"unexpected output/overwritten sentinel");
                    SameNative(native,Read(cs,nonce,native.Cursor),false,newId);
                }
                else
                {
                    var peerBasis=Await(SqlCarActiveCommand.CaptureOwnedSchema32Async(cs,nonce,true,current.Cursor));
                    Need(peerBasis.PersonActiveReady,"separately enabled peer active capability missing");
                    var peerSession=Guid.NewGuid();var peer=SqlCarActiveCommand.Create(nonce,peerBasis,[PeerPersonId],false,
                        Guid.NewGuid(),peerSession,person:true);
                    SavePicker(window,view,output,()=>
                    {
                        var peerResult=Await(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(peer.Intent,peer))));
                        _=SqlWriteReceipt.RequireConfirmed(peerSession,peer.Intent,peerResult);
                        peerVerified=true;
                    },true);
                    Need(peerVerified,"held-dialog peer commit not confirmed");
                    SameNative(native,Read(cs,nonce,native.Cursor),true);
                    Need(Named<ComboBox>(view,"HistoryBox").Items.OfType<SqlServerPeopleAccess.Issue>().Select(x=>x.Id).SequenceEqual(HistoryIds),
                        "stale dialog published a list");
                    staleFilePresent=File.Exists(output);
                    if(staleFilePresent)AssertWorkbook(output,SqlAccessListIssueCommand.Prepare(current,selectedPeople,selectedCars,CompanyId,selectedIntro,Guid.NewGuid()));
                }
            });
            Need(ReferenceEquals(host.Content,page)&&F<ObjectRow>(shell,"_selectedObject").Id==OwnerId,"object navigation replaced on close");
            if(!pin.Stale)
            {
                Need(newId is not null&&fileHash is not null,"actual list issue missing");
                OpenComposer(shell,entry,(_,view)=>
                {
                    var restored=Named<ComboBox>(view,"HistoryBox");
                    Need(restored.SelectedItem is SqlServerPeopleAccess.Issue saved&&saved.Id==newId&&
                        restored.Items.OfType<SqlServerPeopleAccess.Issue>().Select(x=>x.Id).SequenceEqual(new[]{newId.Value}.Concat(HistoryIds))&&
                        SelectedPeople(view).SequenceEqual(selectedPeople!)&&SelectedCars(view).SequenceEqual(selectedCars!)&&
                        Named<ComboBox>(view,"CompanyBox").SelectedItem is AccessCompany company&&company.Id==CompanyId&&
                        Named<TextBox>(view,"IntroBox").Text==selectedIntro&&Hash(output)==fileHash,
                        "normal reopen did not restore exact issued composition");
                });
                SameNative(native,Read(cs,nonce,native.Cursor),false,newId);
                Need(Hash(output)==fileHash,"issued XLSX changed on reopen");
            }
            shell.Close();Need(!shell.IsVisible,"actual shell close refused");shell=null;
            app.Shutdown();app=null;
            Need(!File.Exists(guard.ReportPath),"application attempted forbidden meta.rev");
            guard.Dispose();guard=null;
            Need(Meta(cs,nonce)==meta,"raw native meta changed");
            Console.WriteLine(pin.Stale?
                $"FINAL_QA_LIST_STALE_RESULT actual_saved_dialog=true distinct_peer_journal=1 exact_peer_field=true list_issued=0 unregistered_xlsx={staleFilePresent} old_history_unchanged=true raw_meta=true personal_values_logged=false no_replay=true":
                $"FINAL_QA_LIST_ISSUE_RESULT actual_object_button=true selected_people=2 vehicles=1 own_generated_list={newId} exact_xlsx=true exact_native_receipt=true old_history_unchanged=true close_reopen=true journal=0->1 raw_meta=true personal_values_logged=false");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name+": "+(ex.Message.StartsWith("FINAL_QA_LIST_ISSUE:",StringComparison.Ordinal)?ex.Message:"isolated check failed"));
            // Do not emit exception details, paths, PII or provider values.
            return 1;
        }
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();guard?.Dispose();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
