using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Read-only standard supplied-A actual object-card access history. The
// existing native historical details (not the current directory) are
// compared only in memory. No file path, personal value, or export is read.
internal static class RuntimeFinalQaAccessHistoryChecks
{
    private const int ObjectId=4;
    private static readonly long[] HeaderIds=[7,4,3,2,1];
    private const long FirstId=7,SecondId=4;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_ACCESS_HISTORY: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();
    private sealed record NativeHistory(SqlWriteFeedCursor Cursor,SqlServerPeopleAccess.Issue[] Headers,
        AccessListHistoryPreview.Row[] First,AccessListHistoryPreview.Row[] Second);
    private static int People(IReadOnlyList<AccessListHistoryPreview.Row> rows)=>rows.Count(row=>row.Kind=="\u0421\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a");
    private static int Cars(IReadOnlyList<AccessListHistoryPreview.Row> rows)=>rows.Count(row=>row.Kind=="\u0410\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u044c");
    private static NativeHistory Native(string cs,string nonce,SqlWriteFeedCursor floor)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var snapshot=Await(SqlServerPeopleAccess.IssuedListsAsync(cs,nonce,floor,ObjectId,timeout.Token));
        Need(snapshot.Cursor.IsSameCompletedCheckpoint(floor)&&!snapshot.More&&snapshot.Items.Select(h=>h.Id).SequenceEqual(HeaderIds)&&
            snapshot.Items.All(h=>h.ObjectId==ObjectId),"exact supplied A native history headers differ");
        var first=Await(SqlServerPeopleAccess.IssuedListRowsAsync(cs,nonce,snapshot.Cursor,ObjectId,
            snapshot.Items.Single(h=>h.Id==FirstId),timeout.Token));
        var second=Await(SqlServerPeopleAccess.IssuedListRowsAsync(cs,nonce,first.Cursor,ObjectId,
            snapshot.Items.Single(h=>h.Id==SecondId),timeout.Token));
        Need(first.Cursor.IsSameCompletedCheckpoint(snapshot.Cursor)&&second.Cursor.IsSameCompletedCheckpoint(first.Cursor)&&
            first.Rows.Count==29&&People(first.Rows)==24&&Cars(first.Rows)==5&&
            second.Rows.Count==28&&People(second.Rows)==24&&Cars(second.Rows)==4,
            "exact historical compositions (not current directory) differ");
        return new(snapshot.Cursor,snapshot.Items.ToArray(),first.Rows.ToArray(),second.Rows.ToArray());
    }
    private static bool Same(NativeHistory a,NativeHistory b)=>a.Cursor.IsSameCompletedCheckpoint(b.Cursor)&&
        a.Headers.SequenceEqual(b.Headers)&&a.First.SequenceEqual(b.First)&&a.Second.SequenceEqual(b.Second);
    private static TextBlock Status(DockPanel panel)=>panel.Children.OfType<TextBlock>().Single();
    private static ComboBox Picker(DockPanel panel)=>panel.Children.OfType<ComboBox>().Single();
    private static DataGrid Grid(DockPanel panel)=>panel.Children.OfType<DataGrid>().Single();
    private static bool SelectedReady(ComboBox picker,DataGrid grid,TextBlock status,SqlServerPeopleAccess.Issue selected,
        AccessListHistoryPreview.Row[] rows)
    {
        if(!picker.IsEnabled||!Equals(picker.SelectedItem,selected)||grid.ItemsSource is null||grid.Items.Count!=rows.Length)return false;
        Need(grid.Items.OfType<AccessListHistoryPreview.Row>().SequenceEqual(rows),"actual selected historical composition differs");
        return status.Text==$"\u0421\u043e\u0441\u0442\u0430\u0432 \u043d\u0430 \u0434\u0430\u0442\u0443 \u0432\u044b\u0434\u0430\u0447\u0438, \u0437\u0430\u043f\u0438\u0441\u0435\u0439: {rows.Length}.";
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
            var owner=lease.Objects.Single(o=>o.Id==ObjectId&&!o.Archived);
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce);
            Need(journal==0,"supplied read-only A journal no longer pristine");
            var expected=Native(cs,nonce,lease.Cursor);
            Console.WriteLine("FINAL_QA_ACCESS_BASELINE object=4 headers=5 ids=7,4,3,2,1 first=7 people=24 cars=5 second=4 people=24 cars=4 journal=0 no_more=true");
            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-access-history-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native access history shell");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");
            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(shell,"NavigationTree");
            var node=RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items).Single(n=>n.Tag is ObjectRow {Id:ObjectId,Archived:false});
            node.IsSelected=true;
            var host=Named<ContentControl>(shell,"PageHost");var page=Named<FrameworkElement>(shell,"ObjectPage");
            Program.PumpUntil(()=>ReferenceEquals(host.Content,page)&&F<ObjectRow?>(shell,"_selectedObject") is {Id:ObjectId,Archived:false}&&
                F<int?>(shell,"_displayedObjectId")==ObjectId&&!F<bool>(shell,"_objectCardTransitionPending")&&page.IsLoaded&&page.IsVisible,
                "actual object4 access card ready");
            var entry=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(page).Single(b=>Equals(b.Content,"\u0414\u043e\u043f\u0443\u0441\u043a"));
            Need(node.IsSelected&&entry.IsVisible&&entry.IsEnabled,"real object access button unavailable");
            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_ACCESS_HISTORY timeout in isolated read-only check");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(145),Timeout.InfiniteTimeSpan);
            var title="\u0421\u043f\u0438\u0441\u043a\u0438 \u0434\u043e\u043f\u0443\u0441\u043a\u0430 \u00b7 "+owner.Name;
            var first=expected.Headers.Single(h=>h.Id==FirstId);var second=expected.Headers.Single(h=>h.Id==SecondId);
            Window? seen=null;Exception? failure=null;bool closed=false;var phase=0;
            var watch=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==shell&&w.IsLoaded&&w.Title==title);
                if(dialog is null)return;
                try
                {
                    Need(seen is null||ReferenceEquals(seen,dialog),"unexpected replacement access history window");
                    if(seen is null){seen=dialog;dialog.Closed+=(_,_)=>closed=true;}
                    Need(dialog.Content is DockPanel,"unexpected access history surface");
                    var panel=(DockPanel)dialog.Content;var picker=Picker(panel);var grid=Grid(panel);var status=Status(panel);
                    Need(grid.IsReadOnly&&!grid.CanUserAddRows&&!grid.CanUserDeleteRows&&grid.Columns.Count==3&&
                        !panel.Children.OfType<Button>().Any(),"access history gained mutation/file actions or columns differ");
                    if(phase==0)
                    {
                        if(!picker.IsEnabled||picker.ItemsSource is null)return;
                        Need(picker.Items.OfType<SqlServerPeopleAccess.Issue>().SequenceEqual(expected.Headers)&&
                            picker.SelectedIndex==-1&&grid.Items.Count==0&&grid.ItemsSource is null&&
                            status.Text=="\u0412\u044b\u0431\u0435\u0440\u0438\u0442\u0435 \u0440\u0430\u043d\u0435\u0435 \u0432\u044b\u0434\u0430\u043d\u043d\u044b\u0439 \u0441\u043f\u0438\u0441\u043e\u043a. \u041d\u043e\u0432\u044b\u0439 \u0441\u043f\u0438\u0441\u043e\u043a \u043d\u0435 \u0444\u043e\u0440\u043c\u0438\u0440\u0443\u0435\u0442\u0441\u044f.",
                            "actual header selection/initial read-only history differs");
                        Console.WriteLine($"FINAL_QA_ACCESS_HEADERS exact_native=5 no_selection=true readonly_columns=3 dispatcher_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=1;watch.Restart();
                        // Real ComboBox selection by the mounted native item,
                        // not a call to a private handler or fabricated row.
                        picker.SelectedIndex=0;return;
                    }
                    if(phase==1)
                    {
                        if(!SelectedReady(picker,grid,status,first,expected.First))return;
                        Console.WriteLine($"FINAL_QA_ACCESS_SELECTED id=7 people=24 cars=5 rows=29 exact_native=true dispatcher_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=2;watch.Restart();picker.SelectedIndex=1;return;
                    }
                    if(phase==2)
                    {
                        if(!SelectedReady(picker,grid,status,second,expected.Second))return;
                        Console.WriteLine($"FINAL_QA_ACCESS_SELECTED id=4 people=24 cars=4 rows=28 exact_native=true dispatcher_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=3;timer.Stop();dialog.Close(); // actual normal Window Close/Closed route; no custom close button
                    }
                }
                catch(Exception ex){failure=ex;timer.Stop();dialog.Close();}
            };
            timer.Start();
            try{entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,entry));}
            finally{timer.Stop();}
            if(failure is not null)throw failure;
            Need(phase==3&&closed&&seen is not null&&!Application.Current.Windows.OfType<Window>().Any(w=>w.Owner==shell&&w.Title==title)&&
                ReferenceEquals(host.Content,page)&&F<ObjectRow?>(shell,"_selectedObject") is {Id:ObjectId},
                "actual historical access window did not close cleanly on original object");
            var after=Native(cs,nonce,expected.Cursor);
            Need(Same(after,expected)&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal&&!File.Exists(guard.ReportPath),
                "read-only historical composition changed native data or journal");
            Console.WriteLine("FINAL_QA_ACCESS_HISTORY_RESULT actual_object_access_button=true exact_owner=4 headers=5 two_real_selections=true immutable_historical_compositions=true correct_status_counts=true read_only=true clean_close=true journal=0->0 native_unchanged=true meta_rev=0 external_shell_or_file_or_writer=false personal_values_logged=false timing=dispatcher_sample");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name+": "+(ex.Message.StartsWith("FINAL_QA_ACCESS_HISTORY:",StringComparison.Ordinal)||ex is TimeoutException?ex.Message:"read-only check failed"));
            Console.Error.WriteLine(ex.StackTrace);return 1;
        }
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
