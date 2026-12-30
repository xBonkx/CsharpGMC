using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Actual standard supplied-A People workspace. Compares native scoped snapshots
// in memory; no personal values emitted, no writer/dialog/import/export invoked.
// Exact native inventory pins match the read-only original supplied fixture.
internal static class RuntimeFinalQaPeopleSearchCountChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const int ActivePeople=23,AllPeople=24,ActiveCars=5,AllCars=5;
    private const string ActivePeopleHash="1E53F88788CC6140FADBFEDC47C81E0EA686876B565BB503616D88996C9E0FDE",
        AllPeopleHash="BA47272DCEBE6E73FF9BFC33CAC2A2147A89BF18CC0D4E9DB3EB0B21BB6523DF",
        ActiveCarsHash="B726EED184CEA30D5A57FB645F77527E4232BEC085E24E8D29A6E3B2C84C2DB1",AllCarsHash=ActiveCarsHash;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_PEOPLE_SEARCH_COUNT: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();
    private static string IdHash(IEnumerable<long> ids)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join(",",ids.Order().Select(id=>id.ToString(System.Globalization.CultureInfo.InvariantCulture))))));
    private static bool Same(SqlCarActiveCommand.Snapshot a,SqlCarActiveCommand.Snapshot b)=>
        a.Cursor.IsSameCompletedCheckpoint(b.Cursor)&&a.People.SequenceEqual(b.People)&&a.Cars.SequenceEqual(b.Cars);
    private static bool Pin(SqlCarActiveCommand.Snapshot native,bool all)=>
        native.People.Count==(all?AllPeople:ActivePeople)&&native.Cars.Count==(all?AllCars:ActiveCars)&&
        native.People.Select(p=>p.Id).Distinct().Count()==native.People.Count&&
        native.Cars.Select(c=>c.Id).Distinct().Count()==native.Cars.Count&&
        native.People.All(p=>p.Id>0&&(all||p.Active))&&native.Cars.All(c=>c.Id>0&&(all||c.Active))&&
        IdHash(native.People.Select(p=>p.Id))==(all?AllPeopleHash:ActivePeopleHash)&&
        IdHash(native.Cars.Select(c=>c.Id))==(all?AllCarsHash:ActiveCarsHash);

    private static string PersonText(PeoplePerson p)=>p.Fio+" "+p.Post+" "+p.Birth+" "+p.Note;
    private static string CarText(PeopleCar c)=>c.Model+" "+c.Plate+" "+c.Note;
    private static PeoplePerson[] PeopleFor(SqlCarActiveCommand.Snapshot snapshot,string query)=>snapshot.People
        .Where(p=>PersonText(p).Contains(PeopleRules.Clean(query),StringComparison.CurrentCultureIgnoreCase)).ToArray();
    private static PeopleCar[] CarsFor(SqlCarActiveCommand.Snapshot snapshot,string query)=>snapshot.Cars
        .Where(c=>CarText(c).Contains(PeopleRules.Clean(query),StringComparison.CurrentCultureIgnoreCase)).ToArray();
    private static string PartialQuery(SqlCarActiveCommand.Snapshot snapshot)
    {
        // Use an actual existing searchable token in memory only. Do not
        // log names, plates, notes, addresses or the query string.
        foreach(var p in snapshot.People)
            foreach(var value in new[]{p.Post,p.Fio,p.Note})
                foreach(var part in PeopleRules.Clean(value).Split(' ',StringSplitOptions.RemoveEmptyEntries))
                {
                    var found=PeopleFor(snapshot,part).Length;
                    if(found>0&&found<snapshot.People.Count)return part;
                }
        throw new InvalidOperationException("FINAL_QA_PEOPLE_SEARCH_COUNT: no genuine partial positive search candidate");
    }
    private static SqlCarActiveCommand.Snapshot? Basis(PeopleView view)=>F<SqlCarActiveCommand.Snapshot?>(view,"_scopedBasis");
    private static bool Ready(PeopleView view,SqlCarActiveCommand.Snapshot expected,SqlCarActiveCommand.Snapshot? prior=null)
    {
        if(!view.IsLoaded||!view.IsVisible||F<bool>(view,"_loading")||F<CancellationTokenSource?>(view,"_initialCancellation") is not null||
            F<CancellationTokenSource?>(view,"_reloadCancellation") is not null||Basis(view) is not { } basis||ReferenceEquals(basis,prior))return false;
        Need(view.ScopedAdmissionCurrent&&F<long?>(view,"_objectId") is null&&Same(basis,expected)&&
            F<SqlWriteFeedCursor?>(view,"_scopedObservedCursor")?.IsSameCompletedCheckpoint(expected.Cursor)==true&&
            !F<bool>(view,"_operationBusy")&&!F<bool>(view,"_inlinePending")&&F<object?>(view,"_pendingCarActive") is null,
            "current native People owner/basis differs or mutation pending");
        var people=Named<DataGrid>(view,"PeopleGrid");var cars=Named<DataGrid>(view,"CarsGrid");
        Need(people.IsReadOnly&&cars.IsReadOnly&&Object.ReferenceEquals(F<object>(view,"_scopedCarsSource"),F<object>(view,"_cars"))&&
            F<List<PeoplePerson>>(view,"_people").SequenceEqual(expected.People)&&F<List<PeopleCar>>(view,"_cars").SequenceEqual(expected.Cars),
            "native directory backing rows or read-only policy differs");
        Need(view.FindName("ImportButton") is null,"removed Excel import button is still present");
        foreach(var name in new[]{"PersonUpButton","PersonDownButton","PersonAddButton","PersonActiveButton",
            "PersonDeleteButton","CarUpButton","CarDownButton","CarAddButton","CarDeleteButton"})
            Need(!Named<Button>(view,name).IsEnabled,"unsupported directory writer became available: "+name);
        Need(Named<FrameworkElement>(view,"HistoryPanel").Visibility==Visibility.Collapsed&&
            Named<FrameworkElement>(view,"AccessOptions").Visibility==Visibility.Collapsed&&
            Named<Button>(view,"OrdersButton").Visibility==Visibility.Collapsed&&Named<Button>(view,"ExportButton").Visibility==Visibility.Collapsed,
            "global directory opened access export/Orders route");
        return true;
    }
    private static bool ProjectionReady(PeopleView view,SqlCarActiveCommand.Snapshot snapshot,string query)
    {
        if(!Ready(view,snapshot))return false;
        if(Named<TextBox>(view,"SearchBox").Text!=query)return false;
        var p=PeopleFor(snapshot,query);var c=CarsFor(snapshot,query);
        var pg=Named<DataGrid>(view,"PeopleGrid");var cg=Named<DataGrid>(view,"CarsGrid");
        if(pg.Items.Count!=p.Length||cg.Items.Count!=c.Length)return false;
        Need(pg.Items.OfType<PeoplePerson>().SequenceEqual(p)&&cg.Items.OfType<PeopleCar>().SequenceEqual(c),
            "actual filtered native rows differ");
        return true;
    }
    private static void CheckCounter(PeopleView view,SqlCarActiveCommand.Snapshot snapshot,string query,bool requireFixed,string phase)
    {
        Need(ProjectionReady(view,snapshot,query),"actual filtered native directory did not settle: "+phase);
        var people=PeopleFor(snapshot,query).Length;var cars=CarsFor(snapshot,query).Length;
        var expectedShown=requireFixed?people:snapshot.People.Count;
        var totalActive=snapshot.People.Count(p=>p.Active);
        // "active" continues to describe the loaded directory, while the
        // explicit shown count belongs to its actual current projection.
        Need(Named<TextBlock>(view,"PeopleCount").Text==$"\u0440\u0430\u0431\u043e\u0442\u0430\u044e\u0442 {totalActive}, \u043f\u043e\u043a\u0430\u0437\u0430\u043d\u043e {expectedShown}",
            "people count differs from expected baseline/fixed semantics: "+phase);
        Need(Named<TextBlock>(view,"CarsCount").Text==$"{snapshot.Cars.Count} \u0430\u0432\u0442\u043e",
            "unlabelled car total changed: "+phase);
        Console.WriteLine($"FINAL_QA_PEOPLE_COUNT phase={phase} active_total={totalActive} directory_people={snapshot.People.Count} visible_people={people} displayed_people={expectedShown} directory_cars={snapshot.Cars.Count} visible_cars={cars} accurate={expectedShown==people}");
    }
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual People button unavailable");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private static Button Clear(PeopleView view)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(view)
        .Single(b=>Equals(b.Content,"\u041e\u0447\u0438\u0441\u0442\u0438\u0442\u044c"));
    private static Button Close(PeopleView view)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(view)
        .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c"));

    internal static int Run(string manifestPath,bool requireFixed)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            Need(AllPeople>=ActivePeople&&ActiveCars>=0&&AllCars>=ActiveCars&&
                new[]{ActivePeopleHash,AllPeopleHash,ActiveCarsHash,AllCarsHash}.All(h=>h.Length==64),
                "exact native inventory pins not populated");
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;var nonce=lease.Nonce;
            Need(nonce=="f760f0006bf9444e812ea1c1b722ccd9"&&lease.Cursor.ProtocolEpoch==Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f")&&!lease.Cursor.IsPartial,
                "exact supplied A deployment/epoch differs");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce);
            Need(journal==0,"supplied read-only A journal no longer pristine");
            var active=Await(SqlCarActiveCommand.CaptureOwnedSchema32Async(cs,nonce,false,lease.Cursor));
            var all=Await(SqlCarActiveCommand.CaptureOwnedSchema32Async(cs,nonce,true,active.Cursor));
            Need(Pin(active,false)&&Pin(all,true)&&active.Cursor.IsSameCompletedCheckpoint(lease.Cursor)&&all.Cursor.IsSameCompletedCheckpoint(active.Cursor)&&
                all.People.Where(p=>p.Active).SequenceEqual(active.People)&&all.Cars.Where(c=>c.Active).SequenceEqual(active.Cars)&&
                all.People.Where(p=>!p.Active).Select(p=>p.Id).SequenceEqual(new long[]{13})&&all.Cars.All(c=>c.Active),
                "exact native active/all directory inventory differs");
            var positive=PartialQuery(active);
            var missing="GMC-finalqa-people-missing-"+Guid.NewGuid().ToString("N");
            Need(PeopleFor(all,missing).Length==0&&CarsFor(all,missing).Length==0,"zero-result query not absent in exact inventory");
            Console.WriteLine($"FINAL_QA_PEOPLE_BASELINE active_people={ActivePeople} all_people={AllPeople} active_cars={ActiveCars} all_cars={AllCars} journal=0 exact_ids_hashes=true");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-people-search-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native People workspace shell");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");
            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_PEOPLE_SEARCH_COUNT timeout in isolated read-only check");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(145),Timeout.InfiniteTimeSpan);
            var top=Named<MenuItem>(shell,"MainMenuItem");top.IsSubmenuOpen=true;
            var menu=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041b\u044e\u0434\u0438 \u0438 \u0430\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u0438 (\u0434\u043b\u044f \u0434\u043e\u043f\u0443\u0441\u043a\u0430)\u2026"));
            Need(top.IsEnabled&&menu.IsEnabled&&top.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,menu)),"actual People menu unavailable");
            var host=Named<ContentControl>(shell,"PeopleWorkspaceHost");var tabs=Named<TabControl>(shell,"AuxWorkspaceTabs");
            var peopleTab=Named<TabItem>(shell,"PeopleWorkspaceTab");var documentsTab=Named<TabItem>(shell,"DocumentsWorkspaceTab");
            var time=Stopwatch.StartNew();
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menu));top.IsSubmenuOpen=false;
            Program.PumpUntil(()=>host.Content is PeopleView current&&ReferenceEquals(tabs.SelectedItem,peopleTab)&&
                host.Visibility==Visibility.Visible&&ProjectionReady(current,active,""),"actual embedded native People directory");
            var view=(PeopleView)host.Content;
            Need(ReferenceEquals(F<PeopleView?>(shell,"_peopleWorkspace"),view)&&!Named<CheckBox>(view,"ShowInactive").IsChecked.GetValueOrDefault(),
                "actual People workspace owner/default inactive filter differs");
            Console.WriteLine($"FINAL_QA_PEOPLE_TIMING initial_native_ready_ms={time.Elapsed.TotalMilliseconds:F2}");
            CheckCounter(view,active,"",requireFixed,"initial");
            var search=Named<TextBox>(view,"SearchBox");var cars=Named<DataGrid>(view,"CarsGrid");var carButton=Named<Button>(view,"CarActiveButton");
            Need(cars.SelectedItem is null&&!carButton.IsEnabled,"unselected active mutation available");
            if(cars.Items.Count>0)
            {
                cars.SelectedIndex=0;Need(carButton.IsEnabled,"current native car should have selected action paint only");
            }
            var basis=Basis(view);
            time.Restart();search.Text=positive;
            Program.PumpUntil(()=>ProjectionReady(view,active,positive),"actual genuine positive directory search");
            Need(ReferenceEquals(Basis(view),basis),"local positive search unexpectedly replaced native snapshot");
            CheckCounter(view,active,positive,requireFixed,"positive");
            Console.WriteLine($"FINAL_QA_PEOPLE_TIMING positive_search_ms={time.Elapsed.TotalMilliseconds:F2}");
            time.Restart();search.Text=missing;
            Program.PumpUntil(()=>ProjectionReady(view,active,missing),"actual zero directory search");
            Need(ReferenceEquals(Basis(view),basis)&&cars.SelectedItem is null&&!carButton.IsEnabled,
                "empty search retained stale native car/action or replaced snapshot");
            CheckCounter(view,active,missing,requireFixed,"empty");
            Console.WriteLine($"FINAL_QA_PEOPLE_TIMING zero_search_ms={time.Elapsed.TotalMilliseconds:F2}");
            time.Restart();Click(Clear(view));
            Program.PumpUntil(()=>ProjectionReady(view,active,""),"actual directory Clear search");
            Need(ReferenceEquals(Basis(view),basis),"local Clear unexpectedly replaced native snapshot");
            CheckCounter(view,active,"",requireFixed,"clear");
            Console.WriteLine($"FINAL_QA_PEOPLE_TIMING clear_ms={time.Elapsed.TotalMilliseconds:F2}");

            // Real check-box and retained workspace tab events; fresh native
            // read required, no forced visibility/loading/cursor state.
            var inactive=Named<CheckBox>(view,"ShowInactive");time.Restart();inactive.IsChecked=true;
            Program.PumpUntil(()=>Ready(view,all,basis)&&ProjectionReady(view,all,""),"actual ShowInactive native reload");
            CheckCounter(view,all,"",requireFixed,"show_inactive");
            Console.WriteLine($"FINAL_QA_PEOPLE_TIMING show_inactive_native_ms={time.Elapsed.TotalMilliseconds:F2}");
            basis=Basis(view);tabs.SelectedItem=documentsTab;
            Program.PumpUntil(()=>ReferenceEquals(tabs.SelectedItem,documentsTab)&&!view.IsVisible&&host.Visibility==Visibility.Collapsed,
                "actual People away tab");
            time.Restart();tabs.SelectedItem=peopleTab;
            Program.PumpUntil(()=>ReferenceEquals(host.Content,view)&&ReferenceEquals(tabs.SelectedItem,peopleTab)&&
                host.Visibility==Visibility.Visible&&Ready(view,all,basis)&&ProjectionReady(view,all,""),"actual retained People tab return with current native read");
            CheckCounter(view,all,"",requireFixed,"return");
            Console.WriteLine($"FINAL_QA_PEOPLE_TIMING return_native_ms={time.Elapsed.TotalMilliseconds:F2}");
            basis=Basis(view);inactive.IsChecked=false;
            Program.PumpUntil(()=>Ready(view,active,basis)&&ProjectionReady(view,active,""),"actual active-only native reload");
            CheckCounter(view,active,"",requireFixed,"active_only");
            Need(F<ICollection>(view,"_scopedUndo").Count==0&&F<ICollection>(view,"_scopedRedo").Count==0&&
                F<object?>(view,"_pendingCarActive") is null,"read-only directory audit created write or history");
            Click(Close(view));
            Program.PumpUntil(()=>host.Content is null&&F<PeopleView?>(shell,"_peopleWorkspace") is null&&
                ReferenceEquals(tabs.SelectedItem,documentsTab)&&tabs.Visibility==Visibility.Collapsed,"actual clean People workspace close");
            var after=Await(SqlCarActiveCommand.CaptureOwnedSchema32Async(cs,nonce,true,all.Cursor));
            Need(Same(after,all)&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal&&!File.Exists(guard.ReportPath),
                "read-only People search/tab actions changed native directory or journal");
            Console.WriteLine($"FINAL_QA_PEOPLE_SEARCH_COUNT_RESULT mode={(requireFixed?"fixed":"baseline")} actual_menu=true native_current_scope=true positive_and_zero_counter_correct={requireFixed} clear_correct=true inactive_reload=true retained_tab_current=true read_only_protected=true current_car_paint_only={ActiveCars>0} empty_car_action_disabled=true clean_close=true journal=0->0 native_unchanged=true meta_rev=0 import_export_file_or_mutation=false personal_values_logged=false timing=dispatcher_sample");
            return 0;
        }
        catch(Exception ex)
        {
            // Avoid emitting unexpected native data values; our own assertion
            // reasons and stack locations are sufficient for this audit.
            Console.Error.WriteLine(ex.GetType().Name+": "+(ex.Message.StartsWith("FINAL_QA_PEOPLE_SEARCH_COUNT:",StringComparison.Ordinal)||ex is TimeoutException?ex.Message:"read-only check failed"));
            Console.Error.WriteLine(ex.StackTrace);return 1;
        }
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
