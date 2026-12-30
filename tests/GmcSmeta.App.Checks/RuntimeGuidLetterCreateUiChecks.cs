using System.Data;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// V2 MAIN and optionally the exact receipt-created DOP in fresh V3, each with a signed MAIN.
// No fabricated DOP, legacy save, direct business DML, file/PDF or mail.
// No replay on timeout or possible COMMIT: the separate fixture is consumed.
internal static class RuntimeGuidLetterCreateUiChecks
{
    internal const string Database="GmcSmetaPilot_Test_Dot_LetterCreate_20261230V2";
    internal const string Deployment="3e7beea5219e4777b03424cb31339804";
    internal static readonly Guid DatabaseId=Guid.Parse("a2ab5cc4-ed55-486c-b7bf-0d32bad2eef5");
    internal static readonly Guid Epoch=Guid.Parse("cf686dd7-cc0e-4e2d-9389-ec2be6d98906");
    private const int Owner=10014,Document=20046,SignedOwner=6,SignedDocument=31;
    private const string Profile=@"D:\GMC-S01-Dot-Cache-20261226\letter-create-fixture-3012-v2\isolated-wpf-profile";
    private const string Subject="S-01 QA FirstDraft V2";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("LETTER_CREATE_UI: "+why);}
    private static string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
    private static object? M(object? o,string n)=>o?.GetType().GetField(n,Members)?.GetValue(o)??o?.GetType().GetProperty(n,Members)?.GetValue(o);
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"actual button unavailable");b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));}
    private static Button Button(Window w,string text)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(w).Single(b=>Equals(b.Content,text));
    private static T Named<T>(Window w,string name) where T:class=>w.FindName(name) as T??throw new InvalidOperationException("Missing control "+name);
    private static SqlServerLetters.DraftBasis? Basis(LetterEditorWindow editor)=>M(M(editor,"_scopedDraft"),"Basis") as SqlServerLetters.DraftBasis;
    internal sealed record Journal(Guid Operation,Guid Session,byte[] Fingerprint,int Version,byte Outcome,byte[] Receipt,byte[] Generated);
    internal sealed record Native(string[] Fixed,long Letters,long History,long Files,long Releases,long Sending,Journal[] Journal);

    internal sealed record Scenario(string Database,Guid DatabaseId,string Deployment,Guid Epoch,int Owner,int Document,
        long Legal,string Kind,int? Parent,string Profile,string Subject,string[] Fixed,Journal[] Prior);

    internal static Native Read(string cs,string deployment,Guid? exclude,long? excludeDop=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT CONVERT(nvarchar(max),value) FROM dbo.meta WHERE [key]=N'rev')),2),
                CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.gmc_letters WHERE @id IS NULL OR id<>@id ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
                CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.gmc_letter_history WHERE @id IS NULL OR letter_id<>@id ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
                CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.gmc_letter_files ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
                CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.agreements ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
                CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.contracts WHERE @dop IS NULL OR id<>@dop ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letters),(SELECT COUNT_BIG(*) FROM dbo.gmc_letter_history),
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letter_files),(SELECT COUNT_BIG(*) FROM dbo.gmc_letter_releases),
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letter_sending);
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
                FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=(object?)exclude??DBNull.Value;
        cmd.Parameters.Add("@dop",SqlDbType.BigInt).Value=(object?)excludeDop??DBNull.Value;
        using var r=cmd.ExecuteReader();Need(r.Read(),"missing native fixed snapshot");
        var fixedHashes=Enumerable.Range(0,6).Select(r.GetString).ToArray();
        long letters=r.GetInt64(6),history=r.GetInt64(7),files=r.GetInt64(8),releases=r.GetInt64(9),sending=r.GetInt64(10);
        Need(!r.Read()&&r.NextResult(),"native snapshot cardinality");
        var j=new List<Journal>();
        while(r.Read())
        {
            Need(!r.IsDBNull(5)&&!r.IsDBNull(6),"unexpected journal outcome/missing generated history");
            j.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),r.GetInt32(3),r.GetByte(4),(byte[])r.GetValue(5),(byte[])r.GetValue(6)));
        }
        Need(!r.NextResult(),"unexpected native result");r.Close();tx.Commit();
        return new(fixedHashes,letters,history,files,releases,sending,j.ToArray());
    }
    internal static readonly string[] Fixed=[
        "0B984AB6D80923274049C4A38E4DD6DDDFB5177D4792C387E82A38EF79298014",
        "F14B224ECA2CE4BECDD81202489C19781D967075039D0C53E4D5D3075379A853",
        "71A33D499A3B5DFEBE33240612EACF6B1873D5FB623A5B8C0484E9E9360DF4DA",
        "781E28124EE00B1368EA4D29C6CB83F6E0A7B695894F4CD910A04E5F4D013D10",
        "CE72CDB7A2B5E4211F01A2752F4292E0B5CA4374C7A5461D6858F82AEB3C6A71",
        "990893A63C87E70A91AA880B81CCEAD840BD60D4632C6F98A34F9DC7BB351C6B"];
    internal static bool SameJournal(Journal a,Journal b)=>a.Operation==b.Operation&&a.Session==b.Session&&
        a.Version==b.Version&&a.Outcome==b.Outcome&&a.Fingerprint.SequenceEqual(b.Fingerprint)&&
        a.Receipt.SequenceEqual(b.Receipt)&&a.Generated.SequenceEqual(b.Generated);
    private static Native NativeExact(string cs,Scenario scenario,Guid? letter,int operations)
    {
        var n=Read(cs,scenario.Deployment,letter);
        Need(n.Fixed.SequenceEqual(scenario.Fixed)&&n.Letters==(letter.HasValue?2:1)&&n.History==1+operations&&n.Files==3&&
            n.Releases==0&&n.Sending==0&&n.Journal.Length==scenario.Prior.Length+operations&&
            scenario.Prior.All(old=>n.Journal.Count(now=>SameJournal(now,old))==1),"exact donor/owner/children/journal mismatch");
        // Preserve the typed DOP creation receipt as a separate exact baseline.
        var letterRows=n.Journal.Where(now=>scenario.Prior.All(old=>old.Operation!=now.Operation)).ToArray();
        Need(letterRows.Length==operations,"non-letter baseline journal drift");
        return n with {Journal=letterRows};
    }
    private static string NextNativeNumber(string cs,string deployment,DateTime day)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,deployment);
        using var cmd=new SqlCommand("SELECT outgoing_number FROM dbo.gmc_letters WHERE letter_year=@year;",conn);
        cmd.Parameters.Add("@year",SqlDbType.Int).Value=day.Year;
        using var r=cmd.ExecuteReader();var numbers=new List<string>();
        while(r.Read())numbers.Add(r.GetString(0));
        return LettersRules.NextNumber(day,numbers);
    }
    private static void NativeCreatedExact(string cs,string deployment,SqlServerLetters.DraftBasis basis)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status,l.payload_json,l.revision,
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letters x WHERE x.letter_year=l.letter_year AND x.normalized_number=l.normalized_number),
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letter_files WHERE letter_id=l.id),
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letter_releases WHERE letter_id=l.id),
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letter_sending WHERE letter_id=l.id)
            FROM dbo.gmc_letters l WHERE id=@id;
            SELECT id,revision,DATALENGTH(payload_json),CONVERT(varchar(64),HASHBYTES('SHA2_256',payload_json),2)
                FROM dbo.gmc_letter_history WHERE letter_id=@id ORDER BY id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=basis.Key.LetterId;
        using var r=cmd.ExecuteReader();
        var d=basis.Document();
        Need(r.Read()&&r.GetString(0)==d.Number&&r.GetDateTime(1)==LettersRules.ParseDate(d.Date)&&
            r.GetString(2)==d.Subject&&r.GetString(3)==d.Recipient&&r.GetString(4)==d.Status&&r.GetString(5)==basis.Raw&&
            r.GetInt64(6)==basis.Key.Revision&&r.GetInt64(7)==1&&r.GetInt64(8)==0&&r.GetInt64(9)==0&&r.GetInt64(10)==0&&
            !r.Read()&&r.NextResult(),"native root/number/zero-children readback");
        foreach(var h in basis.History)
            Need(r.Read()&&r.GetInt64(0)==h.Id&&r.GetInt64(1)==h.Revision&&Convert.ToInt64(r.GetValue(2))==h.Bytes&&
                r.GetString(3)==h.Digest,"independent history row mismatch");
        Need(!r.Read()&&!r.NextResult(),"unexpected native history");
        r.Close();tx.Commit();
    }
    internal static SqlWriteReceipt Receipt(Journal row,SqlWriteIntent intent,string deployment,long history)
    {
        Need(row.Version==SqlWriteReceiptCodec.Version&&row.Outcome==1&&row.Fingerprint.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),
            "wrong exact durable operation fingerprint");
        var receipt=SqlWriteReceiptCodec.Decode(row.Receipt,intent);
        Need(SqlWriteGeneratedIds.Decode(row.Generated,intent,deployment,1).Single()==history,"wrong generated history ID");
        return receipt;
    }
    private static void OpenModal(MainWindow shell,MenuItem action,Action<Window> automation,string label)
    {
        Exception? error=null;bool done=false;int inside=0;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            var list=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==shell&&w.IsLoaded);
            if(list is null||!list.IsVisible||done||Interlocked.Exchange(ref inside,1)!=0)return;
            try{automation(list);}
            catch(Exception e){error=e;timer.Stop();Console.Error.WriteLine(label+": "+e);Environment.Exit(1);}
            finally{Interlocked.Exchange(ref inside,0);}
        };
        // Most clicks return through an async continuable route. If a modal unexpectedly
        // does not resolve, kill only this isolated test process; inspect native, no retry.
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("LETTER_CREATE_UI timeout "+label+" INSERT outcome not to be replayed");Environment.Exit(1);},null,TimeSpan.FromSeconds(60),Timeout.InfiniteTimeSpan);
        timer.Start();
        try{action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));done=true;}
        finally{timer.Stop();}
        if(error is not null)throw new InvalidOperationException(label,error);
    }
    internal static int Run()
    {
        MainWindow? shell=null;var oldSettings=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            var cs=Env("GMC_SMETA_SQL_CONNECTION");
            var scenario=RuntimeGuidDopLetterFixtureChecks.LetterRequested?
                RuntimeGuidDopLetterFixtureChecks.LoadScenario(cs):
                new Scenario(Database,DatabaseId,Deployment,Epoch,Owner,Document,10,"main",null,Profile,Subject,Fixed,[]);
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
                Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==scenario.DatabaseId&&Env("GMC_COST_DEPLOYMENT")==scenario.Deployment&&
                Guid.Parse(Env("GMC_COST_EPOCH"))==scenario.Epoch,"exact unconsumed disposable fixture required");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,scenario.Database,scenario.DatabaseId);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,scenario.Deployment,scenario.Epoch,default,SqlRuntimeSecurity.GuidContractVersion).GetAwaiter().GetResult();
            Need(SqlRuntimeAdmission.GuidReaderReady&&lease.Cursor.ProtocolEpoch==scenario.Epoch&&
                lease.Documents.Any(d=>d.Id==scenario.Document&&d.ObjectId==scenario.Owner&&d.Kind==scenario.Kind&&
                    !d.Locked&&d.BaseContractId==scenario.Parent&&d.LegalIdentity?.AgreementId==scenario.Legal)&&
                lease.Documents.Any(d=>d.Id==SignedDocument&&d.ObjectId==SignedOwner&&d.Kind=="main"),"unexpected active document set");
            NativeExact(cs,scenario,null,0);
            if(scenario.Kind=="dop")RuntimeGuidDopLetterFixtureChecks.RequireAuxiliaryUnchanged(cs,scenario);
            SqlServerLetters.DraftCreateOwner? offered=null;
            var day=DateTime.Today;var expectedNumber=NextNativeNumber(cs,scenario.Deployment,day);
            _=SqlServerLetters.ObjectHeadersAsync(cs,scenario.Deployment,lease.Cursor,scenario.Owner,default,scenario.Document,owner=>offered=owner).GetAwaiter().GetResult();
            Need(offered is not null&&offered.Agreement==scenario.Legal&&offered.Contract==scenario.Document&&
                offered.ObjectId==scenario.Owner&&offered.Kind==scenario.Kind&&offered.Parent==scenario.Parent,
                "native active unsigned owner is not admitted for creation");
            SqlServerLetters.DraftCreateOwner? negative=null;
            _=SqlServerLetters.ObjectHeadersAsync(cs,scenario.Deployment,lease.Cursor,SignedOwner,default,SignedDocument,owner=>negative=owner).GetAwaiter().GetResult();
            Need(negative is null,"signed owner erroneously offered");
            Directory.CreateDirectory(scenario.Profile);EstimateUiSettings.CheckProfileDirectory=scenario.Profile;
            GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false, Width=1440,Height=900};
            typeof(MainWindow).GetField("_navigationSettings",Members)!.SetValue(shell,new WpfSettingsStore(Path.Combine(scenario.Profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"native letter workspace");Need(init.GetAwaiter().GetResult(),"workspace initialization failed");
            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(shell,"NavigationTree");var host=Named<ContentControl>(shell,"PageHost");
            MenuItem LetterMenu(int owner,int document)
            {
                var node=RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items).Single(n=>n.Tag is DocRow d&&d.Id==document&&d.ObjectId==owner);
                node.IsSelected=true;
                Program.PumpUntil(()=>host.Content is EstimateView page&&shell.IsCurrentEstimatePage(document,owner,page)&&page.CanOpenOwnedFiles(cs,scenario.Deployment),"actual selected legal document");
                return (MenuItem)typeof(RuntimeArchivedAttachmentMenuChecks).GetMethod("OpenMenu",BindingFlags.Static|BindingFlags.NonPublic)!
                    .Invoke(null,[shell,tree,node,"Письма документа…"])!;
            }
            bool protectedSeen=false;
            OpenModal(shell,LetterMenu(SignedOwner,SignedDocument),list=>
            {
                var grid=RuntimeArchivedAttachmentMenuChecks.Descendants<DataGrid>(list).Single();
                if(grid.ItemsSource is null)return;
                Need(!Button(list,"Новое письмо").IsVisible,"signed MAIN creation exposed");
                NativeExact(cs,scenario,null,0);protectedSeen=true;list.Close();
            },"signed negative");
            Need(protectedSeen,"signed list not exercised");
            int phase=0;SqlServerLetters.DraftBasis? first=null;Journal? original=null;Guid created=Guid.Empty;
            OpenModal(shell,LetterMenu(scenario.Owner,scenario.Document),list=>
            {
                var editor=Application.Current.Windows.OfType<LetterEditorWindow>().SingleOrDefault(e=>e.Owner==list&&e.IsLoaded);
                var prompt=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==list&&w.Title=="Новое письмо"&&w.IsLoaded);
                var create=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(list).Single(b=>Equals(b.Content,"Новое письмо")||Equals(b.Content,"Сверить создание"));
                if(phase==0&&create.IsEnabled){phase=1;Click(create);}
                else if(phase==1&&prompt is not null){phase=2;Click(Button(prompt,"Нет"));}
                else if(phase==2&&create.IsEnabled)
                {
                    NativeExact(cs,scenario,null,0);phase=3;Click(create);
                }
                else if(phase==3&&prompt is not null){phase=4;Click(Button(prompt,"Да"));}
                else if(phase==4&&editor is not null&&Basis(editor) is {} basis)
                {
                    var d=basis.Document();created=d.Id;first=basis;
                    Need(created!=Guid.Empty&&basis.Key.Revision==1&&basis.Key.ObjectId==scenario.Owner&&basis.Key.BoundContract==scenario.Document&&
                        d.AgreementId==scenario.Legal&&d.Number==expectedNumber&&d.NumberAuto&&d.Date==day.ToString("dd.MM.yyyy",System.Globalization.CultureInfo.InvariantCulture)&&
                        d.Files.Count==0&&d.Releases.Count==0&&d.Sent is null&&string.IsNullOrEmpty(d.Subject)&&basis.History.Count==1,
                        "first editor not exact bound blank draft");
                    var expected=offered!.NewLetter(created,day,d.Number);
                    Need(basis.Raw==JsonSerializer.Serialize(expected,LettersRules.Json),"unexpected default native payload");
                    var n=NativeExact(cs,scenario,created,1);original=n.Journal.Single();
                    Need(M(shell,"_shellTrashSession") is Guid session && session==original.Session,"wrong creation UI session");
                    var intent=SqlWriteIntent.CreateFirstLetterDraft(original.Operation,original.Session,scenario.Epoch,created,
                        scenario.Owner,scenario.Document,scenario.Legal,Hash(JsonSerializer.Serialize(offered)),Hash(basis.Raw));
                    _=Receipt(original,intent,scenario.Deployment,basis.History.Single().Id);NativeCreatedExact(cs,scenario.Deployment,basis);
                    Need(basis.History[0].Revision==1&&basis.History[0].Digest==Hash(basis.Raw),"wrong first history");
                    phase=5;Click(Named<Button>(editor,"CloseButton"));
                }
                else if(phase==5&&editor is null&&create.IsEnabled)
                {phase=6;list.Close();}
            },"Cancel then create");
            Need(phase==6&&first is not null&&original is not null&&created!=Guid.Empty,"creation modal never completed");
            phase=0;bool closed=false;var closeWait=new System.Diagnostics.Stopwatch();
            OpenModal(shell,LetterMenu(scenario.Owner,scenario.Document),list=>
            {
                var grid=RuntimeArchivedAttachmentMenuChecks.Descendants<DataGrid>(list).Single();
                var editor=Application.Current.Windows.OfType<LetterEditorWindow>().SingleOrDefault(e=>e.Owner==list&&e.IsLoaded);
                if(phase==0&&grid.ItemsSource is not null)
                {
                    grid.SelectedItem=grid.Items.OfType<SqlServerLetters.ObjectLetterHeader>().Single(h=>h.Key?.LetterId==created);
                    phase=1;Click(Button(list,"Просмотреть письмо…"));
                }
                else if(phase==1&&editor is not null&&Basis(editor) is {} reopened)
                {
                    Need(first!.SameImage(reopened)&&Named<Button>(editor,"SaveButton").IsEnabled,"same exact draft did not reopen editable");
                    var subject=Named<TextBox>(editor,"SubjectBox");Need(subject.IsEnabled&&!subject.IsReadOnly,"subject editor unavailable");
                    subject.Focus();subject.Text=scenario.Subject;phase=2;Click(Named<Button>(editor,"SaveButton"));
                }
                else if(phase==2&&editor is not null&&Basis(editor) is {Key.Revision:2} next)
                {
                    var expected=first!.Document();expected.Subject=scenario.Subject;
                    var n=NativeExact(cs,scenario,created,2);var second=n.Journal.Single(j=>j.Operation!=original!.Operation);
                    Need(second.Session!=original!.Session&&next.Raw==JsonSerializer.Serialize(expected,LettersRules.Json)&&
                        next.History.Count==2&&next.History[0]==first.History[0],"own editing route or initial history drift");
                    var intent=SqlWriteIntent.CreateLetterDraft(second.Operation,second.Session,scenario.Epoch,created,first.Digest,
                        Hash(next.Raw),first.Key.Revision,first.HistoryDigest,first.Created,first.Updated);
                    _=Receipt(second,intent,scenario.Deployment,next.History[1].Id);NativeCreatedExact(cs,scenario.Deployment,next);
                    Need(n.Journal.Single(j=>j.Operation==original.Operation).Receipt.SequenceEqual(original.Receipt),"original create receipt changed");
                    // Basis/J2 can be published before the async handler's finally
                    // re-enables buttons. Keep the receipt/native assertions above,
                    // then wait for the real editor to become closable.
                    phase=3;closeWait.Restart();
                    Console.WriteLine("LETTER_CREATE_UI exact_J2_confirmed; waiting for settled editor");
                }
                else if(phase==3)
                {
                    Need(editor is not null && closeWait.Elapsed<TimeSpan.FromSeconds(10),
                        "confirmed rev2 but editor did not settle to enabled CloseButton");
                    var close=Named<Button>(editor!,"CloseButton");
                    if(!close.IsEnabled||!close.IsVisible||M(editor,"_busy") is not false)return;
                    editor!.Closed+=(_,_)=>closed=true;
                    phase=4;Click(close);
                }
                else if(phase==4&&editor is null&&closed&&Button(list,"Новое письмо").IsEnabled)
                {
                    Console.WriteLine($"LETTER_CREATE_UI actual_editor_closed=true settle_ms={closeWait.ElapsedMilliseconds}");
                    phase=5;list.Close();
                }
            },"reopen and normal edit");
            Need(phase==5&&closed,"reopened edit did not complete/close through actual control");
            NativeExact(cs,scenario,created,2);
            if(scenario.Kind=="dop")
            {
                RuntimeGuidDopLetterFixtureChecks.RequireAuxiliaryUnchanged(cs,scenario);
                Console.WriteLine("LETTER_CREATE_DOP_UI_RESULT signed_refusal=true baseline_J1_exact=true cancel_J1=true create_J2=true history_rev1=true reopen_edit_J3=true prior_rows_exact=true no_release_send=true");
            }
            else Console.WriteLine("LETTER_CREATE_UI_RESULT signed_refusal=true cancel_J0=true create_J1=true history_rev1=true reopen_edit_J2=true prior_rows_exact=true no_release_send=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{shell?.Close();EstimateUiSettings.CheckProfileDirectory=oldSettings;}
    }
}
