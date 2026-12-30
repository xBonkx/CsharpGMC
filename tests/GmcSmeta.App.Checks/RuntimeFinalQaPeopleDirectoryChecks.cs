using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native final QA: actual shell menu and retained PeopleView on the exact
// supplied read-only directory. Compare full in-memory projections; never
// log people's names, plates or contact fields. Only no-selection clicks; no writer.
internal static class RuntimeFinalQaPeopleDirectoryChecks
{
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_PEOPLE_DIRECTORY: "+why);
    }

    private static T F<T>(object target,string field)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,field);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private static bool SamePeople(IEnumerable<PeoplePerson> actual,IEnumerable<PeoplePerson> expected)=>
        actual.Select(p=>p with {Selected=false}).SequenceEqual(expected.Select(p=>p with {Selected=false}));

    private static bool SameCars(IEnumerable<PeopleCar> actual,IEnumerable<PeopleCar> expected)=>
        actual.Select(p=>p with {Selected=false}).SequenceEqual(expected.Select(p=>p with {Selected=false}));

    private static bool Ready(PeopleView view)=>
        view.IsLoaded && view.IsVisible && view.ScopedAdmissionCurrent &&
        view.Content is UIElement {IsEnabled:true} &&
        !F<bool>(view,"_loading") && !F<bool>(view,"_operationBusy") &&
        F<object?>(view,"_initialCancellation") is null &&
        F<object?>(view,"_reloadCancellation") is null &&
        F<SqlCarActiveCommand.Snapshot?>(view,"_scopedBasis") is not null;

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? shell=null;
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_PEOPLE_DIRECTORY_EXPECT");
            Need(expectation is "old-enabled" or "fixed-disabled","explicit old/fixed expectation required");
            var old=expectation=="old-enabled";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            var beforeJournal=RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce);
            Need(beforeJournal==0,"supplied A journal changed");
            var expected=Await(SqlCarActiveCommand.CaptureOwnedSchema32Async(connection,nonce,true,
                lease.Cursor,CancellationToken.None));
            var active=expected.Cars.Where(c=>c.Active).ToArray();
            Need(expected.Cursor.IsCompletedContinuationOf(lease.Cursor) && expected.People.Count==24 && expected.Cars.Count==5 &&
                active.Length==5 && active.Any(c=>c.Id==1),"exact native directory count/candidate/cursor unavailable");
            Console.WriteLine($"FINAL_QA_PEOPLE_BASELINE people={expected.People.Count} cars={expected.Cars.Count} active_cars={active.Length} journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-people-"+Guid.NewGuid().ToString("N"));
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
            Program.PumpUntil(()=>init.IsCompleted,"supplied people workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");

            var top=(MenuItem)shell.FindName("MainMenuItem");
            top.IsSubmenuOpen=true;
            var entry=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,
                "\u041b\u044e\u0434\u0438 \u0438 \u0430\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u0438 (\u0434\u043b\u044f \u0434\u043e\u043f\u0443\u0441\u043a\u0430)\u2026"));
            Need(shell.IsLoaded && shell.IsVisible && top.IsEnabled && entry.IsEnabled &&
                top.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),
                "actual directory menu unavailable");
            try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
            finally{top.IsSubmenuOpen=false;}
            Program.PumpUntil(()=>F<PeopleView?>(shell,"_peopleWorkspace") is { } opened && Ready(opened),
                "actual directory menu and native rows");
            var view=F<PeopleView>(shell,"_peopleWorkspace");
            var host=(ContentControl)shell.FindName("PeopleWorkspaceHost");
            var surface=(UIElement)shell.FindName("DocumentsWorkspaceSurface");
            var tabs=(TabControl)shell.FindName("AuxWorkspaceTabs");
            var peopleTab=(TabItem)shell.FindName("PeopleWorkspaceTab");
            var docsTab=(TabItem)shell.FindName("DocumentsWorkspaceTab");
            var people=(DataGrid)view.FindName("PeopleGrid");
            var cars=(DataGrid)view.FindName("CarsGrid");
            var toggle=(Button)view.FindName("CarActiveButton");
            var search=(TextBox)view.FindName("SearchBox");
            var inactive=(CheckBox)view.FindName("ShowInactive");

            SqlCarActiveCommand.Snapshot CheckDirectory(bool includeInactive)
            {
                var basis=F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis");
                Need(Ready(view) && ReferenceEquals(host.Content,view) && host.IsVisible && !surface.IsVisible &&
                    ReferenceEquals(tabs.SelectedItem,peopleTab) && basis.Cursor.IsCompletedContinuationOf(expected.Cursor) &&
                    ReferenceEquals(F<object>(view,"_scopedCarsSource"),F<List<PeopleCar>>(view,"_cars")),
                    "actual owner or complete read floor unavailable");
                Need(SamePeople(F<List<PeoplePerson>>(view,"_people"),
                        expected.People.Where(p=>includeInactive||p.Active)) &&
                    SameCars(F<List<PeopleCar>>(view,"_cars"),
                        expected.Cars.Where(c=>includeInactive||c.Active)) &&
                    SamePeople(people.Items.OfType<PeoplePerson>(),expected.People.Where(p=>includeInactive||p.Active)) &&
                    SameCars(cars.Items.OfType<PeopleCar>(),expected.Cars.Where(c=>includeInactive||c.Active)),
                    "published directory differs from native rows");
                Need(view.FindName("ImportButton") is null,"removed Excel import button is still present");
                Need(people.IsReadOnly && cars.IsReadOnly &&
                    new[]{"PersonUpButton","PersonDownButton","PersonAddButton","PersonActiveButton",
                        "PersonDeleteButton","CarUpButton","CarDownButton","CarAddButton","CarDeleteButton"}
                        .All(name=>view.FindName(name) is Control {IsEnabled:false}),
                    "untransferred directory mutation exposed");
                Need(F<object?>(view,"_pendingCarActive") is null && !view.HasPendingMutation,
                    "clean native directory has pending mutation");
                return basis;
            }

            var basis=CheckDirectory(inactive.IsChecked==true);
            cars.UnselectAll();
            Need(cars.SelectedItems.Count==0,"actual initial no-selection not established");
            var noSelectionEnabled=toggle.IsEnabled;
            Need(noSelectionEnabled==old,"no-selection car action did not match explicit expectation");
            var noSelectionClicks=0;
            if(old)
            {
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(!view.HasPendingMutation,"no-selection click unexpectedly created mutation");
                noSelectionClicks++;
            }
            var picked=cars.Items.OfType<PeopleCar>().Single(c=>c.Id==1);
            cars.SelectedItem=picked;
            Need(ReferenceEquals(cars.SelectedItem,picked) && toggle.IsEnabled,
                "actual selected current car action unavailable");

            var query="FINALQA-NO-MATCH-"+Guid.NewGuid().ToString("N");
            search.Text=query;
            Program.PumpUntil(()=>people.Items.Count==0 && cars.Items.Count==0 && cars.SelectedItems.Count==0,
                "actual search empty directory");
            var noMatchEnabled=toggle.IsEnabled;
            Need(noMatchEnabled==old,"empty filtered directory action did not match expectation");
            if(old)
            {
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(!view.HasPendingMutation,"empty search click unexpectedly created mutation");
                noSelectionClicks++;
            }
            search.Text="";
            Program.PumpUntil(()=>people.Items.Count==expected.People.Count(p=>inactive.IsChecked==true||p.Active) &&
                cars.Items.Count==expected.Cars.Count(c=>inactive.IsChecked==true||c.Active),"actual cleared directory search");
            CheckDirectory(inactive.IsChecked==true);

            inactive.IsChecked=inactive.IsChecked!=true;
            Program.PumpUntil(()=>Ready(view) && !ReferenceEquals(F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis"),basis),
                "actual active/all directory checkbox");
            basis=CheckDirectory(inactive.IsChecked==true);
            cars.UnselectAll();
            Need(toggle.IsEnabled==old,"read filter lost no-selection availability");

            // The retained People tab is left and then revisited through the
            // actual TabControl selection route, not a second synthetic view.
            tabs.SelectedItem=docsTab;
            Program.PumpUntil(()=>surface.IsVisible && !host.IsVisible && !view.IsVisible,
                "actual return to documents");
            Need(!view.HasPendingMutation,"clean directory blocked documents");
            tabs.SelectedItem=peopleTab;
            Program.PumpUntil(()=>Ready(view) && !ReferenceEquals(F<SqlCarActiveCommand.Snapshot>(view,"_scopedBasis"),basis),
                "retained people tab fresh native visit");
            var final=CheckDirectory(inactive.IsChecked==true);
            cars.UnselectAll();
            Need(toggle.IsEnabled==old,"retained no-selection availability");

            var close=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(view)
                .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c"));
            Need(close.IsEnabled,"actual clean directory Close unavailable");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>F<PeopleView?>(shell,"_peopleWorkspace") is null && host.Content is null &&
                surface.IsVisible && tabs.Visibility==Visibility.Collapsed,"actual clean close");
            var after=Await(SqlCarActiveCommand.CaptureOwnedSchema32Async(connection,nonce,true,
                final.Cursor,CancellationToken.None));
            Need(SamePeople(after.People,expected.People) && SameCars(after.Cars,expected.Cars) &&
                after.Cursor.IsCompletedContinuationOf(final.Cursor) &&
                RuntimeArchivedAttachmentMenuChecks.Journal(connection,nonce)==beforeJournal &&
                !File.Exists(guard.ReportPath),"directory read changed native data or journal");
            Console.WriteLine($"FINAL_QA_PEOPLE_DIRECTORY_RESULT actual_menu=true selected_id=1 selected_action_enabled=true empty_clicks={noSelectionClicks} no_selection_enabled={noSelectionEnabled} empty_search_enabled={noMatchEnabled} filter_exact=true retained_tab_refresh=true clean_close=true journal=0->0 native_unchanged=true meta_rev=0 writes=0");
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
