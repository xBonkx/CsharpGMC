using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using HeaderCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.App.Checks;

// Read-only standard supplied-A legal-card continuation to the real folder
// and tag dialog. All native identity/property comparison happens in memory;
// the alternative folder string/tag are local drafts cancelled without Save.
internal static class RuntimeFinalQaLegalFolderTagCancelChecks
{
    private const int ObjectId=4,DocumentId=4;
    private const long LegalId=2,CompanyId=2;
    private const string ExpectedTagDigest="C9B32E1A78C1803679C6C172B9A61091F989549AED6203F88882A81939C75F3F";
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_LEGAL_FOLDER_TAG_CANCEL: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();
    private static string Sha(string? v)=>v is null?"NULL":Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(v)));
    private static string TagDigest(HeaderCommand.DialogBasis basis)=>Sha(string.Join("\n",basis.Tags.Select(t=>
        (t.Id?.ToString(CultureInfo.InvariantCulture)??"")+"|"+Sha(t.Key)+"|"+Sha(t.Name)+"|"+Sha(t.Rules))));
    private static bool SameHeader(HeaderCommand.DialogBasis a,HeaderCommand.DialogBasis b)=>a.Id==b.Id&&
        a.Cursor.IsSameCompletedCheckpoint(b.Cursor)&&a.Values.SequenceEqual(b.Values)&&a.Tags.SequenceEqual(b.Tags);
    private static bool SameCard(SqlServerWorkspace.AgreementCardSnapshot a,SqlServerWorkspace.AgreementCardSnapshot b)=>
        a.Properties==b.Properties&&a.Print==b.Print&&a.Agreement==b.Agreement&&a.Contractor==b.Contractor&&
        a.LegalEnabled==b.LegalEnabled&&a.RequiresLegalSelection==b.RequiresLegalSelection&&
        Equals(a.SelectedLegal,b.SelectedLegal)&&a.LegalCards.SequenceEqual(b.LegalCards)&&
        a.LegalCompanies.SequenceEqual(b.LegalCompanies)&&a.Documents.SequenceEqual(b.Documents)&&
        a.SignedLegalFiles.SequenceEqual(b.SignedLegalFiles)&&a.SignedLegalPdf==b.SignedLegalPdf&&a.Tags.SequenceEqual(b.Tags)&&
        a.ScopedCursor?.IsSameCompletedCheckpoint(b.ScopedCursor)==true;
    private sealed record NativeBasis(SqlServerWorkspace.AgreementCardSnapshot Legal,HeaderCommand.DialogBasis Header);
    private static NativeBasis Native(string cs,string nonce,SqlWriteFeedCursor floor)
    {
        var legal=Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(cs,nonce,ObjectId,displayed:floor));
        Need(legal.LegalEnabled&&!legal.RequiresLegalSelection&&legal.LegalCards.Count==1&&
            legal.SelectedLegal is {Id:LegalId,ObjectId:ObjectId,CompanyId:CompanyId}&&
            legal.ScopedCursor?.IsSameCompletedCheckpoint(floor)==true&&
            legal.Documents.SingleOrDefault(r=>r.Document.Id==DocumentId) is {Document.Locked:true,CanEdit:false,CanEditOwnedApplication:false} row&&
            row.Document.ObjectId==ObjectId&&row.Document.CompanyId==CompanyId&&
            row.Document.LegalIdentity is {AgreementId:LegalId,ActiveCard:true},"wrong exact sole legal/locked application baseline");
        var header=Await(HeaderCommand.CaptureDialogAsync(cs,nonce,ObjectId,displayed:legal.ScopedCursor,requireUnambiguousLegalCard:true));
        Need(header.Id==ObjectId&&header.Cursor.IsSameCompletedCheckpoint(floor)&&header.Values.Count==6&&
            header.Values[3]==""&&header.Values[5]==""&&header.Tags.Count==4&&
            header.Tags.Select(t=>t.Id).SequenceEqual(new long?[]{null,1,3,2})&&header.Tags[0].Key==""&&
            TagDigest(header)==ExpectedTagDigest&&header.Display==legal.Properties,
            "exact native folder/tag owner and choice evidence differs");
        return new(legal,header);
    }
    private static void Click(Button b)
    {
        Need(b.IsVisible&&b.IsEnabled,"real legal folder/tag action unavailable");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private static void Cancel(ObjectDialog window)
    {
        var cancel=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(window).Single(b=>b.IsCancel);
        Need(cancel.IsVisible&&cancel.IsEnabled,"actual folder/tag Cancel unavailable");
        ((IInvokeProvider)new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;var nonce=lease.Nonce;
            Need(nonce=="f760f0006bf9444e812ea1c1b722ccd9"&&lease.Cursor.ProtocolEpoch==Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f")&&!lease.Cursor.IsPartial,
                "exact supplied A runtime deployment/epoch differs");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce);
            Need(journal==0,"supplied read-only A journal no longer pristine");
            var expected=Native(cs,nonce,lease.Cursor);
            Console.WriteLine("FINAL_QA_LEGAL_FOLDER_TAG_BASELINE object=4 agreement=2 company=2 locked_document=4 folder_empty=true form_empty=true tag_choices=4 digest_exact=true journal=0");
            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-legal-folder-tag-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native folder/tag shell");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");
            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(shell,"NavigationTree");var node=RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items)
                .Single(n=>n.Tag is ObjectRow {Id:ObjectId,Archived:false});node.IsSelected=true;
            var host=Named<ContentControl>(shell,"PageHost");var cardPage=Named<FrameworkElement>(shell,"ObjectPage");
            var entry=Named<Button>(shell,"ObjectPropertiesButton");
            Program.PumpUntil(()=>ReferenceEquals(host.Content,cardPage)&&F<ObjectRow?>(shell,"_selectedObject") is {Id:ObjectId,Archived:false}&&
                F<int?>(shell,"_displayedObjectId")==ObjectId&&!F<bool>(shell,"_objectCardTransitionPending")&&
                entry.IsLoaded&&entry.IsVisible&&entry.IsEnabled,"actual object4 legal properties button ready");
            Need(node.IsSelected,"actual object4 card selection lost");
            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_LEGAL_FOLDER_TAG_CANCEL timeout in isolated read-only check");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(145),Timeout.InfiniteTimeSpan);
            Exception? failure=null;Window? legalWindow=null;ObjectDialog? folderWindow=null;
            bool legalClosed=false,folderClosed=false;var phase=0;var watch=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                if(phase==0)
                {
                    var modal=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==shell&&w.Content is AgreementCardView);
                    if(modal?.Content is not AgreementCardView page||!page.IsLoaded)return;
                    try
                    {
                        if(legalWindow is null){legalWindow=modal;modal.Closed+=(_,_)=>legalClosed=true;}
                        Need(ReferenceEquals(legalWindow,modal),"unexpected replacement legal modal");
                        if(F<bool>(page,"_loadingCard")||F<SqlServerWorkspace.AgreementCardSnapshot?>(page,"_snapshot") is not { } actual)return;
                        Need(SameCard(actual,expected.Legal)&&!F<bool>(page,"_saving")&&
                            Equals(Named<ComboBox>(page,"LegalSelector").SelectedValue,LegalId)&&
                            Named<TextBox>(page,"NameBox").IsReadOnly&&Named<TextBox>(page,"FolderBox").IsReadOnly&&
                            !Named<ComboBox>(page,"TagBox").IsEnabled,"actual legal card owner/readonly object fields differ");
                        var action=Named<Button>(page,"EditObjectFolderTagButton");
                        Console.WriteLine($"FINAL_QA_LEGAL_FOLDER_TAG_CARD exact_legal=true locked_application=true folder_readonly_on_legal_card=true continuation_visible={action.IsVisible} continuation_enabled={action.IsEnabled} dispatcher_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=1;watch.Restart();Click(action);return;
                    }
                    catch(Exception ex){failure=ex;timer.Stop();modal.Close();return;}
                }
                if(phase!=1)return;
                var dialog=Application.Current.Windows.OfType<ObjectDialog>().SingleOrDefault(w=>w.Owner==shell&&w.IsLoaded);
                if(dialog is null)return;
                try
                {
                    Need(legalClosed&&legalWindow is not null&&!legalWindow.IsVisible&&F<bool>(shell,"_objectHeaderBusy")&&
                        dialog.Title=="\u041f\u0430\u043f\u043a\u0430 \u0438 \u0442\u0435\u0433 \u043e\u0431\u044a\u0435\u043a\u0442\u0430","folder/tag continuation did not close the exact legal modal or wrong mode");
                    if(folderWindow is null){folderWindow=dialog;dialog.Closed+=(_,_)=>folderClosed=true;}
                    Need(ReferenceEquals(folderWindow,dialog),"unexpected replacement folder/tag modal");
                    var native=expected.Header.Display;
                    foreach(var (name,value) in new[]{("NameInput",native.Name),("CustomerInput",native.Customer),("AddressInput",native.Address),("NoteInput",native.Note)})
                    {
                        var field=Named<TextBox>(dialog,name);
                        Need(field.IsReadOnly&&field.Text==value,"protected native object field not exact/read-only: "+name);
                    }
                    var folder=Named<TextBox>(dialog,"FolderInput");var tag=Named<ComboBox>(dialog,"TagInput");
                    Need(folder.Text==native.Folder&&!folder.IsReadOnly&&folder.IsEnabled&&tag.IsEnabled&&
                        Equals(tag.SelectedValue,native.Form)&&tag.Items.OfType<ObjectTag>().SequenceEqual(expected.Header.DisplayTags)&&
                        Named<Button>(dialog,"SaveButton").IsEnabled&&dialog.Values is null,"actual folder/tag editing permissions or exact choices differ");
                    // A plain local draft text string only: never probe, create,
                    // browse, move or open the path, and never invoke Save.
                    var draft=Path.Combine(Path.GetTempPath(),"gmc-finalqa-cancel-folder-"+Guid.NewGuid().ToString("N"));
                    folder.Text=draft;tag.SelectedIndex=1; // actual existing distinct native tag choice
                    Need(folder.Text==draft&&draft!=native.Folder&&Equals(tag.SelectedValue,expected.Header.DisplayTags[1].Key)&&
                        !Equals(tag.SelectedValue,native.Form)&&dialog.Values is null,"actual local folder/tag draft selection not retained before Cancel");
                    Console.WriteLine($"FINAL_QA_LEGAL_FOLDER_TAG_MODAL exact_previous_values=true protected_fields=4 editable_fields=2 real_draft_folder=true real_alternative_tag=true no_browse_save_or_probe=true dispatcher_ms={watch.Elapsed.TotalMilliseconds:F2}");
                    phase=2;timer.Stop();Cancel(dialog);
                }
                catch(Exception ex){failure=ex;timer.Stop();dialog.Close();}
            };
            timer.Start();
            try
            {
                Click(entry);
                Program.PumpUntil(()=>failure is not null||phase==2&&folderClosed&&!F<bool>(shell,"_objectHeaderBusy"),"actual legal-to-folder/tag continuation and Cancel");
            }
            finally{timer.Stop();}
            if(failure is not null)throw failure;
            Need(phase==2&&legalClosed&&folderClosed&&folderWindow is {Values:null}&&!folderWindow.IsVisible&&
                F<object?>(shell,"_objectHeaderPending") is null&&F<ICollection>(shell,"_objectHeaderUndo").Count==0&&F<ICollection>(shell,"_objectHeaderRedo").Count==0&&
                ReferenceEquals(host.Content,cardPage)&&F<ObjectRow?>(shell,"_selectedObject") is {Id:ObjectId}&&F<int?>(shell,"_displayedObjectId")==ObjectId,
                "actual Cancel did not restore original card or left pending/history/native result");
            var after=Native(cs,nonce,expected.Header.Cursor);
            Need(SameHeader(after.Header,expected.Header)&&SameCard(after.Legal,expected.Legal)&&
                RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal&&!File.Exists(guard.ReportPath),
                "cancelled local folder/tag draft changed exact native legal/object state or journal");
            Console.WriteLine("FINAL_QA_LEGAL_FOLDER_TAG_CANCEL_RESULT actual_legal_card_button=true actual_folder_tag_continuation=true exact_native_owner_4=true protected_fields_4=true editable_folder_tag_2=true changed_local_draft_cancelled=true native_values_tags_legal_unchanged=true clean_current_card=true undo_redo_pending_false=true journal=0->0 meta_rev=0 browse_path_file_or_writer=false personal_values_logged=false timing=dispatcher_sample");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name+": "+(ex.Message.StartsWith("FINAL_QA_LEGAL_FOLDER_TAG_CANCEL:",StringComparison.Ordinal)||ex is TimeoutException?ex.Message:"read-only check failed"));
            Console.Error.WriteLine(ex.StackTrace);return 1;
        }
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
