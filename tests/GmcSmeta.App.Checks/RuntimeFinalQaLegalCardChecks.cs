using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native final QA on exact supplied A, independent from the attachment
// dialog. No writes, legal file opens, synthetic cards or legacy fallback.
internal static class RuntimeFinalQaLegalCardChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    private const int ObjectId=4,DocumentId=4;
    private const long LegalId=2,CompanyId=2;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_LEGAL_CARD: "+why);
    }

    private static T Await<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private static bool SameCard(SqlServerWorkspace.AgreementCardSnapshot a,SqlServerWorkspace.AgreementCardSnapshot b) =>
        a.Properties==b.Properties && a.Print==b.Print && a.Agreement==b.Agreement && a.Contractor==b.Contractor &&
        a.LegalEnabled==b.LegalEnabled && a.RequiresLegalSelection==b.RequiresLegalSelection &&
        Equals(a.SelectedLegal,b.SelectedLegal) && a.LegalCards.SequenceEqual(b.LegalCards) &&
        a.LegalCompanies.SequenceEqual(b.LegalCompanies) && a.Documents.SequenceEqual(b.Documents) &&
        a.SignedLegalFiles.SequenceEqual(b.SignedLegalFiles) && a.SignedLegalPdf==b.SignedLegalPdf &&
        a.Tags.SequenceEqual(b.Tags);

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
            Need(journal==0,"supplied A read-only journal changed");
            var initial=Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(connection,nonce,ObjectId,displayed:lease.Cursor));
            Need(initial.LegalEnabled && initial.LegalCards.Any(c=>c.Id==LegalId && c.ObjectId==ObjectId && c.CompanyId==CompanyId) &&
                initial.ScopedCursor?.IsCompletedContinuationOf(lease.Cursor)==true,
                "active exact legal card in supplied A absent");
            var expected=initial.SelectedLegal?.Id==LegalId ? initial :
                Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(connection,nonce,ObjectId,LegalId,displayed:initial.ScopedCursor));
            Need(expected is {RequiresLegalSelection:false,SelectedLegal:{Id:LegalId,ObjectId:ObjectId,CompanyId:CompanyId}} &&
                expected.ScopedCursor?.IsCompletedContinuationOf(initial.ScopedCursor)==true &&
                expected.Documents.SingleOrDefault(r=>r.Document.Id==DocumentId) is {Document.Locked:true,CanEdit:false,CanEditOwnedApplication:false} row &&
                row.Document.ObjectId==ObjectId && row.Document.CompanyId==CompanyId &&
                row.Document.LegalIdentity is {AgreementId:LegalId,ActiveCard:true},
                "exact selected legal card/locked native application absent");
            Console.WriteLine($"FINAL_QA_LEGAL_BASELINE object=4 agreement=2 company=2 locked_document=4 legal_cards={initial.LegalCards.Count} " +
                $"explicit_selection_required={initial.RequiresLegalSelection} signed_pdf_versions={expected.SignedLegalFiles.Count} journal=0");

            // Same actual shell used by the active attachment test; a private
            // settings destination prevents navigation/geometry persistence
            // from changing the user's settings.
            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-legal-"+Guid.NewGuid().ToString("N"));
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
            Program.PumpUntil(()=>init.IsCompleted,"supplied legal card workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");
            ((RadioButton)shell.FindName("ContractsMode")).IsChecked=true;
            var tree=(TreeView)shell.FindName("NavigationTree");
            var objectNode=RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items)
                .Single(n=>n.Tag is ObjectRow {Id:ObjectId,Archived:false});
            objectNode.IsSelected=true;
            var entry=(Button)shell.FindName("ObjectPropertiesButton");
            var content=(ContentControl)shell.FindName("PageHost");
            Program.PumpUntil(()=>ReferenceEquals(content.Content,shell.FindName("ObjectPage")) &&
                RuntimeArchivedAttachmentMenuChecks.Field<ObjectRow?>(shell,"_selectedObject") is {Id:ObjectId,Archived:false} &&
                RuntimeArchivedAttachmentMenuChecks.Field<int?>(shell,"_displayedObjectId")==ObjectId &&
                entry.IsLoaded && entry.IsVisible && entry.IsEnabled,
                "actual object4 legal requisites button");
            Need(objectNode.IsSelected,"actual object4 tree selection lost");

            bool seen=false,explicitSelected=false;
            Exception? failure=null;
            var clock=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                var host=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==shell && w.Content is AgreementCardView);
                if(host?.Content is not AgreementCardView page || !page.IsLoaded)return;
                try
                {
                    var snapshot=RuntimeArchivedAttachmentMenuChecks.Field<SqlServerWorkspace.AgreementCardSnapshot?>(page,"_snapshot");
                    if(RuntimeArchivedAttachmentMenuChecks.Field<bool>(page,"_loadingCard") || snapshot is null)
                    {
                        if(clock.Elapsed>TimeSpan.FromSeconds(25))throw new TimeoutException("native legal card read");
                        return;
                    }
                    var legal=(ComboBox)page.FindName("LegalSelector");
                    var company=(ComboBox)page.FindName("LegalCompanySelector");
                    var save=(Button)page.FindName("SaveButton");
                    if(!explicitSelected && initial.RequiresLegalSelection)
                    {
                        Need(SameCard(snapshot,initial) && snapshot.RequiresLegalSelection &&
                            legal.SelectedIndex==-1 && !save.IsEnabled && legal.IsEnabled,
                            "unselected legal cards inferred edit owner");
                        legal.SelectedValue=LegalId; // actual bound SelectionChanged route
                        explicitSelected=true;
                        return;
                    }
                    timer.Stop();
                    Need(SameCard(snapshot,expected) && !snapshot.RequiresLegalSelection &&
                        snapshot.ScopedCursor?.IsCompletedContinuationOf(expected.ScopedCursor)==true &&
                        Equals(legal.SelectedValue,LegalId) && Equals(company.SelectedValue,CompanyId),
                        "actual legal modal native snapshot/selection differs");
                    var number=(TextBox)page.FindName("AgreementNumberBox");
                    var date=(TextBox)page.FindName("AgreementDateBox");
                    Need(number.Text==expected.SelectedLegal!.Number && date.Text==expected.SelectedLegal.Date &&
                        number.IsReadOnly && date.IsReadOnly,"signed legal number/date not exact/read-only");
                    var grid=(DataGrid)page.FindName("SourceGrid");
                    Need(grid.Items.OfType<SqlServerWorkspace.AgreementCardDocument>().SequenceEqual(expected.Documents) &&
                        grid.Items.OfType<SqlServerWorkspace.AgreementCardDocument>().Single(r=>r.Document.Id==DocumentId)
                            is {Document.Locked:true,CanEditOwnedApplication:false},
                        "actual legal document list leaked edit permission to signed application");
                    var open=(Button)page.FindName("OpenLegalPdfButton");
                    Need(open.IsEnabled==(snapshot.ScopedPdfHistory is not null && snapshot.SignedLegalFiles.Count>0),
                        "PDF availability differs from native history");
                    Need(!RuntimeArchivedAttachmentMenuChecks.Field<bool>(page,"_saving") &&
                        typeof(AgreementCardView).GetMethod("HasUnsavedOwnedSubject",Members)!.Invoke(page,[snapshot]) is false,
                        "native read created a dirty/pending card");
                    Console.WriteLine($"FINAL_QA_LEGAL_MODAL selected_id=2 company=2 locked_doc4=true actual_readonly_number_date=true " +
                        $"explicit_selected={explicitSelected} pdf_open_available={open.IsEnabled} save_available={save.IsEnabled} no_write_invoked=true");
                    seen=true;
                    RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(page)
                        .Single(b=>Equals(b.Content,"\u041a \u043a\u0430\u0440\u0442\u043e\u0447\u043a\u0435 \u0434\u043e\u0433\u043e\u0432\u043e\u0440\u0430"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch(Exception ex){failure=ex;timer.Stop();host.Close();}
            };
            timer.Start();
            try{entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            finally{timer.Stop();}
            if(failure is not null)throw failure;
            Need(seen && explicitSelected==initial.RequiresLegalSelection &&
                !Application.Current.Windows.OfType<Window>().Any(w=>w.Owner==shell && w.Content is AgreementCardView),
                "actual clean Back did not close the exact legal modal");
            var after=Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(connection,nonce,ObjectId,LegalId,displayed:expected.ScopedCursor));
            Need(SameCard(after,expected) && after.ScopedCursor?.IsCompletedContinuationOf(expected.ScopedCursor)==true &&
                RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce)==journal && !File.Exists(guard.ReportPath),
                "native legal/card read changed original state or journal");
            Console.WriteLine("FINAL_QA_LEGAL_CARD_RESULT actual_object_requisites_modal=true exact_agreement_company=true locked_application_protected=true clean_back=true journal=0->0 native_unchanged=true meta_rev=0 external_shell_or_file_open=false");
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
