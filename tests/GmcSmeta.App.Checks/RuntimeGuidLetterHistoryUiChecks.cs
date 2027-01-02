using System.Data;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

/// <summary>Actual routed History button/selection on the reviewed gen2
/// fixture after the native and WPF metadata runs. Every SQL operation here
/// is read-only. No files are resolved, no private admission is installed.</summary>
internal static class RuntimeGuidLetterHistoryUiChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_LetterGuid_20261225";
    private const string Deployment="e8d119be37fd4a43afd8906a808bcbbd";
    private static readonly Guid DatabaseId=Guid.Parse("863d5b11-42e6-49aa-81c6-3eae65362b96");
    private static readonly Guid Epoch=Guid.Parse("c9680e07-04a3-4838-a30d-32f7d359f94c");
    private static readonly Guid LetterId=Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9100");
    private static readonly Guid[] Files=[
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9101"),
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9102"),
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9103")];
    private const int Owner=4,Document=4,Revision=33,Operations=32;
    internal static bool ReadOnlyOpenMode=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_READONLY_OPEN")=="1";
    internal static bool ReadOnlyPreviewMode=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_READONLY_TEXT_PREVIEW")=="1";
    internal static bool ReadOnlyScanPreviewMode=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_READONLY_SCAN_PREVIEW")=="1";
    internal const string ReadOnlyScanPreviewFixture=@"D:\GMC-S01-Dot-Cache-20261226\letter-readonly-scan-preview-fixture-2812z";
    internal const string ReadOnlyScanPreviewArchive=ReadOnlyScanPreviewFixture+@"\archive";
    internal static string ReadOnlyDatabase=>ReadOnlyScanPreviewMode?"GmcSmetaPilot_Test_Dot_LetterGuidReadOnlyScanPreview_20261229":ReadOnlyPreviewMode?"GmcSmetaPilot_Test_Dot_LetterGuidReadOnlyTextPreview2_20261229":ReadOnlyOpenMode?"GmcSmetaPilot_Test_Dot_LetterGuidReadOnlyOpen_20261228":"GmcSmetaPilot_Test_Dot_LetterGuidHistoryReadOnly_20261226";
    internal static Guid ReadOnlyDatabaseId=>Guid.Parse(ReadOnlyScanPreviewMode?"3a19f0cd-076b-4931-85eb-6595d791a563":ReadOnlyPreviewMode?"cfdc9803-8056-4403-b417-61e5bf12fec4":ReadOnlyOpenMode?"d37a967d-7b7c-4d1d-b3cd-a33a235320b8":"0640ee1c-8357-4686-8754-f43117b17c71");
    internal const string ReadOnlyPreviewFixture=@"D:\GMC-S01-Dot-Cache-20261226\letter-readonly-text-preview-fixture-2812x";
    internal static string ReadOnlyPreviewBody=>"xaml:"+Convert.ToBase64String(Encoding.UTF8.GetBytes("""
        <Section xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xml:space="preserve"><Paragraph><Run FontWeight="Bold">S01 QA read-only rich preview</Run></Paragraph></Section>
        """));
    internal const string ReadOnlyOpenFixture=@"D:\GMC-S01-Dot-Cache-20261226\letter-readonly-open-fixture-2812r";
    internal const string ReadOnlyOpenArchive=ReadOnlyOpenFixture+@"\archive";
    internal static readonly string[] ReadOnlyOpenHashes=["9af15b0c74f80832754b45decf4e0fef926ce1c9090dd40990d07e2e16f9cf00",
        "4e7a0e447752a182555d19ffa1be1e3ce45f1b4642c1c5207de05a288093b135",new string('C',64)];
    internal static bool ReadOnlyMode=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_HISTORY_READONLY")=="1";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    internal static string ReadOnlyHistoryRaw(LetterDocument current,int revision)
    {
        var snapshot=JsonSerializer.Deserialize<LetterDocument>(Json(current),LettersRules.Json)!;
        switch(revision)
        {
            case 1:snapshot.Subject="S01 historical initial subject";break;
            case 2:snapshot.Files[1].Included=true;break;
            case 3:snapshot.Files[0].Title="S01 historical attachment name";break;
            case 4:break;
            default:throw new InvalidOperationException("Unknown synthetic read-only version");
        }
        LettersRules.Validate(snapshot);return Json(snapshot);
    }
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("GUID_LETTER_HISTORY_UI: "+why);
    }
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)
        ??throw new InvalidOperationException("Missing "+name);
    private static string ExactConnection()
    {
        Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId &&
            Env("GMC_COST_DEPLOYMENT")==Deployment && Guid.Parse(Env("GMC_COST_EPOCH"))==Epoch,"exact installed disposable fixture required");
        string cs=Env("GMC_SMETA_SQL_CONNECTION");
        var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);
        return cs;
    }
    private static T AwaitResult<T>(Task<T> task,string label)
    {
        Program.PumpUntil(()=>task.IsCompleted,label);
        return task.GetAwaiter().GetResult();
    }
    private static string Json(LetterDocument document)=>JsonSerializer.Serialize(document,LettersRules.Json);
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T selected)yield return selected;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    private static HashSet<Guid> JournalIds(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT operation_id FROM dbo.gmc_write_operations;",conn);
        using var reader=cmd.ExecuteReader();
        var result=new HashSet<Guid>();
        while(reader.Read())Need(result.Add(reader.GetGuid(0)),"duplicate journal PK");
        return result;
    }

    private sealed record ExpectedVersion(SqlServerLetters.DraftHistory Witness,LetterDocument Snapshot);
    private static ExpectedVersion ReadNativeExpected(string cs,string nonce,SqlServerLetters.DraftHistory witness,string expectedRaw,string? currentRaw=null)
    {
        string raw;
        if(currentRaw is not null)raw=currentRaw;
        else
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var sql=new SqlCommand("""
                SELECT id,letter_id,revision,saved_utc,DATALENGTH(payload_json),payload_json
                FROM dbo.gmc_letter_history WHERE id=@history AND letter_id=@letter AND revision=@revision;
                """,conn);
            sql.Parameters.AddWithValue("@history",witness.Id);
            sql.Parameters.AddWithValue("@letter",LetterId);
            sql.Parameters.AddWithValue("@revision",witness.Revision);
            using var r=sql.ExecuteReader();
            Need(r.Read()&&r.GetInt64(0)==witness.Id&&r.GetGuid(1)==LetterId&&r.GetInt64(2)==witness.Revision&&
                r.GetDateTime(3)==witness.SavedUtc&&r.GetInt64(4)==witness.Bytes&&!r.IsDBNull(5),"historical native identity mismatch");
            raw=r.GetString(5);
            Need(!r.Read(),"historical row ambiguous");
        }
        Need(raw.Length*2L==witness.Bytes&&Hash(raw)==witness.Digest,"historical native payload digest mismatch");
        var historical=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)
            ??throw new InvalidOperationException("Unexpected synthetic history payload");
        Need(historical.Id==LetterId&&historical.ObjectId==Owner&&historical.ContractId==Document,"historical bound identity mismatch");
        LettersRules.Validate(historical);
        Need(raw==expectedRaw,"independent synthetic history expectation mismatch at "+witness.Revision);
        return new(witness,historical);
    }

    private static ExpectedVersion ReadExpected(string cs,string nonce,SqlServerLetters.DraftBasis basis,long revision,string? expectedRaw=null)
    {
        var witness=basis.History.Single(h=>h.Revision==revision);
        // Reconstruct independent expected edits made by the already verified
        // WPF metadata run, including old raw padded title.
        if(expectedRaw is null)
        {
            var expected=basis.Document();
            switch(revision)
            {
                case Revision:break;
                case 18:expected.Files[0].Title="S01 UI renamed";break;
                case 22:expected.Files[1].Included=true;break;
                case 26:(expected.Files[0],expected.Files[1])=(expected.Files[1],expected.Files[0]);break;
                case 30:(expected.Files[1],expected.Files[2])=(expected.Files[2],expected.Files[1]);break;
                default:throw new InvalidOperationException("Unexpected acceptance revision");
            }
            expectedRaw=Json(expected);
        }
        return ReadNativeExpected(cs,nonce,witness,expectedRaw,revision==basis.Key.Revision?basis.Raw:null);
    }

    private static void ExactDisplayed(TextBox details,ExpectedVersion expected)
    {
        var text=details.Text.Replace("\r\n","\n");
        var witness=expected.Witness;var snapshot=expected.Snapshot;
        // Native raw payload and digest were already verified independently
        // in ReadNativeExpected. The History UI deliberately displays the
        // safe plain text projection, never the serialized rich XAML.
        if(ReadOnlyPreviewMode)Need(snapshot.Body==ReadOnlyPreviewBody,"unexpected native rich history fixture body");
        string body=ReadOnlyPreviewMode?"S01 QA read-only rich preview":snapshot.Body.Trim().Replace("\r\n","\n");
        Need(text.StartsWith($"Версия: {witness.Revision} · {witness.SavedUtc:dd.MM.yyyy HH:mm:ss} UTC\n",StringComparison.Ordinal) &&
            text.Contains($"Тема: {snapshot.Subject}\n",StringComparison.Ordinal)&&
            text.Contains($"Текст письма:\n{body}\n\nФайлы:\n",StringComparison.Ordinal),
            "wrong displayed exact historical revision or safe body projection at "+witness.Revision);
        // Title including native whitespace, include status, pages/hash,
        // and physical position from the actual displayed file lines.
        const string fileHeader="Файлы:\n",releaseHeader="\n\nВыпуски:";
        int start=text.IndexOf(fileHeader,StringComparison.Ordinal),end=text.IndexOf(releaseHeader,StringComparison.Ordinal);
        Need(start>=0&&end>start,"historical file detail section missing");
        var displayed=text[(start+fileHeader.Length)..end].Split('\n');
        var expectedLines=snapshot.Files.Select(f=>
            $"{f.Kind}: {f.Title} ({f.Pages} стр., {(f.Included?"включён":"исключён")}, SHA-256 {f.Sha256})");
        Need(displayed.SequenceEqual(expectedLines),"displayed title/include/order/hash mismatch at "+witness.Revision);
    }

    private static void ViewHistory(LetterEditorWindow editor,IReadOnlyList<SqlServerLetters.DraftHistory> history,int currentRevision,
        IReadOnlyList<ExpectedVersion> expected,Action<bool> setOwnerCurrent)
    {
        var witnesses=history.OrderByDescending(h=>h.Revision).ThenByDescending(h=>h.Id).ToArray();
        Need(expected.Count>=4&&expected[0].Witness.Revision==currentRevision&&expected.Select(x=>x.Witness.Revision).Distinct().Count()==expected.Count&&
            witnesses.Select(h=>h.Revision).SequenceEqual(Enumerable.Range(1,currentRevision).Reverse().Select(i=>(long)i)),
            "fixture historical revision sequence changed");
        var historyButton=(Button)editor.FindName("HistoryButton");
        Need(historyButton.IsEnabled&&historyButton.IsVisible,"actual History button unavailable");
        int Index(long revision)=>Array.FindIndex(witnesses,h=>h.Revision==revision);
        Window? dialog=null;ListBox? list=null;TextBox? details=null;
        int step=0,raceStable=0,staleStable=0;
        bool passed=false;
        Exception? modalError=null;
        var started=System.Diagnostics.Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            try
            {
                if(dialog is null)
                {
                    dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>
                        ReferenceEquals(w.Owner,editor)&&w.IsVisible&&w.Title.StartsWith("История изменений",StringComparison.Ordinal));
                    if(dialog is null)return;
                }
                if(started.Elapsed>TimeSpan.FromSeconds(45))throw new TimeoutException("owned history modal acceptance");
                if(!dialog.IsLoaded)return;
                if(list is null)
                {
                    list=Visuals<ListBox>(dialog).Single();
                    details=Visuals<TextBox>(dialog).Single();
                    Need(details.IsReadOnly&&list.Items.Count==currentRevision&&list.SelectedIndex==0,"history dialog initial selection/read-only shape");
                    for(int i=0;i<witnesses.Length;i++)
                    {
                        var witness=witnesses[i];
                        Need(Equals(list.Items[i],$"Версия {witness.Revision} — {witness.SavedUtc:dd.MM.yyyy HH:mm:ss}"),
                            "history list revision/time mismatch");
                    }
                }
                if(step<expected.Count)
                {
                    var item=expected[step];
                    Need(list.SelectedIndex==Index(item.Witness.Revision),"wrong actual list selection");
                    if(details!.Text.Length==0)return;
                    ExactDisplayed(details,item);
                    Console.WriteLine($"GUID_LETTER_HISTORY_UI revision={item.Witness.Revision} history={item.Witness.Id} displayed_title_include_order=True");
                    step++;
                    if(step<expected.Count)list.SelectedIndex=Index(expected[step].Witness.Revision);
                    else
                    {
                        // Start two older read requests and then return to
                        // the current item in the SAME dispatcher callback.
                        // No artificial delay; any late selection must lose.
                        list.SelectedIndex=Index(expected[1].Witness.Revision);
                        list.SelectedIndex=Index(expected[2].Witness.Revision);
                        list.SelectedIndex=0;
                    }
                    return;
                }
                if(step==expected.Count)
                {
                    Need(list.SelectedIndex==0,"rapid selection did not restore current row");
                    if(details!.Text.Length==0)return;
                    ExactDisplayed(details,expected[0]);
                    if(++raceStable<3)return;
                    // Simulate the parent selection invalidating this exact
                    // card owner while the history window remains open.
                    setOwnerCurrent(false);
                    list.SelectedIndex=Index(expected[3].Witness.Revision);
                    Need(details.Text.Length==0,"obsolete owner published historical content");
                    step++;
                    return;
                }
                Need(list.SelectedIndex==Index(expected[3].Witness.Revision)&&details!.Text.Length==0,"stale-owner history selection published content");
                if(++staleStable<3)return;
                passed=true;timer.Stop();dialog.Close();
            }
            catch(Exception ex)
            {
                modalError=ex;timer.Stop();
                if(dialog?.IsVisible==true)dialog.Close();
            }
        };
        timer.Start();
        try { historyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        finally { timer.Stop(); }
        if(modalError is not null)throw new InvalidOperationException("Owned history dialog failed",modalError);
        Need(passed,"actual History modal did not complete");
    }

    internal static void VerifyRestoredReviewHistory(LetterEditorWindow editor,string cs,string nonce,SqlServerLetters.DraftBasis basis,
        string originalRaw,string renamedRaw,Action<bool> setOwnerCurrent)
    {
        Need(RuntimeGuidLetterOpenReadOnlyChecks.AttachmentReview&&basis.Key.LetterId==LetterId&&basis.Key.Revision==5&&
            basis.History.Count==5&&basis.Raw==originalRaw,"exact restored attachment review history required");
        // Current, rename, first undo, redo, original. All five are read by
        // the actual history dialog; exact payload is also independently
        // verified by native history ID, revision, digest and raw JSON.
        var expected=new[]{(5,originalRaw),(2,renamedRaw),(3,originalRaw),(4,renamedRaw),(1,originalRaw)}
            .Select(x=>ReadExpected(cs,nonce,basis,x.Item1,x.Item2)).ToArray();
        ViewHistory(editor,basis.History,checked((int)basis.Key.Revision),expected,setOwnerCurrent);
        Console.WriteLine("GUID_LETTER_ATTACHMENT_REVIEW_HISTORY versions=5 restored_current=true old_title_include_order=true exact_native_path_hash=true stale_owner_refused=true external_shell_launched=false");
    }

    private static SqlRuntimeInstallTarget ReadOnlyTarget()
    {
        Need(ReadOnlyMode&&new[]{ReadOnlyPreviewMode,ReadOnlyOpenMode,ReadOnlyScanPreviewMode}.Count(x=>x)<=1&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==ReadOnlyDatabaseId,
            "exact isolated read-only history fixture required");
        var target=new SqlRuntimeInstallTarget(Env("GMC_SMETA_SQL_CONNECTION"),Environment.MachineName,ReadOnlyDatabase,ReadOnlyDatabaseId);
        using var c=new SqlConnection(target.ConnectionString);c.Open();target.RequireIdentity(c);return target;
    }
    private sealed record Adapter(string Kind,int Protocol,bool Enabled);
    private static Adapter[] Adapters(SqlConnection c,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("SELECT kind,protocol_version,enabled FROM dbo.gmc_write_adapters ORDER BY kind;",c,tx);
        using var r=cmd.ExecuteReader();var list=new List<Adapter>();while(r.Read())list.Add(new(r.GetString(0),r.GetInt32(1),r.GetBoolean(2)));
        return list.ToArray();
    }
    private static string[] OriginalValues(SqlConnection c,SqlTransaction tx)
    {
        // Every archive row is synthetic; verify exact owner/card data and
        // all letter history/metadata without resolving an archive file.
        var tables=new (string,string,string)[]{("gmc_letters","1=1","id"),("gmc_letter_files","1=1","id"),
            ("gmc_letter_history","1=1","id"),("gmc_letter_releases","1=1","id"),("gmc_letter_sending","1=1","letter_id"),
            ("objects","id=4","id"),("contracts","id=4","id"),("agreements","id=2","id"),("companies","id=2","id"),
            ("gmc_write_operations","1=1","operation_id")};
        var values=new List<string>();foreach(var (table,where,order) in tables)
        {
            // The installed SQL Server returns SQL NULL from the nested
            // FOR JSON for an empty table. Keep an explicit native row count
            // and hash that exact empty set as [], rather than skipping it.
            // Every named table must still exist and be readable.
            using var cmd=new SqlCommand($"SELECT (SELECT COUNT_BIG(*) FROM dbo.[{table}] WHERE {where}),CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[{table}] WHERE {where} ORDER BY [{order}] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2);",c,tx);
            using var r=cmd.ExecuteReader();Need(r.Read()&&!r.IsDBNull(0)&&!r.IsDBNull(1)&&r.GetString(1).Length==64,"missing native original fingerprint: "+table);
            long count=r.GetInt64(0);string digest=r.GetString(1);Need(!r.Read()&&!r.NextResult(),"ambiguous native original fingerprint: "+table);
            values.Add($"{count}:{digest}");
        }
        return values.ToArray();
    }
    private static string[] OriginalValues(string cs,string nonce)
    {using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);var values=OriginalValues(c,tx);tx.Commit();return values;}
    private static void VerifySeed(SqlConnection c,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("""
            SELECT id,revision,payload_json FROM dbo.gmc_letters;
            SELECT id,letter_id,revision,payload_json FROM dbo.gmc_letter_history ORDER BY revision,id;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_letter_files),(SELECT COUNT_BIG(*) FROM dbo.gmc_letter_releases),
                (SELECT COUNT_BIG(*) FROM dbo.gmc_letter_sending),(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations);
            """,c,tx);using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==LetterId&&r.GetInt64(1)==4,"exact synthetic history current missing");
        var letter=JsonSerializer.Deserialize<LetterDocument>(r.GetString(2),LettersRules.Json)!;
        Need(letter.Id==LetterId&&letter.ObjectId==Owner&&letter.ContractId==Document&&letter.Subject=="S01 synthetic read-only history current"&&
            letter.Number=="S01-GUID-READONLY-HISTORY-25122026"&&letter.Sent is null&&letter.Releases.Count==0&&letter.Files.Select(f=>f.Id).SequenceEqual(Files)&&!r.Read()&&r.NextResult(),"exact synthetic owner/current seed mismatch");
        for(int rev=1;rev<=4;rev++)Need(r.Read()&&r.GetInt64(0)>0&&r.GetGuid(1)==LetterId&&r.GetInt64(2)==rev&&r.GetString(3)==ReadOnlyHistoryRaw(letter,rev),"pre-runtime historical payload mismatch");
        Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetInt64(0)==3&&r.GetInt64(1)==0&&r.GetInt64(2)==0&&r.GetInt64(3)==0&&!r.Read()&&!r.NextResult(),"archive/receipt seed is not pristine");
    }
    private static int DisableWriterFixture()
    {
        var target=ReadOnlyTarget();var deployment=Env("GMC_COST_DEPLOYMENT");var epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
        Need(!SqlRuntimeAdmission.Active&&Guid.TryParseExact(deployment,"N",out _)&&epoch!=Guid.Empty,"separate exact admin fixture process only");
        using var c=new SqlConnection(target.ConnectionString);c.Open();using var tx=c.BeginTransaction(IsolationLevel.ReadCommitted);target.RequireIdentity(c,tx);
        SqlRuntimeInstaller.RequireIdle(c,tx);
        SqlWriteScopeLocks.Acquire(c,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]),0);
        Need(SqlRuntimeObjectCreateUpgrade.HasExactInstallation(c,tx,deployment,epoch,SqlRuntimeSecurity.GuidContractVersion),"exact installed gen2 manifest required");
        VerifySeed(c,tx);var original=OriginalValues(c,tx);var before=Adapters(c,tx);
        var writer=before.Single(a=>a.Kind==SqlServerLetters.DraftCommand.FixtureKind);
        Need(writer is {Protocol:2,Enabled:true},"only the fresh enabled writer may be disabled; no retry");
        using(var cmd=new SqlCommand("""
            UPDATE dbo.gmc_write_adapters SET enabled=0
            WHERE protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@kind)
              AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
            """,c,tx))
        {cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=writer.Kind;Need(cmd.ExecuteNonQuery()==1,"exact one fixture adapter was not disabled");}
        var after=Adapters(c,tx);
        Need(after.SequenceEqual(before.Select(a=>a==writer?a with {Enabled=false}:a))&&OriginalValues(c,tx).SequenceEqual(original)&&
            SqlRuntimeObjectCreateUpgrade.HasExactInstallation(c,tx,deployment,epoch,SqlRuntimeSecurity.GuidContractVersion),
            "disabled-row manifest, other adapters or original native values changed");
        VerifySeed(c,tx);tx.Commit(); // on uncertain COMMIT inspect only, never repeat
        Console.WriteLine("GUID_LETTER_HISTORY_READONLY_PREPARED exact_gen2_manifest=true one_writer_disabled=true other_adapters_unchanged=true native_originals_unchanged=true journal=0 no_grants=true");return 0;
    }
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static int RunReadOnly()
    {
        LetterEditorWindow? editor=null;bool routeCurrent=true,closed=false;
        try
        {
            if(Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_HISTORY_DISABLE")=="1")return DisableWriterFixture();
            var target=ReadOnlyTarget();string cs=target.ConnectionString,deployment=Env("GMC_COST_DEPLOYMENT");var epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            using var lease=AwaitResult(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default,SqlRuntimeSecurity.GuidContractVersion),"actual installed read-only-capable gen2 runtime");
            Need(SqlRuntimeAdmission.GuidReaderReady&&lease.Objects.Any(o=>o.Id==Owner&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==Owner&&d.Kind=="main"&&!d.IsStage&&!d.StageRest),"exact native active bound main required");
            Adapter[] ReadAdapters()
            {using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);var rows=Adapters(c,tx);tx.Commit();return rows;}
            var adapters=ReadAdapters();Need(adapters.Single(x=>x.Kind==SqlServerLetters.DraftCommand.FixtureKind) is {Protocol:2,Enabled:false},"actual draft writer must be disabled");
            var before=OriginalValues(cs,lease.Nonce);Need(JournalIds(cs,lease.Nonce).Count==0,"read-only fixture requires zero operations");
            var headers=AwaitResult(SqlServerLetters.ObjectHeadersAsync(cs,lease.Nonce,lease.Cursor,Owner,default,Document),"native bound headers");
            Need(!headers.More&&headers.Headers.Count==1&&headers.Headers[0].Key is {LetterId:var key,Revision:4,BoundObject:Owner,BoundContract:Document}&&key==LetterId,"exact native read-only header missing");
            var header=headers.Headers[0];
            (LetterDocument Letter,SqlWriteFeedCursor Cursor,SqlServerLetters.ReadOnlyDraftHistory History) ReadCard(SqlWriteFeedCursor floor)
            {
                var card=AwaitResult(SqlServerLetters.ObjectLetterCardAsync(cs,lease.Nonce,floor,header,default),"actual native read-only card");
                Need(card.Draft is null&&card.History is not null&&card.Cursor.IsCompletedContinuationOf(floor)&&card.History.Owns(card.Letter)&&card.Letter.Revision==4,
                    "disabled writer leaked editable basis or no exact history capability");
                return (card.Letter,card.Cursor,card.History!);
            }
            var basis=ReadCard(headers.Cursor);var seed=basis.Letter;var witnesses=basis.History.History.ToArray();string originalRaw=Json(seed);
            Need(witnesses.Length==4&&seed.Subject=="S01 synthetic read-only history current"&&seed.Number=="S01-GUID-READONLY-HISTORY-25122026"&&
                seed.Files.Select(f=>f.Id).SequenceEqual(Files)&&seed.Files[0].Title=="  A  "&&seed.Files[0].Included&&!seed.Files[1].Included&&seed.Files[2].Included,
                "unexpected exact synthetic read-only original");
            var expected=new[]{4,1,2,3}.Select(rev=>ReadNativeExpected(cs,lease.Nonce,witnesses.Single(h=>h.Revision==rev),ReadOnlyHistoryRaw(seed,rev))).ToArray();
            // Refuse the same synthetic ID when presented under a foreign
            // native object/document, without reading any unrelated letter.
            var foreignHeader=header with {Key=header.Key! with {ObjectId=12,BoundObject=12,DocumentFilter=38,BoundContract=38}};
            bool refused=false;try{_=AwaitResult(SqlServerLetters.ObjectLetterCardAsync(cs,lease.Nonce,basis.Cursor,foreignHeader,default),"foreign owner refusal");}
            catch(SqlWriteDependencyException){refused=true;}
            var foreign=JsonSerializer.Deserialize<LetterDocument>(originalRaw,LettersRules.Json)!;foreign.Revision=4;foreign.ObjectId=12;foreign.ContractId=38;
            Need(refused&&!basis.History.Owns(foreign),"foreign bound owner received exact history capability");
            bool hasArchive=ReadOnlyOpenMode||ReadOnlyScanPreviewMode;
            string root=ReadOnlyScanPreviewMode?ReadOnlyScanPreviewArchive:ReadOnlyPreviewMode?Path.Combine(ReadOnlyPreviewFixture,"archive-not-created"):ReadOnlyOpenMode?ReadOnlyOpenArchive:
                Path.Combine(Path.GetTempPath(),"gmc-letter-history-noarchive-"+Guid.NewGuid().ToString("N"));
            Need(hasArchive?Directory.Exists(root)&&!Directory.Exists(Path.Combine(root,"exports")):!Directory.Exists(root),"exact read-only archive precondition");
            Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",root);
            editor=LetterEditorWindow.ViewHistorySnapshot(seed,LettersPdf.SnapshotBodyText(seed.Body),cs,basis.History,()=>routeCurrent&&!closed);
            var view=editor;view.Closed+=(_,_)=>{closed=true;routeCurrent=false;};view.Show();Program.PumpUntil(()=>view.IsLoaded&&view.IsVisible,"actual historical read-only editor");
            var history=(Button)view.FindName("HistoryButton");var close=(Button)view.FindName("CloseButton");
            var preview=(Button)view.FindName("PreviewButton");
            Program.PumpUntil(()=>preview.IsVisible&&preview.IsEnabled,"admitted exact safe preview on reader-only card");
            bool scanRootRefused=false;
            void ReadOnlyControls()
            {
                Need(Member(view,"SnapshotOnly") is true&&Member(view,"_scopedDraft") is null&&Member(view,"_legacyArchive") is null,"reader-only editor acquired a writer");
                foreach(UIElement action in ((Panel)view.FindName("EditorActions")).Children)
                    if(!ReferenceEquals(action,history)&&!ReferenceEquals(action,close)&&!ReferenceEquals(action,preview))Need(action.Visibility==Visibility.Collapsed&&!action.IsEnabled,"reader-only action enabled");
                Need(preview.IsVisible&&preview.IsEnabled==!scanRootRefused,"reader-only safe preview or rooted refusal incorrect");
                foreach(string name in new[]{"NumberButton","FormattingBar","CompanyButton","ObjectButton","CombineBox"})
                {var control=(UIElement)view.FindName(name);Need(control.Visibility==Visibility.Collapsed&&!control.IsEnabled,"reader-only edit/storage control enabled: "+name);}
                var commands=(Panel)view.FindName("FileCommands");var open=(Button)view.FindName("FileOpenButton");
                Need(commands.Visibility==(hasArchive?Visibility.Visible:Visibility.Collapsed)&&commands.IsEnabled==hasArchive,"read-only attachment cohort incorrect");
                if(hasArchive)foreach(UIElement control in commands.Children)
                    if(!ReferenceEquals(control,open))Need(control.Visibility==Visibility.Collapsed&&!control.IsEnabled,"reader-only attachment mutation enabled");
                foreach(string name in new[]{"NumberBox","DateBox","ObjectBox","SubjectBox","SenderBox","RecipientBox","GreetingBox","SignerBox"})
                    Need(((TextBox)view.FindName(name)).IsReadOnly,"editable reader-only header: "+name);
                Need(((RichTextBox)view.FindName("BodyBox")).IsReadOnly&&((DataGrid)view.FindName("FilesGrid")).IsReadOnly&&history.IsVisible&&history.IsEnabled,"actual reader-only body/files/history controls invalid");
            }
            ReadOnlyControls();
            if(ReadOnlyPreviewMode)
            {
                Need(seed.Body==ReadOnlyPreviewBody&&!seed.UseScan&&!Directory.Exists(root),"exact safe rich reader-only text fixture required");
                var temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                Need(temp==Path.Combine(ReadOnlyPreviewFixture,"temp")&&Directory.Exists(temp)&&
                    !Directory.EnumerateDirectories(temp,"gmc-letter-preview-*").Any(),"exact private preview temp root required");
                var run=typeof(LetterEditorWindow).GetMethod("RunAsync",Members)!;
                string[] paths=new string[2];
                for(int index=0;index<2;index++)
                {
                    Exception? failure=null;bool entered=false;
                    Func<Task> action=async()=>
                    {
                        entered=true;
                        try{paths[index]=await view.PrepareScopedPreviewAsync()??throw new InvalidOperationException("reader-only text preview refused");}
                        catch(Exception ex){failure=ex;}
                    };
                    var task=(Task)run.Invoke(view,[action,true,true])!;
                    Program.PumpUntil(()=>task.IsCompleted,"shared reader-only preview action");task.GetAwaiter().GetResult();
                    Need(entered,"reader-only preview skipped its action gate");
                    if(failure is not null)throw new InvalidOperationException("actual reader-only text preview failed",failure);
                    Need(Path.GetFileName(paths[index])=="preview.pdf"&&GmcSmeta.Core.Isolation.IsolatedProfile.IsWithin(temp,paths[index]),"unexpected preview path");
                    using(var pdf=PdfSharp.Pdf.IO.PdfReader.Open(paths[index],PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
                        Need(pdf.PageCount>0&&pdf.Info.Title==seed.Subject,"actual reader-only PDF title or pages mismatch");
                }
                Need(paths.Distinct(StringComparer.OrdinalIgnoreCase).Count()==2,"reader-only previews replaced existing output");
                routeCurrent=false;bool staleEntered=false;
                var stale=(Task)run.Invoke(view,[(Func<Task>)(()=>{staleEntered=true;return Task.CompletedTask;}),true,true])!;
                Program.PumpUntil(()=>stale.IsCompleted,"retired reader-only preview gate refused");stale.GetAwaiter().GetResult();
                Need(!staleEntered&&AwaitResult(view.PrepareScopedPreviewAsync(),"stale native owner refused") is null,"retired owner accepted preview");
                routeCurrent=true;
                var scan=(CheckBox)view.FindName("ScanMode");Need(!scan.IsEnabled,"scan mode unexpectedly editable");
                scan.IsChecked=true;Need(AwaitResult(view.PrepareScopedPreviewAsync(),"unsupported scan refused") is null,"reader-only scan preview accepted without proof");scan.IsChecked=false;
                Need(Directory.EnumerateDirectories(temp,"gmc-letter-preview-*").Count()==2&&!Directory.Exists(root)&&
                    OriginalValues(cs,lease.Nonce).SequenceEqual(before)&&adapters.SequenceEqual(ReadAdapters())&&JournalIds(cs,lease.Nonce).Count==0,
                    "reader-only text preview changed storage/native current or adapter state");
                Console.WriteLine("GUID_LETTER_READONLY_TEXT_PREVIEW_RESULT actual_button=true shared_private_render=true safe_rich_body=true distinct_pdfs=2 stale_owner_refused=true scan_refused=true original_archive_absent=true native_history_unchanged=true journal_delta=0 no_grants=true viewer_shell_not_executed=true");
            }
            if(ReadOnlyScanPreviewMode)
            {
                Need(seed.UseScan&&basis.History.FileMetadataReady&&seed.Files.Select(f=>f.Sha256).SequenceEqual(ReadOnlyOpenHashes)&&
                    seed.Files.Take(2).All(f=>f.Kind=="Скан письма"&&f.Pages==1)&&seed.Files[2].Kind=="Приложение", "exact native ordered scan cohort required");
                var archive=LettersArchive.RequireExistingOpenRoot(root);
                var originals=seed.Files.Take(2).Select(f=>Path.Combine(archive,f.Path.Replace('/',Path.DirectorySeparatorChar))).ToArray();
                string[] OriginalHashes()=>originals.Select(p=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant()).ToArray();
                bool ArchiveUnchanged()=>OriginalHashes().SequenceEqual(ReadOnlyOpenHashes.Take(2))&&Directory.GetFiles(Path.Combine(archive,"files")).Length==2&&
                    !File.Exists(Path.Combine(archive,seed.Files[2].Path.Replace('/',Path.DirectorySeparatorChar)))&&!Directory.Exists(Path.Combine(root,"exports"));
                Need(ArchiveUnchanged(),"exact synthetic scan archive required");
                var temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                Need(temp==Path.Combine(ReadOnlyScanPreviewFixture,"temp")&&Directory.Exists(temp)&&
                    !Directory.EnumerateDirectories(temp,"gmc-letter-preview-*").Any(),"exact private preview temp root required");
                var run=typeof(LetterEditorWindow).GetMethod("RunAsync",Members)!;
                string[] paths=new string[2];
                for(int index=0;index<2;index++)
                {
                    Exception? failure=null;bool entered=false;
                    Func<Task> action=async()=>
                    {
                        entered=true;
                        try{paths[index]=await view.PrepareScopedPreviewAsync()??throw new InvalidOperationException("reader-only scan preview refused");}
                        catch(Exception ex){failure=ex;}
                    };
                    var task=(Task)run.Invoke(view,[action,true,true])!;
                    Program.PumpUntil(()=>task.IsCompleted,"shared reader-only scan preview action");task.GetAwaiter().GetResult();
                    Need(entered,"reader-only scan preview skipped its action gate");
                    if(failure is not null)throw new InvalidOperationException("actual reader-only scan preview failed",failure);
                    Need(Path.GetFileName(paths[index])=="preview.pdf"&&GmcSmeta.Core.Isolation.IsolatedProfile.IsWithin(temp,paths[index]),"unexpected scan preview path");
                    using(var pdf=PdfSharp.Pdf.IO.PdfReader.Open(paths[index],PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
                        Need(pdf.PageCount==2&&pdf.Pages[0].Width.Point==420&&pdf.Pages[1].Width.Point==595,"actual scan PDF page count/physical order mismatch");
                    Need(Directory.GetFiles(Path.GetDirectoryName(paths[index])!).Length==1,"private staged original remained after render");
                }
                Need(paths.Distinct(StringComparer.OrdinalIgnoreCase).Count()==2,"reader-only scan previews replaced existing output");
                routeCurrent=false;bool staleEntered=false;
                var stale=(Task)run.Invoke(view,[(Func<Task>)(()=>{staleEntered=true;return Task.CompletedTask;}),true,true])!;
                Program.PumpUntil(()=>stale.IsCompleted,"retired reader-only scan preview gate refused");stale.GetAwaiter().GetResult();
                Need(!staleEntered&&AwaitResult(view.PrepareScopedPreviewAsync(),"stale native owner refused") is null,"retired owner accepted scan preview");
                routeCurrent=true;
                string wrong=Path.Combine(ReadOnlyScanPreviewFixture,"archive-not-created");Need(!Directory.Exists(wrong),"wrong root must remain absent");
                try
                {
                    Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",wrong);
                    Need(AwaitResult(view.PrepareScopedPreviewAsync(),"changed archive root refused") is null&&!preview.IsEnabled,"changed root retained scan preview admission");
                    scanRootRefused=true;
                }
                finally{Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",root);}
                Need(!Directory.Exists(wrong)&&Directory.EnumerateDirectories(temp,"gmc-letter-preview-*").Count()==2&&ArchiveUnchanged()&&
                    OriginalValues(cs,lease.Nonce).SequenceEqual(before)&&adapters.SequenceEqual(ReadAdapters())&&JournalIds(cs,lease.Nonce).Count==0,
                    "reader-only scan preview changed archive/native current or adapter state");
                Console.WriteLine("GUID_LETTER_READONLY_SCAN_PREVIEW_RESULT actual_button=true shared_held_prepare_render=true distinct_pdfs=2 ordered_pages=2 stale_owner_refused=true changed_root_refused=true originals_unchanged=true unrelated_attachment_absent=true native_history_unchanged=true journal_delta=0 no_grants=true viewer_shell_not_executed=true");
            }
            if(ReadOnlyOpenMode)
            {
                Need(seed.Files.Select(f=>f.Sha256).SequenceEqual(ReadOnlyOpenHashes)&&basis.History.FileMetadataReady,"pinned native attachment hashes required");
                var archive=LettersArchive.RequireExistingOpenRoot(root);
                var paths=seed.Files.Take(2).Select(f=>Path.Combine(archive,f.Path.Replace('/',Path.DirectorySeparatorChar))).ToArray();
                string[] OriginalHashes()=>paths.Select(p=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant()).ToArray();
                Need(OriginalHashes().SequenceEqual(ReadOnlyOpenHashes.Take(2))&&Directory.GetFiles(Path.Combine(archive,"files")).Length==2,"exact synthetic archive must be present");
                var grid=(DataGrid)view.FindName("FilesGrid");var open=(Button)view.FindName("FileOpenButton");
                ((TabControl)view.FindName("LetterTabs")).SelectedIndex=2;view.UpdateLayout();
                var run=typeof(LetterEditorWindow).GetMethod("RunAsync",Members)!;
                for(int index=0;index<2;index++)
                {
                    grid.SelectedIndex=index;view.UpdateLayout();
                    Need(open.IsVisible&&open.IsEnabled&&grid.IsReadOnly,"actual reader-only Open button not admitted");
                    var selected=(LetterAttachment)grid.SelectedItem;
                    Exception? failure=null;bool entered=false;
                    Func<Task> action=async()=>
                    {
                        entered=true;
                        try
                        {
                            using var prepared=await view.PrepareScopedOpenFileAsync(selected);
                            Need(prepared?.CurrentPath()==paths[index],"same production held attachment preparation did not confirm exact original");
                            bool denied=false;try{using var writer=File.Open(paths[index],FileMode.Open,FileAccess.Write,FileShare.ReadWrite);}
                            catch(IOException){denied=true;}
                            Need(denied,"held exact original allowed competing write");
                            routeCurrent=false;Need(prepared!.CurrentPath() is null,"stale owner retained shell admission");routeCurrent=true;
                            grid.SelectedIndex=2;Need(prepared.CurrentPath() is null,"changed selection retained shell admission");grid.SelectedIndex=index;
                        }
                        catch(Exception ex){failure=ex;}
                        finally{routeCurrent=true;}
                    };
                    var actionTask=(Task)run.Invoke(view,[action,true,true])!;
                    Program.PumpUntil(()=>actionTask.IsCompleted,"shared reader-only Open admission and verification");actionTask.GetAwaiter().GetResult();
                    Need(entered,"reader-only action gate skipped Open");
                    if(failure is not null)throw new InvalidOperationException("Actual shared reader-only Open failed",failure);
                }
                grid.SelectedIndex=2;view.UpdateLayout();
                Need(!open.IsEnabled,"absent original was enabled");
                var currentSelection=(LetterAttachment)grid.SelectedItem;
                routeCurrent=false;
                Need(AwaitResult(view.PrepareScopedOpenFileAsync(currentSelection),"stale owner refused") is null,"stale owner received file lease");
                routeCurrent=true;
                Need(OriginalHashes().SequenceEqual(ReadOnlyOpenHashes.Take(2))&&Directory.GetFiles(Path.Combine(archive,"files")).Length==2&&
                    !Directory.Exists(Path.Combine(root,"exports"))&&OriginalValues(cs,lease.Nonce).SequenceEqual(before)&&adapters.SequenceEqual(ReadAdapters())&&JournalIds(cs,lease.Nonce).Count==0,
                    "read-only Open changed archive, native card/owner or adapter state");
                Console.WriteLine("GUID_LETTER_READONLY_OPEN_RESULT actual_button=true shared_held_prepare=true opened_two_exact_originals=true stale_owner_refused=true missing_original_disabled=true native_history_unchanged=true journal_delta=0 no_grants=true viewer_shell_not_executed=true");
                ((TabControl)view.FindName("LetterTabs")).SelectedIndex=0;
            }
            ViewHistory(view,witnesses,4,expected,value=>routeCurrent=value);
            Need(!routeCurrent&&Json((LetterDocument)Member(view,"_letter")!)==originalRaw,"History changed current reader snapshot");
            var current=ReadCard(basis.Cursor);Need(Json(current.Letter)==originalRaw&&current.History.History.SequenceEqual(witnesses)&&
                OriginalValues(cs,lease.Nonce).SequenceEqual(before)&&adapters.SequenceEqual(ReadAdapters())&&JournalIds(cs,lease.Nonce).Count==0,"read-only History changed native current/history or adapter state");
            routeCurrent=true;ReadOnlyControls();view.Close();Program.PumpUntil(()=>closed,"normal reader-only close");
            Need(OriginalValues(cs,lease.Nonce).SequenceEqual(before)&&adapters.SequenceEqual(ReadAdapters())&&JournalIds(cs,lease.Nonce).Count==0,"reader-only close changed native data");
            Console.WriteLine("GUID_LETTER_HISTORY_READONLY_RESULT actual_gen2_card=true native_writer_disabled=true versions=4 actual_history_button=true stale_owner_refused=true foreign_bound_owner_refused=true edit_storage_undo_disabled=true journal_delta=0 original_values_unchanged=true no_grants=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{routeCurrent=false;if(editor is not null&&!closed)editor.Close();}
    }

    internal static int Run()
    {
        if(ReadOnlyMode)return RunReadOnly();
        LetterEditorWindow? window=null;
        bool closed=false,routeCurrent=true;
        try
        {
            string cs=ExactConnection();
            using var lease=AwaitResult(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                cs,Deployment,Epoch,default,SqlRuntimeSecurity.GuidContractVersion),"actual gen2 runtime startup");
            Need(SqlRuntimeAdmission.GuidReaderReady &&
                lease.Objects.Any(o=>o.Id==Owner&&!o.Archived) &&
                lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==Owner&&d.Kind=="main"&&!d.IsStage&&!d.StageRest),
                "exact active GUID runtime main required");
            SqlServerLetters.DraftBasis ReadCard(SqlWriteFeedCursor floor)
            {
                var headers=AwaitResult(SqlServerLetters.ObjectHeadersAsync(cs,lease.Nonce,floor,Owner,default,Document),"native letter header");
                Need(!headers.More&&headers.Headers.Count==1&&headers.Headers[0].Key?.LetterId==LetterId,"unexpected archive contents");
                var card=AwaitResult(SqlServerLetters.ObjectLetterCardAsync(cs,lease.Nonce,headers.Cursor,headers.Headers[0],default),"native letter card");
                var current=card.Draft??throw new InvalidOperationException("Actual card is read-only");
                Need(current.Key.BoundObject==Owner&&current.Key.BoundContract==Document&&current.Cursor.IsCompletedContinuationOf(floor),
                    "exact bound history card missing");
                return current;
            }
            var basis=ReadCard(lease.Cursor);
            var baseline=JournalIds(cs,lease.Nonce);
            var seed=basis.Document();
            Need(basis.Key.Revision==Revision&&basis.History.Count==Revision&&baseline.Count==Operations&&
                seed.Files.Select(f=>f.Id).SequenceEqual(Files)&&seed.Files[0].Title=="  A  "&&
                seed.Files[0].Included&&!seed.Files[1].Included&&seed.Files[2].Included,
                "requires the exact restored revision33/history33 fixture; do not replay");
            var expected=new[]{Revision,18,22,26,30}.Select(rev=>ReadExpected(cs,lease.Nonce,basis,rev)).ToArray();
            window=LetterEditorWindow.EditScopedDraft(basis,LettersPdf.SnapshotBodyText(seed.Body),cs,new OrderedWriteGate(),
                ()=>routeCurrent&&!closed&&SqlRuntimeAdmission.GuidReaderReady);
            var editor=window;
            editor.Closed+=(_,_)=>{closed=true;routeCurrent=false;};
            editor.Show();
            Program.PumpUntil(()=>editor.IsLoaded&&editor.IsVisible,"actual bound editor loaded");
            ViewHistory(editor,basis.History,Revision,expected,value=>routeCurrent=value);
            // Restore the TEST parent selection only after independently
            // confirming that the actual card/metadata are still exact.
            Need(baseline.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor)),
                "read-only History changed native payload or journal");
            routeCurrent=true;
            Need(Json(editor.DraftInput())==basis.Raw&&editor.DraftInput().Revision==Revision,"history replaced current editor snapshot");
            editor.Close();Program.PumpUntil(()=>closed,"normal unchanged editor close");
            Need(baseline.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor)),
                "closing unchanged editor performed a write");
            Console.WriteLine("GUID_LETTER_HISTORY_UI_RESULT versions=5 stale_selection_refused=True stale_owner_refused=True journal_delta=0 raw_unchanged=True routed_wpf_buttons=True physical_os_input=False");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            routeCurrent=false;
            if(window is not null&&!closed)
            {
                // Failure cleanup only; no Save or retry is used to dismiss
                // an editor whose state/admission was not proven.
                typeof(LetterEditorWindow).GetField("_closeApproved",BindingFlags.Instance|BindingFlags.NonPublic)?.SetValue(window,true);
                window.Close();
            }
        }
    }
}
