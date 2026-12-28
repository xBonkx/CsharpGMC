using System.Reflection;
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

/// <summary>Routed WPF button acceptance on the exact isolated gen2 letter
/// fixture after its 16 native-command checks. No file paths are resolved,
/// no direct editor writer call is made, and no unknown outcome is retried.</summary>
internal static class RuntimeGuidLetterMetadataUiChecks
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
    private const int Owner=4,Document=4,StartRevision=17,StartOperations=16;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("GUID_LETTER_METADATA_UI: "+why);
    }
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)
        ??throw new InvalidOperationException("Missing "+name);
    private static string ExactConnection(bool review,out string deployment,out Guid epoch)
    {
        string database=review?RuntimeGuidLetterOpenReadOnlyChecks.SelectedSeedDatabase:Database;
        Guid databaseId=review?RuntimeGuidLetterOpenReadOnlyChecks.SelectedSeedDatabaseId:DatabaseId;
        deployment=Env("GMC_COST_DEPLOYMENT");epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
        Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==databaseId &&
            (review?Guid.TryParseExact(deployment,"N",out _)&&epoch!=Guid.Empty:deployment==Deployment&&epoch==Epoch),"exact installed disposable fixture required");
        string cs=Env("GMC_SMETA_SQL_CONNECTION");
        var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,database,databaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);
        return cs;
    }
    private static T AwaitResult<T>(Task<T> task,string label)
    {
        Program.PumpUntil(()=>task.IsCompleted,label);
        return task.GetAwaiter().GetResult();
    }
    private static string Json(LetterDocument document)=>JsonSerializer.Serialize(document,LettersRules.Json);
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T selected)yield return selected;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    private static void Click(Button button)
    {
        Need(button.IsEnabled && button.IsVisible,"actual button unavailable: "+button.Name+" "+button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void RenameDialog(LetterEditorWindow window,Button rename,string original,string? newText)
    {
        bool answered=false;
        Exception? promptError=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        var started=System.Diagnostics.Stopwatch.StartNew();
        timer.Tick+=(_,_) =>
        {
            // Only the actual owned PromptDialog. Never dismiss an unrelated
            // message box or synthesize an OS key to a different window.
            var prompt=Application.Current.Windows.OfType<PromptDialog>()
                .SingleOrDefault(w=>ReferenceEquals(w.Owner,window) && w.IsVisible);
            if(prompt is null)return;
            try
            {
                if(!prompt.IsLoaded && started.Elapsed<TimeSpan.FromSeconds(5))return;
                var box=Visuals<TextBox>(prompt).Single();
                var ok=Visuals<Button>(prompt).Single(b=>b.IsDefault);
                Need(prompt.RawValue==original,"rename dialog did not carry exact native original");
                if(newText is not null)box.Text=newText;
                answered=true;timer.Stop();Click(ok);
            }
            catch(Exception ex)
            {
                promptError=ex;timer.Stop();
                if(prompt.IsVisible)prompt.DialogResult=false;
            }
        };
        timer.Start();
        try { Click(rename); }
        finally { timer.Stop(); }
        if(promptError is not null)throw new InvalidOperationException("Owned rename dialog failed",promptError);
        Need(answered,"actual rename dialog was not reached");
    }

    private sealed record Journal(Guid Operation,Guid Session,byte[] Fingerprint,int Version,byte Outcome,byte[] Receipt,byte[] Generated);
    private static HashSet<Guid> JournalIds(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT operation_id FROM dbo.gmc_write_operations;",conn);
        using var reader=cmd.ExecuteReader();
        var result=new HashSet<Guid>();
        while(reader.Read())Need(result.Add(reader.GetGuid(0)),"duplicate journal PK");
        return result;
    }
    private static Journal ReadJournal(string cs,string nonce,Guid operation)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations WHERE operation_id=@operation;
            """,conn);
        cmd.Parameters.AddWithValue("@operation",operation);
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==operation&&!r.IsDBNull(5)&&!r.IsDBNull(6),"missing committed native journal");
        var result=new Journal(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),r.GetInt32(3),r.GetByte(4),
            (byte[])r.GetValue(5),(byte[])r.GetValue(6));
        Need(!r.Read(),"ambiguous operation");
        return result;
    }

    internal static int Run()
    {
        LetterEditorWindow? window=null;
        bool open=false,closed=false;
        try
        {
            bool review=RuntimeGuidLetterOpenReadOnlyChecks.ExistingArchiveFixture;
            bool multi=RuntimeGuidLetterOpenReadOnlyChecks.AttachmentMulti;
            bool manualFile=RuntimeGuidLetterOpenReadOnlyChecks.AttachmentManualFile;
            bool mixed=RuntimeGuidLetterOpenReadOnlyChecks.AttachmentMixed||manualFile;
            int startRevision=review?1:StartRevision,startOperations=review?0:StartOperations;
            string cs=ExactConnection(review,out var deployment,out var epoch);
            if(review)RuntimeGuidLetterOpenReadOnlyChecks.RequireReviewArchive();
            using var lease=AwaitResult(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                cs,deployment,epoch,default,SqlRuntimeSecurity.GuidContractVersion),"actual gen2 runtime startup");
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
                Need(current.FileMetadataReady&&current.FileOrderReady&&current.Key.BoundObject==Owner&&current.Key.BoundContract==Document&&
                    current.Cursor.IsCompletedContinuationOf(floor)&&(!mixed||current.NumberingReady),"exact native scoped metadata/order proof missing");
                return current;
            }
            var basis=ReadCard(lease.Cursor);
            var seed=basis.Document();string original=basis.Raw;
            var known=JournalIds(cs,lease.Nonce);
            Need(basis.Key.Revision==startRevision&&basis.History.Count==startRevision&&known.Count==startOperations&&
                seed.Files.Select(f=>f.Id).SequenceEqual(Files)&&seed.Files[0].Title=="  A  "&&
                seed.Files[0].Included&&!seed.Files[1].Included&&seed.Files[2].Included,
                "requires the exact reviewed native fixture starting image; do not replay");
            if(review)Need(seed.Number=="S01-GUID-OPEN-25122026"&&seed.Subject=="S01 synthetic open only"&&seed.Sent is null&&seed.Releases.Count==0&&
                seed.Files.Select(f=>f.Sha256).SequenceEqual(RuntimeGuidLetterOpenReadOnlyChecks.ExpectedHashes)&&
                seed.Files.Select(f=>f.Title).SequenceEqual(["  A  ","B","C"])&&seed.Files.Select(f=>f.Pages).SequenceEqual([1,2,3])&&
                seed.Files.All(LettersArchive.IsCanonicalOpenAttachment),"review requires the pristine existing-only synthetic archive");
            open=true;
            window=LetterEditorWindow.EditScopedDraft(basis,LettersPdf.SnapshotBodyText(seed.Body),cs,new OrderedWriteGate(),
                ()=>open&&!closed&&SqlRuntimeAdmission.GuidReaderReady);
            var editor=window;
            editor.Closed+=(_,_)=>{closed=true;open=false;};
            editor.Show();
            Program.PumpUntil(()=>editor.IsLoaded&&editor.IsVisible,"bound draft window loaded");
            var tabs=(TabControl)editor.FindName("LetterTabs");
            var actions=(Panel)editor.FindName("EditorActions");
            tabs.SelectedIndex=2;
            var grid=(DataGrid)editor.FindName("FilesGrid");
            Program.PumpUntil(()=>grid.IsVisible&&grid.Items.Count==3,"existing files tab loaded");
            Need(grid.IsReadOnly&&grid.IsEnabled&&!grid.CanUserSortColumns,"native metadata table is not physical read-only order");
            Button ButtonNamed(string name)=>(Button)editor.FindName(name);
            var rename=ButtonNamed("FileRenameButton");var include=ButtonNamed("FileToggleButton");
            var up=ButtonNamed("FileUpButton");var down=ButtonNamed("FileDownButton");
            var undo=actions.Children.OfType<Button>().Single(b=>Equals(b.Content,"Отменить сохранение"));
            var redo=actions.Children.OfType<Button>().Single(b=>Equals(b.Content,"Повторить сохранение"));
            Need(ButtonNamed("FileAddButton").Visibility==Visibility.Collapsed&&
                (review||ButtonNamed("FileOpenButton").Visibility==Visibility.Collapsed),"storage command unexpectedly enabled");
            bool Idle()=>!closed&&tabs.IsEnabled&&actions.IsEnabled;
            void Select(Guid id)
            {
                Need(Idle(),"editor not ready for next independent command");
                grid.SelectedItem=grid.Items.OfType<LetterAttachment>().Single(f=>f.Id==id);
                Need(grid.SelectedItem is LetterAttachment chosen&&chosen.Id==id,"selected native file GUID mismatch");
                if(review)grid.UpdateLayout();
            }
            void VisibleExact(SqlServerLetters.DraftBasis current)
            {
                var visible=editor.DraftInput();
                Need(visible.Revision==current.Key.Revision&&Json(visible)==current.Raw,"editor did not publish the exact confirmed payload");
                Need(grid.Items.OfType<LetterAttachment>().Select(f=>(f.Id,f.Title,f.Included))
                    .SequenceEqual(current.Document().Files.Select(f=>(f.Id,f.Title,f.Included))),"visible file order/metadata mismatch");
            }

            // Real prompt with unchanged padded title: not even a root
            // history append or journal operation may occur.
            Select(Files[0]);
            if(review)Need(ButtonNamed("FileOpenButton").IsVisible&&ButtonNamed("FileOpenButton").IsEnabled,"actual existing A Open not offered before metadata edits");
            RenameDialog(editor,rename,"  A  ",null);
            Program.PumpUntil(Idle,"unchanged rename finished");
            Need(known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor))&&!undo.IsEnabled&&!redo.IsEnabled,
                "unchanged padded dialog performed a write");
            VisibleExact(basis);
            Console.WriteLine("GUID_LETTER_METADATA_UI unchanged_rename zero_journal=True");

            // The real card validates the current root and every native file;
            // only in the mixed fixture also read the actual computed year/key
            // to prove cross-year manual number uniqueness, not an allocated ID.
            void CheckNativeNumber(LetterDocument expected)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var cmd=new SqlCommand("""
                    SELECT l.outgoing_number,l.letter_date,l.letter_year,l.normalized_number,
                           (SELECT COUNT_BIG(*) FROM dbo.gmc_letters n WHERE n.letter_year=l.letter_year
                              AND n.normalized_number=l.normalized_number AND n.outgoing_number<>N'')
                    FROM dbo.gmc_letters l WHERE l.id=@letter;
                    """,conn);
                cmd.Parameters.AddWithValue("@letter",LetterId);using var r=cmd.ExecuteReader();
                var day=LettersRules.ParseDate(expected.Date);
                Need(r.Read()&&r.GetString(0)==expected.Number&&r.GetDateTime(1)==day&&r.GetInt32(2)==day.Year&&
                    r.GetString(3)==LettersRules.NormalizeNumber(expected.Number)&&r.GetInt64(4)==1&&!r.Read(),"exact native manual number/year unique key mismatch");
            }
            Guid? uiSession=null;int operations=0;
            void ActionCheck(string label,Action click,string expectedRaw,bool isUndo,bool? canUndo=null,bool? canRedo=null)
            {
                var prior=basis;
                var expected=JsonSerializer.Deserialize<LetterDocument>(expectedRaw,LettersRules.Json)
                    ??throw new InvalidOperationException("Invalid expected synthetic payload");
                expected.Revision=prior.Key.Revision;
                var previous=prior.Document();
                var expectedFiles=new List<(SqlWriteTarget Target,object Before,object After)>();
                for(int i=0;i<previous.Files.Count;i++)
                {
                    var file=previous.Files[i];int next=expected.Files.FindIndex(f=>f.Id==file.Id);
                    Need(next>=0,"unexpected file deletion");
                    var desired=expected.Files[next];
                    if(file.Title!=desired.Title)expectedFiles.Add((new(SqlWriteEntity.LetterFile,file.Id,"title"),file.Title,desired.Title));
                    if(file.Included!=desired.Included)expectedFiles.Add((new(SqlWriteEntity.LetterFile,file.Id,"included"),file.Included,desired.Included));
                    if(next!=i)expectedFiles.Add((new(SqlWriteEntity.LetterFile,file.Id,"position"),i,next));
                }
                bool headerOnly=mixed&&expectedFiles.Count==0&&
                    (previous.Subject!=expected.Subject ^ previous.Date!=expected.Date)&&previous.Number==expected.Number&&
                    !previous.NumberAuto&&!expected.NumberAuto;
                Need((expectedFiles.Count is 1 or 2||headerOnly)&&Idle(),"invalid owned action or previous action incomplete");
                click();
                Program.PumpUntil(Idle,label+" editor ACK");
                var ids=JournalIds(cs,lease.Nonce);
                var added=ids.Except(known).ToArray();
                Need(known.IsSubsetOf(ids)&&added.Length==1,label+" did not generate precisely one new journal operation");
                var row=ReadJournal(cs,lease.Nonce,added[0]);
                uiSession??=row.Session;
                Need(row.Session==uiSession&&row.Outcome==1&&row.Version==SqlWriteReceiptCodec.Version,
                    label+" not confirmed in original UI session");
                // Reconstruct only the expected immutable intent from the
                // real operation/session IDs and exact preimage; never submit.
                var expectedCommand=SqlServerLetters.DraftCommand.Create(prior,expected,row.Operation,row.Session)
                    ??throw new InvalidOperationException("Expected nontrivial metadata change");
                var intent=expectedCommand.Intent;
                Need(row.Fingerprint.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&(!mixed||!expectedCommand.RequiresNumberAllocation),label+" exact request fingerprint/numbering mismatch");
                var receipt=SqlWriteReceiptCodec.Decode(row.Receipt,intent);
                Need(receipt.Changes.Count==expectedFiles.Count+2&&expectedFiles.All(e=>
                    receipt.Changes.Count(c=>c.Target==e.Target&&c.Before.MatchesNative(e.Before)&&c.After.MatchesNative(e.After))==1)&&
                    receipt.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Letter,LetterId,"payload_digest")&&c.Before.MatchesNative(prior.Digest)&&c.After.MatchesNative(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes(expectedRaw)))))&&
                    receipt.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Letter,LetterId,"revision")&&c.Before.MatchesNative(prior.Key.Revision)&&c.After.MatchesNative(prior.Key.Revision+1)),
                    label+" exact GUID file receipt mismatch");
                var history=SqlWriteGeneratedIds.Decode(row.Generated,intent,lease.Nonce,1).Single();
                basis=ReadCard(prior.Cursor);
                Need(basis.Key==(prior.Key with {Revision=prior.Key.Revision+1})&&basis.Created==prior.Created&&basis.Raw==expectedRaw&&
                    basis.History.Count==prior.History.Count+1&&basis.History.Take(prior.History.Count).SequenceEqual(prior.History)&&
                    basis.History[^1].Id==history&&basis.History[^1].Digest==basis.Digest,
                    label+" native root/file/history postimage mismatch");
                VisibleExact(basis);
                if(mixed)
                {
                    CheckNativeNumber(expected);
                    Need(basis.Header.Number==expected.Number&&basis.Header.Date==expected.Date&&basis.Header.Subject==expected.Subject&&
                        ((TextBox)editor.FindName("DateBox")).Text==expected.Date&&((TextBox)editor.FindName("SubjectBox")).Text==expected.Subject&&
                        ((TextBox)editor.FindName("RecipientBox")).Text==expected.Recipient&&
                        ((TextBox)editor.FindName("NumberBox")).Text==expected.Number,
                        "actual confirmed mixed header fields not published");
                }
                Need(undo.IsEnabled==(canUndo??!isUndo)&&redo.IsEnabled==(canRedo??isUndo),label+" actual own history buttons mismatch");
                known=ids;operations++;
                Console.WriteLine($"GUID_LETTER_METADATA_UI operation={label} native_rows={expectedFiles.Count} receipt=exact history={history}");
            }

            var gestures=new (string,Guid,Action<LetterDocument>,Action)[]
            {
                ("rename",Files[0],d=>d.Files[0].Title="S01 UI renamed",()=>RenameDialog(editor,rename,"  A  "," S01 UI renamed ")),
                ("include",Files[1],d=>d.Files[1].Included=!d.Files[1].Included,()=>Click(include)),
                ("down",Files[0],d=>(d.Files[0],d.Files[1])=(d.Files[1],d.Files[0]),()=>Click(down)),
                ("up",Files[2],d=>(d.Files[1],d.Files[2])=(d.Files[2],d.Files[1]),()=>Click(up))
            };
            string? reviewRenamedRaw=null;
            if(mixed)
            {
                Need(seed.Date=="25.12.2026"&&!seed.NumberAuto,"exact manual numbering starting point required");
                CheckNativeNumber(seed);
                void HeaderInput(string name,string value)
                {
                    tabs.SelectedIndex=0;var input=(TextBox)editor.FindName(name);
                    Program.PumpUntil(()=>input.IsVisible,"actual header tab for "+name);
                    Need(input.IsEnabled&&!input.IsReadOnly,"actual header input unavailable: "+name);
                    input.Focus();input.Text=value;Need(input.Text==value,"actual text entry lost: "+name);
                }
                var subject=basis.Document();subject.Subject="S01 mixed header and attachment history";string subjectRaw=Json(subject);
                HeaderInput("SubjectBox",subject.Subject);Need(Json(editor.DraftInput())==subjectRaw,"subject proposal changed another member");
                ActionCheck("subject",()=>Click(ButtonNamed("SaveButton")),subjectRaw,false,true,false);
                if(manualFile)
                {
                    var renamed=basis.Document();renamed.Date="02.01.2027";renamed.Number="S01-MANUAL-FILE-02";
                    HeaderInput("DateBox",renamed.Date);HeaderInput("NumberBox",renamed.Number);
                    Need(Json(editor.DraftInput())==Json(renamed)&&known.SetEquals(JournalIds(cs,lease.Nonce)),"dirty manual date/number changed another member or wrote prematurely");
                    tabs.SelectedIndex=2;Program.PumpUntil(()=>grid.IsVisible,"actual attachment tab after dirty numbering");
                    renamed.Files[0].Title="S01 manual number and renamed A";string renameRaw=Json(renamed);
                    Select(Files[0]);ActionCheck("dirty_manual_date_number_rename",()=>RenameDialog(editor,rename,"  A  ",renamed.Files[0].Title),renameRaw,false,true,false);
                    var ordered=basis.Document();ordered.Date="03.01.2028";ordered.Number="S01-MANUAL-FILE-03";
                    HeaderInput("DateBox",ordered.Date);HeaderInput("NumberBox",ordered.Number);
                    Need(Json(editor.DraftInput())==Json(ordered)&&known.SetEquals(JournalIds(cs,lease.Nonce)),"dirty numbering before move wrote prematurely");
                    tabs.SelectedIndex=2;Program.PumpUntil(()=>grid.IsVisible,"actual attachment tab after second numbering");
                    (ordered.Files[0],ordered.Files[1])=(ordered.Files[1],ordered.Files[0]);string orderRaw=Json(ordered);
                    Select(Files[0]);ActionCheck("dirty_manual_date_number_down",()=>Click(down),orderRaw,false,true,false);
                    Need(grid.SelectedItem is LetterAttachment moved&&moved.Id==Files[0]&&grid.SelectedIndex==1,"actual selected file lost on mixed adjacent move");
                    ActionCheck("undo_number_down",()=>Click(undo),renameRaw,true,true,true);
                    ActionCheck("undo_number_rename",()=>Click(undo),subjectRaw,true,true,true);
                    ActionCheck("undo_subject",()=>Click(undo),original,true,false,true);
                    ActionCheck("redo_subject",()=>Click(redo),subjectRaw,false,true,true);
                    ActionCheck("redo_number_rename",()=>Click(redo),renameRaw,false,true,true);
                    ActionCheck("redo_number_down",()=>Click(redo),orderRaw,false,true,false);
                    ActionCheck("restore_number_down",()=>Click(undo),renameRaw,true,true,true);
                    ActionCheck("restore_number_rename",()=>Click(undo),subjectRaw,true,true,true);
                    ActionCheck("restore_subject",()=>Click(undo),original,true,false,true);
                }
                else
                {
                var included=basis.Document();included.Recipient="S01 dirty recipient before attachment inclusion";
                HeaderInput("RecipientBox",included.Recipient);
                Need(Json(editor.DraftInput())==Json(included)&&known.SetEquals(JournalIds(cs,lease.Nonce)),
                    "actual dirty header changed another member or was written prematurely");
                tabs.SelectedIndex=2;Program.PumpUntil(()=>grid.IsVisible,"actual attachment tab after dirty header");
                included.Files[1].Included=true;string includeRaw=Json(included);
                Select(Files[1]);ActionCheck("dirty_recipient_include_B",()=>Click(include),includeRaw,false,true,false);
                var dated=basis.Document();dated.Date="02.01.2027";string dateRaw=Json(dated);
                HeaderInput("DateBox",dated.Date);Need(!dated.NumberAuto&&dated.Number==seed.Number&&Json(editor.DraftInput())==dateRaw,"manual date proposal changed another member");
                ActionCheck("manual_date",()=>Click(ButtonNamed("SaveButton")),dateRaw,false,true,false);
                ActionCheck("undo_date",()=>Click(undo),includeRaw,true,true,true);
                ActionCheck("undo_include",()=>Click(undo),subjectRaw,true,true,true);
                ActionCheck("undo_subject",()=>Click(undo),original,true,false,true);
                ActionCheck("redo_subject",()=>Click(redo),subjectRaw,false,true,true);
                ActionCheck("redo_include",()=>Click(redo),includeRaw,false,true,true);
                ActionCheck("redo_date",()=>Click(redo),dateRaw,false,true,false);
                ActionCheck("restore_date",()=>Click(undo),includeRaw,true,true,true);
                ActionCheck("restore_include",()=>Click(undo),subjectRaw,true,true,true);
                ActionCheck("restore_subject",()=>Click(undo),original,true,false,true);
                }
                tabs.SelectedIndex=2;Program.PumpUntil(()=>grid.IsVisible,"actual restored attachment tab");
            }
            else if(multi)
            {
                // Two independent real metadata gestures without an inverse
                // between them. The earlier isolated one-slot checks did not
                // cover retaining both in the same native own session.
                var included=basis.Document();included.Files[1].Included=true;string includeRaw=Json(included);
                Select(Files[1]);ActionCheck("include_B",()=>Click(include),includeRaw,false,true,false);
                var ordered=basis.Document();(ordered.Files[0],ordered.Files[1])=(ordered.Files[1],ordered.Files[0]);string orderRaw=Json(ordered);
                Select(Files[0]);ActionCheck("down_A",()=>Click(down),orderRaw,false,true,false);
                Need(grid.SelectedItem is LetterAttachment moved&&moved.Id==Files[0]&&grid.SelectedIndex==1,"actual selected file lost on adjacent move");
                ActionCheck("undo_down",()=>Click(undo),includeRaw,true,true,true);
                ActionCheck("undo_include",()=>Click(undo),original,true,false,true);
                ActionCheck("redo_include",()=>Click(redo),includeRaw,false,true,true);
                ActionCheck("redo_down",()=>Click(redo),orderRaw,false,true,false);
                ActionCheck("restore_down",()=>Click(undo),includeRaw,true,true,true);
                ActionCheck("restore_include",()=>Click(undo),original,true,false,true);
            }
            else foreach(var (label,file,edit,click) in gestures.Take(review?1:gestures.Length))
            {
                string before=basis.Raw;var desired=basis.Document();edit(desired);string after=Json(desired);
                if(review)reviewRenamedRaw=after;
                Select(file);
                ActionCheck(label,click,after,false);
                ActionCheck(label+"_own_undo",()=>Click(undo),before,true);
                ActionCheck(label+"_own_redo",()=>Click(redo),after,false);
                ActionCheck(label+"_restore",()=>Click(undo),before,true);
                Need(basis.Raw==original,label+" did not restore exact initial payload");
            }
            Need(operations==(mixed?12:multi?8:review?4:16)&&basis.History.Count==startRevision+operations&&basis.Raw==original,
                "unexpected final native history sequence");
            if(review)
            {
                Need(mixed||multi||reviewRenamedRaw is not null,"missing exact synthetic rename history oracle");
                void Unchanged(string phase)
                {
                    Need(known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor))&&
                        Json(editor.DraftInput())==basis.Raw,"read-only restored review changed original metadata/journal: "+phase);
                    RuntimeGuidLetterOpenReadOnlyChecks.RequireReviewArchive();
                }
                Unchanged("restored attachment ready");
                RuntimeGuidLetterOpenReadOnlyChecks.VerifyRestoredReviewOpen(editor,basis,ReadCard,value=>open=value,Unchanged);
                if(!multi&&!mixed)
                {
                    RuntimeGuidLetterHistoryUiChecks.VerifyRestoredReviewHistory(editor,cs,lease.Nonce,basis,original,reviewRenamedRaw!,value=>open=value);
                    Unchanged("actual restored History modal");
                }
                open=true;
                VisibleExact(basis);
            }
            editor.Close();Program.PumpUntil(()=>closed,"normal unchanged editor close");
            Need(known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor)),
                "closing restored editor performed another write");
            if(review)
            {
                RuntimeGuidLetterOpenReadOnlyChecks.RequireReviewArchive();
                Console.WriteLine(manualFile
                    ?"GUID_LETTER_MANUAL_FILE_RESULT subject_dirty_number_rename_dirty_number_down=true exact_cross_year_manual_numbers=true undo3_redo3_restore3=true operations=12 history=13 exact_native=true unique_native_number_key=true restored_open_hash_path=true read_only_journal_delta=0 stale_owner_refused=true external_shell_launched=false"
                    :mixed
                    ?"GUID_LETTER_ATTACHMENT_MIXED_RESULT subject_include_B_manual_date=true dirty_recipient_autosaved=true undo3_redo3_restore3=true operations=12 history=13 exact_native=true unique_native_number_key=true restored_open_hash_path=true read_only_journal_delta=0 stale_owner_refused=true external_shell_launched=false"
                    :multi
                    ?"GUID_LETTER_ATTACHMENT_MULTI_RESULT include_then_down=true undo2_redo2_restore2=true operations=8 history=9 exact_native=true restored_open_hash_path=true read_only_journal_delta=0 stale_owner_refused=true external_shell_launched=false"
                    :"GUID_LETTER_ATTACHMENT_REVIEW_RESULT rename_undo_redo_restore=true operations=4 history=5 exact_native=true restored_open_hash_path=true history_versions=5 read_only_journal_delta=0 stale_owner_refused=true external_shell_launched=false");
            }
            else Console.WriteLine($"GUID_LETTER_METADATA_UI_RESULT operations={operations} exact_native=True restored=True routed_wpf_buttons=True physical_os_input=False");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            open=false;
            if(window is not null&&!closed)
            {
                // Cleanup only. A failed/unknown command is never saved or
                // retried to dismiss the fixture window.
                typeof(LetterEditorWindow).GetField("_closeApproved",BindingFlags.Instance|BindingFlags.NonPublic)?.SetValue(window,true);
                window.Close();
            }
        }
    }
}
