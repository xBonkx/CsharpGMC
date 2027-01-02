using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real bound gen2 editor, routed existing controls, exact confirmed native
// header/number/history/own inverse. No legacy save, direct writer call, file
// access, release, email or external viewer. An unknown result is never retried.
internal static class RuntimeGuidLetterHeaderUIChecks
{
    internal const string Database="GmcSmetaPilot_Test_Dot_LetterGuidHeader_20261225";
    internal static readonly Guid DatabaseId=Guid.Parse("b32cfb8e-cde8-4e68-b446-b27e4c1388f5");
    private const string HistoryDatabase="GmcSmetaPilot_Test_Dot_LetterGuidHistory_20261225";
    private static readonly Guid HistoryDatabaseId=Guid.Parse("848cb03a-9c2f-4b99-8b86-15dc2075462c");
    private const string CompanyDatabase="GmcSmetaPilot_Test_Dot_LetterGuidCompanyHistory_20261228";
    private static readonly Guid CompanyDatabaseId=Guid.Parse("23a7ec1a-24b4-4f05-bbb5-3194b8129408");
    private const string MixedDatabase="GmcSmetaPilot_Test_Dot_LetterGuidManualMixedHistory_20261228";
    private static readonly Guid MixedDatabaseId=Guid.Parse("38976f94-898f-455f-8d4c-4b44c14364a3");
    private const string BodyDatabase="GmcSmetaPilot_Test_Dot_LetterGuidBody_20261226";
    private static readonly Guid BodyDatabaseId=Guid.Parse("692fbb0b-e41f-4454-93f3-9092569e2426");
    private const string ThreeDatabase="GmcSmetaPilot_Test_Dot_LetterGuidThree_20261226";
    private static readonly Guid ThreeDatabaseId=Guid.Parse("4b87a973-6bf6-4316-85ec-ee548ffe8392");
    private const string HeaderFieldsDatabase="GmcSmetaPilot_Test_Dot_LetterGuidScanHistory_20261228";
    private static readonly Guid HeaderFieldsDatabaseId=Guid.Parse("9b81c8df-26dc-4df0-ba38-1242af39ed76");
    private const string PreviewDatabase="GmcSmetaPilot_Test_Dot_LetterGuidTextPreview_20261228";
    private static readonly Guid PreviewDatabaseId=Guid.Parse("8538784f-a509-4db1-8dfc-362228850b9a");
    private const string ScanPreviewDatabase="GmcSmetaPilot_Test_Dot_LetterGuidWritableScanRegression_20261229";
    private static readonly Guid ScanPreviewDatabaseId=Guid.Parse("b1c01284-87f6-4452-8f8e-c5830d1f46f8");
    internal const string ScanPreviewFixtureRoot=@"D:\GMC-S01-Dot-Cache-20261226\letter-writable-scan-regression-fixture-2812ab";
    internal const string ScanPreviewArchive=ScanPreviewFixtureRoot+@"\archive";
    internal static readonly string[] ScanPreviewHashes=["9af15b0c74f80832754b45decf4e0fef926ce1c9090dd40990d07e2e16f9cf00",
        "4e7a0e447752a182555d19ffa1be1e3ce45f1b4642c1c5207de05a288093b135",new string('C',64)];
    internal static bool ScanPreviewHistory=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_SCAN_PREVIEW")=="1";
    internal static bool PreviewHistory=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_TEXT_PREVIEW")=="1";
    internal static bool HeaderFieldsHistory=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_HEADER_FIELDS_HISTORY")=="1";
    internal static bool ThreeHistory=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_THREE_HISTORY")=="1";
    internal static bool BodyHistory=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_BODY_HISTORY")=="1";
    internal static bool MixedNumbering=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_MIXED_NUMBERING")=="1";
    internal static bool HistoryChain=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_HISTORY_CHAIN")=="1";
    internal static bool CompanyPicker=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_COMPANY_PICKER")=="1";
    private static (string Name,Guid Id) SelectedFixture=>(HistoryChain,CompanyPicker,MixedNumbering,BodyHistory,ThreeHistory,HeaderFieldsHistory,PreviewHistory,ScanPreviewHistory) switch
    {
        (true,false,false,false,false,false,false,false)=>(HistoryDatabase,HistoryDatabaseId),
        (false,true,false,false,false,false,false,false)=>(CompanyDatabase,CompanyDatabaseId),
        (false,false,true,false,false,false,false,false)=>(MixedDatabase,MixedDatabaseId),
        (false,false,false,true,false,false,false,false)=>(BodyDatabase,BodyDatabaseId),
        (false,false,false,false,true,false,false,false)=>(ThreeDatabase,ThreeDatabaseId),
        (false,false,false,false,false,true,false,false)=>(HeaderFieldsDatabase,HeaderFieldsDatabaseId),
        (false,false,false,false,false,false,true,false)=>(PreviewDatabase,PreviewDatabaseId),
        (false,false,false,false,false,false,false,true)=>(ScanPreviewDatabase,ScanPreviewDatabaseId),
        (false,false,false,false,false,false,false,false)=>(Database,DatabaseId),
        _=>throw new InvalidOperationException("Select precisely one exact GUID letter fixture.")
    };
    internal static string SelectedDatabase=>SelectedFixture.Name;
    internal static Guid SelectedDatabaseId=>SelectedFixture.Id;
    private const string AbsentArchive=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidHeader-noarchive";
    private const string HistoryAbsentArchive=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidHistory-noarchive";
    private const string CompanyAbsentArchive=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidCompanyHistory2812b-noarchive";
    private const string MixedAbsentArchive=@"D:\GMC-S01-Dot-Cache-20261226\letter-manual-number-history-fixture-2812f\archive-not-created";
    private const string BodyAbsentArchive=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidBody-noarchive";
    private const string ThreeAbsentArchive=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidThree-noarchive";
    private const string HeaderFieldsAbsentArchive=@"D:\GMC-S01-Dot-Cache-20261226\letter-scan-history-fixture-2812e\archive-not-created";
    private const string PreviewFixtureRoot=@"D:\GMC-S01-Dot-Cache-20261226\letter-text-preview-fixture-2812m";
    private const string PreviewAbsentArchive=PreviewFixtureRoot+@"\archive-not-created";
    private static readonly Guid LetterId=Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9100");
    private static readonly Guid[] Files=[Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9101"),
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9102"),Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9103")];
    private const int Owner=4,Document=4;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("GUID_LETTER_HEADER_UI: "+why);}
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static string Json(LetterDocument document)=>JsonSerializer.Serialize(document,LettersRules.Json);
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static bool Busy(LetterEditorWindow editor)=>Member(editor,"_busy") is true;
    private static T AwaitResult<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static T Named<T>(LetterEditorWindow editor,string name) where T:class=>
        editor.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Click(Button button)
    {Need(button.IsEnabled&&button.IsVisible,"unavailable actual button "+button.Name+" "+button.Content);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static void TextInput(TextBox control,string value)
    {
        Need(control.IsEnabled&&control.IsVisible&&!control.IsReadOnly,"actual header input unavailable "+control.Name);
        control.Focus();control.Text=value;
        Need(control.Text==value,"actual text entry lost "+control.Name);
    }
    private static string RichText(FlowDocument document)=>new TextRange(document.ContentStart,document.ContentEnd).Text;
    private static IEnumerable<Run> Runs(InlineCollection inlines)
    {
        foreach(var inline in inlines)
        {
            if(inline is Run run)yield return run;
            else if(inline is Span span)foreach(var nested in Runs(span.Inlines))yield return nested;
        }
    }
    private static bool BoldText(FlowDocument document)
    {
        var runs=document.Blocks.OfType<Paragraph>().SelectMany(p=>Runs(p.Inlines)).Where(r=>!string.IsNullOrWhiteSpace(r.Text)).ToArray();
        return runs.Length>0&&runs.All(r=>r.FontWeight==FontWeights.Bold);
    }
    private static Button Undo(LetterEditorWindow editor)=>Named<Panel>(editor,"EditorActions").Children.OfType<Button>()
        .Single(b=>Equals(b.Content,"Отменить сохранение"));
    private static Button Redo(LetterEditorWindow editor)=>Named<Panel>(editor,"EditorActions").Children.OfType<Button>()
        .Single(b=>Equals(b.Content,"Повторить сохранение"));
    private static SqlServerLetters.DraftCommand.Confirmed LatestAccepted(LetterEditorWindow editor,bool undo)
    {
        var state=Member(editor,"_scopedDraft");
        // Observe the actual confirmed native command retained by the editor.
        // Never set admission state, install a receipt, or invoke its writer.
        var history=Member(state,"History");
        return Member(history,"LastAccepted") as SqlServerLetters.DraftCommand.Confirmed??
            Member(state,undo?"Redo":"Undo") as SqlServerLetters.DraftCommand.Confirmed??
            throw new InvalidOperationException("No actual confirmed editor receipt");
    }
    private sealed record Journal(Guid Operation,Guid Session,byte[] Fingerprint,int Version,byte Outcome,byte[] Receipt,byte[] Generated);
    private static HashSet<Guid> JournalIds(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT operation_id FROM dbo.gmc_write_operations;",conn);
        using var reader=cmd.ExecuteReader();var ids=new HashSet<Guid>();
        while(reader.Read())Need(ids.Add(reader.GetGuid(0)),"duplicate journal PK");return ids;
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
        Need(r.Read()&&r.GetGuid(0)==operation&&!r.IsDBNull(5)&&!r.IsDBNull(6),"missing committed exact journal");
        var result=new Journal(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),r.GetInt32(3),r.GetByte(4),(byte[])r.GetValue(5),(byte[])r.GetValue(6));
        Need(!r.Read(),"ambiguous operation");return result;
    }
    private sealed record CompanyImage(long Id,string Name,string Full,string Post,string Signer,
        string CompaniesDigest,string ObjectDigest,string ContractDigest,string AgreementDigest);
    private static CompanyImage ReadCompanyImage(string cs,string nonce,bool requireSyntheticPicker=true)
    {
        // Independent, test-only SQL oracle. Exact synthetic company and full
        // native owner/contract/agreement/company images; no write, no new
        // identity or role granted by the chosen display text.
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("""
            SELECT id,name,legal_full,signer_post,signer_name FROM dbo.companies WHERE id=1;
            SELECT HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT * FROM dbo.companies ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES))),
                   HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT * FROM dbo.objects WHERE id=@object FOR JSON PATH,INCLUDE_NULL_VALUES))),
                   HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT * FROM dbo.contracts WHERE id=@document FOR JSON PATH,INCLUDE_NULL_VALUES))),
                   HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT a.* FROM dbo.agreements a JOIN dbo.contracts c
                        ON c.agreement_id=a.id AND c.object_id=a.object_id WHERE c.id=@document AND c.object_id=@object FOR JSON PATH,INCLUDE_NULL_VALUES)));
            """,conn);
        cmd.Parameters.AddWithValue("@object",Owner);cmd.Parameters.AddWithValue("@document",Document);
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&SqlInteger.ReadInt64(r,0)==1,"missing original company witness");
        string Text(int i)=>r.IsDBNull(i)?"":r.GetString(i);
        string name=Text(1),full=Text(2),post=Text(3),signer=Text(4);
        Need(!requireSyntheticPicker||name=="S01 QA picker company"&&full=="S01 synthetic full company for picker"&&
            post=="S01 QA director"&&signer=="S01 QA signer B","not the exact reviewed synthetic company witness");
        Need(!r.Read()&&r.NextResult()&&r.Read(),"missing native company/owner digest witness");
        string Digest(int i)=>r.GetValue(i) is byte[] {Length:32} bytes?Convert.ToHexString(bytes):throw new InvalidOperationException("missing native digest");
        var image=new CompanyImage(1,name,full,post,signer,Digest(0),Digest(1),Digest(2),Digest(3));
        Need(!r.Read()&&!r.NextResult(),"ambiguous native owner/company image");
        return image;
    }

    private static void PickCompany(LetterEditorWindow editor,CompanyImage company)
    {
        bool answered=false;Exception? failure=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>
                ReferenceEquals(w.Owner,editor)&&w.IsVisible&&w.Title=="Наши организации");
            if(dialog is null||!dialog.IsLoaded)return;
            try
            {
                var list=Visuals<ListBox>(dialog).Single();var expected=$"{company.Id}: {company.Name}";
                var items=list.Items.Cast<object>().Select((o,index)=>(o,index)).Where(v=>Equals(v.o,expected)).ToArray();
                Need(items.Length==1,"actual company selector missing exact synthetic ID/name");
                list.SelectedIndex=items[0].index;
                var ok=Visuals<Button>(dialog).Single(b=>Equals(b.Content,"Выбрать"));
                Need(Equals(list.SelectedItem,expected),"actual selection not the native company");
                answered=true;timer.Stop();Click(ok);
            }
            catch(Exception ex){failure=ex;timer.Stop();if(dialog.IsVisible)dialog.DialogResult=false;}
        };
        timer.Start();
        try
        {
            var button=Named<Button>(editor,"CompanyButton");button.BringIntoView();
            InvokeAndWait(()=>Click(button),()=>!Busy(editor),"actual owned company picker");
        }
        finally{timer.Stop();}
        if(failure is not null)throw new InvalidOperationException("Owned company selector failed",failure);
        Need(answered,"actual owned company selector was not reached");
    }
    // Only the isolated test process is bounded. An unexpected owned or
    // unrelated modal is never answered; timeout prints a no-replay failure.
    private static void InvokeAndWait(Action invoke,Func<bool> ready,string label)
    {
        int completed=0;
        using var watchdog=new System.Threading.Timer(_=>
        {
            if(Interlocked.CompareExchange(ref completed,1,0)!=0)return;
            Console.Error.WriteLine("GUID_LETTER_HEADER_UI: timed out at "+label+"; inspect exact native journal; no retry or modal dismissal");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
        try{invoke();Program.PumpUntil(ready,label);}
        finally{Interlocked.Exchange(ref completed,1);}
    }

    internal static int Run()
    {
        var windows=new List<LetterEditorWindow>();
        var originalRoot=Environment.GetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT");
        try
        {
            bool chainMode=HistoryChain,companyMode=CompanyPicker,mixedMode=MixedNumbering,bodyMode=BodyHistory,threeMode=ThreeHistory,headerFieldsMode=HeaderFieldsHistory,previewMode=PreviewHistory,scanPreviewMode=ScanPreviewHistory;
            string absentArchive=chainMode?HistoryAbsentArchive:companyMode?CompanyAbsentArchive:mixedMode?MixedAbsentArchive:bodyMode?BodyAbsentArchive:threeMode?ThreeAbsentArchive:headerFieldsMode?HeaderFieldsAbsentArchive:previewMode?PreviewAbsentArchive:scanPreviewMode?ScanPreviewArchive:AbsentArchive;
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==SelectedDatabaseId&&
                (scanPreviewMode?Directory.Exists(absentArchive)&&!Directory.Exists(Path.Combine(absentArchive,"exports")):!Directory.Exists(absentArchive)),"only the exact synthetic header fixture and reviewed private archive");
            Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",absentArchive);
            string cs=Env("GMC_SMETA_SQL_CONNECTION"),deployment=Env("GMC_COST_DEPLOYMENT");Guid epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            Need(Guid.TryParseExact(deployment,"N",out _)&&epoch!=Guid.Empty,"actual installed gen2 identities required");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,SelectedDatabase,SelectedDatabaseId);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            using var lease=AwaitResult(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                cs,deployment,epoch,default,SqlRuntimeSecurity.GuidContractVersion),"actual gen2 startup");
            Need(SqlRuntimeAdmission.GuidReaderReady&&lease.Cursor.ProtocolEpoch==epoch&&
                lease.Objects.Any(o=>o.Id==Owner&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==Owner&&d.Kind=="main"&&!d.IsStage&&!d.StageRest),"exact bound native main owner required");
            SqlServerLetters.DraftBasis ReadCard(SqlWriteFeedCursor floor)
            {
                var headers=AwaitResult(SqlServerLetters.ObjectHeadersAsync(cs,lease.Nonce,floor,Owner,default,Document),"native letter header");
                Need(!headers.More&&headers.Headers.Count==1&&headers.Headers[0].Key?.LetterId==LetterId,"unexpected synthetic archive contents");
                var card=AwaitResult(SqlServerLetters.ObjectLetterCardAsync(cs,lease.Nonce,headers.Cursor,headers.Headers[0],default),"native letter card");
                var current=card.Draft??throw new InvalidOperationException("Actual draft is read-only");
                Need(current.NumberingReady&&current.FileMetadataReady&&current.Key.BoundObject==Owner&&current.Key.BoundContract==Document&&
                    current.Cursor.IsCompletedContinuationOf(floor)&&current.Cursor.ProtocolEpoch==epoch,"native numbering/owner proof missing");
                return current;
            }
            var basis=ReadCard(lease.Cursor);var seed=basis.Document();string initialRaw=basis.Raw;
            var known=JournalIds(cs,lease.Nonce);var initialHistory=basis.History.Single();
            Need(known.Count==0&&basis.Key.Revision==1&&seed.Revision==1&&seed.Sent is null&&seed.Releases.Count==0&&
                seed.Number=="S01-GUID-HEADER-25122026"&&seed.Date=="25.12.2026"&&!seed.NumberAuto&&
                seed.Subject=="S01 synthetic header only"&&seed.Body=="S01 QA body"&&
                seed.Files.Select(f=>f.Id).SequenceEqual(Files)&&seed.Files.Select(f=>f.Sha256).SequenceEqual(scanPreviewMode?ScanPreviewHashes:[new string('A',64),new string('B',64),new string('C',64)]),
                "requires pristine bound header fixture, never replay");
            var sessions=new Dictionary<LetterEditorWindow,Guid>();int operations=0;
            LetterDocument FromRaw(string raw)=>JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)
                ??throw new InvalidOperationException("invalid synthetic snapshot");
            void NativeExact(SqlServerLetters.DraftBasis current,LetterDocument expected,long historyId)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var cmd=new SqlCommand("""
                    SELECT l.id,l.outgoing_number,l.letter_date,l.letter_year,l.normalized_number,l.subject,l.object_name,
                           l.recipient,l.status,l.payload_json,l.revision,l.created_utc,l.updated_utc,
                           (SELECT COUNT_BIG(*) FROM dbo.gmc_letters n WHERE n.letter_year=l.letter_year
                             AND n.normalized_number=l.normalized_number AND n.outgoing_number<>N'')
                    FROM dbo.gmc_letters l WHERE l.id=@letter;
                    SELECT COUNT_BIG(*) FROM dbo.gmc_letters;
                    SELECT id,letter_id,revision,saved_utc,DATALENGTH(payload_json),payload_json
                    FROM dbo.gmc_letter_history WHERE id=@history AND letter_id=@letter;
                    """,conn);
                cmd.Parameters.AddWithValue("@letter",LetterId);cmd.Parameters.AddWithValue("@history",historyId);
                using var r=cmd.ExecuteReader();var day=LettersRules.ParseDate(expected.Date);
                Need(r.Read()&&r.GetGuid(0)==LetterId&&r.GetString(1)==expected.Number&&r.GetDateTime(2)==day&&
                    r.GetInt32(3)==day.Year&&r.GetString(4)==LettersRules.NormalizeNumber(expected.Number)&&
                    r.GetString(5)==expected.Subject&&r.GetString(6)==expected.Object&&r.GetString(7)==expected.Recipient&&
                    r.GetString(8)==expected.Status&&r.GetString(9)==Json(expected)&&r.GetInt64(10)==current.Key.Revision&&
                    r.GetDateTime(11)==current.Created&&r.GetDateTime(12)==current.Updated&&r.GetInt64(13)==1&&!r.Read()&&r.NextResult(),
                    "exact native header/year/normalized unique key mismatch");
                Need(r.Read()&&r.GetInt64(0)==1&&!r.Read()&&r.NextResult(),"foreign letter entered the synthetic archive");
                var witness=current.History.Single(h=>h.Id==historyId);
                Need(r.Read()&&r.GetInt64(0)==witness.Id&&r.GetGuid(1)==LetterId&&r.GetInt64(2)==current.Key.Revision&&
                    r.GetDateTime(3)==witness.SavedUtc&&r.GetInt64(4)==witness.Bytes&&r.GetString(5)==Json(expected)&&
                    witness.Digest==Hash(Json(expected))&&!r.Read()&&!r.NextResult(),"exact generated history row mismatch");
            }
            NativeExact(basis,seed,initialHistory.Id);
            void VisibleExact(LetterEditorWindow editor,SqlServerLetters.DraftBasis expected)
            {
                var visible=editor.DraftInput();
                Need(visible.Revision==expected.Key.Revision&&Json(visible)==expected.Raw&&
                    Named<TextBox>(editor,"NumberBox").Text==visible.Number&&Named<TextBox>(editor,"DateBox").Text==visible.Date&&
                    Named<TextBox>(editor,"SubjectBox").Text==visible.Subject&&Named<TextBox>(editor,"RecipientBox").Text==visible.Recipient&&
                    !Busy(editor)&&Member(editor,"_revisionConflict") is false&&Member(Member(editor,"_scopedDraft"),"Pending") is null,
                    "editor did not publish the exact confirmed native header/number/body");
            }
            void NoWrite(LetterEditorWindow editor,string phase)
            {
                Need(known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor)),"unsubmitted/no-op action wrote a letter at "+phase);
                VisibleExact(editor,basis);
            }
            LetterEditorWindow OpenEditor(SqlServerLetters.DraftBasis current,LetterEditorWindow? parent=null)
            {
                var editor=LetterEditorWindow.EditScopedDraft(current,LettersPdf.SnapshotBodyText(current.Document().Body),cs,new OrderedWriteGate(),
                    ()=>SqlRuntimeAdmission.GuidReaderReady);
                if(parent is not null)editor.Owner=parent;
                windows.Add(editor);editor.Show();Program.PumpUntil(()=>editor.IsLoaded&&editor.IsVisible,"actual bound WPF editor");
                Need(Named<Button>(editor,"SaveButton").IsVisible&&Named<Button>(editor,"NumberButton").IsVisible&&
                    !Named<TextBox>(editor,"NumberBox").IsReadOnly&&!Named<TextBox>(editor,"DateBox").IsReadOnly&&
                    !Undo(editor).IsEnabled&&!Redo(editor).IsEnabled&&Named<Button>(editor,"SendButton").Visibility==Visibility.Collapsed&&
                    Named<Button>(editor,"FileOpenButton").Visibility==(scanPreviewMode?Visibility.Visible:Visibility.Collapsed),"actual scoped header, own history, or restricted storage unavailable");
                VisibleExact(editor,current);return editor;
            }
            void CloseEditor(LetterEditorWindow editor,string label)
            {
                VisibleExact(editor,basis);bool closed=false;editor.Closed+=(_,_)=>closed=true;
                InvokeAndWait(editor.Close,()=>closed,label+" normal unchanged close");
                windows.Remove(editor);
                Need(known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor)),"normal unchanged close wrote a draft at "+label);
            }
            void ActionCheck(LetterEditorWindow editor,string label,Button action,string expectedRaw,bool isUndo,bool allocation,bool undoEnabled,bool redoEnabled,Action? prepareWithoutViewer=null)
            {
                var prior=basis;var expected=FromRaw(expectedRaw);expected.Revision=prior.Key.Revision;
                Need(!Busy(editor)&&Member(Member(editor,"_scopedDraft"),"Pending") is null,"previous action incomplete at "+label);
                InvokeAndWait(prepareWithoutViewer??(()=>Click(action)),()=>!Busy(editor),label+" editor ACK");
                var ids=JournalIds(cs,lease.Nonce);var added=ids.Except(known).ToArray();
                Need(known.IsSubsetOf(ids)&&added.Length==1,label+" did not generate precisely one new journal operation; no replay");
                var row=ReadJournal(cs,lease.Nonce,added[0]);
                if(!sessions.TryGetValue(editor,out var session))
                {
                    Need(!sessions.Values.Contains(row.Session),"new bound editor reused unrelated own history session");
                    sessions.Add(editor,session=row.Session);
                }
                Need(row.Session==session&&row.Outcome==1&&row.Version==SqlWriteReceiptCodec.Version,label+" not confirmed in original UI session");
                // Independent expected intent only, from known frozen raw
                // header payload and actual journal IDs; never submit it.
                var intent=SqlWriteIntent.CreateLetterDraft(row.Operation,row.Session,epoch,LetterId,prior.Digest,Hash(expectedRaw),
                    prior.Key.Revision,prior.HistoryDigest,prior.Created,prior.Updated);
                Need(row.Fingerprint.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),label+" precise request fingerprint mismatch");
                var receipt=SqlWriteReceiptCodec.Decode(row.Receipt,intent);
                Need(receipt.Changes.Count==2&&receipt.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Letter&&c.Target.GuidId==LetterId)&&
                    receipt.Changes.Any(c=>c.Target.Field=="payload_digest"&&c.Before.MatchesNative(prior.Digest)&&c.After.MatchesNative(Hash(expectedRaw)))&&
                    receipt.Changes.Any(c=>c.Target.Field=="revision"&&c.Before.MatchesNative(prior.Key.Revision)&&c.After.MatchesNative(prior.Key.Revision+1)),
                    label+" exact native payload/revision receipt mismatch");
                var history=SqlWriteGeneratedIds.Decode(row.Generated,intent,lease.Nonce,1).Single();
                var accepted=LatestAccepted(editor,isUndo);var nativeIntent=accepted.Command.Intent;
                var expectedYears=new[]{LettersRules.ParseDate(prior.Document().Date).Year,LettersRules.ParseDate(expected.Date).Year}.Distinct().Order().ToArray();
                Need(nativeIntent.OperationId==row.Operation&&nativeIntent.RequestFingerprint==intent.RequestFingerprint&&
                    SqlWriteReceipt.IsConfirmed(session,nativeIntent,accepted.Result)&&accepted.Result.Receipt!.Changes.SequenceEqual(receipt.Changes)&&
                    accepted.Result.Receipt.GeneratedIdentity!.SequenceEqual(row.Generated)&&accepted.HistoryId==history&&
                    accepted.Command.RequiresNumberAllocation==allocation&&accepted.Command.NumberingYears.SequenceEqual(expectedYears),
                    label+" actual own confirmed command/numbering policy disagreed with independent journal");
                basis=ReadCard(prior.Cursor);
                Need(accepted.Basis.SameImage(basis)&&basis.Key.Revision==prior.Key.Revision+1&&basis.Created==prior.Created&&basis.Raw==expectedRaw&&
                    basis.History.Count==prior.History.Count+1&&basis.History.Take(prior.History.Count).SequenceEqual(prior.History)&&
                    basis.History[^1].Id==history&&basis.History[^1].Digest==basis.Digest&&basis.History[0]==initialHistory,
                    label+" exact native header/history/untouched file postimage mismatch");
                NativeExact(basis,expected,history);VisibleExact(editor,basis);
                Need(Undo(editor).IsEnabled==undoEnabled&&Redo(editor).IsEnabled==redoEnabled,label+" actual own inverse buttons mismatch");
                known=ids;operations++;
                Console.WriteLine($"GUID_LETTER_HEADER_UI action={label} revision={basis.Key.Revision} history={history} allocated={allocation} year={LettersRules.ParseDate(expected.Date).Year} unique_native_key=true exact_receipt=true");
            }
            void RoundTrip(LetterEditorWindow editor,string label,string changed,bool allocation)
            {
                string original=basis.Raw;
                ActionCheck(editor,label+"_save",Named<Button>(editor,"SaveButton"),changed,false,allocation,true,false);
                ActionCheck(editor,label+"_undo",Undo(editor),original,true,false,false,true);
                ActionCheck(editor,label+"_redo",Redo(editor),changed,false,false,true,false);
                ActionCheck(editor,label+"_restore",Undo(editor),original,true,false,false,true);
                Need(basis.Raw==original,label+" did not restore exact raw bytes");
            }

            if(scanPreviewMode)
            {
                var company=ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false);
                var temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                Need(temp==Path.Combine(ScanPreviewFixtureRoot,"temp")&&Directory.Exists(temp)&&
                    !Directory.EnumerateDirectories(temp,"gmc-letter-preview-*").Any(),"exact private preview temp root required");
                var archive=LettersArchive.RequireExistingOpenRoot(ScanPreviewArchive);
                var originals=seed.Files.Take(2).Select(f=>Path.Combine(archive,f.Path.Replace('/',Path.DirectorySeparatorChar))).ToArray();
                Need(seed.Files.Take(2).All(f=>f.Kind=="Скан письма"&&f.Pages==1)&&seed.Files[2].Kind=="Приложение"&&
                    !File.Exists(Path.Combine(archive,seed.Files[2].Path.Replace('/',Path.DirectorySeparatorChar))),"exact synthetic scan cohort / absent non-scan attachment required");
                void OriginalProof()
                {
                    Need(originals.Select(p=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant()).SequenceEqual(ScanPreviewHashes.Take(2))&&
                        Directory.EnumerateFiles(Path.Combine(archive,"files")).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(originals.Order(StringComparer.OrdinalIgnoreCase))&&
                        !Directory.Exists(Path.Combine(archive,"exports"))&&ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company,"preview altered original bytes, archive membership or owner");
                }
                OriginalProof();var editor=OpenEditor(basis);var preview=Named<Button>(editor,"PreviewButton");
                var scan=Named<CheckBox>(editor,"ScanMode");var toggle=(IToggleProvider)new CheckBoxAutomationPeer(scan).GetPattern(PatternInterface.Toggle)!;
                toggle.Toggle();Program.PumpUntil(()=>scan.IsChecked==true&&preview.IsEnabled,"real scan preview controls and originals ready");
                Need(known.SetEquals(JournalIds(cs,lease.Nonce)),"scan checkbox wrote before protected preview");
                var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string PrepareWithoutViewer()
                {
                    Need(preview.IsEnabled&&preview.IsVisible,"actual scan preview button not admitted");string? path=null;
                    var run=typeof(LetterEditorWindow).GetMethod("RunAsync",Members)!;
                    var task=(Task)run.Invoke(editor,[(Func<Task>)(async()=>{path=await editor.PrepareScopedPreviewAsync();}),false,false])!;
                    Program.PumpUntil(()=>task.IsCompleted,"shared actual held scan preview and typed Save");task.GetAwaiter().GetResult();
                    return path??throw new InvalidOperationException("Actual scan preview did not publish its local PDF");
                }
                void CheckPdf(string path)
                {
                    Need(paths.Add(path)&&File.Exists(path)&&Path.GetFileName(path)=="preview.pdf"&&Path.GetDirectoryName(Path.GetDirectoryName(path))==temp&&
                        GmcSmeta.Core.Isolation.IsolatedProfile.IsUnredirectedProfilePath(temp,path)&&Directory.EnumerateFiles(Path.GetDirectoryName(path)!).Count()==1,"preview left copied originals or reused a path");
                    using var pdf=PdfSharp.Pdf.IO.PdfReader.Open(path,PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                    Need(pdf.PageCount==2&&Math.Abs(pdf.Pages[0].Width.Point-420)<1&&Math.Abs(pdf.Pages[1].Width.Point-595)<1,"actual scan preview lost physical order/pages (including excluded scan)");
                    OriginalProof();
                }
                var next=FromRaw(initialRaw);next.UseScan=true;string edited=Json(next);
                string dirty="";ActionCheck(editor,"dirty_scan_preview",preview,edited,false,false,true,false,()=>dirty=PrepareWithoutViewer());CheckPdf(dirty);
                string noOp="";InvokeAndWait(()=>noOp=PrepareWithoutViewer(),()=>!Busy(editor),"actual unchanged scan preview");
                NoWrite(editor,"unchanged scan preview");CheckPdf(noOp);Need(Undo(editor).IsEnabled&&!Redo(editor).IsEnabled,"scan preview lost own Undo");
                ActionCheck(editor,"scan_preview_undo",Undo(editor),initialRaw,true,false,false,true);
                ActionCheck(editor,"scan_preview_redo",Redo(editor),edited,false,false,true,false);
                string redo="";InvokeAndWait(()=>redo=PrepareWithoutViewer(),()=>!Busy(editor),"actual redone scan preview");NoWrite(editor,"redone scan preview");CheckPdf(redo);
                ActionCheck(editor,"scan_preview_restore",Undo(editor),initialRaw,true,false,false,true);
                CloseEditor(editor,"exact scan preview history restore");OriginalProof();
                Need(operations==4&&known.Count==4&&basis.Key.Revision==5&&basis.History.Count==5&&basis.Raw==initialRaw&&sessions.Count==1&&paths.Count==3&&
                    known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor)),"exact scan preview journal/history restore required");
                Console.WriteLine("GUID_LETTER_SCAN_PREVIEW_RESULT real_button_admission=true shared_held_prepare_render=true actual_pdfs=3 ordered_pages=2 no_op_zero_writes=true dirty_typed_save=true native_operations=4 history=5 own_sessions=1 exact_restore=true unchanged_originals=true unrelated_attachment_absent=true release_send_absent=true viewer_shell_not_executed=true");
                return 0;
            }
            if(previewMode)
            {
                var company=ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false);
                var temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
                Need(temp==Path.Combine(PreviewFixtureRoot,"temp")&&Directory.Exists(temp)&&
                    !Directory.EnumerateDirectories(temp,"gmc-letter-preview-*").Any(),"exact private preview temp root required");
                var editor=OpenEditor(basis);var preview=Named<Button>(editor,"PreviewButton");
                Need(preview.IsVisible&&preview.IsEnabled&&!seed.UseScan,"real text preview control not available");
                var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string PrepareWithoutViewer()
                {
                    Need(preview.IsEnabled&&preview.IsVisible,"actual preview button not admitted");
                    string? path=null;
                    // The actual Preview_Click uses this very preparation followed
                    // by ordinary shell OpenPath. Use the same RunAsync admission;
                    // do not launch the user's normal PDF/browser viewer in QA.
                    var run=typeof(LetterEditorWindow).GetMethod("RunAsync",Members)!;
                    var task=(Task)run.Invoke(editor,[ (Func<Task>)(async()=>{path=await editor.PrepareScopedPreviewAsync();}),false,false ])!;
                    Program.PumpUntil(()=>task.IsCompleted,"shared actual preview Save/render");task.GetAwaiter().GetResult();
                    return path??throw new InvalidOperationException("Actual preview did not publish its local PDF");
                }
                void CheckPdf(string path,string raw)
                {
                    Need(paths.Add(path)&&File.Exists(path)&&
                        Path.GetFileName(path)=="preview.pdf"&&Path.GetDirectoryName(Path.GetDirectoryName(path))==temp&&
                        GmcSmeta.Core.Isolation.IsolatedProfile.IsUnredirectedProfilePath(temp,path),"preview did not use a distinct exact private local file");
                    using var pdf=PdfSharp.Pdf.IO.PdfReader.Open(path,PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                    Need(pdf.PageCount>0&&pdf.Info.Title==FromRaw(raw).Subject,"real preview PDF lost exact native subject/pages");
                    Need(!Directory.Exists(absentArchive)&&ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company,"preview touched archive or foreign owner");
                }
                var scan=Named<CheckBox>(editor,"ScanMode");var toggle=(IToggleProvider)new CheckBoxAutomationPeer(scan).GetPattern(PatternInterface.Toggle)!;
                toggle.Toggle();Program.PumpUntil(()=>scan.IsChecked==true&&!preview.IsEnabled,"actual scan refusal");
                InvokeAndWait(()=>preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),()=>!Busy(editor),"actual disabled Preview handler refusal");
                toggle.Toggle();Program.PumpUntil(()=>scan.IsChecked==false&&preview.IsEnabled,"actual text preview restored");
                NoWrite(editor,"scan refused");Need(!Directory.EnumerateDirectories(temp,"gmc-letter-preview-*").Any(),"scan handler made an output");
                string first="";InvokeAndWait(()=>first=PrepareWithoutViewer(),()=>!Busy(editor),"actual no-op preview");
                NoWrite(editor,"unchanged preview");CheckPdf(first,initialRaw);
                var next=FromRaw(initialRaw);next.Subject="S01 preview saved subject";string edited=Json(next);
                TextInput(Named<TextBox>(editor,"SubjectBox"),next.Subject);
                string dirty="";ActionCheck(editor,"dirty_preview",preview,edited,false,false,true,false,()=>dirty=PrepareWithoutViewer());CheckPdf(dirty,edited);
                string noOp="";InvokeAndWait(()=>noOp=PrepareWithoutViewer(),()=>!Busy(editor),"actual saved no-op preview");
                NoWrite(editor,"saved no-op preview");CheckPdf(noOp,edited);Need(Undo(editor).IsEnabled&&!Redo(editor).IsEnabled,"no-op preview discarded own Undo");
                ActionCheck(editor,"preview_undo",Undo(editor),initialRaw,true,false,false,true);
                string restored="";InvokeAndWait(()=>restored=PrepareWithoutViewer(),()=>!Busy(editor),"actual restored no-op preview");
                NoWrite(editor,"restored preview");CheckPdf(restored,initialRaw);Need(!Undo(editor).IsEnabled&&Redo(editor).IsEnabled,"no-op preview discarded own Redo");
                ActionCheck(editor,"preview_redo",Redo(editor),edited,false,false,true,false);
                ActionCheck(editor,"preview_restore",Undo(editor),initialRaw,true,false,false,true);
                CloseEditor(editor,"exact preview history restore");
                Need(operations==4&&known.Count==4&&basis.Key.Revision==5&&basis.History.Count==5&&basis.Raw==initialRaw&&sessions.Count==1&&paths.Count==4&&
                    known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor))&&!Directory.Exists(absentArchive),"exact preview journal/history restore required");
                Console.WriteLine("GUID_LETTER_TEXT_PREVIEW_RESULT real_button_admission=true actual_scan_handler_refused=true shared_prepare_render=true actual_pdfs=4 no_op_zero_writes=true dirty_typed_save=true native_operations=4 history=5 own_sessions=1 exact_restore=true archive_absent=true viewer_shell_not_executed=true external_send=false");
                return 0;
            }
            if(headerFieldsMode)
            {
                var company=ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false);
                var editor=OpenEditor(basis);
                void CheckOrdinary(string raw)
                {
                    var expected=FromRaw(raw);
                    Need(Named<TextBox>(editor,"GreetingBox").Text==expected.Greeting&&Named<TextBox>(editor,"SignerBox").Text==expected.Signer&&
                        Named<TextBox>(editor,"SenderBox").Text==expected.Sender&&Named<CheckBox>(editor,"ScanMode").IsChecked==expected.UseScan&&
                        Json(editor.DraftInput())==raw&&
                        ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company,
                        "actual confirmed ordinary header/current owner was not exact");
                }
                string SaveField(string label,string name,string text,Action<LetterDocument> edit)
                {
                    var desired=basis.Document();edit(desired);string raw=Json(desired);
                    TextInput(Named<TextBox>(editor,name),text);Need(Json(editor.DraftInput())==raw,"actual single literal proposal changed another member");
                    ActionCheck(editor,label,Named<Button>(editor,"SaveButton"),raw,false,false,true,false);CheckOrdinary(raw);return raw;
                }
                string subjectRaw=SaveField("ordinary_subject","SubjectBox","S01 ordinary subject",d=>d.Subject="S01 ordinary subject");
                var scanGreeting=basis.Document();scanGreeting.Greeting="S01 ordinary greeting";scanGreeting.UseScan=!scanGreeting.UseScan;
                string greetingRaw=Json(scanGreeting);TextInput(Named<TextBox>(editor,"GreetingBox"),scanGreeting.Greeting);
                var scan=Named<CheckBox>(editor,"ScanMode");Need(scan.IsEnabled&&scan.IsVisible,"actual scan-mode checkbox unavailable");
                ((IToggleProvider)new CheckBoxAutomationPeer(scan).GetPattern(PatternInterface.Toggle)!).Toggle();
                Program.PumpUntil(()=>scan.IsChecked==scanGreeting.UseScan,"actual scan-mode toggle");
                Need(Json(editor.DraftInput())==greetingRaw&&known.SetEquals(JournalIds(cs,lease.Nonce)),"actual checkbox/header proposal wrote before Save or changed another member");
                ActionCheck(editor,"ordinary_greeting_scan",Named<Button>(editor,"SaveButton"),greetingRaw,false,false,true,false);CheckOrdinary(greetingRaw);
                string signerRaw=SaveField("ordinary_signer","SignerBox","S01 ordinary signer",d=>d.Signer="S01 ordinary signer");
                void Move(string label,bool undo,string raw,bool canUndo,bool canRedo)
                {ActionCheck(editor,label,undo?Undo(editor):Redo(editor),raw,undo,false,canUndo,canRedo);CheckOrdinary(raw);}
                Move("undo_signer",true,greetingRaw,true,true);
                Move("undo_greeting",true,subjectRaw,true,true);
                Move("undo_subject",true,initialRaw,false,true);
                Move("redo_subject",false,subjectRaw,true,true);
                Move("redo_greeting",false,greetingRaw,true,true);
                Move("redo_signer",false,signerRaw,true,false);
                Move("restore_signer",true,greetingRaw,true,true);
                Move("restore_greeting",true,subjectRaw,true,true);
                Move("restore_subject",true,initialRaw,false,true);
                CloseEditor(editor,"exact ordinary header history restore");
                Need(operations==12&&known.Count==12&&basis.Key.Revision==13&&basis.History.Count==13&&basis.Raw==initialRaw&&sessions.Count==1&&
                    known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor))&&
                    ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company&&!Directory.Exists(absentArchive),"exact ordinary literal chain native restore failed");
                Console.WriteLine("GUID_LETTER_HEADER_FIELDS_HISTORY_RESULT subject_greeting_signer=true actual_scan_mode=true operations=12 history=13 own_sessions=1 exact_restore=true unchanged_company_owner_contract_agreement=true external_file_or_mail=false");
                return 0;
            }
            if(companyMode)
            {
                var company=ReadCompanyImage(cs,lease.Nonce);
                var editor=OpenEditor(basis);var proposed=FromRaw(initialRaw);
                string sender=company.Full,signer=company.Post+" "+company.Signer;
                proposed.Sender=sender.Trim();proposed.Signer=signer.Trim();
                Need(proposed.Sender!=seed.Sender&&proposed.Signer!=seed.Signer,"synthetic company did not change both literal fields");
                PickCompany(editor,company);
                Need(Named<TextBox>(editor,"SenderBox").Text==sender&&Named<TextBox>(editor,"SignerBox").Text==signer&&
                    Json(editor.DraftInput())==Json(proposed)&&!Undo(editor).IsEnabled&&!Redo(editor).IsEnabled&&
                    known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor))&&
                    ReadCompanyImage(cs,lease.Nonce)==company,"picker changed native data before Save or copied wrong literal/owner");
                Console.WriteLine("GUID_LETTER_COMPANY_PICKER selected_id=1 literal_sender_signer=true journal_delta=0 no_company_binding=true");
                string changed=Json(proposed);
                void CheckCompany()=>Need(ReadCompanyImage(cs,lease.Nonce)==company,"native company, object, agreement or contract changed");
                ActionCheck(editor,"company_picker_save",Named<Button>(editor,"SaveButton"),changed,false,false,true,false);CheckCompany();
                proposed.Subject="S01 after company picker";string second=Json(proposed);
                TextInput(Named<TextBox>(editor,"SubjectBox"),proposed.Subject);
                Need(Json(editor.DraftInput())==second,"subsequent edit lost company literals");
                ActionCheck(editor,"post_picker_save",Named<Button>(editor,"SaveButton"),second,false,false,true,false);CheckCompany();
                ActionCheck(editor,"post_picker_undo",Undo(editor),changed,true,false,true,true);CheckCompany();
                ActionCheck(editor,"company_picker_undo",Undo(editor),initialRaw,true,false,false,true);CheckCompany();
                ActionCheck(editor,"company_picker_redo",Redo(editor),changed,false,false,true,true);CheckCompany();
                ActionCheck(editor,"post_picker_redo",Redo(editor),second,false,false,true,false);CheckCompany();
                ActionCheck(editor,"post_picker_restore",Undo(editor),changed,true,false,true,true);CheckCompany();
                ActionCheck(editor,"company_picker_restore",Undo(editor),initialRaw,true,false,false,true);CheckCompany();
                CloseEditor(editor,"company picker restored");
                Need(operations==8&&known.Count==8&&basis.Key.Revision==9&&basis.History.Count==9&&
                    basis.Raw==initialRaw&&sessions.Count==1&&known.SetEquals(JournalIds(cs,lease.Nonce))&&
                    basis.SameImage(ReadCard(basis.Cursor))&&ReadCompanyImage(cs,lease.Nonce)==company&&!Directory.Exists(absentArchive),
                    "exact 8 native receipts/9 history/current raw/unchanged company-owner-archive required");
                Console.WriteLine("GUID_LETTER_COMPANY_PICKER_RESULT actual_owned_picker=true picker_Journal_delta=0 operations=8 history=9 own_sessions=1 exact_restore=true unchanged_company_owner_contract_agreement=true external_file_or_mail=false");
                return 0;
            }
            if(bodyMode||threeMode)
            {
                var company=ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false);
                void CheckOwner()=>Need(ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company,
                    "native company, object, agreement or contract changed during Body history");
                var editor=OpenEditor(basis);var bodySubject=FromRaw(initialRaw);bodySubject.Subject="S01 compact Body history subject";
                string bodyRawA=Json(bodySubject);TextInput(Named<TextBox>(editor,"SubjectBox"),bodySubject.Subject);
                Need(Json(editor.DraftInput())==bodyRawA,"subject input altered the existing Body");
                ActionCheck(editor,"body_history_subject_save",Named<Button>(editor,"SaveButton"),bodyRawA,false,false,true,false);CheckOwner();
                string bodyBaseRaw=bodyRawA;
                if(threeMode)
                {
                    var bodyDate=FromRaw(bodyRawA);bodyDate.Date="02.01.2027";
                    bodyBaseRaw=Json(bodyDate);TextInput(Named<TextBox>(editor,"DateBox"),bodyDate.Date);
                    Need(!bodyDate.NumberAuto&&bodyDate.Number==seed.Number&&Json(editor.DraftInput())==bodyBaseRaw,
                        "actual manual cross-year date proposal altered another literal");
                    ActionCheck(editor,"body_history_date_save",Named<Button>(editor,"SaveButton"),bodyBaseRaw,false,false,true,false);CheckOwner();
                }
                Named<TabControl>(editor,"LetterTabs").SelectedIndex=1;
                var actualBody=Named<RichTextBox>(editor,"BodyBox");Program.PumpUntil(()=>actualBody.IsVisible,"actual Body tab");
                Need(!actualBody.IsReadOnly&&!BoldText(actualBody.Document),"original literal Body was not editable/unformatted");
                var originalText=RichText(actualBody.Document);actualBody.Focus();actualBody.Selection.Select(actualBody.Document.ContentStart,actualBody.Document.ContentEnd);
                var boldButton=Named<Panel>(editor,"FormattingBar").Children.OfType<Button>().Single(button=>Equals(button.Content,"Жирный"));Click(boldButton);
                var bodyFormatted=FromRaw(bodyBaseRaw);bodyFormatted.Body=LettersPdf.SaveBody(actualBody.Document);
                string bodyRawB=Json(bodyFormatted);
                Need(bodyFormatted.Body!=seed.Body&&JsonSerializer.Serialize(seed.Body,LettersRules.Json).Length+
                    JsonSerializer.Serialize(bodyFormatted.Body,LettersRules.Json).Length<=16*1024&&
                    ScopedLetterRichBody.TryDecode(bodyFormatted.Body,out var safe)&&RichText(safe!)==originalText&&BoldText(safe!)&&
                    Json(editor.DraftInput())==bodyRawB,"actual format-only safe Body literal did not form exact bounded proposal");
                void CheckBody(LetterEditorWindow page,bool boldExpected)
                {
                    var document=Named<RichTextBox>(page,"BodyBox");
                    Need(!document.IsReadOnly&&RichText(document.Document)==originalText&&BoldText(document.Document)==boldExpected,
                        "actual confirmed Body lost text, safe editability or bold formatting");CheckOwner();
                }
                ActionCheck(editor,"body_history_format_save",Named<Button>(editor,"SaveButton"),bodyRawB,false,false,true,false);CheckBody(editor,true);
                var richReopen=OpenEditor(basis,editor);Named<TabControl>(richReopen,"LetterTabs").SelectedIndex=1;
                Program.PumpUntil(()=>Named<RichTextBox>(richReopen,"BodyBox").IsVisible,"actual reopened safe Body");
                CheckBody(richReopen,true);Need(Json(richReopen.DraftInput())==bodyRawB,"actual reopened Body normalized the saved raw literal");
                InvokeAndWait(()=>Click(Named<Button>(richReopen,"SaveButton")),()=>!Busy(richReopen),"actual reopened Body no-op Save");
                NoWrite(richReopen,"reopened Body unchanged");CloseEditor(richReopen,"reopened Body unchanged");
                ActionCheck(editor,"body_history_undo_format",Undo(editor),bodyBaseRaw,true,false,true,true);CheckBody(editor,false);
                if(threeMode){ActionCheck(editor,"body_history_undo_date",Undo(editor),bodyRawA,true,false,true,true);CheckBody(editor,false);}
                ActionCheck(editor,"body_history_undo_subject",Undo(editor),initialRaw,true,false,false,true);CheckBody(editor,false);
                ActionCheck(editor,"body_history_redo_subject",Redo(editor),bodyRawA,false,false,true,true);CheckBody(editor,false);
                if(threeMode){ActionCheck(editor,"body_history_redo_date",Redo(editor),bodyBaseRaw,false,false,true,true);CheckBody(editor,false);}
                ActionCheck(editor,"body_history_redo_format",Redo(editor),bodyRawB,false,false,true,false);CheckBody(editor,true);
                ActionCheck(editor,"body_history_restore_format",Undo(editor),bodyBaseRaw,true,false,true,true);CheckBody(editor,false);
                if(threeMode){ActionCheck(editor,"body_history_restore_date",Undo(editor),bodyRawA,true,false,true,true);CheckBody(editor,false);}
                ActionCheck(editor,"body_history_restore_subject",Undo(editor),initialRaw,true,false,false,true);CheckBody(editor,false);
                CloseEditor(editor,"exact Body history restore");
                int expectedOperations=threeMode?12:8;
                Need(operations==expectedOperations&&known.Count==expectedOperations&&basis.Key.Revision==expectedOperations+1&&basis.History.Count==expectedOperations+1&&
                    basis.Raw==initialRaw&&sessions.Count==1&&known.SetEquals(JournalIds(cs,lease.Nonce))&&
                    basis.SameImage(ReadCard(basis.Cursor))&&ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company&&
                    !Directory.Exists(absentArchive),"exact mixed Body receipts/history/current raw/unchanged company-owner-archive required");
                if(threeMode)Console.WriteLine("GUID_LETTER_THREE_HISTORY_RESULT subject_manual_date_cross_year_format_only=true safe_reopened=true operations=12 history=13 own_sessions=1 exact_native_key=true exact_restore=true unchanged_company_owner_contract_agreement=true external_file_or_mail=false");
                else Console.WriteLine("GUID_LETTER_BODY_HISTORY_RESULT subject_format_only=true safe_reopened=true operations=8 history=9 own_sessions=1 exact_native_key=true exact_restore=true unchanged_company_owner_contract_agreement=true external_file_or_mail=false");
                return 0;
            }
            if(mixedMode)
            {
                // Three fresh sessions: prior Subject, then date only, number
                // only or both manual values with an ordinary dirty header.
                // Every Save/Undo/Redo uses the same native uniqueness key;
                // no automatic allocator or external action is involved.
                var company=ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false);
                void CheckOwner()=>Need(ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company,
                    "native company, object, agreement or contract changed during mixed numbering history");
                foreach(string mode in new[]{"date","number","combined"})
                {
                    string label="mixed_manual_"+mode;
                    var editor=OpenEditor(basis);var mixedSubject=FromRaw(initialRaw);mixedSubject.Subject="S01 "+label+" subject";
                    string mixedRawA=Json(mixedSubject);TextInput(Named<TextBox>(editor,"SubjectBox"),mixedSubject.Subject);
                    Need(Json(editor.DraftInput())==mixedRawA&&!editor.DraftInput().NumberAuto,"exact subject proposal changed numbering");
                    ActionCheck(editor,label+"_subject",Named<Button>(editor,"SaveButton"),mixedRawA,false,false,true,false);CheckOwner();
                    var mixedNumbering=FromRaw(mixedRawA);
                    if(mode!="number"){mixedNumbering.Date="02.01.2027";TextInput(Named<TextBox>(editor,"DateBox"),mixedNumbering.Date);}
                    if(mode!="date"){mixedNumbering.Number="s01-Mixed-Manual-02";TextInput(Named<TextBox>(editor,"NumberBox"),"  "+mixedNumbering.Number+"  ");}
                    if(mode=="combined"){mixedNumbering.Greeting="S01 new manual greeting";TextInput(Named<TextBox>(editor,"GreetingBox"),mixedNumbering.Greeting);}
                    string mixedRawB=Json(mixedNumbering);
                    Need(!mixedNumbering.NumberAuto&&Json(editor.DraftInput())==mixedRawB&&known.SetEquals(JournalIds(cs,lease.Nonce)),"manual proposal changed another operand or wrote before Save");
                    ActionCheck(editor,label+"_numbering",Named<Button>(editor,"SaveButton"),mixedRawB,false,false,true,false);CheckOwner();
                    ActionCheck(editor,label+"_undo_numbering",Undo(editor),mixedRawA,true,false,true,true);CheckOwner();
                    ActionCheck(editor,label+"_undo_subject",Undo(editor),initialRaw,true,false,false,true);CheckOwner();
                    ActionCheck(editor,label+"_redo_subject",Redo(editor),mixedRawA,false,false,true,true);CheckOwner();
                    ActionCheck(editor,label+"_redo_numbering",Redo(editor),mixedRawB,false,false,true,false);CheckOwner();
                    ActionCheck(editor,label+"_restore_numbering",Undo(editor),mixedRawA,true,false,true,true);CheckOwner();
                    ActionCheck(editor,label+"_restore_subject",Undo(editor),initialRaw,true,false,false,true);CheckOwner();
                    CloseEditor(editor,label+" exact restore");
                }
                Need(operations==24&&known.Count==24&&basis.Key.Revision==25&&basis.History.Count==25&&
                    basis.Raw==initialRaw&&sessions.Count==3&&known.SetEquals(JournalIds(cs,lease.Nonce))&&
                    basis.SameImage(ReadCard(basis.Cursor))&&ReadCompanyImage(cs,lease.Nonce,requireSyntheticPicker:false)==company&&
                    !Directory.Exists(absentArchive),"exact 24 mixed numbering receipts/25 history/current raw/unchanged company-owner-archive required");
                Console.WriteLine("GUID_LETTER_MIXED_NUMBERING_RESULT subject_date_cross_year=true subject_manual_number=true both_manual_date_number_greeting=true operations=24 history=25 own_sessions=3 exact_native_key=true exact_restore=true unchanged_company_owner_contract_agreement=true external_file_or_mail=false");
                return 0;
            }
            if(chainMode)
            {
                // Fresh exact fixture and isolated owner: four independent
                // native text saves, including consecutive edits of the same
                // Subject, then the real buttons Undo all, Redo all, Undo all.
                var history=OpenEditor(basis);var raw=new List<string>{initialRaw};
                foreach(var (name,value) in new[]{("SubjectBox","S01 chain A"),("RecipientBox","S01 chain B"),
                    ("SubjectBox","S01 chain C longer"),("SubjectBox","S01 chain D")})
                {
                    var proposed=FromRaw(raw[^1]);
                    if(name=="SubjectBox")proposed.Subject=value;else proposed.Recipient=value;
                    TextInput(Named<TextBox>(history,name),value);
                    string saved=Json(proposed);raw.Add(saved);
                    Need(Json(history.DraftInput())==saved,"actual repeated header input did not form exact proposal");
                    ActionCheck(history,"history_save_"+(raw.Count-1),Named<Button>(history,"SaveButton"),saved,false,false,true,false);
                }
                for(int i=raw.Count-2;i>=0;i--)
                    ActionCheck(history,"history_undo_"+(i+1),Undo(history),raw[i],true,false,i!=0,true);
                for(int i=1;i<raw.Count;i++)
                    ActionCheck(history,"history_redo_"+i,Redo(history),raw[i],false,false,true,i!=raw.Count-1);
                for(int i=raw.Count-2;i>=0;i--)
                    ActionCheck(history,"history_restore_"+(i+1),Undo(history),raw[i],true,false,i!=0,true);
                CloseEditor(history,"repeated same-owner header chain");
                Need(operations==16&&known.Count==16&&basis.Key.Revision==17&&basis.History.Count==17&&
                    basis.Raw==initialRaw&&sessions.Count==1&&known.SetEquals(JournalIds(cs,lease.Nonce))&&
                    basis.SameImage(ReadCard(basis.Cursor))&&!Directory.Exists(absentArchive),
                    "exact 16 native receipts/17 history/current raw/empty archive restore required");
                Console.WriteLine("GUID_LETTER_HEADER_HISTORY_CHAIN_RESULT repeated_subject=true saves=4 undo=4 redo=4 restored=4 operations=16 exact_native_key=true exact_restore=true own_sessions=1 history=17 external_file_or_mail=false");
                return 0;
            }
            var manual=OpenEditor(basis);var expected=FromRaw(initialRaw);
            expected.Number="s01-Header-Mixed";expected.Date="02.01.2027";expected.NumberAuto=false;
            expected.Subject="S01 actual header subject";expected.Object="S01 actual object caption";
            expected.Sender="S01 actual sender";expected.Recipient="S01 actual recipient";expected.Greeting="S01 actual greeting";
            expected.Signer="S01 actual signer";expected.UseScan=!expected.UseScan;
            TextInput(Named<TextBox>(manual,"NumberBox"),"  "+expected.Number+"  ");
            TextInput(Named<TextBox>(manual,"DateBox"),expected.Date);
            TextInput(Named<TextBox>(manual,"SubjectBox"),"  "+expected.Subject+"  ");
            TextInput(Named<TextBox>(manual,"ObjectBox"),expected.Object);TextInput(Named<TextBox>(manual,"SenderBox"),expected.Sender);
            TextInput(Named<TextBox>(manual,"RecipientBox"),expected.Recipient);TextInput(Named<TextBox>(manual,"GreetingBox"),expected.Greeting);
            TextInput(Named<TextBox>(manual,"SignerBox"),expected.Signer);
            Named<CheckBox>(manual,"ScanMode").IsChecked=expected.UseScan;
            Need(Json(manual.DraftInput())==Json(expected),"actual manual number/date/header inputs did not form exact native proposal");
            RoundTrip(manual,"manual_cross_year_header",Json(expected),false);CloseEditor(manual,"manual");

            var format=OpenEditor(basis);var tabs=Named<TabControl>(format,"LetterTabs");tabs.SelectedIndex=1;
            var body=Named<RichTextBox>(format,"BodyBox");Program.PumpUntil(()=>body.IsVisible,"actual body tab");
            Need(!body.IsReadOnly&&!BoldText(body.Document),"reviewed original body formatting changed");
            var plain=RichText(body.Document);body.Focus();body.Selection.Select(body.Document.ContentStart,body.Document.ContentEnd);
            var bold=Named<Panel>(format,"FormattingBar").Children.OfType<Button>().Single(b=>Equals(b.Content,"Жирный"));Click(bold);
            Need(BoldText(body.Document)&&RichText(body.Document)==plain,"actual Bold button did not preserve literal body text");
            var formatted=FromRaw(initialRaw);formatted.Body=LettersPdf.SaveBody(body.Document);
            Need(formatted.Body!=seed.Body&&ScopedLetterRichBody.TryDecode(formatted.Body,out var decoded)&&decoded is not null&&
                RichText(decoded)==plain&&BoldText(decoded)&&Json(format.DraftInput())==Json(formatted),"actual format-only proposal cannot be safely reopened");
            var richRaw=Json(formatted);
            ActionCheck(format,"format_only_save",Named<Button>(format,"SaveButton"),richRaw,false,false,true,false);
            var reopened=OpenEditor(basis,format);Named<TabControl>(reopened,"LetterTabs").SelectedIndex=1;
            var reopenedBody=Named<RichTextBox>(reopened,"BodyBox");Program.PumpUntil(()=>reopenedBody.IsVisible,"actual reopened rich body tab");
            Need(!reopenedBody.IsReadOnly&&RichText(reopenedBody.Document)==plain&&BoldText(reopenedBody.Document)&&Json(reopened.DraftInput())==richRaw,
                "actual stored rich draft reopen lost format/text or normalized raw body");
            InvokeAndWait(()=>Click(Named<Button>(reopened,"SaveButton")),()=>!Busy(reopened),"reopened rich no-op Save");
            NoWrite(reopened,"reopen rich unchanged");CloseEditor(reopened,"reopened rich");
            ActionCheck(format,"format_only_undo",Undo(format),initialRaw,true,false,false,true);
            ActionCheck(format,"format_only_redo",Redo(format),richRaw,false,false,true,false);
            ActionCheck(format,"format_only_restore",Undo(format),initialRaw,true,false,false,true);CloseEditor(format,"format");

            var auto=OpenEditor(basis);var number=Named<TextBox>(auto,"NumberBox");var autoExpected=FromRaw(initialRaw);
            // Exactly one native letter, excluded by the existing allocator,
            // so this date's first free number is independently known.
            autoExpected.Number="25.12-01";autoExpected.NumberAuto=true;
            InvokeAndWait(()=>Click(Named<Button>(auto,"NumberButton")),()=>number.Text==autoExpected.Number&&auto.DraftInput().NumberAuto,"actual auto-number preview");
            Need(known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor))&&
                Json(auto.DraftInput())==Json(autoExpected),"auto suggestion wrote prematurely or changed another operand");
            Console.WriteLine("GUID_LETTER_HEADER_UI auto_preview exact_number=25.12-01 journal_delta=0");
            RoundTrip(auto,"auto_number",Json(autoExpected),true);CloseEditor(auto,"auto");

            // Separate editor/session, so the two-step chain cannot inherit
            // history from single-step number/format/auto checks above.
            var chain=OpenEditor(basis);var a=FromRaw(initialRaw);a.Subject="S01 history chain A";string rawA=Json(a);
            TextInput(Named<TextBox>(chain,"SubjectBox"),a.Subject);
            ActionCheck(chain,"history_chain_A",Named<Button>(chain,"SaveButton"),rawA,false,false,true,false);
            var b=FromRaw(rawA);b.Recipient="S01 history chain B";string rawB=Json(b);
            TextInput(Named<TextBox>(chain,"RecipientBox"),b.Recipient);
            ActionCheck(chain,"history_chain_B",Named<Button>(chain,"SaveButton"),rawB,false,false,true,false);
            ActionCheck(chain,"history_chain_undo_B",Undo(chain),rawA,true,false,true,true);
            ActionCheck(chain,"history_chain_undo_A",Undo(chain),initialRaw,true,false,false,true);
            ActionCheck(chain,"history_chain_redo_A",Redo(chain),rawA,false,false,true,true);
            ActionCheck(chain,"history_chain_redo_B",Redo(chain),rawB,false,false,true,false);
            ActionCheck(chain,"history_chain_restore_B",Undo(chain),rawA,true,false,true,true);
            ActionCheck(chain,"history_chain_restore_A",Undo(chain),initialRaw,true,false,false,true);CloseEditor(chain,"two-step chain");
            Need(operations==20&&known.Count==20&&basis.Key.Revision==21&&basis.History.Count==21&&
                basis.Raw==initialRaw&&sessions.Count==4&&known.SetEquals(JournalIds(cs,lease.Nonce))&&basis.SameImage(ReadCard(basis.Cursor))&&
                !Directory.Exists(AbsentArchive),"exact 20 native receipts/21 history/current raw/empty archive restore required");
            Console.WriteLine("GUID_LETTER_HEADER_UI_RESULT manual_cross_year_header=true format_only_saved_reopened=true auto_preview_then_native_save=true two_step_own_history=true operations=20 exact_native_key=true exact_restore=true own_sessions=4 history=21 external_file_or_mail=false");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",originalRoot);
            // Failure cleanup only; never save/re-submit an uncertain intent.
            foreach(var editor in windows.AsEnumerable().Reverse())
                if(editor.IsVisible&&!Busy(editor))
                {typeof(LetterEditorWindow).GetField("_closeApproved",Members)!.SetValue(editor,true);editor.Close();}
        }
    }
}
