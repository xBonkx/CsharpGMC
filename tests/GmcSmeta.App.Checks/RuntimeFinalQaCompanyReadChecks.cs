using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// Native final QA: exact supplied A directory, real top menu, refresh and
// close. Never change company/contact fields, invoke a writer or open any
// file. Snapshot comparison uses in-memory values; no contact data is logged.
internal static class RuntimeFinalQaCompanyReadChecks
{
    private const long CompanyId=2;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_COMPANY_READ: "+why);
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
            if((left with {Logo=null})!=(right with {Logo=null}) ||
                (left.Logo is null)!=(right.Logo is null) ||
                left.Logo is { } bytes && !bytes.SequenceEqual(right.Logo!))return false;
        }
        return true;
    }

    private static bool SamePolicy(SqlServerWorkspaceNavigation.OwnedCompanySnapshot a,
        SqlServerWorkspaceNavigation.OwnedCompanySnapshot b)=>
        a.ContactEditable==b.ContactEditable && a.CreateEditable==b.CreateEditable &&
        a.DeleteEditable==b.DeleteEditable && a.MetadataEditable==b.MetadataEditable &&
        a.CreatedId==b.CreatedId;

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? shell=null;
        try
        {
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce);
            Need(journal==0,"supplied A journal changed");
            var expected=Await(SqlServerWorkspaceNavigation.ReadOwnedCompaniesAsync(
                connection,nonce,lease.Cursor,CancellationToken.None));
            var company=expected.Rows.Single(r=>r.Id==CompanyId);
            Need(expected.Cursor.IsCompletedContinuationOf(lease.Cursor) && company.Uses>0 &&
                company.AgreementUses>0 && expected.CreatedId is null,"exact used company2 absent");
            Console.WriteLine($"FINAL_QA_COMPANY_BASELINE company=2 rows={expected.Rows.Count} used=true agreement_used=true journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-company-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,
                ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();
            shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"supplied company workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");

            var top=(MenuItem)shell.FindName("MainMenuItem");
            top.IsSubmenuOpen=true;
            var entry=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041d\u0430\u0448\u0438 \u043e\u0440\u0433\u0430\u043d\u0438\u0437\u0430\u0446\u0438\u0438\u2026"));
            // The isolated desktop can leave Popup unrealized even while
            // the actual MainMenuItem route and enabled child remain current.
            // Use the same exact bound MenuItem.Click route as the native
            // trash checks, not a synthetic dialog or a production guard bypass.
            Need(shell.IsLoaded && shell.IsVisible && ReferenceEquals(shell.FindName("MainMenuItem"),top) &&
                top.IsEnabled && entry.IsEnabled && top.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),
                "actual current company menu command unavailable");
            Console.WriteLine($"FINAL_QA_COMPANY_MENU current_member=true enabled=true submenu_open={top.IsSubmenuOpen} entry_loaded={entry.IsLoaded}");
            CompanyWindow? opened=null;
            IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry>? beforeRefresh=null;
            SqlWriteFeedCursor? refreshFloor=null,finalCursor=null;
            Exception? failure=null;
            var phase=0;
            var seenContactEditable=false;
            var clock=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                var dialog=Application.Current.Windows.OfType<CompanyWindow>().SingleOrDefault(w=>w.Owner==shell);
                if(dialog is null||!dialog.IsLoaded)return;
                try
                {
                    Need(opened is null||ReferenceEquals(opened,dialog),"unexpected replacement company dialog");
                    opened=dialog;
                    if(clock.Elapsed>TimeSpan.FromSeconds(40))throw new TimeoutException("native company refresh/selection");
                    var rows=F<IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry>>(dialog,"_companies");
                    var cursor=F<SqlWriteFeedCursor?>(dialog,"_companiesCursor");
                    if(F<ReferenceWindowOperation>(dialog,"_operation").IsBusy ||
                        F<bool>(dialog,"_loading") || rows.Count==0 || cursor is null)return;
                    Need(cursor.IsCompletedContinuationOf(expected.Cursor) && SameRows(rows,expected.Rows),
                        "actual company modal native list differs");
                    var list=F<ListBox>(dialog,"_list");
                    var owned=F<CompanyWindow.OwnedCompanyRead?>(dialog,"_ownedCompanies");
                    Need(owned is not null && owned.Nonce==nonce && owned.Current() is { } live &&
                        (live.IsCompletedContinuationOf(cursor)||cursor.IsCompletedContinuationOf(live)),
                        "native company owner unavailable");
                    Need(list.Items.OfType<SqlServerWorkspaceNavigation.CompanyEntry>().SequenceEqual(rows) &&
                        F<bool>(dialog,"_contactCapability")==expected.ContactEditable &&
                        F<bool>(dialog,"_createCapability")==expected.CreateEditable &&
                        F<bool>(dialog,"_deleteCapability")==expected.DeleteEditable &&
                        F<bool>(dialog,"_metadataCapability")==expected.MetadataEditable,
                        "native list/policy not published");
                    if(phase==0)
                    {
                        list.SelectedItem=rows.Single(r=>r.Id==CompanyId);
                        phase=1;return;
                    }
                    if(phase==2 && ReferenceEquals(rows,beforeRefresh))return;
                    Need(list.SelectedItem is SqlServerWorkspaceNavigation.CompanyEntry {Id:CompanyId} selected &&
                        ReferenceEquals(selected,rows.Single(r=>r.Id==CompanyId)) &&
                        F<long>(dialog,"_editingId")==CompanyId,"exact company2 selection lost");
                    var fields=F<Dictionary<string,TextBox>>(dialog,"_fields");
                    Need(fields["Name"].Text==company.Name && fields["Address"].Text==company.Address &&
                        fields["InnKpp"].Text==company.InnKpp && fields["Phone"].Text==company.Phone &&
                        fields["Email"].Text==company.Email && fields["Vat"].Text==company.VatRate.ToString(
                            "0.############################",CultureInfo.GetCultureInfo("ru-RU")) &&
                        fields["LegalFull"].Text==company.LegalFull && fields["SignerPost"].Text==company.SignerPost &&
                        fields["SignerName"].Text==company.SignerName,"displayed company fields differ");
                    var contactEditable=expected.ContactEditable && company.NativeContacts is not null;
                    Need(fields.Where(p=>p.Key!="Phone"&&p.Key!="Email").All(p=>p.Value.IsReadOnly) &&
                        fields["Phone"].IsReadOnly==!contactEditable && fields["Email"].IsReadOnly==!contactEditable &&
                        !F<Button>(dialog,"_deleteCompanyButton").IsEnabled &&
                        !F<Button>(dialog,"_chooseCompanyLogo").IsEnabled && !F<Button>(dialog,"_clearCompanyLogo").IsEnabled,
                        "used company metadata/delete restriction or exact contacts policy differs");
                    Need(!F<bool>(dialog,"_dirty") && F<object?>(dialog,"_pendingContact") is null &&
                        F<object?>(dialog,"_contactUndo") is null &&
                        !F<Button>(dialog,"_contactSave").IsEnabled && !F<Button>(dialog,"_contactUndoButton").IsEnabled,
                        "clean company acquired a Save/Undo or pending operation");
                    var refresh=F<Button>(dialog,"_contactRefresh");
                    Need(refresh.IsEnabled && Equals(refresh.Content,"\u041e\u0431\u043d\u043e\u0432\u0438\u0442\u044c"),
                        "company read refresh unavailable");
                    seenContactEditable=contactEditable;
                    if(phase==1)
                    {
                        beforeRefresh=rows;refreshFloor=cursor;phase=2;
                        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        return;
                    }
                    Need(phase==2 && refreshFloor is not null &&
                        cursor.IsCompletedContinuationOf(refreshFloor),"refresh did not prove current native list");
                    finalCursor=cursor;phase=3;timer.Stop();
                    var close=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog)
                        .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c"));
                    Need(close.IsEnabled,"clean company Close unavailable");
                    close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch(Exception ex){failure=ex;timer.Stop();dialog.Close();}
            };
            timer.Start();
            try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
            finally{timer.Stop();top.IsSubmenuOpen=false;}
            if(failure is not null)throw failure;
            Need(phase==3 && opened is not null && finalCursor is not null &&
                !Application.Current.Windows.OfType<CompanyWindow>().Any(w=>w.Owner==shell),
                "actual company menu/refresh/clean close not completed");
            var after=Await(SqlServerWorkspaceNavigation.ReadOwnedCompaniesAsync(
                connection,nonce,finalCursor!,CancellationToken.None));
            Need(SameRows(expected.Rows,after.Rows) && SamePolicy(expected,after) &&
                after.Cursor.IsCompletedContinuationOf(finalCursor) &&
                RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce)==journal && !File.Exists(guard.ReportPath),
                "native company read changed original state or journal");
            Console.WriteLine($"FINAL_QA_COMPANY_READ_RESULT actual_menu=true selected_company=2 refresh_preserved_selection=true metadata_delete_protected=true contact_editable={seenContactEditable} clean_save_undo_disabled=true clean_close=true journal=0->0 native_unchanged=true meta_rev=0 external_shell_or_file_open=false");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
