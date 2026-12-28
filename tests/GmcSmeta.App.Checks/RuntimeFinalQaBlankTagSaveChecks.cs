using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native read-only A: actual customer tags menu, blank local New draft.
// Only the proven invalid old blank Save is invoked; valid draft Save
// never is. The actual owned StyledMessageBox WPF controls dismiss the
// validation error and discard only unsubmitted in-memory changes.
internal static class RuntimeFinalQaBlankTagSaveChecks
{
    private const long Tag=1;
    private const string MenuCaption="\u0422\u0435\u0433\u0438 \u0437\u0430\u043a\u0430\u0437\u0447\u0438\u043a\u043e\u0432 (\u043f\u0440\u0430\u0432\u0438\u043b\u0430)\u2026";
    private const string FormCaption="\u0422\u0435\u0433\u0438 \u0437\u0430\u043a\u0430\u0437\u0447\u0438\u043a\u043e\u0432";
    private const string ErrorCaption="\u0421\u043e\u0445\u0440\u0430\u043d\u0435\u043d\u0438\u0435 \u0442\u0435\u0433\u0430";
    private const string ErrorBody="\u041d\u0430\u0437\u0432\u0430\u043d\u0438\u0435 \u0442\u0435\u0433\u0430 \u043e\u0431\u044f\u0437\u0430\u0442\u0435\u043b\u044c\u043d\u043e (\u0434\u043e 120 \u0441\u0438\u043c\u0432\u043e\u043b\u043e\u0432); \u043f\u0440\u0438\u043c\u0435\u0447\u0430\u043d\u0438\u0435 \u2014 \u0434\u043e 16000.\n\u0417\u0430\u043f\u0438\u0441\u044c \u043d\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u0430. \u041f\u0435\u0440\u0435\u0434 \u043f\u043e\u0432\u0442\u043e\u0440\u043e\u043c \u043e\u0431\u043d\u043e\u0432\u0438\u0442\u0435 \u0441\u043f\u0438\u0441\u043e\u043a \u0438 \u043f\u0440\u043e\u0432\u0435\u0440\u044c\u0442\u0435 \u0434\u0430\u043d\u043d\u044b\u0435.";
    private const string DiscardBody="\u0417\u0430\u043a\u0440\u044b\u0442\u044c \u0431\u0435\u0437 \u0441\u043e\u0445\u0440\u0430\u043d\u0435\u043d\u0438\u044f \u0438\u0437\u043c\u0435\u043d\u0435\u043d\u0438\u0439 \u0442\u0435\u0433\u0430?";
    private const string Ok="\u041e\u041a",Yes="\u0414\u0430",No="\u041d\u0435\u0442",Close="\u0417\u0430\u043a\u0440\u044b\u0442\u044c";

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_BLANK_TAG_SAVE: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private sealed record NativeRefs(SqlWriteFeedCursor Cursor,SqlServerWorkspaceReferenceWrites.TagValues[] Tags,
        (long Tag,long Id,string Form)[] Documents,(long Tag,long Id,string Form)[] Objects);
    private sealed record Native(SqlTagUpdateCommand.Snapshot Directory,NativeRefs References,long Journal);
    private static Native ReadNative(string connection,string nonce,SqlWriteFeedCursor floor)
    {
        var directory=Await(SqlTagUpdateCommand.CaptureOwnedSchema32Async(connection,nonce,displayed:floor));
        var refs=Await(SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,directory.Cursor);
            Need(cursor.IsSameCompletedCheckpoint(directory.Cursor)&&
                SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlTagUpdateCommand.FixtureKind),
                "native tag writer capability/current snapshot missing");
            var tags=directory.Rows.Select(t=>SqlServerWorkspaceReferenceWrites.ReadTagForWrite(conn,tx,t.Id,false,ct)).ToArray();
            Need(tags.SequenceEqual(directory.Rows.Select(SqlServerWorkspaceReferenceWrites.TagValues.FromDisplayed)),
                "native directory raw tag fields differ");
            // Only exact native references of the tags, never unrelated
            // customer/document/private payload. No write nor setup SQL.
            using var cmd=new SqlCommand("""
                SELECT t.id,c.id,c.form FROM dbo.tags t JOIN dbo.contracts c ON t.[key]=c.form
                    ORDER BY t.id,c.id;
                SELECT t.id,o.id,o.form FROM dbo.tags t JOIN dbo.objects o ON t.[key]=o.form
                    ORDER BY t.id,o.id;
                """,conn,tx);
            using var registration=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            (long Tag,long Id,string Form)[] Rows()
            {
                var values=new List<(long Tag,long Id,string Form)>();
                while(reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    Need(!reader.IsDBNull(2),"native tag reference form absent");
                    values.Add((Convert.ToInt64(reader.GetValue(0)),Convert.ToInt64(reader.GetValue(1)),reader.GetString(2)));
                }
                return values.ToArray();
            }
            var docs=Rows();Need(reader.NextResult(),"native object reference result absent");
            var objects=Rows();
            Need(!reader.NextResult()&&directory.Rows.All(t=>
                docs.LongCount(d=>d.Tag==t.Id)==t.Documents&&objects.LongCount(o=>o.Tag==t.Id)==t.Objects),
                "native reference membership differs from directory counts");
            return new NativeRefs(cursor,tags,docs,objects);
        },CancellationToken.None));
        Need(directory.Cursor.IsSameCompletedCheckpoint(floor)&&refs.Cursor.IsSameCompletedCheckpoint(floor),
            "native original checkpoint changed");
        return new(directory,refs,RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce));
    }
    private static void Preserve(Native original,Native actual)
    {
        Need(actual.Journal==0&&original.Journal==0&&actual.Directory.Cursor.IsSameCompletedCheckpoint(original.Directory.Cursor)&&
            actual.Directory.Rows.SequenceEqual(original.Directory.Rows)&&
            actual.References.Tags.SequenceEqual(original.References.Tags)&&
            actual.References.Documents.SequenceEqual(original.References.Documents)&&
            actual.References.Objects.SequenceEqual(original.References.Objects),
            "native tag rows/reference membership/journal changed");
    }

    private static void Click(Button button)
    {
        button.BringIntoView();
        Need(button.IsLoaded&&button.IsVisible&&button.IsEnabled&&PresentationSource.FromVisual(button) is not null,
            "actual current tag action unavailable");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Select(ListBox list,SqlServerWorkspaceNavigation.TagEntry row)
    {
        list.ScrollIntoView(row);list.UpdateLayout();
        Need(list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem {IsLoaded:true,IsVisible:true,IsEnabled:true},
            "actual tag row not mounted");
        var peer=UIElementAutomationPeer.CreatePeerForElement(list) as SelectorAutomationPeer??new ListBoxAutomationPeer(list);
        ((ISelectionItemProvider)new ListBoxItemAutomationPeer(row,peer).GetPattern(PatternInterface.SelectionItem)!).Select();
        Need(ReferenceEquals(list.SelectedItem,row),"actual selection did not choose exact native tag");
    }
    private static void Type(TextBox editor,string value)
    {
        Need(editor.IsLoaded&&editor.IsVisible&&editor.IsEnabled&&!editor.IsReadOnly,"actual local tag editor unavailable");
        ((IValueProvider)new TextBoxAutomationPeer(editor).GetPattern(PatternInterface.Value)!).SetValue(value);
        Need(editor.Text==value,"actual tag editor did not accept exact local text");
    }
    private static void NoPending(TagsWindow dialog)
    {
        Need(F<object?>(dialog,"_pendingTag") is null&&F<object?>(dialog,"_tagNoteUndo") is null&&
            !F<Button>(dialog,"_undoNoteButton").IsVisible,
            "invalid/local tag draft acquired native operation/history");
    }
    private static Button CloseAction(TagsWindow dialog)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog)
        .Single(b=>Equals(b.Content,Close));

    // The global MessageBox alias uses StyledMessageBox and creates an
    // owned WPF Window, not a Win32 #32770 dialog in the app. Respond only
    // to the exact expected body/actions on that actual window.
    internal static void ActWithPrompt(Window owner,Action action,string title,string body,string answer,string? defaultAnswer=null)
    {
        Window? observed=null;
        Exception? failure=null;
        var clock=Stopwatch.StartNew();
        using var watchdog=new System.Threading.Timer(_=>Stop("owned WPF validation/discard did not settle"),
            null,TimeSpan.FromSeconds(25),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            try
            {
                var candidates=Application.Current.Windows.OfType<Window>().Where(w=>ReferenceEquals(w.Owner,owner)&&
                    w.IsLoaded&&w.IsVisible).ToArray();
                if(candidates.Length==0)return;
                Need(candidates.Length==1&&candidates[0].GetType()==typeof(Window)&&candidates[0].Title==title,
                    "ambiguous/unexpected own WPF prompt; no response");
                var prompt=candidates[0];
                Need(observed is null||ReferenceEquals(observed,prompt),"own WPF prompt replaced");
                var texts=RuntimeArchivedAttachmentMenuChecks.Descendants<TextBlock>(prompt).ToArray();
                Need(texts.Any(t=>t.Text==title)&&texts.Any(t=>t.Text==body),"exact owned validation/discard body differs");
                var buttons=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(prompt).ToArray();
                Need(answer==Ok?buttons.Length==1&&Equals(buttons[0].Content,Ok):
                    buttons.Length==2&&buttons.Any(b=>Equals(b.Content,Yes))&&buttons.Any(b=>Equals(b.Content,No)),
                    "exact owned prompt action set differs");
                Need(defaultAnswer is null||buttons.Where(b=>b.IsDefault).Select(b=>b.Content).SequenceEqual(new object[]{defaultAnswer}),
                    "exact owned prompt default action differs");
                var response=buttons.Single(b=>Equals(b.Content,answer));
                observed=prompt;
                timer.Stop();
                Click(response);
            }
            catch(Exception ex)
            {
                failure=ex;
                timer.Stop();
                Stop("exact WPF prompt verification failed: "+ex.Message);
            }
        };
        timer.Start();
        try
        {
            action();
            Program.PumpUntil(()=>observed is not null&&!Application.Current.Windows.OfType<Window>()
                .Any(w=>ReferenceEquals(w,observed)), "exact actual owned WPF prompt dismissed");
            if(failure is not null)throw failure;
            Need(observed is not null&&clock.Elapsed<TimeSpan.FromSeconds(25),"exact owned response timed out");
        }
        finally{timer.Stop();}
    }
    private static void Stop(string reason)
    {
        Console.Error.WriteLine("FINAL_QA_BLANK_TAG_SAVE STOP: "+reason);
        Console.Error.Flush();
        Console.Out.Flush();
        Environment.Exit(3);
    }

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? shell=null;
        var step="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_BLANK_TAG_SAVE_EXPECT");
            Need(expectation is "old-invalidates" or "fixed-disables","explicit old/fixed expectation required");
            var old=expectation=="old-invalidates";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            var original=ReadNative(connection,nonce,lease.Cursor);
            var tag=original.Directory.Rows.Single(t=>t.Id==Tag);
            Need(original.Journal==0&&original.Directory.Rows.Count>=2&&tag.Documents==5&&tag.Objects==0,
                "exact supplied A native referenced tag/neighbor differs");
            Console.WriteLine($"FINAL_QA_BLANK_TAG_NATIVE rows={original.Directory.Rows.Count} tag={Tag} linked_documents=5 linked_objects=0 journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-blank-tag-save-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"exact supplied tag workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");

            var menu=(MenuItem)shell.FindName("MainMenuItem");menu.IsSubmenuOpen=true;
            var entry=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MenuCaption));
            Need(shell.IsLoaded&&shell.IsVisible&&menu.IsEnabled&&entry.IsEnabled&&
                ReferenceEquals(shell.FindName("MainMenuItem"),menu)&&
                menu.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),
                "actual current tag directory menu unavailable");

            var phase=0;
            TagsWindow? opened=null;
            Exception? error=null;
            SqlTagUpdateCommand.Snapshot? initialBasis=null;
            using var modalWatchdog=new System.Threading.Timer(_=>Stop("actual tag modal did not settle"),
                null,TimeSpan.FromSeconds(95),Timeout.InfiniteTimeSpan);
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                TagsWindow? dialog=null;
                try
                {
                    dialog=Application.Current.Windows.OfType<TagsWindow>().SingleOrDefault(w=>w.Owner==shell);
                    if(dialog is null||!dialog.IsLoaded)return;
                    Need(opened is null||ReferenceEquals(opened,dialog),"actual tag modal replaced");
                    opened=dialog;
                    Need(dialog.Title==FormCaption,"actual tag window title differs");
                    if(F<ReferenceWindowOperation>(dialog,"_operation").IsBusy||F<bool>(dialog,"_loading"))return;
                    NoPending(dialog);
                    var basis=F<SqlTagUpdateCommand.Snapshot?>(dialog,"_scopedBasis");
                    if(basis is null&&phase==0)return;
                    var rows=F<IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry>>(dialog,"_tags");
                    var list=F<ListBox>(dialog,"_list");
                    var save=F<Button>(dialog,"_saveButton");
                    var add=F<Button>(dialog,"_newButton");
                    var refresh=F<Button>(dialog,"_refreshButton");
                    var delete=F<Button>(dialog,"_deleteButton");
                    var name=F<TextBox>(dialog,"_name");
                    var note=F<TextBox>(dialog,"_note");
                    var rules=F<Dictionary<string,CheckBox>>(dialog,"_rules");
                    var live=F<Func<SqlWriteFeedCursor?>?>(dialog,"_liveTagCursor")?.Invoke();
                    Need(F<string?>(dialog,"_scopedNonce")==nonce&&live is {} current&&
                        current.IsSameCompletedCheckpoint(original.Directory.Cursor),
                        "exact native tags owner/cursor changed");
                    bool Published()=>basis is not null&&ReferenceEquals(basis.Rows,rows)&&ReferenceEquals(list.ItemsSource,rows)&&
                        basis.Cursor.IsSameCompletedCheckpoint(original.Directory.Cursor)&&
                        rows.SequenceEqual(original.Directory.Rows)&&list.Items.OfType<SqlServerWorkspaceNavigation.TagEntry>().SequenceEqual(rows);
                    if(phase==0)
                    {
                        Need(Published()&&list.IsEnabled&&add.IsEnabled&&refresh.IsEnabled,"actual tag list not ready");
                        initialBasis=basis;
                        Select(list,rows.Single(r=>r.Id==Tag));
                        phase=1;return;
                    }
                    if(phase==1)
                    {
                        Need(Published()&&ReferenceEquals(basis,initialBasis)&&
                            ReferenceEquals(list.SelectedItem,rows.Single(r=>r.Id==Tag))&&
                            F<long>(dialog,"_editingId")==Tag&&!F<bool>(dialog,"_dirty")&&add.IsEnabled,
                            "actual original referenced tag selection differs");
                        Click(add);
                        phase=2;return;
                    }
                    if(phase==3)
                    {
                        if(basis is null)return;
                        Need(Published()&&!ReferenceEquals(basis,initialBasis)&&list.IsEnabled&&add.IsEnabled&&refresh.IsEnabled&&
                            !F<bool>(dialog,"_dirty"),"actual Refresh did not restore exact authoritative tag list");
                        Console.WriteLine("FINAL_QA_BLANK_TAG_REFRESH actual_refresh=true exact_native_basis_restored=true");
                        phase=4;timer.Stop();Click(CloseAction(dialog));return;
                    }
                    Need(phase==2&&Published()&&ReferenceEquals(basis,initialBasis)&&
                        F<long>(dialog,"_editingId")==0&&list.SelectedItem is null&&!F<bool>(dialog,"_dirty")&&
                        name.Text==""&&note.Text==""&&rules.Values.All(c=>c.IsChecked==false)&&
                        !name.IsReadOnly&&!note.IsReadOnly&&add.IsEnabled&&!delete.IsEnabled&&refresh.IsEnabled,
                        "actual clean New-tag blank local draft differs");
                    if(old)
                    {
                        Need(save.IsEnabled,"baseline blank New-tag Save not enabled");
                        timer.Stop();
                        ActWithPrompt(dialog,()=>Click(save),ErrorCaption,ErrorBody,Ok);
                        Program.PumpUntil(()=>!F<ReferenceWindowOperation>(dialog,"_operation").IsBusy,
                            "blank tag validation settled");
                        NoPending(dialog);
                        Need(F<SqlTagUpdateCommand.Snapshot?>(dialog,"_scopedBasis") is null&&
                            ReferenceEquals(F<IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry>>(dialog,"_tags"),rows)&&
                            list.SelectedItem is null&&F<long>(dialog,"_editingId")==0&&name.Text==""&&note.Text==""&&
                            !F<bool>(dialog,"_dirty")&&!save.IsEnabled&&!add.IsEnabled&&!list.IsEnabled&&
                            name.IsReadOnly&&note.IsReadOnly&&refresh.IsEnabled,
                            "old invalid blank Save did not reproduce lost writable directory");
                        Console.WriteLine("FINAL_QA_BLANK_TAG_OLD blank_save_enabled=true actual_validation_error=true local_fields_unchanged=true basis_lost=true list_enabled=false new_enabled=false native_submit=false");
                        phase=3;timer.Start();Click(refresh);return;
                    }
                    Need(!save.IsEnabled,"fixed blank New-tag Save still enabled");
                    Type(name,"   ");Need(!save.IsEnabled,"whitespace-only new tag can Save");
                    Type(name,new string('X',121));Need(!save.IsEnabled,"overlength new tag name can Save");
                    Type(name," "+new string('X',120)+" ");Need(save.IsEnabled,"valid trimmed 120-character new tag cannot Save");
                    Type(note,new string('N',16001));Need(!save.IsEnabled,"overlength new tag note can Save");
                    Type(note,new string('N',16000));Need(save.IsEnabled,"valid max-length note cannot Save");
                    Type(note,"");Type(name,"");Need(!save.IsEnabled,"cleared new tag can Save");
                    Need(ReferenceEquals(F<SqlTagUpdateCommand.Snapshot?>(dialog,"_scopedBasis"),initialBasis)&&
                        ReferenceEquals(list.ItemsSource,rows)&&list.IsEnabled&&add.IsEnabled&&refresh.IsEnabled&&
                        F<long>(dialog,"_editingId")==0&&list.SelectedItem is null&&F<bool>(dialog,"_dirty"),
                        "fixed input validity changed current original directory or draft owner");
                    NoPending(dialog);
                    Console.WriteLine("FINAL_QA_BLANK_TAG_FIXED blank_disabled=true whitespace_disabled=true name121_disabled=true trimmed120_enabled=true note16001_disabled=true note16000_enabled=true cleared_disabled=true basis_exact=true valid_save_invoked=false");
                    phase=4;timer.Stop();
                    ActWithPrompt(dialog,()=>Click(CloseAction(dialog)),FormCaption,DiscardBody,Yes);
                    Console.WriteLine("FINAL_QA_BLANK_TAG_CANCEL actual_discard_local_typed_draft=true");
                }
                catch(Exception ex)
                {
                    error=ex;timer.Stop();
                    if(dialog is {IsLoaded:true})
                    {
                        try
                        {
                            NoPending(dialog);
                            if(F<ReferenceWindowOperation>(dialog,"_operation").IsBusy)Stop("unexpected active tag operation");
                            if(F<bool>(dialog,"_dirty"))
                                ActWithPrompt(dialog,()=>Click(CloseAction(dialog)),FormCaption,DiscardBody,Yes);
                            else Click(CloseAction(dialog));
                        }
                        catch(Exception cleanup){Console.Error.WriteLine(cleanup);Stop("actual tag modal cleanup failed");}
                    }
                }
            };
            step="actual_modal";
            timer.Start();
            try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
            finally{timer.Stop();menu.IsSubmenuOpen=false;}
            if(error is not null)throw error;
            Need(phase==4&&opened is not null&&F<bool>(opened,"_closed")&&
                !Application.Current.Windows.OfType<TagsWindow>().Any(w=>w.Owner==shell),
                "actual tag modal not completely closed");
            step="native_terminal";
            var after=ReadNative(connection,nonce,original.Directory.Cursor);
            Preserve(original,after);
            Need(!File.Exists(guard.ReportPath),"legacy MetaRev activity detected");
            Console.WriteLine($"FINAL_QA_BLANK_TAG_RESULT actual_menu_new=true old_validation_clicked={old} valid_save_invoked=false native_tags={after.Directory.Rows.Count} reference_membership_exact=true native_originals_exact=true journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_BLANK_TAG_SAVE FAIL step="+step+" "+ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
