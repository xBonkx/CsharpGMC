using System.Data;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using PdfSharp.Pdf.IO;

namespace GmcSmeta.App.Checks;

// The genuine bound editor, real FileAdd button and its own native picker.
// Synthetic seed contains three intentionally unavailable old PDF placeholders;
// no existing physical original is invented. Only the new one-page PDF exists.
// The successful Open path stops at the actual shared verified shell lease.
// This fixture is one-shot. No replay, real shell dispatch, mail or release.
internal static class RuntimeGuidLetterFileAppendUiChecks
{
    internal const string Database="GmcSmetaPilot_Test_Dot_LetterAppend_20261230V1";
    internal static readonly Guid DatabaseId=Guid.Parse("868889f4-dd8b-47b8-99a1-9219f74dbf77");
    private const string Folder=@"D:\GMC-S01-Dot-Cache-20261226\letter-append-fixture-3012-v1";
    private const string Root=Folder+@"\archive";
    private const string Source=Folder+@"\input\S01-QA-append-one-page.pdf";
    private const string SourceSha="e6719dc8e277acb28c57a5d64d2b273a1544206c8d003c729aa1f8b090f54394";
    private const long SourceBytes=346;
    private const string PickerTitle="Добавить одно вложение PDF";
    private const string Title="S01-QA-append-one-page";
    private const int Owner=4,Document=4;
    private static readonly Guid Letter=Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9100");
    private static readonly Guid[] Originals=[Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9101"),
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9102"),Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9103")];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("LETTER_APPEND_UI: "+why);}
    private static string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
    private static object? M(object? o,string n)=>o?.GetType().GetField(n,Members)?.GetValue(o)??o?.GetType().GetProperty(n,Members)?.GetValue(o);
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static string FileHash(Stream stream){stream.Position=0;return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
    private static string Json<T>(T value)=>JsonSerializer.Serialize(value,LettersRules.Json);
    private static T Named<T>(Window w,string n) where T:class=>w.FindName(n) as T??throw new InvalidOperationException("Missing "+n);
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"actual button unavailable "+b.Name);b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));}
    private static bool Settled(LetterEditorWindow editor)=>M(editor,"_busy") is false&&M(editor,"_revisionConflict") is false&&M(M(editor,"_scopedDraft"),"Pending") is null;
    private static SqlServerLetters.DraftBasis Basis(LetterEditorWindow editor)=>M(M(editor,"_scopedDraft"),"Basis") as SqlServerLetters.DraftBasis??throw new InvalidOperationException("No actual scoped draft");
    private static T Wait<T>(Task<T> t,string label){Program.PumpUntil(()=>t.IsCompleted,label);return t.GetAwaiter().GetResult();}

    // A real Common Item Dialog may be hosted on its own STA. Accept only the
    // exact current process, #32770 title and actual editor ownership chain;
    // no ambient input, global keyboard, unrelated window inspection or close.
    private delegate bool EnumNative(nint window,nint unused);
    [DllImport("user32.dll")]private static extern bool EnumWindows(EnumNative callback,nint unused);
    [DllImport("user32.dll")]private static extern bool EnumChildWindows(nint window,EnumNative callback,nint unused);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint window,out uint process);
    [DllImport("user32.dll")]private static extern nint GetWindow(nint window,uint cmd);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(nint window,StringBuilder name,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool SetWindowText(nint window,string text);
    [DllImport("user32.dll")]private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll")]private static extern nint GetDlgItem(nint window,int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool PostMessage(nint window,uint message,nint wParam,nint lParam);
    private static string Class(nint h){var b=new StringBuilder(128);GetClassName(h,b,b.Capacity);return b.ToString();}
    private static string Caption(nint h){var b=new StringBuilder(256);GetWindowText(h,b,b.Capacity);return b.ToString();}
    private static bool Owned(nint h,nint owner){for(var p=GetWindow(h,4);p!=0;p=GetWindow(p,4))if(p==owner)return true;return false;}
    private static nint Picker(nint owner)
    {
        var found=new List<nint>();
        EnumWindows((h,_)=>{GetWindowThreadProcessId(h,out var pid);if(pid==(uint)Environment.ProcessId&&
            IsWindowVisible(h)&&Owned(h,owner)&&Class(h)=="#32770"&&Caption(h)==PickerTitle)found.Add(h);return true;},0);
        Need(found.Count<=1,"ambiguous exact owned attachment picker");return found.SingleOrDefault();
    }
    private static nint Filename(nint picker)
    {
        var visible=new List<(nint Handle,int Id)>();
        EnumChildWindows(picker,(h,_)=>{if(IsWindowVisible(h)&&IsWindowEnabled(h)&&Class(h)=="Edit")
            visible.Add((h,GetDlgCtrlID(h)));return true;},0);
        var known=visible.Where(x=>x.Id==1001).ToArray();
        return known.Length==1?known[0].Handle:visible.Count==1&&visible[0].Id==1148?visible[0].Handle:0;
    }
    private static void RunChooser(LetterEditorWindow editor,bool cancel)
    {
        Need(Settled(editor),"previous editor action unsettled");
        var button=Named<Button>(editor,"FileAddButton");
        var h=new WindowInteropHelper(editor).Handle;GetWindowThreadProcessId(h,out var process);
        Need(h!=0&&process==(uint)Environment.ProcessId&&button.IsVisible&&button.IsEnabled,"actual own editor/Add unavailable");
        bool submitted=false,entered=false;var label=cancel?"Cancel":"Select";
        using var watchdog=new System.Threading.Timer(_=>{
            Console.Error.WriteLine("LETTER_APPEND_UI picker/ACK timeout "+label+"; no replay");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(60),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>{
            if(submitted)return;
            try
            {
                var dlg=Picker(h);if(dlg==0)return;
                int id=cancel?2:1;
                if(!cancel&&!entered)
                {
                    var input=Filename(dlg);if(input==0)return;
                    Need(SetWindowText(input,Source),"failed exact own filename input");entered=true;
                    return;
                }
                var answer=GetDlgItem(dlg,id);
                if(answer==0||Class(answer)!="Button"||!IsWindowVisible(answer)||!IsWindowEnabled(answer))return;
                Need(PostMessage(dlg,0x111,id,answer),"exact own picker command not delivered");
                submitted=true;timer.Stop();
            }
            catch(Exception e){timer.Stop();Console.Error.WriteLine(e);Console.Error.Flush();Environment.Exit(1);}
        };
        timer.Start();
        try{Click(button);Program.PumpUntil(()=>submitted&&Settled(editor),label+" actual picker closed and native ACK settled");}
        finally{timer.Stop();}
        Need(submitted&&Picker(h)==0,"actual picker not conclusively closed");
    }

    private static void NativeExact(string cs,string dep,SqlServerLetters.DraftBasis basis,Guid? newFile)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,dep);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status,l.payload_json,l.revision,l.created_utc,l.updated_utc
                FROM dbo.gmc_letters l WHERE id=@id;
            SELECT id,letter_id,title,kind,relative_path,pages,sha256,included,position
                FROM dbo.gmc_letter_files ORDER BY position,id;
            SELECT id,letter_id,revision,saved_utc,DATALENGTH(payload_json),CONVERT(varchar(64),HASHBYTES('SHA2_256',payload_json),2)
                FROM dbo.gmc_letter_history ORDER BY id;
            SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.gmc_letter_files WHERE @new IS NULL OR id<>@new ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
                CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.gmc_letter_history WHERE revision=1 ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2);
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=Letter;
        cmd.Parameters.Add("@new",SqlDbType.UniqueIdentifier).Value=(object?)newFile??DBNull.Value;
        var d=basis.Document();using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetString(0)==d.Number&&r.GetDateTime(1)==LettersRules.ParseDate(d.Date)&&
            r.GetString(2)==d.Subject&&r.GetString(3)==d.Recipient&&r.GetString(4)==d.Status&&r.GetString(5)==basis.Raw&&
            r.GetInt64(6)==basis.Key.Revision&&r.GetDateTime(7)==basis.Created&&r.GetDateTime(8)==basis.Updated&&
            !r.Read()&&r.NextResult(),"native header/raw mismatch");
        for(int i=0;i<d.Files.Count;i++)
        {
            var f=d.Files[i];
            Need(r.Read()&&r.GetGuid(0)==f.Id&&r.GetGuid(1)==Letter&&r.GetString(2)==f.Title&&r.GetString(3)==f.Kind&&
                r.GetString(4)==f.Path&&r.GetInt32(5)==f.Pages&&r.GetString(6)==f.Sha256&&r.GetBoolean(7)==f.Included&&
                r.GetInt32(8)==i,"native exact file member differs "+i);
        }
        Need(!r.Read()&&r.NextResult(),"unexpected native file member");
        foreach(var h in basis.History)
            Need(r.Read()&&r.GetInt64(0)==h.Id&&r.GetGuid(1)==Letter&&r.GetInt64(2)==h.Revision&&
                r.GetDateTime(3)==h.SavedUtc&&Convert.ToInt64(r.GetValue(4))==h.Bytes&&r.GetString(5)==h.Digest,"native exact history differs");
        Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetString(0)==RuntimeGuidLetterCreateUiChecks.Fixed[3]&&
            r.GetString(1)==RuntimeGuidLetterCreateUiChecks.Fixed[2]&&!r.Read()&&!r.NextResult(),"old synthetic file/history rows drifted");
        r.Close();tx.Commit();
    }

    private static void ArchiveExact(Guid? file=null)
    {
        Need(Directory.Exists(Root)&&Directory.Exists(Path.Combine(Root,"files"))&&
            Directory.GetDirectories(Root).SequenceEqual([Path.Combine(Root,"files")])&&
            !Directory.GetDirectories(Path.Combine(Root,"files")).Any(),"unexpected archive directory");
        var actual=Directory.GetFiles(Root,"*",SearchOption.AllDirectories);
        Need(actual.Length==(file.HasValue?1:0),"unexpected physical copy/temporary");
        if(file.HasValue)
        {
            var path=Path.Combine(Root,"files",file.Value.ToString("N")+".pdf");
            Need(actual.Single()==path&&new FileInfo(path).Length==SourceBytes,"canonical physical copy path/bytes differ");
            using var stream=File.OpenRead(path);Need(FileHash(stream)==SourceSha,"new physical bytes differ");
        }
    }

    internal static int Run()
    {
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        var oldTableProfile=TableColumnMenu.TestProfileDirectory;
        var entered=false;LetterEditorWindow? editor=null;bool routeCurrent=true;
        try
        {
            var cs=Env("GMC_SMETA_SQL_CONNECTION");var dep=Env("GMC_COST_DEPLOYMENT");var epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
                Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId&&Guid.TryParseExact(dep,"N",out _)&&epoch!=Guid.Empty&&
                Env("GMC_SMETA_LETTERS_ROOT")==Root,"exact fresh isolated fixture/admission identities required");
            using var sourceHold=File.OpenRead(Source);Need(sourceHold.Length==SourceBytes&&FileHash(sourceHold)==SourceSha,"synthetic PDF pin differs");
            using(var pdf=PdfReader.Open(Source,PdfDocumentOpenMode.Import))Need(pdf.PageCount==1,"one physical PDF page required");
            Need(LettersWindow.ExistingArchiveRoot()==Root,"actual canonical archive unavailable");ArchiveExact();
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,dep,epoch,default,
                SqlRuntimeSecurity.GuidContractVersion),"actual gen2 lease");
            Need(SqlRuntimeAdmission.GuidReaderReady&&lease.Cursor.ProtocolEpoch==epoch&&
                lease.Objects.Any(o=>o.Id==Owner&&!o.Archived)&&lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==Owner&&
                    d.Kind=="main"&&!d.IsStage&&!d.StageRest&&d.LegalIdentity?.AgreementId==2),"exact active legal owner unavailable");
            SqlServerLetters.DraftBasis ReadCard(SqlWriteFeedCursor floor)
            {
                var list=Wait(SqlServerLetters.ObjectHeadersAsync(cs,dep,floor,Owner,default,Document),"native letter list");
                Need(!list.More&&list.Headers.Count==1&&list.Headers[0].Key?.LetterId==Letter,"exact native letter unavailable");
                var card=Wait(SqlServerLetters.ObjectLetterCardAsync(cs,dep,list.Cursor,list.Headers[0],default),"native letter card");
                var b=card.Draft??throw new InvalidOperationException("Native letter not an editable draft");
                Need(b.Key.BoundObject==Owner&&b.Key.BoundContract==Document&&b.Cursor.IsCompletedContinuationOf(floor)&&
                    b.FileAppendReady&&b.FileMetadataReady&&b.FileOrderReady,"exact typed append admission missing");
                return b;
            }
            var before=ReadCard(lease.Cursor);var seed=before.Document();
            Need(before.Key.Revision==1&&before.History.Count==1&&seed.Id==Letter&&seed.AgreementId==2&&seed.Releases.Count==0&&
                seed.Status=="Черновик"&&seed.Sent is null&&seed.Files.Select(f=>f.Id).SequenceEqual(Originals)&&
                seed.Files.Select(f=>f.Sha256).SequenceEqual([new string('A',64),new string('B',64),new string('C',64)]),
                "seed isn't the exact old synthetic unsigned draft");
            var baseline=RuntimeGuidLetterCreateUiChecks.Read(cs,dep,null);
            Need(baseline.Fixed.SequenceEqual(RuntimeGuidLetterCreateUiChecks.Fixed)&&baseline.Letters==1&&baseline.History==1&&
                baseline.Files==3&&baseline.Releases==0&&baseline.Sending==0&&baseline.Journal.Length==0,"exact pristine native J0 differs");
            NativeExact(cs,dep,before,null);
            var marker=Path.Combine(Folder,"append-inner-attempt.json");
            using(var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(attempt,new{Database,DatabaseId,dep,epoch,SourceSha,SourceBytes,Letter,StartedUtc=DateTime.UtcNow});attempt.Flush(true);}
            entered=true;
            var profile=Path.Combine(Folder,"isolated-wpf-profile");Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;TableColumnMenu.TestProfileDirectory=profile;GridEditInteraction.Install();

            LetterEditorWindow OpenEditor(SqlServerLetters.DraftBasis b)
            {
                routeCurrent=true;
                var w=LetterEditorWindow.EditScopedDraft(b,LettersPdf.SnapshotBodyText(b.Document().Body),cs,new OrderedWriteGate(),
                    ()=>routeCurrent&&SqlRuntimeAdmission.GuidReaderReady);
                w.Show();Program.PumpUntil(()=>w.IsLoaded&&w.IsVisible,"actual bound editor");
                Named<TabControl>(w,"LetterTabs").SelectedIndex=2;
                var grid=Named<DataGrid>(w,"FilesGrid");
                Program.PumpUntil(()=>grid.IsVisible&&grid.Items.Count==b.Document().Files.Count&&Settled(w),"actual saved files tab");
                Need(Basis(w).SameImage(b)&&Json(w.DraftInput())==b.Raw&&Named<Button>(w,"FileAddButton").IsVisible&&
                    Named<Button>(w,"FileAddButton").IsEnabled&&Named<Button>(w,"SendButton").Visibility==Visibility.Collapsed,
                    "actual scoped FileAdd not available or dirty draft");
                return w;
            }
            void CloseEditor(LetterEditorWindow w)
            {
                bool closed=false;w.Closed+=(_,_)=>closed=true;
                Program.PumpUntil(()=>Settled(w)&&Named<Button>(w,"CloseButton").IsEnabled,"settled real Close");
                Click(Named<Button>(w,"CloseButton"));Program.PumpUntil(()=>closed,"actual editor Closed");
                routeCurrent=false;
            }
            editor=OpenEditor(before);
            Need(M(M(editor,"_scopedDraft"),"Session") is Guid,"actual editor session missing");
            var session=(Guid)M(M(editor,"_scopedDraft"),"Session")!;
            RunChooser(editor,true);
            var cancel=RuntimeGuidLetterCreateUiChecks.Read(cs,dep,null);
            Need(cancel.Fixed.SequenceEqual(baseline.Fixed)&&cancel.Journal.Length==0&&cancel.History==1&&cancel.Files==3&&
                before.SameImage(ReadCard(before.Cursor))&&before.SameImage(Basis(editor)),"Cancel changed native draft or journal");
            ArchiveExact();Console.WriteLine("LETTER_APPEND_UI Cancel real picker J0/no physical file");

            RunChooser(editor,false);
            var after=Basis(editor);var final=after.Document();
            Need(after.Key.Revision==2&&after.Created==before.Created&&after.History.Count==2&&after.History[0]==before.History[0]&&
                after.History[1].Revision==2&&after.History[1].Digest==Hash(after.Raw)&&final.Files.Count==4,"append did not publish exact revision/history/file");
            var added=final.Files[3];
            Need(added.Id!=Guid.Empty&&!Originals.Contains(added.Id)&&added.Title==Title&&added.Kind=="Приложение"&&added.Included&&
                added.Pages==1&&added.Sha256==SourceSha&&added.Path==$"files/{added.Id:N}.pdf","exact published PDF metadata differs");
            var expected=before.Document();expected.Files.Add(added);
            Need(Json(expected)==after.Raw&&Json(editor.DraftInput())==after.Raw&&
                M(editor,"_draftUndo") is Button {IsEnabled:false}&&M(editor,"_draftRedo") is Button {IsEnabled:false},"non-append payload or inverse changed");
            ArchiveExact(added.Id);NativeExact(cs,dep,after,added.Id);
            var actual=RuntimeGuidLetterCreateUiChecks.Read(cs,dep,null);
            Need(actual.Fixed[0]==baseline.Fixed[0]&&actual.Fixed[4]==baseline.Fixed[4]&&actual.Fixed[5]==baseline.Fixed[5]&&
                actual.Letters==1&&actual.History==2&&actual.Files==4&&actual.Releases==0&&actual.Sending==0&&actual.Journal.Length==1,
                "append touched original legal/meta/release/sending or wrong receipt count");
            var journal=actual.Journal.Single();
            Need(journal.Session==session,"native append has wrong editor author");
            var intent=SqlWriteIntent.CreateLetterFileAppend(journal.Operation,session,epoch,Letter,before.Digest,Hash(after.Raw),
                before.Key.Revision,before.HistoryDigest,before.Created,before.Updated,added,3,SourceBytes,Hash(Root),Hash(Json(added)));
            _=RuntimeGuidLetterCreateUiChecks.Receipt(journal,intent,dep,after.History[1].Id);
            Console.WriteLine($"LETTER_APPEND_UI exact_J1 file={added.Id:D} history={after.History[1].Id} operation={journal.Operation:D} bytes={SourceBytes} page=1");
            CloseEditor(editor);editor=null;
            var reopened=ReadCard(after.Cursor);Need(after.SameImage(reopened),"same current draft did not reopen");
            editor=OpenEditor(reopened);
            var grid=Named<DataGrid>(editor,"FilesGrid");var selection=grid.Items.OfType<LetterAttachment>().Single(f=>f.Id==added.Id);
            grid.SelectedItem=selection;grid.UpdateLayout();
            Need(ReferenceEquals(grid.SelectedItem,selection)&&Named<Button>(editor,"FileOpenButton").IsEnabled,"actual appended file cannot be selected/opened");
            using(var prepared=Wait(editor.PrepareScopedOpenFileAsync(selection),"actual verified selected file open preparation"))
            {
                var path=Path.Combine(Root,"files",added.Id.ToString("N")+".pdf");
                Need(prepared is not null&&prepared.CurrentPath()==path,"actual native/current selected file verified route unavailable");
                bool denied=false;try{using var competing=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);}
                catch(IOException){denied=true;}
                Need(denied,"verified held lease allowed competing write");
            }
            CloseEditor(editor);editor=null;
            Need(after.SameImage(ReadCard(after.Cursor)),"reopen and normal Close changed native image");
            var end=RuntimeGuidLetterCreateUiChecks.Read(cs,dep,null);
            Need(end.Fixed.SequenceEqual(actual.Fixed)&&end.Journal.Length==1&&
                RuntimeGuidLetterCreateUiChecks.SameJournal(end.Journal.Single(),journal)&&end.History==2&&end.Files==4&&
                end.Releases==0&&end.Sending==0&&FileHash(sourceHold)==SourceSha,"reopen/Open proof changed source or native receipt");
            ArchiveExact(added.Id);NativeExact(cs,dep,after,added.Id);
            Console.WriteLine("LETTER_APPEND_UI_RESULT real_picker_cancel_J0=true real_add_J1=true old_native_rows_exact=true exact_pdf_hash_size_pages=true normal_close_reopen=true actual_verified_open_preparation=true external_shell_launched=false release_send=false");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);Console.Error.Flush();
            // No implicit Save/Close/retry after an entered attempt; the
            // coordinator independently inspects native and physical outcome.
            if(entered)Environment.Exit(1);
            return 1;
        }
        finally{routeCurrent=false;EstimateUiSettings.CheckProfileDirectory=oldProfile;TableColumnMenu.TestProfileDirectory=oldTableProfile;}
    }
}