using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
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
    private static ExpectedVersion ReadExpected(string cs,string nonce,SqlServerLetters.DraftBasis basis,long revision,string? expectedRaw=null)
    {
        var witness=basis.History.Single(h=>h.Revision==revision);
        // Independent, precise native lookup used only as test evidence.
        // The production UI independently reads its own selected witness.
        string raw;
        if(revision==basis.Key.Revision)raw=basis.Raw;
        else
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var sql=new SqlCommand("""
                SELECT id,letter_id,revision,saved_utc,DATALENGTH(payload_json),payload_json
                FROM dbo.gmc_letter_history WHERE id=@history AND letter_id=@letter AND revision=@revision;
                """,conn);
            sql.Parameters.AddWithValue("@history",witness.Id);
            sql.Parameters.AddWithValue("@letter",LetterId);
            sql.Parameters.AddWithValue("@revision",revision);
            using var r=sql.ExecuteReader();
            Need(r.Read()&&r.GetInt64(0)==witness.Id&&r.GetGuid(1)==LetterId&&r.GetInt64(2)==revision&&
                r.GetDateTime(3)==witness.SavedUtc&&r.GetInt64(4)==witness.Bytes&&!r.IsDBNull(5),"historical native identity mismatch");
            raw=r.GetString(5);
            Need(!r.Read(),"historical row ambiguous");
        }
        Need(raw.Length*2L==witness.Bytes&&Hash(raw)==witness.Digest,"historical native payload digest mismatch");
        var historical=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)
            ??throw new InvalidOperationException("Unexpected synthetic history payload");
        Need(historical.Id==LetterId&&historical.ObjectId==Owner&&historical.ContractId==Document,"historical bound identity mismatch");
        LettersRules.Validate(historical);
        // Reconstruct independent expected edits made by the already
        // verified WPF metadata run, including old raw padded title.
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
        Need(raw==expectedRaw,"independent synthetic history expectation mismatch at "+revision);
        return new(witness,historical);
    }

    private static void ExactDisplayed(TextBox details,ExpectedVersion expected)
    {
        var text=details.Text.Replace("\r\n","\n");
        var witness=expected.Witness;var snapshot=expected.Snapshot;
        Need(text.StartsWith($"Версия: {witness.Revision} · {witness.SavedUtc:dd.MM.yyyy HH:mm:ss} UTC\n",StringComparison.Ordinal) &&
            text.Contains($"Тема: {snapshot.Subject}\n",StringComparison.Ordinal)&&
            text.Contains(snapshot.Body,StringComparison.Ordinal),"wrong displayed exact historical revision/body at "+witness.Revision);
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

    private static void ViewHistory(LetterEditorWindow editor,SqlServerLetters.DraftBasis basis,
        IReadOnlyList<ExpectedVersion> expected,Action<bool> setOwnerCurrent)
    {
        var witnesses=basis.History.OrderByDescending(h=>h.Revision).ThenByDescending(h=>h.Id).ToArray();
        int currentRevision=checked((int)basis.Key.Revision);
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
        ViewHistory(editor,basis,expected,setOwnerCurrent);
        Console.WriteLine("GUID_LETTER_ATTACHMENT_REVIEW_HISTORY versions=5 restored_current=true old_title_include_order=true exact_native_path_hash=true stale_owner_refused=true external_shell_launched=false");
    }

    internal static int Run()
    {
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
            ViewHistory(editor,basis,expected,value=>routeCurrent=value);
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
