using System.Data;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real loaded scoped OrdersWindow, real template choices/Make, generated Word
// files, own native journal and actual refreshed history. The established
// nonce-owned installation/profile isolates every preference, template and
// export from the user's normal folders. No product hooks or writer calls.
internal static class RuntimeOwnedOrderIssueChecks
{
    private const string FixtureRoot=@"D:\GMC-S01-Dot-Cache-20261226\order-issue-ui-fixture-2812l";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("S01 OWNED ORDER UI: "+why);}
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual "+name);
    private static object? Member(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)
        ??target.GetType().GetProperty(name,Members)?.GetValue(target);
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static T Await<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static string FileHash(string path)
    {using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
    private static void Click(Button button)
    {Need(button.IsEnabled&&button.IsVisible,"unavailable actual button "+button.Name);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
    private sealed record Fixture(string Status,string FixtureProfile,string Instance,string Database,string Nonce,string Epoch,string ServerIdentity,Guid DatabaseGuid);
    private sealed record Native(long Journal,long History,string Image);
    private static Native ReadNative(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
              (SELECT COUNT_BIG(*) FROM dbo.access_lists),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.people ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.cars ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.companies ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.objects ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.contracts ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.agreements ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.systems ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT * FROM dbo.positions ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2);
            """,conn,tx);
        Native native;
        using(var r=cmd.ExecuteReader())
        {
            Need(r.Read(),"native inventory missing");var hashes=Enumerable.Range(2,8).Select(r.GetString).ToArray();
            Need(hashes.All(h=>h.Length==64&&h.All(Uri.IsHexDigit)),"native collateral digest missing");
            native=new(r.GetInt64(0),r.GetInt64(1),string.Join("|",hashes));Need(!r.Read(),"ambiguous native inventory");
        }
        tx.Commit();return native;
    }
    private static void NativeReceipt(string cs,string nonce,SqlWriteIntent intent,Guid session)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@operation;",conn);
        cmd.Parameters.AddWithValue("@operation",intent.OperationId);
        using var r=cmd.ExecuteReader();Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1,"native order journal owner/fingerprint/outcome mismatch");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent);var expected=intent.Changes.Single();
        var applied=receipt.Changes.Single();Need(applied.Target==expected.Target&&Equals(applied.Before,expected.Expected)&&Equals(applied.After,expected.Desired)&&!r.Read(),"native order receipt exact payload mismatch");
    }
    private static string WordText(string path)
    {
        using var doc=ZipFile.OpenRead(path);using var xml=(doc.GetEntry("word/document.xml")??throw new InvalidDataException("Invalid Word archive")).Open();
        return string.Concat(XDocument.Load(xml).Descendants().Where(n=>n.Name.LocalName=="t").Select(n=>n.Value));
    }

    internal static int Run()
    {
        Application? app=null;OrdersWindow? window=null;
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
                !IsolatedProfile.Active&&IsolatedProfile.IsUnredirectedProfilePath(@"D:\",FixtureRoot),"exact isolated disposable order fixture required");
            var manifest=Path.Combine(FixtureRoot,"fixture.json");var seedMarker=Path.Combine(FixtureRoot,"seed-attempt.json");var attempt=Path.Combine(FixtureRoot,"wpf-attempt.json");
            Need(File.Exists(manifest)&&File.Exists(seedMarker)&&!File.Exists(attempt)&&IsolatedProfile.IsUnredirectedProfilePath(FixtureRoot,manifest)&&IsolatedProfile.IsUnredirectedProfilePath(FixtureRoot,seedMarker),"new reviewed seed manifest required, never replay");
            var fixture=JsonSerializer.Deserialize<Fixture>(File.ReadAllText(manifest))??throw new InvalidDataException("Missing fixture");
            using var seed=JsonDocument.Parse(File.ReadAllText(seedMarker));
            Need(fixture.Status=="PASS"&&fixture.FixtureProfile=="owned-order-ui-v1"&&Regex.IsMatch(fixture.Instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z")&&
                Guid.TryParseExact(fixture.Nonce,"N",out var nonceId)&&nonceId!=Guid.Empty&&fixture.Database=="GmcSmetaPilot_SqlConcur_"+fixture.Nonce[..12]&&
                fixture.DatabaseGuid!=Guid.Empty&&seed.RootElement.GetProperty("Instance").GetString()==fixture.Instance&&seed.RootElement.GetProperty("Database").GetString()==fixture.Database&&
                seed.RootElement.GetProperty("Nonce").GetString()==fixture.Nonce,"fixture provenance mismatch");
            string nonce=fixture.Nonce;
            var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\"+fixture.Instance,InitialCatalog=fixture.Database,IntegratedSecurity=true,Encrypt=false,Pooling=false,Enlist=false,ConnectRetryCount=0}.ConnectionString;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                using var cmd=new SqlCommand("SELECT CONVERT(nvarchar(128),@@SERVERNAME),database_guid,CONVERT(int,SERVERPROPERTY('IsLocalDB')) FROM sys.database_recovery_status WHERE database_id=DB_ID();",conn,tx);
                using var r=cmd.ExecuteReader();Need(r.Read()&&r.GetString(0)==fixture.ServerIdentity&&r.GetGuid(1)==fixture.DatabaseGuid&&r.GetInt32(2)==1&&!r.Read(),"exact native database identity differs");r.Close();tx.Commit();
            }
            // The common CreateApplication locates App.xaml under the source tree
            // from AppContext.BaseDirectory. A canonical owned test install is
            // outside that tree: stage a hash-verified copy of this exact build's
            // source asset in its private directory, not in the user's profile.
            var install=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            var xaml=Path.Combine(install,"src","GmcSmeta.App","App.xaml");
            var expectedXamlHash=Environment.GetEnvironmentVariable("GMC_INPUT_ORDER_APP_XAML_SHA256");
            Need(expectedXamlHash is {Length:64}&&expectedXamlHash.All(Uri.IsHexDigit)&&File.Exists(xaml)&&
                IsolatedProfile.IsUnredirectedProfilePath(install,xaml)&&FileHash(xaml).Equals(expectedXamlHash,StringComparison.OrdinalIgnoreCase),
                "exact current App.xaml source must be staged inside the canonical owned test install before the attempt");
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var expectedProfile=Path.Combine(local,"GMC-Smeta-Demo","CSharp","owned-s01-profiles",nonce);
            Need(!Directory.Exists(expectedProfile)&&!File.Exists(expectedProfile)&&IsolatedProfile.IsUnredirectedProfilePath(local,expectedProfile),"new private owned profile required; normal profile forbidden");
            int blocked=0;using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce,_=>Interlocked.Increment(ref blocked));
            var native=ReadNative(cs,nonce);Need(native.Journal==0&&native.History==0,"fresh exact J0 required");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(cs,nonce,Guid.ParseExact(fixture.Epoch,"N"),default).GetAwaiter().GetResult();
            var first=SqlOrderIssueCommand.CaptureOwnedSchema32Async(cs,nonce,1,1,lease.Cursor).GetAwaiter().GetResult();
            Need(first.ObjectId==1&&first.DocumentId==1&&first.Site.Id==1&&first.Site.AgreementId==1&&first.Site.AgreementCompanyId==1&&first.Site.SiteFull=="Объект"&&first.History.Count==0&&
                first.People.Select(p=>p.Id).Order().SequenceEqual(new long[]{1,2})&&first.People.All(p=>p.Active)&&first.Companies.Select(c=>c.Id).Order().SequenceEqual(new long[]{1,2})&&
                first.People.Single(p=>p.Id==1).Fio=="Иванов Иван Иванович"&&first.People.Single(p=>p.Id==2).Fio=="Сидоров Сергей Сергеевич"&&first.Companies.Single(c=>c.Id==1).SignerName=="Петров Пётр","unexpected synthetic owner/directory");
            using(var marker=new FileStream(attempt,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Nonce,fixture.Epoch,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            // Standard owned-process admission requires the canonical installed
            // test executable and configures a new nonce-specific profile BEFORE WPF.
            IsolatedProfile.ConfigureOwnedProcess(lease);
            Need(IsolatedProfile.Active&&IsolatedProfile.ProfileRoot==expectedProfile&&IsolatedProfile.ApplicationData==Path.Combine(expectedProfile,"profile")&&
                IsolatedProfile.IsUnredirectedProfilePath(expectedProfile,PeopleDocuments.TemplatesFolder),"private profile admission failed");
            app=Program.CreateApplication();
            var owned=new OrdersWindow(cs,1,1,nonce,lease.Cursor,()=>lease.Cursor,()=>lease.HasRetainedTransport){ShowInTaskbar=false};
            window=owned;owned.Show();
            Program.PumpUntil(()=>Member(owned,"_initializing") is false&&Member(owned,"_initialCancellation") is null&&Member(owned,"_scopedBasis") is SqlOrderIssueCommand.Snapshot,"actual loaded owned Orders window");
            var personBox=Named<ComboBox>(owned,"PersonBox");var make=Named<Button>(owned,"MakeButton");var templateList=Named<ItemsControl>(owned,"TemplateList");
            var history=Named<ListBox>(owned,"OrderHistory");var folder=Named<TextBlock>(owned,"FolderInfo").Text;
            var expectedFolder=Path.Combine(expectedProfile,"workspace","orders",PeopleRules.SafeFileName(first.Site.Name),"допуск");
            Need(folder==expectedFolder&&IsolatedProfile.IsUnredirectedProfilePath(expectedProfile,folder)&&Equals(Member(owned,"_folder"),folder)&&
                (!Directory.Exists(folder)||!Directory.EnumerateFileSystemEntries(folder).Any()),"only empty private local output folder may be opened");
            var choices=templateList.Items.Cast<OrdersWindow.OrderTemplateChoice>().ToArray();
            Need(choices.Length==3&&choices.All(c=>Path.GetDirectoryName(c.Path)==PeopleDocuments.TemplatesFolder&&File.Exists(c.Path)&&IsolatedProfile.IsUnredirectedProfilePath(expectedProfile,c.Path)),"reviewed embedded templates only");
            var templateHashes=choices.ToDictionary(c=>c.Path,c=>FileHash(c.Path));
            var settings=Path.Combine(IsolatedProfile.ApplicationData,"GMC-Smeta-Next","orders-off.json");
            Need(!File.Exists(settings)&&IsolatedProfile.IsUnredirectedProfilePath(expectedProfile,settings),"private fresh preferences required");
            void SetChoices(params int[] selected)
            {
                for(int i=0;i<choices.Length;i++)
                {
                    var choice=choices[i];bool wanted=selected.Contains(i);CheckBox? check=null;
                    Program.PumpUntil(()=>templateList.ItemContainerGenerator.ContainerFromItem(choice) is DependencyObject container&&
                        (check=Visuals<CheckBox>(container).SingleOrDefault(c=>ReferenceEquals(c.DataContext,choice))) is {IsLoaded:true,IsVisible:true,IsEnabled:true},"actual template checkbox mounted");
                    if(choice.Checked!=wanted)((IToggleProvider)new CheckBoxAutomationPeer(check!).GetPattern(PatternInterface.Toggle)!).Toggle();
                    Program.PumpUntil(()=>choice.Checked==wanted&&check!.IsChecked==wanted,"actual template selection");
                }
                Need(make.IsEnabled==(selected.Length>0),"template selection did not immediately control Make");
            }
            bool PreferencesMatch(int[] selected)
            {
                try{return File.Exists(settings)&&JsonSerializer.Deserialize<string[]>(File.ReadAllText(settings)) is {} disabled&&
                    disabled.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(choices.Where((_,i)=>!selected.Contains(i)).Select(c=>Path.GetFileName(c.Path)).Order(StringComparer.OrdinalIgnoreCase));}
                catch(IOException){return false;}catch(JsonException){return false;}
            }
            SqlOrderIssueCommand.Snapshot Current()=>Member(owned,"_scopedBasis") as SqlOrderIssueCommand.Snapshot??throw new InvalidOperationException("actual confirmed basis missing");
            var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var ops=new HashSet<Guid>();
            var session=(Guid)Member(owned,"_scopedSession")!;Need(session!=Guid.Empty,"actual session required");
            void Issue(long personId,DateTime day,string number,string contract,string siteName,int[] selected)
            {
                var before=Current();Need(before.History.Count==ops.Count&&before.Site==first.Site&&before.People.SequenceEqual(first.People)&&before.Companies.SequenceEqual(first.Companies),"actual next-order basis no longer matches native owner/directory");
                var person=before.People.Single(p=>p.Id==personId);personBox.SelectedItem=person;
                Need(ReferenceEquals(personBox.SelectedItem,person),"actual selected current employee missing");
                Named<DatePicker>(owned,"DayPicker").SelectedDate=day;Named<TextBox>(owned,"NumberBox").Text=number;
                Named<TextBox>(owned,"ContractBox").Text=contract;Named<TextBox>(owned,"SiteBox").Text=siteName;
                SetChoices(selected);Need(ReadNative(cs,nonce)==(native with {Journal=ops.Count,History=ops.Count}),"order input wrote before Make");
                var expectedFiles=new List<string>();var nextNumber=number;
                foreach(var i in selected)
                {
                    var name=PeopleRules.SafeFileName("Приказ №"+nextNumber.Replace('/','-')+" "+choices[i].Title)+".docx";
                    var path=Path.Combine(folder,name);Need(IsolatedProfile.IsUnredirectedProfilePath(expectedProfile,path)&&!File.Exists(path),"expected fresh private file absent");expectedFiles.Add(path);nextNumber=PeopleRules.NextNumber(nextNumber);
                }
                // A failed modal or unknown commit is never dismissed/replayed.
                // Observe on the UI thread; watchdog reads only immutable strings.
                // Distinguish a blocked dispatcher from an unmet ACK predicate,
                // a local preference write, or the test's own native/file oracle.
                string phase="before_click",lastUi="no dispatcher observation";
                void Mark(string value)
                {
                    Volatile.Write(ref phase,value);Console.WriteLine($"OWNED_ORDER_UI_PHASE person={personId} phase={value}");Console.Out.Flush();
                }
                using var watchdog=new System.Threading.Timer(_=>
                {
                    Console.Error.WriteLine($"S01 OWNED ORDER UI: timed out phase={Volatile.Read(ref phase)} last_ui={Volatile.Read(ref lastUi)}; inspect native journal only, no retry");
                    Console.Error.Flush();Environment.Exit(1);
                },null,TimeSpan.FromSeconds(55),Timeout.InfiniteTimeSpan);
                Mark("click");Click(make);Mark("await_ui_readback");
                Program.PumpUntil(()=>
                {
                    bool issuing=Member(owned,"_issuing") is true,pending=Member(owned,"_pendingScopedOrder") is not null;
                    var current=Current();int count=current.History.Count;bool enabled=make.IsEnabled;
                    bool currentPerson=personBox.SelectedItem is PeoplePerson selectedPerson&&current.People.Any(p=>ReferenceEquals(p,selectedPerson));
                    bool currentSource=ReferenceEquals(personBox.ItemsSource,Member(owned,"_people"));
                    var state=$"issuing={issuing} pending={pending} history={count}/{before.History.Count+1} make_enabled={enabled} person_current_ref={currentPerson} source_current={currentSource} checked_templates={choices.Count(c=>c.Checked)} status={Named<TextBlock>(owned,"StatusInfo").Text}";
                    if(state!=Volatile.Read(ref lastUi)){Volatile.Write(ref lastUi,state);Console.WriteLine("OWNED_ORDER_UI_GATE "+state);Console.Out.Flush();}
                    return !issuing&&!pending&&count==before.History.Count+1&&enabled;
                },"actual Make + SQL readback");
                Mark("await_private_preferences");
                Program.PumpUntil(()=>PreferencesMatch(selected),"confirmed private template preferences");
                Mark("ui_readback_and_preferences_confirmed");
                var after=Current();Need(ReferenceEquals(personBox.SelectedItem,after.People.Single(p=>p.Id==personId)),"confirmed native employee reference not rebound");
                var row=after.History[0];var snapshot=JsonSerializer.Deserialize<OrderSnapshot>(row.Data)??throw new InvalidDataException("Missing native order payload");
                Need(ops.Add(snapshot.OperationId)&&row.ObjectId==1&&row.Kind=="order"&&row.File==folder&&after.History.Skip(1).SequenceEqual(before.History)&&
                    history.Items.Cast<object>().Select(item=>(AccessHistory)Member(item,"History")!).SequenceEqual(after.History),"actual/native history identity or previous order changed");
                var expected=new OrderSnapshot(person.Id,person.Fio,expectedFiles,number,snapshot.OperationId){DocumentId=1,AgreementId=1,AgreementCompanyId=1,ContractReference=contract};
                var raw=JsonSerializer.Serialize(expected);Need(row.Data==raw,"exact native order payload/selected employee/files/requisites mismatch");
                var intent=SqlOrderIssueCommand.Create(nonce,before,person.Id,1,folder,raw,siteName,snapshot.OperationId,session).Intent; // preparation only, never execute
                Mark("native_receipt");NativeReceipt(cs,nonce,intent,session);
                Mark("independent_native_readback");
                var confirming=Await(SqlOrderIssueCommand.CaptureOwnedSchema32Async(cs,nonce,1,1,before.Cursor),"independent current native readback");
                Need(confirming.History.SequenceEqual(after.History)&&confirming.Site==first.Site&&confirming.People.SequenceEqual(first.People)&&confirming.Companies.SequenceEqual(first.Companies)&&
                    confirming.DocumentState==first.DocumentState&&ReadNative(cs,nonce)==(native with {Journal=ops.Count,History=ops.Count}),"native order collateral or current history differs");
                Mark("exact_word_check");nextNumber=number;
                foreach(var path in expectedFiles)
                {
                    Need(File.Exists(path)&&IsolatedProfile.IsUnredirectedProfilePath(expectedProfile,path),"private actual Word output missing");var text=WordText(path);
                    Need(!Regex.IsMatch(text,@"\{[А-Яа-я_]+\}")&&(text.Contains(person.DisplayGenitive,StringComparison.Ordinal)||text.Contains(person.Fio,StringComparison.Ordinal))&&
                        text.Contains(contract,StringComparison.Ordinal)&&text.Contains(siteName,StringComparison.Ordinal)&&text.Contains(nextNumber,StringComparison.Ordinal)&&
                        text.Contains(PeopleRules.DateLong(day),StringComparison.Ordinal)&&text.Contains(first.Companies.Single(c=>c.Id==1).SignerName,StringComparison.Ordinal),"actual Word current employee/date/requisites mismatch");
                    files.Add(path,FileHash(path));nextNumber=PeopleRules.NextNumber(nextNumber);
                }
                Mark("immutable_file_inventory");Need(files.All(kv=>FileHash(kv.Key)==kv.Value)&&templateHashes.All(kv=>FileHash(kv.Key)==kv.Value)&&
                    Directory.EnumerateFiles(folder).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(files.Keys.Order(StringComparer.OrdinalIgnoreCase)),"previous outputs/templates changed or unexpected files appeared");
                Console.WriteLine($"OWNED_ORDER_UI action={ops.Count} person={personId} chosen_templates={selected.Length} native_journal={ops.Count} exact_receipt=true exact_word=true");
            }
            SetChoices();Need(!make.IsEnabled&&ReadNative(cs,nonce)==native,"all-off template choice wrote data or enabled Make");
            Issue(1,new DateTime(2026,12,23),"23/12-01","S01 QA contract first","S01 QA site first",[0]);
            Issue(2,new DateTime(2026,12,24),"24/12-01","S01 QA contract second","S01 QA site second",[1,2]);
            Need(ops.Count==2&&files.Count==3&&blocked==0&&Member(owned,"_registrationUncertain") is false,"final native journal/file/guard mismatch");
            Click(Named<Button>(owned,"CloseButton"));window=null;
            Console.WriteLine("OWNED_ORDER_UI_RESULT real_template_toggle=true actual_make_twice=true exact_native_journal=2 own_session=1 actual_word=3 current_second_person_and_requisites=true unchanged_peers_templates=true meta_rev=0 private_profile=true private_folder_shell_only=true external_send=false");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();}
    }
}