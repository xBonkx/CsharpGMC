using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// Native directory read-only A: actual top menu -> CompanyWindow. The
// empty-logo draft is purely local: never click Save, Delete or file pick.
// Any discard prompt is the exact own process/window/owner/body and is
// answered only to abandon the unsubmitted in-memory draft.
internal static class RuntimeFinalQaCompanyEmptyLogoChecks
{
    private const long UsedCompany=2;
    private const string Caption="\u041d\u0430\u0448\u0438 \u043e\u0440\u0433\u0430\u043d\u0438\u0437\u0430\u0446\u0438\u0438";
    private const string MenuCaption="\u041d\u0430\u0448\u0438 \u043e\u0440\u0433\u0430\u043d\u0438\u0437\u0430\u0446\u0438\u0438\u2026";
    private const string DiscardBody="\u0417\u0430\u043a\u0440\u044b\u0442\u044c \u0431\u0435\u0437 \u0441\u043e\u0445\u0440\u0430\u043d\u0435\u043d\u0438\u044f \u0438\u0437\u043c\u0435\u043d\u0451\u043d\u043d\u044b\u0445 \u0440\u0435\u043a\u0432\u0438\u0437\u0438\u0442\u043e\u0432?";
    private const string CloseCaption="\u0417\u0430\u043a\u0440\u044b\u0442\u044c";
    private const string AddCaption="\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c";
    private const string ClearCaption="\u0423\u0431\u0440\u0430\u0442\u044c";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_COMPANY_EMPTY_LOGO: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private static bool SameRows(IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry> a,
        IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry> b)
    {
        if(a.Count!=b.Count)return false;
        for(var i=0;i<a.Count;i++)
        {
            var left=a[i];var right=b[i];
            if((left with {Logo=null})!=(right with {Logo=null})||
                (left.Logo is null)!=(right.Logo is null)||
                left.Logo is {} bytes&&!bytes.SequenceEqual(right.Logo!))return false;
        }
        return true;
    }
    private static bool SamePolicy(SqlServerWorkspaceNavigation.OwnedCompanySnapshot a,
        SqlServerWorkspaceNavigation.OwnedCompanySnapshot b)=>
        a.ContactEditable==b.ContactEditable&&a.CreateEditable==b.CreateEditable&&a.DeleteEditable==b.DeleteEditable&&
        a.MetadataEditable==b.MetadataEditable&&a.CreatedId==b.CreatedId;

    private static void Click(Button button)
    {
        button.BringIntoView();
        Need(button.IsLoaded&&button.IsVisible&&button.IsEnabled&&PresentationSource.FromVisual(button) is not null,
            "actual current button unavailable");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Select(ListBox list,SqlServerWorkspaceNavigation.CompanyEntry row)
    {
        list.ScrollIntoView(row);list.UpdateLayout();
        var container=list.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
        Need(container is {IsLoaded:true,IsVisible:true,IsEnabled:true},"actual company list row unavailable");
        var listPeer=UIElementAutomationPeer.CreatePeerForElement(list) as SelectorAutomationPeer ?? new ListBoxAutomationPeer(list);
        ((ISelectionItemProvider)new ListBoxItemAutomationPeer(row,listPeer).GetPattern(PatternInterface.SelectionItem)!).Select();
        Need(ReferenceEquals(list.SelectedItem,row),"actual company selection did not choose the exact row");
    }

    private static void NoPending(CompanyWindow dialog)
    {
        Need(F<object?>(dialog,"_pendingContact") is null&&F<object?>(dialog,"_contactUndo") is null&&
            !F<ReferenceWindowOperation>(dialog,"_operation").IsBusy&&!F<bool>(dialog,"_loading")&&
            !F<Button>(dialog,"_contactUndoButton").IsEnabled,
            "local company draft acquired native write/recovery ownership");
    }

    // WM_COMMAND IDYES is allowed only on the exact owned discard message
    // created by the actual Close click, with both buttons and exact body.
    // No OS/global input, arbitrary dialog closes, or WM_COMMAND to Save.
    private static bool ActualClose(CompanyWindow dialog)
    {
        NoPending(dialog);
        Need(dialog.Title==Caption,"unexpected company dialog title");
        var button=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog)
            .Single(b=>Equals(b.Content,CloseCaption));
        var owner=new WindowInteropHelper(dialog).Handle;
        var thread=GetWindowThreadProcessId(owner,out var process);
        Need(owner!=0&&thread!=0&&process==(uint)Environment.ProcessId,"exact company native owner unavailable");
        using var stop=new CancellationTokenSource();
        var watcher=Task.Run(()=>
        {
            var elapsed=Stopwatch.StartNew();
            while(!stop.IsCancellationRequested)
            {
                var dialogs=OwnedDiscardDialogs(thread,owner);
                if(dialogs.Length>1)Stop("ambiguous own company discard windows");
                if(dialogs.Length==1)
                {
                    var window=dialogs[0];
                    var bodies=new List<string>();
                    EnumChildWindows(window,(control,_) =>
                    {
                        if(IsWindowVisible(control)&&Class(control)=="Static")bodies.Add(Text(control));
                        return true;
                    },0);
                    var yes=GetDlgItem(window,6);var no=GetDlgItem(window,7);
                    if(!bodies.Contains(DiscardBody,StringComparer.Ordinal)||yes==0||no==0||
                        Class(yes)!="Button"||Class(no)!="Button"||
                        !IsWindowVisible(yes)||!IsWindowVisible(no)||!IsWindowEnabled(yes)||!IsWindowEnabled(no))
                        Stop("exact discard text/button proof failed; no response sent");
                    if(!PostMessage(window,0x111,6,yes))
                        Stop("exact owned discard response not delivered");
                    return true;
                }
                if(elapsed.Elapsed>TimeSpan.FromSeconds(20))Stop("exact own Close did not settle; no foreign action");
                Thread.Sleep(20);
            }
            return false;
        });
        try{Click(button);}
        finally{stop.Cancel();}
        return Await(watcher);
    }
    private static void Stop(string reason)
    {
        Console.Error.WriteLine("FINAL_QA_COMPANY_EMPTY_LOGO STOP: "+reason);
        Console.Error.Flush();
        Console.Out.Flush();
        Environment.Exit(3);
    }
    private static bool Owned(nint handle,nint owner)
    {
        for(nint p=GetWindow(handle,4);p!=0;p=GetWindow(p,4))if(p==owner)return true;
        return false;
    }
    private static string Class(nint handle)
    {
        var text=new StringBuilder(128);GetClassName(handle,text,text.Capacity);return text.ToString();
    }
    private static string Text(nint handle)
    {
        var text=new StringBuilder(1024);GetWindowText(handle,text,text.Capacity);return text.ToString();
    }
    private static nint[] OwnedDiscardDialogs(uint thread,nint owner)
    {
        var result=new HashSet<nint>();
        bool Add(nint window)
        {
            GetWindowThreadProcessId(window,out var process);
            if(process==(uint)Environment.ProcessId&&IsWindowVisible(window)&&Owned(window,owner)&&
                Class(window)=="#32770"&&Text(window)==Caption)result.Add(window);
            return true;
        }
        EnumThreadWindows(thread,(window,_)=>Add(window),0);
        EnumWindows((window,_)=>Add(window),0);
        return result.ToArray();
    }

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? shell=null;
        var step="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_COMPANY_EMPTY_LOGO_EXPECT");
            Need(expectation is "old-dirties" or "fixed-clean","explicit old/fixed expectation required");
            var old=expectation=="old-dirties";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce);
            var expected=Await(SqlServerWorkspaceNavigation.ReadOwnedCompaniesAsync(
                connection,nonce,lease.Cursor,CancellationToken.None));
            var used=expected.Rows.Single(r=>r.Id==UsedCompany);
            Need(journal==0&&expected.Rows.Count==2&&expected.Cursor.IsSameCompletedCheckpoint(lease.Cursor)&&
                expected.CreatedId is null&&expected.CreateEditable&&used.Uses>0&&used.AgreementUses>0,
                "exact supplied A native creation right/used company/directory differs");
            // If native metadata permits an unused row with real existing
            // logo bytes, exercise the positive action separately, always
            // discarding the local change. Never pick an external image.
            var positive=expected.MetadataEditable?expected.Rows.FirstOrDefault(r=>r.Uses==0&&r.AgreementUses==0&&
                r.NativeContacts is {Form:not null}&&r.Logo is {Length:>0}):null;
            Console.WriteLine($"FINAL_QA_COMPANY_LOGO_NATIVE rows={expected.Rows.Count} create_right=true used_company={UsedCompany} nonnull_positive_available={positive is not null} journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-company-empty-logo-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,
                ShowInTaskbar=false,Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();
            shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"exact supplied company workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");

            void RunModal(SqlServerWorkspaceNavigation.CompanyEntry target,bool existingLogo)
            {
                var top=(MenuItem)shell.FindName("MainMenuItem");
                top.IsSubmenuOpen=true;
                var entry=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MenuCaption));
                Need(shell.IsLoaded&&shell.IsVisible&&ReferenceEquals(shell.FindName("MainMenuItem"),top)&&
                    top.IsEnabled&&entry.IsEnabled&&top.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),
                    "actual current company menu command unavailable");
                CompanyWindow? opened=null;
                Exception? failure=null;
                var phase=0;
                var clock=Stopwatch.StartNew();
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_) =>
                {
                    CompanyWindow? dialog=null;
                    try
                    {
                        if(clock.Elapsed>TimeSpan.FromSeconds(45))throw new TimeoutException("exact native company modal phase "+phase);
                        dialog=Application.Current.Windows.OfType<CompanyWindow>().SingleOrDefault(w=>w.Owner==shell);
                        if(dialog is null||!dialog.IsLoaded)return;
                        Need(opened is null||ReferenceEquals(opened,dialog),"actual company modal replaced");
                        opened=dialog;
                        var rows=F<IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry>>(dialog,"_companies");
                        var cursor=F<SqlWriteFeedCursor?>(dialog,"_companiesCursor");
                        if(F<ReferenceWindowOperation>(dialog,"_operation").IsBusy||F<bool>(dialog,"_loading")||
                            rows.Count==0||cursor is null)return;
                        Need(cursor.IsSameCompletedCheckpoint(expected.Cursor)&&SameRows(rows,expected.Rows),
                            "actual published company snapshot differs");
                        var owner=F<CompanyWindow.OwnedCompanyRead?>(dialog,"_ownedCompanies");
                        Need(owner is not null&&owner.Nonce==nonce&&owner.Current() is {} live&&
                            live.IsSameCompletedCheckpoint(expected.Cursor)&&F<bool>(dialog,"_createCapability"),
                            "exact live company creation/directory owner lost");
                        var list=F<ListBox>(dialog,"_list");
                        Need(ReferenceEquals(list.ItemsSource,rows)&&list.Items.OfType<SqlServerWorkspaceNavigation.CompanyEntry>().SequenceEqual(rows),
                            "actual list does not own the exact native directory");
                        var add=F<Button>(dialog,"_newCompanyButton");
                        var clear=F<Button>(dialog,"_clearCompanyLogo");
                        var choose=F<Button>(dialog,"_chooseCompanyLogo");
                        var save=F<Button>(dialog,"_contactSave");
                        var logoView=F<Image>(dialog,"_logoView");
                        var fields=F<Dictionary<string,TextBox>>(dialog,"_fields");
                        Need(Equals(add.Content,AddCaption)&&Equals(clear.Content,ClearCaption),"actual company actions differ");
                        NoPending(dialog);
                        if(phase==0)
                        {
                            Select(list,rows.Single(r=>r.Id==target.Id));
                            phase=1;return;
                        }
                        if(phase==1)
                        {
                            Need(ReferenceEquals(list.SelectedItem,rows.Single(r=>r.Id==target.Id))&&
                                F<long>(dialog,"_editingId")==target.Id&&!F<bool>(dialog,"_creatingCompany")&&
                                !F<bool>(dialog,"_dirty")&&!save.IsEnabled&&add.IsEnabled,
                                "clean actual selected company differs");
                            if(existingLogo)
                            {
                                Need(target.Logo is {Length:>0}&&F<byte[]?>(dialog,"_logo") is {} original&&
                                    original.SequenceEqual(target.Logo)&&clear.IsEnabled&&choose.IsEnabled,
                                    "native unused existing logo control not eligible");
                                var before=fields.ToDictionary(p=>p.Key,p=>p.Value.Text);
                                Click(clear);
                                Need(F<byte[]?>(dialog,"_logo") is null&&logoView.Source is null&&F<bool>(dialog,"_dirty")&&
                                    save.IsEnabled&&!add.IsEnabled&&clear.IsEnabled==old&&
                                    fields.All(p=>p.Value.Text==before[p.Key]),"actual nonnull-logo Clear lost unrelated inputs or draft state");
                                NoPending(dialog);
                                phase=3;timer.Stop();
                                Need(ActualClose(dialog),"actual existing-logo local modification lacked discard confirmation");
                                Console.WriteLine("FINAL_QA_COMPANY_LOGO_POSITIVE actual_existing_clear=true local_dirty=true actual_discard=true");
                                return;
                            }
                            Need(target.Id==UsedCompany&&target.Uses>0&&target.AgreementUses>0&&
                                !choose.IsEnabled&&!clear.IsEnabled,"used company logo protection differs");
                            Click(add);
                            phase=2;return;
                        }
                        Need(!existingLogo&&phase==2&&list.SelectedItem is null&&F<long>(dialog,"_editingId")==0&&
                            F<bool>(dialog,"_creatingCompany")&&!F<bool>(dialog,"_dirty")&&F<byte[]?>(dialog,"_logo") is null&&
                            logoView.Source is null&&choose.IsEnabled&&!save.IsEnabled&&add.IsEnabled&&
                            fields.All(p=>p.Key=="Vat"?p.Value.Text=="22":p.Value.Text==""),
                            "actual local new-company empty/logo-free clean draft differs");
                        var originalFields=fields.ToDictionary(p=>p.Key,p=>p.Value.Text);
                        var allowed=clear.IsEnabled;
                        if(old)
                        {
                            Need(allowed,"baseline no-logo Clear unavailable");
                            Click(clear);
                        }
                        else Need(!allowed,"fixed no-logo Clear still enabled");
                        var dirty=F<bool>(dialog,"_dirty");
                        Need(F<byte[]?>(dialog,"_logo") is null&&logoView.Source is null&&list.SelectedItem is null&&
                            F<long>(dialog,"_editingId")==0&&F<bool>(dialog,"_creatingCompany")&&
                            fields.All(p=>p.Value.Text==originalFields[p.Key])&&choose.IsEnabled&&
                            dirty==old&&save.IsEnabled==old&&add.IsEnabled==!old&&clear.IsEnabled==old,
                            "empty-logo action differs from exact old/fixed local state");
                        NoPending(dialog);
                        Console.WriteLine($"FINAL_QA_COMPANY_LOGO_EMPTY clear_enabled_before={allowed} actual_clear_clicks={(old?1:0)} logo_still_null=true all_fields_exact=true dirty={dirty} save_enabled={save.IsEnabled} add_enabled={add.IsEnabled}");
                        phase=3;timer.Stop();
                        var discarded=ActualClose(dialog);
                        Need(discarded==old,"actual false discard prompt differs from requested expectation");
                        Console.WriteLine($"FINAL_QA_COMPANY_LOGO_CLOSE actual_close=true discard_prompt={discarded} native_save_invoked=false");
                    }
                    catch(Exception ex)
                    {
                        failure=ex;timer.Stop();
                        if(dialog is {IsLoaded:true})
                        {
                            try{ActualClose(dialog);}
                            catch(Exception cleanup){Console.Error.WriteLine(cleanup);Stop("actual owned modal cleanup failed");}
                        }
                    }
                };
                timer.Start();
                try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
                finally{timer.Stop();top.IsSubmenuOpen=false;}
                if(failure is not null)throw failure;
                Need(phase==3&&opened is not null&&F<bool>(opened,"_closed")&&
                    !Application.Current.Windows.OfType<CompanyWindow>().Any(w=>w.Owner==shell),
                    "actual company modal not fully closed");
            }
            step="actual_empty_logo_draft";
            RunModal(used,false);
            if(positive is not null)
            {
                step="actual_existing_logo_control";
                RunModal(positive,true);
            }
            step="native_terminal";
            var after=Await(SqlServerWorkspaceNavigation.ReadOwnedCompaniesAsync(
                connection,nonce,expected.Cursor,CancellationToken.None));
            Need(SameRows(expected.Rows,after.Rows)&&SamePolicy(expected,after)&&
                after.Cursor.IsSameCompletedCheckpoint(expected.Cursor)&&
                RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce)==0&&!File.Exists(guard.ReportPath),
                "local company logo test changed exact native originals/metadata/journal");
            Console.WriteLine($"FINAL_QA_COMPANY_LOGO_RESULT actual_menu_new=true used_company_protected=true empty_draft_native_unchanged=true nonnull_positive_tested={positive is not null} all_native_directory_logo_bytes_exact=true journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_COMPANY_EMPTY_LOGO FAIL step="+step+" "+ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }

    private delegate bool Visitor(nint window,nint state);
    [DllImport("user32.dll")]private static extern bool EnumThreadWindows(uint thread,Visitor visitor,nint state);
    [DllImport("user32.dll")]private static extern bool EnumWindows(Visitor visitor,nint state);
    [DllImport("user32.dll")]private static extern bool EnumChildWindows(nint window,Visitor visitor,nint state);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
    [DllImport("user32.dll")]private static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")]private static extern nint GetDlgItem(nint window,int id);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll")]private static extern bool PostMessage(nint window,uint message,nint wparam,nint lparam);
}
