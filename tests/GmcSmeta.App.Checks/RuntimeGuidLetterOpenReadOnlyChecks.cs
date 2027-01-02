using System.IO;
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

// Read-only live GUID card and routed refused Open actions. The real accepted
// path is verified through the same shared owner/card/path/hash components up
// to the shell dispatch, which has no injectable seam. Never launch a viewer.
internal static class RuntimeGuidLetterOpenReadOnlyChecks
{
    internal const string Database="GmcSmetaPilot_Test_Dot_LetterGuidOpen_20261225";
    internal static readonly Guid DatabaseId=Guid.Parse("bbf24f09-929d-4b69-9d43-c8cc0386e933");
    private const string ArchiveRoot=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidOpen-archive";
    internal const string ReviewDatabase="GmcSmetaPilot_Test_Dot_LetterGuidAttachmentReview_20261226";
    internal static readonly Guid ReviewDatabaseId=Guid.Parse("767aae8a-c736-430c-ad96-31bf9ef0fad0");
    private const string ReviewArchiveRoot=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidAttachmentReview-archive";
    internal static bool AttachmentReview=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_ATTACHMENT_REVIEW")=="1";
    internal const string MultiDatabase="GmcSmetaPilot_Test_Dot_LetterGuidAttachmentMulti_20261226";
    internal static readonly Guid MultiDatabaseId=Guid.Parse("ede6fb20-2452-4dca-ad87-f83178c71ac1");
    private const string MultiArchiveRoot=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidAttachmentMulti-archive";
    internal static bool AttachmentMulti=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_ATTACHMENT_MULTI")=="1";
    internal const string MixedDatabase="GmcSmetaPilot_Test_Dot_LetterGuidAttachmentMixedHistory_20261228";
    internal static readonly Guid MixedDatabaseId=Guid.Parse("8d7f8f4e-06f9-4a2f-b02a-3861b19929d2");
    private const string MixedArchiveRoot=@"C:\Users\user\GMC_S01_Dot_20261225\letterguidAttachmentMixed2812c-archive";
    internal static bool AttachmentMixed=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_ATTACHMENT_MIXED")=="1";
    internal const string ManualFileDatabase="GmcSmetaPilot_Test_Dot_LetterGuidManualFileHistory_20261228";
    internal static readonly Guid ManualFileDatabaseId=Guid.Parse("60a1603e-9ada-42f0-944b-629593f88b43");
    internal const string ManualFileArchiveRoot=@"D:\GMC-S01-Dot-Cache-20261226\letter-manual-file-fixture-2812t\archive";
    internal static bool AttachmentManualFile=>Environment.GetEnvironmentVariable("GMC_INPUT_GUID_LETTER_ATTACHMENT_MANUAL_FILE")=="1";
    internal static bool ExistingArchiveFixture=>AttachmentReview||AttachmentMulti||AttachmentMixed||AttachmentManualFile;
    internal static string SelectedSeedDatabase=>AttachmentManualFile?ManualFileDatabase:AttachmentMixed?MixedDatabase:AttachmentMulti?MultiDatabase:AttachmentReview?ReviewDatabase:Database;
    internal static Guid SelectedSeedDatabaseId=>AttachmentManualFile?ManualFileDatabaseId:AttachmentMixed?MixedDatabaseId:AttachmentMulti?MultiDatabaseId:AttachmentReview?ReviewDatabaseId:DatabaseId;
    private static readonly Guid LetterId=Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9100");
    private static readonly Guid[] Files=[Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9101"),
        Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9102"),Guid.Parse("d018d01a-a3c1-4d85-9e10-033d8b8b9103")];
    internal static readonly string[] ExpectedHashes=["8d949d928f0778d86df66b3c2578c6671b6eaa51608143f1b3d534ab58f98c30",
        "de12f73e8eb422d343f8554147dc57aad22b05c8990cfdbaa3e476ab8388cd61",
        "c79502014c17de507cc229e123c0b3b16548dd47221ae07c09f79d0609ac4377"];
    private static readonly byte[] ABytes=Encoding.UTF8.GetBytes("%PDF-1.4\n% scoped attachment check\n");
    private static readonly byte[] BChangedBytes=Encoding.UTF8.GetBytes("%PDF-1.4\n% changed B\n");
    private const int Owner=4,Document=4;
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("GUID_LETTER_OPEN_READONLY: "+why);}
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)
        ??throw new InvalidOperationException("Missing "+name);
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string Json(LetterDocument document)=>JsonSerializer.Serialize(document,LettersRules.Json);
    private static bool Busy(LetterEditorWindow editor)=>(bool)typeof(LetterEditorWindow).GetField("_busy",Private)!.GetValue(editor)!;
    private static long Attempt(LetterEditorWindow editor)=>(long)typeof(LetterEditorWindow).GetField("_numberRequest",Private)!.GetValue(editor)!;
    private static T AwaitResult<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static void Refuse<T>(Action action,string why) where T:Exception
    {try{action();}catch(T){return;}throw new InvalidOperationException(why);}
    private static long JournalCount(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn);
        return Convert.ToInt64(cmd.ExecuteScalar(),System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static int Run()
    {
        LetterEditorWindow? editor=null;bool closed=false,routeCurrent=true;
        string? originalRoot=Environment.GetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT");
        try
        {
            // Exact local DB identity and actual installed gen2 runtime; the
            // deployment/epoch are generated by the installer after the
            // pre-runtime seed and are verified by the real native lease.
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId&&
                originalRoot==ArchiveRoot&&Hash(ABytes)==ExpectedHashes[0]&&Hash(BChangedBytes)!=ExpectedHashes[1],
                "exact fresh synthetic archive/database required");
            string cs=Env("GMC_SMETA_SQL_CONNECTION"),deployment=Env("GMC_COST_DEPLOYMENT");
            Guid epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            Need(Guid.TryParseExact(deployment,"N",out _)&&epoch!=Guid.Empty,"installed runtime identities required");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            string root=LettersArchive.RequireExistingOpenRoot(ArchiveRoot);
            Need(root==ArchiveRoot&&LettersWindow.ExistingArchiveRoot()==root&&!Directory.Exists(Path.Combine(root,"exports")),
                "synthetic canonical existing-only archive root required");
            string ExactPath(Guid id)=>Path.Combine(root,"files",id.ToString("N")+".pdf");
            var aPath=ExactPath(Files[0]);var bPath=ExactPath(Files[1]);var cPath=ExactPath(Files[2]);
            Need(GmcSmeta.Core.Isolation.IsolatedProfile.RequireUnredirectedProfilePath(root,aPath)==aPath&&
                GmcSmeta.Core.Isolation.IsolatedProfile.RequireUnredirectedProfilePath(root,bPath)==bPath&&
                File.ReadAllBytes(aPath).SequenceEqual(ABytes)&&File.ReadAllBytes(bPath).SequenceEqual(BChangedBytes)&&!File.Exists(cPath),
                "exact synthetic A, deliberately modified B, and absent C required");

            using var lease=AwaitResult(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                cs,deployment,epoch,default,SqlRuntimeSecurity.GuidContractVersion),"actual gen2 runtime startup");
            Need(SqlRuntimeAdmission.GuidReaderReady&&lease.Cursor.ProtocolEpoch==epoch&&
                lease.Objects.Any(o=>o.Id==Owner&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==Owner&&d.Kind=="main"&&!d.IsStage&&!d.StageRest),"exact active bound native owner");
            SqlServerLetters.DraftBasis ReadCard(SqlWriteFeedCursor floor)
            {
                var headers=AwaitResult(SqlServerLetters.ObjectHeadersAsync(cs,lease.Nonce,floor,Owner,default,Document),"native letter header");
                Need(!headers.More&&headers.Headers.Count==1&&headers.Headers[0].Key?.LetterId==LetterId,"unexpected synthetic archive contents");
                var card=AwaitResult(SqlServerLetters.ObjectLetterCardAsync(cs,lease.Nonce,headers.Cursor,headers.Headers[0],default),"native letter card");
                var basis=card.Draft??throw new InvalidOperationException("Actual native draft is read-only");
                Need(basis.FileMetadataReady&&basis.Key.BoundObject==Owner&&basis.Key.BoundContract==Document&&
                    basis.Cursor.IsCompletedContinuationOf(floor)&&basis.Cursor.ProtocolEpoch==epoch,"exact bound GUID attachment proof missing");
                return basis;
            }
            var basis=ReadCard(lease.Cursor);var seed=basis.Document();
            Need(basis.Key.Revision==1&&basis.History.Count==1&&seed.Id==LetterId&&seed.Revision==1&&seed.Sent is null&&
                seed.Number=="S01-GUID-OPEN-25122026"&&seed.Subject=="S01 synthetic open only"&&JournalCount(cs,lease.Nonce)==0&&
                seed.Files.Select(f=>f.Id).SequenceEqual(Files)&&seed.Files.Select(f=>f.Sha256).SequenceEqual(ExpectedHashes)&&
                seed.Files.Select(f=>f.Title).SequenceEqual(["  A  ","B","C"])&&seed.Files.Select(f=>f.Pages).SequenceEqual([1,2,3])&&
                seed.Files.Select(f=>f.Included).SequenceEqual([true,false,true])&&
                seed.Files.All(f=>LettersArchive.IsCanonicalOpenAttachment(f)&&f.Kind=="Приложение"),"not the exact unedited Open fixture");
            void Unchanged(string phase)
            {
                Need(JournalCount(cs,lease.Nonce)==0&&basis.SameImage(ReadCard(basis.Cursor)),"read-only action changed raw native card/history/journal: "+phase);
            }

            editor=LetterEditorWindow.EditScopedDraft(basis,LettersPdf.SnapshotBodyText(seed.Body),cs,new OrderedWriteGate(),
                ()=>routeCurrent&&!closed&&SqlRuntimeAdmission.GuidReaderReady);
            editor.Closed+=(_,_)=>{closed=true;routeCurrent=false;};
            editor.Show();Program.PumpUntil(()=>editor.IsLoaded&&editor.IsVisible,"actual bound WPF editor");
            ((TabControl)editor.FindName("LetterTabs")).SelectedIndex=2;
            var grid=(DataGrid)editor.FindName("FilesGrid");var open=(Button)editor.FindName("FileOpenButton");
            Program.PumpUntil(()=>grid.IsVisible&&grid.Items.Count==3,"actual existing Files tab loaded");
            Need(grid.IsEnabled&&grid.IsReadOnly&&!grid.CanUserSortColumns&&grid.Items.OfType<LetterAttachment>().Select(f=>f.Id).SequenceEqual(Files)&&
                ((Button)editor.FindName("FileAddButton")).Visibility==Visibility.Collapsed,"actual scoped files selector/blocked Add");
            LetterAttachment Select(Guid id,bool enabled)
            {
                var file=grid.Items.OfType<LetterAttachment>().Single(f=>f.Id==id);
                grid.SelectedItem=file;grid.UpdateLayout();
                Need(ReferenceEquals(grid.SelectedItem,file)&&open.IsVisible&&open.Visibility==Visibility.Visible&&open.IsEnabled==enabled,
                    "actual Open button state for selected native GUID "+id);
                return file;
            }

            var selectedA=Select(Files[0],true);
            VerifyHeldOpen(grid,open,basis,selectedA,root,aPath,ReadCard);
            Unchanged("valid native card + accepted read seam, no shell");
            Console.WriteLine("GUID_LETTER_OPEN_VALID actual_card=true actual_selection=true held_hash_lease=true stale_file_snapshot_refused=true external_shell_launched=false");
            VerifyRetiredOwner(editor,open,value=>routeCurrent=value,Unchanged);

            // Existing canonical B is deliberately known to have the wrong
            // bytes; the actual routed Open must show the exact hash rejection.
            var selectedB=Select(Files[1],true);
            using(var changedGuard=File.OpenRead(bPath))
            {
                // Pin the reviewed wrong bytes read-only throughout the real
                // rejected click; the file cannot become a valid shell target.
                Need(selectedB.Sha256==ExpectedHashes[1]&&
                    Convert.ToHexString(SHA256.HashData(changedGuard)).ToLowerInvariant()==Hash(BChangedBytes)&&
                    Hash(BChangedBytes)!=selectedB.Sha256,"changed B proof lost");
                ClickWarning(editor,open,"Контрольная сумма вложения не совпадает: B");
            }
            Unchanged("hash refusal click");
            Console.WriteLine("GUID_LETTER_OPEN_CHANGED_DIGEST routed_click=true exact_warning=true journal_delta=0");

            // No fabricated click on a disabled real control. C's native
            // canonical path has no original, so the actual selection is inert.
            var selectedC=Select(Files[2],false);
            Need(!LettersArchive.HasExistingOpenAttachment(root,selectedC)&&!File.Exists(cPath),"missing original was offered by FileOpen");
            Unchanged("missing selection");
            Console.WriteLine("GUID_LETTER_OPEN_MISSING actual_selection=true open_disabled=true journal_delta=0");

            // Change only this process's test root to a forbidden alias after
            // a valid selection. Actual stale enabled button must refuse it
            // before launching anything; no user preferences are persisted.
            Select(Files[0],true);
            Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",Path.Combine(root,"files",".."));
            Need(LettersWindow.ExistingArchiveRoot() is null&&open.IsEnabled,"expected stale displayed control for refused root alias");
            ClickWarning(editor,open,"Корень архива изменился. Выберите вложение заново.");
            Need(open.Visibility==Visibility.Collapsed&&!open.IsEnabled,"refused root did not retire Open capability");
            Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",root);
            Unchanged("redirected root click");
            Need(Json(editor.DraftInput())==basis.Raw,"read-only clicks changed the current draft");
            editor.Close();Program.PumpUntil(()=>closed,"normal unchanged editor close");
            Unchanged("normal close");
            Need(File.ReadAllBytes(aPath).SequenceEqual(ABytes)&&File.ReadAllBytes(bPath).SequenceEqual(BChangedBytes)&&!File.Exists(cPath)&&
                !Directory.Exists(Path.Combine(root,"exports")),"read-only Open changed existing-only synthetic archive");
            Console.WriteLine("GUID_LETTER_OPEN_READONLY_RESULT valid_card_path_hash_lease=true stale_owner_routed_refused=true modified_digest_routed_refused=true missing_disabled=true redirected_root_routed_refused=true exact_native_raw_history_unchanged=true journal_delta=0 external_shell_launched=false");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            Environment.SetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT",originalRoot);
            routeCurrent=false;
            if(editor is not null&&!closed)
            {
                // Failure cleanup only, never save or replay a write.
                typeof(LetterEditorWindow).GetField("_closeApproved",Private)!.SetValue(editor,true);
                if(!Busy(editor))editor.Close();
            }
        }
    }

    // Shared actual selected native card/path/hash lease, stopping before
    // shell dispatch. Both fixtures use the same validated synthetic bytes.
    private static void VerifyHeldOpen(DataGrid grid,Button open,SqlServerLetters.DraftBasis basis,LetterAttachment selectedA,
        string root,string aPath,Func<SqlWriteFeedCursor,SqlServerLetters.DraftBasis> readCard)
    {
        var original=LetterEditorWindow.ConfirmScopedOpenFile(basis,basis,selectedA);
        using(var verified=LettersArchive.OpenExistingVerifiedAttachment(root,original))
        {
            var fresh=readCard(basis.Cursor);
            var exact=LetterEditorWindow.ConfirmScopedOpenFile(basis,fresh,selectedA);
            Need(verified.RequireCurrent(root,exact)==aPath&&ReferenceEquals(grid.SelectedItem,selectedA)&&open.IsEnabled,
                "actual current native file/selected WPF row/held verified path mismatch");
            // No bytes are written; competing write handle must be refused.
            Refuse<IOException>(()=>{using var denied=File.Open(aPath,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);},
                "the live verified attachment lease allowed a competing write handle");
            var stale=new LetterAttachment{Id=selectedA.Id,Title=selectedA.Title,Kind=selectedA.Kind,Path=selectedA.Path,
                Pages=selectedA.Pages,Sha256=ExpectedHashes[1],Included=selectedA.Included};
            Refuse<SqlWriteDependencyException>(()=>LetterEditorWindow.ConfirmScopedOpenFile(basis,fresh,stale),
                "stale selected native attachment digest was accepted");
        }
        Need(File.ReadAllBytes(aPath).SequenceEqual(ABytes),"valid read lease changed original bytes");
    }

    private static void VerifyRetiredOwner(LetterEditorWindow editor,Button open,Action<bool> routeCurrent,Action<string> unchanged)
    {
        // Actual stale enabled button must stop before any file/shell dispatch.
        long beforeAttempt=Attempt(editor);routeCurrent(false);
        Need(open.IsEnabled,"expected stale displayed Open button");
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.PumpUntil(()=>!Busy(editor),"retired parent owner read-only click");
        Need(Attempt(editor)==beforeAttempt+1,"actual stale-owner Open handler did not run exactly once");
        unchanged("retired owner click");routeCurrent(true);
        Console.WriteLine("GUID_LETTER_OPEN_STALE_OWNER routed_click=true refused=true journal_delta=0");
    }

    // Only the separately pinned review copy and newly created private QA
    // root. No production path, no directory creation or external launch.
    internal static string RequireReviewArchive()
    {
        string archive=AttachmentManualFile?ManualFileArchiveRoot:AttachmentMixed?MixedArchiveRoot:AttachmentMulti?MultiArchiveRoot:ReviewArchiveRoot;
        Need(new[]{AttachmentReview,AttachmentMulti,AttachmentMixed,AttachmentManualFile}.Count(x=>x)==1&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==SelectedSeedDatabaseId&&
            Environment.GetEnvironmentVariable("GMC_SMETA_LETTERS_ROOT")==archive,"exact attachment review fixture required");
        string root=LettersArchive.RequireExistingOpenRoot(archive);
        Need(root==archive&&LettersWindow.ExistingArchiveRoot()==root&&!Directory.Exists(Path.Combine(root,"exports")),
            "exact canonical review archive required");
        string PathFor(Guid id)=>Path.Combine(root,"files",id.ToString("N")+".pdf");
        var a=PathFor(Files[0]);var b=PathFor(Files[1]);
        Need(GmcSmeta.Core.Isolation.IsolatedProfile.RequireUnredirectedProfilePath(root,a)==a&&
            GmcSmeta.Core.Isolation.IsolatedProfile.RequireUnredirectedProfilePath(root,b)==b&&
            Hash(ABytes)==ExpectedHashes[0]&&Hash(BChangedBytes)!=ExpectedHashes[1]&&
            File.ReadAllBytes(a).SequenceEqual(ABytes)&&File.ReadAllBytes(b).SequenceEqual(BChangedBytes)&&!File.Exists(PathFor(Files[2])),
            "review synthetic A/B/C archive changed");
        return root;
    }
    internal static void VerifyRestoredReviewOpen(LetterEditorWindow editor,SqlServerLetters.DraftBasis basis,
        Func<SqlWriteFeedCursor,SqlServerLetters.DraftBasis> readCard,Action<bool> ownerCurrent,Action<string> unchanged)
    {
        var root=RequireReviewArchive();var grid=(DataGrid)editor.FindName("FilesGrid");var open=(Button)editor.FindName("FileOpenButton");
        var selected=grid.Items.OfType<LetterAttachment>().Single(f=>f.Id==Files[0]);
        grid.SelectedItem=selected;grid.UpdateLayout();
        int revision=AttachmentManualFile||AttachmentMixed?13:AttachmentMulti?9:5;
        Need(basis.Key.LetterId==LetterId&&basis.Key.Revision==revision&&basis.History.Count==revision&&
            selected.Title=="  A  "&&selected.Sha256==ExpectedHashes[0]&&ReferenceEquals(grid.SelectedItem,selected)&&open.IsVisible&&open.IsEnabled,
            "actual restored native A selection/Open capability missing");
        VerifyHeldOpen(grid,open,basis,selected,root,Path.Combine(root,"files",Files[0].ToString("N")+".pdf"),readCard);
        unchanged("restored valid native Open seam, no shell");
        VerifyRetiredOwner(editor,open,ownerCurrent,unchanged);
        RequireReviewArchive();
        Console.WriteLine("GUID_LETTER_ATTACHMENT_REVIEW_OPEN restored_title=true exact_card=true held_hash_path=true stale_owner_routed_refused=true external_shell_launched=false journal_delta=0");
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    // RunAsync uses StyledMessageBox: the exact themed WPF notification is
    // owned by this editor. Answer ONLY its exact title, message and single
    // default Cyrillic ОК button. No generic/native dialog dismissal, OS
    // interaction, key injection or external shell handler.
    private static void ClickWarning(LetterEditorWindow editor,Button button,string expected)
    {
        Need(button.IsVisible&&button.IsEnabled&&!Busy(editor),"actual Open action was not available at refusal start");
        bool seen=false;long before=Attempt(editor);int completed=0;
        // A wrong/unrelated dialog is never answered. If the nested modal
        // loop cannot finish, exit only this isolated READ-ONLY test process
        // instead of hanging the coordinator or dismissing another prompt.
        using var watchdog=new System.Threading.Timer(_=>
        {
            if(Interlocked.CompareExchange(ref completed,1,0)!=0)return;
            Console.Error.WriteLine("GUID_LETTER_OPEN_READONLY: exact owned warning timed out; no unrelated dialog dismissed; no retry");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(30),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialogs=Application.Current.Windows.OfType<Window>().Where(w=>
                w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,editor)&&w.Title=="Письмо").ToArray();
            if(dialogs.Length!=1)return;
            var dialog=dialogs[0];
            if(!Visuals<TextBlock>(dialog).Any(label=>label.Text==expected))return;
            var buttons=Visuals<Button>(dialog).Where(b=>b.IsVisible).ToArray();
            if(buttons is not [var ok]||!ok.IsDefault||!ok.IsEnabled||!Equals(ok.Content,"ОК"))return;
            seen=true;timer.Stop();ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        timer.Start();
        try
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>seen&&!Busy(editor)||Attempt(editor)>before&&!Busy(editor),"actual owned Open refusal warning");
            Need(seen&&Attempt(editor)==before+1,"exact actual Open warning was not observed");
        }
        finally{Interlocked.Exchange(ref completed,1);timer.Stop();}
    }
}
