using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native read-only A: actual estimate toolbar -> owned catalogue picker.
// Page marking changes ONLY the dialog's temporary selection; no Accept,
// confirmation, native insert, writer, or global input is invoked.
internal static class RuntimeFinalQaCatalogPickerPageChecks
{
    private const int Document=39,Owner=13,Anchor=16762,SystemId=1642,PageSize=200;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),
        Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_CATALOG_PICKER_PAGE: "+why);
    }

    private static object? F(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)??
        target.GetType().GetProperty(name,Members)?.GetValue(target);
    private static T Field<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    private static string PageIdsHash(IEnumerable<SqlServerWorkspaceNavigation.CatalogEntry> rows)=>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",",
            rows.Select(r=>r.Id.ToString(CultureInfo.InvariantCulture))))));

    // Exact currently visible Button.Click route. For the debounce test keep
    // both actual clicks in the same dispatcher turn as the TextChanged;
    // no sleeps/forced request state, and never raise a disabled button.
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsLoaded&&button.IsEnabled,"actual page action inaccessible");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Search(TextBox filter,string text)
    {
        Need(filter.IsLoaded&&filter.IsVisible&&filter.IsEnabled&&!filter.IsReadOnly,"actual search unavailable");
        ((IValueProvider)new TextBoxAutomationPeer(filter).GetPattern(PatternInterface.Value)!).SetValue(text);
        Need(filter.Text==text,"actual search did not receive the value");
    }

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? main=null;
        var step="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_CATALOG_PICKER_PAGE_EXPECT");
            Need(expectation is "old-enables" or "fixed-disables","explicit baseline/fixed expectation required");
            var old=expectation=="old-enables";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(
                connection,nonce,Database,DatabaseGuid,Epoch,includeNumberAdmission:true,
                document:Document,objectId:Owner,positions:16);
            Need(lease.Documents.Single(d=>d.Id==Document) is {ObjectId:Owner,Positions:16,Locked:false},
                "exact supplied opening card differs");
            var before=Native();
            Need(before.Journal==0&&before.IncomingBase==0,"exact pristine standalone native basis required");

            // Confirm genuine native catalogue data, disjoint first/second
            // pages and exact zero-result input before showing the dialog.
            const string zeroSearch="zzgmcqaemptycatalogf3b49a7e42165c0d";
            (IReadOnlyList<SqlServerWorkspaceNavigation.CatalogEntry> Rows,SqlWriteFeedCursor Cursor) ReadPage(
                string search,int skip,SqlWriteFeedCursor floor)=>Await(SqlServerWorkspaceNavigation.CatalogOwnedPageAsync(
                    connection,nonce,search,skip,PageSize+1,floor,CancellationToken.None,includeEstimateOffer:true));
            var first=ReadPage("",0,before.Cursor);
            var second=ReadPage("",PageSize,first.Cursor);
            var empty=ReadPage(zeroSearch,0,second.Cursor);
            var firstRows=first.Rows.Take(PageSize).ToArray();
            var secondRows=second.Rows.Take(PageSize).ToArray();
            var firstIds=firstRows.Select(r=>r.Id).ToHashSet();
            var secondIds=secondRows.Select(r=>r.Id).ToHashSet();
            Need(first.Rows.Count==PageSize+1&&second.Rows.Count==PageSize+1&&firstIds.Count==PageSize&&secondIds.Count==PageSize&&
                !firstIds.Overlaps(secondIds)&&empty.Rows.Count==0&&
                first.Rows[0].Id==218&&firstRows[^1].Id==2372&&first.Rows[^1].Id==2371&&
                second.Rows[0].Id==2371&&secondRows[^1].Id==3751&&second.Rows[^1].Id==3747&&
                PageIdsHash(firstRows)=="B6B2AA254FA5699059BB798D2EF170D37AB0F998D8D0D721CC5D5F8E8D6F870C"&&
                PageIdsHash(secondRows)=="8E36ADDDFDF2169F3F2621C3FCD83555882260E40284E7C52A3E2D5FBED63A70"&&
                first.Rows.Concat(second.Rows).All(r=>r.Id>0&&r.EstimateOffer is not null)&&
                first.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&
                second.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&empty.Cursor.IsSameCompletedCheckpoint(before.Cursor),
                "exact native catalogue did not provide two disjoint offer pages plus zero-result query");
            Console.WriteLine($"FINAL_QA_CATALOG_PAGE_NATIVE first={firstRows.Length} second={secondRows.Length} empty=0 offers_exact=true journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-catalog-page-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();
            main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual native shell");
            Need(init.GetAwaiter().GetResult(),"actual native shell failed");
            main.RetentionOpen(Document);
            var host=(ContentControl)main.FindName("PageHost");
            Program.PumpUntil(()=>F(main,"_openDocumentId") is int id&&id==Document&&host.Content is EstimateView p&&
                p.IsLoaded&&p.IsVisible&&p.CanTransferDocument&&!p.HasCellRecovery&&!p.HasUnsettledCacheWrites,
                "actual current settled document");
            var page=(EstimateView)host.Content;
            var grid=(DataGrid)page.FindName("EstimateGrid");
            var toolbar=(Button)page.FindName("CatalogAddButton");
            bool Ready()=>F(main,"_openDocumentId") is int id&&id==Document&&ReferenceEquals(host.Content,page)&&
                page.IsLoaded&&page.IsVisible&&page.CanTransferDocument&&!page.HasCellRecovery&&!page.HasUnsettledCacheWrites&&
                F(page,"_materialsPrewarmScheduled") is false&&F(page,"_scopedCellBurst") is null&&
                F(page,"_publishedEstimateRevision") is string published&&published.Length>0&&
                Equals(published,F(page,"_serverRevision"))&&TableColumnMenu.CanChange(grid);
            Program.PumpUntil(Ready,"actual clean estimate layout");
            var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==Anchor&&!r.IsSystem);
            Need(row.Source.SystemId==SystemId&&!row.IsSub&&!row.IsVirtual&&!row.IsAreaSummary&&!row.OutOfKp&&
                row.Source.ParentPositionId is null&&!EstimateStatistics.IsWorkName(row.Source.Name),"exact native anchor differs");
            var originals=Field<IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>?>(page,"_scopedPositionInsertOriginals");
            Need(originals is not null&&originals.TryGetValue(SystemId,out var section)&&
                section.RequiresProtectedIdentity&&section.SystemId==SystemId&&
                Equals(section.Identity,F(page,"_scopedStructureIdentity"))&&
                section.Members is [{Id:Anchor,ParentId:null,Order:0,StageSource:null,Outside:false}],
                "exact protected insertion member basis differs");
            var name=grid.Columns.Single(c=>c.SortMemberPath=="name"&&c.Visibility==Visibility.Visible);
            grid.ScrollIntoView(row,name);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,name)??
                throw new InvalidOperationException("Exact physical anchor cell not realized");
            GridEditingChecks.Click(cell,1);
            Need(ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentItem,row)&&
                grid.SelectedItems.Count==1&&!cell.IsEditing,"actual single selection did not choose the native anchor");
            // Observe the actual existing insertion guard; never invoke or
            // force its writer. This must be a placement picker, not browse-only.
            bool AnchorAdmitted()=>typeof(EstimateView).GetMethod("CanStartScopedPositionInsert",Members)!
                .Invoke(page,new object?[]{row,false,null}) is true;
            Program.PumpUntil(()=>Ready()&&AnchorAdmitted()&&toolbar.IsVisible&&toolbar.IsEnabled&&
                Equals(toolbar.Content,"\u0418\u0437 \u0441\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a\u0430"),
                "exact current toolbar and placement owner");
            Console.WriteLine($"FINAL_QA_CATALOG_PAGE_TOOLBAR id={row.Id} system={row.Source.SystemId} native_anchor_admitted=true visible=true enabled=true");

            var phase=0;
            CatalogPickerWindow? opened=null;
            Exception? failure=null;
            Dictionary<long,CatalogPickRow>? retained=null;
            var oldActionClicks=0;
            var clock=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                CatalogPickerWindow? dialog=null;
                try
                {
                    if(clock.Elapsed>TimeSpan.FromSeconds(45))throw new TimeoutException("native catalogue picker phase "+phase);
                    // The actual command must open the precise placement
                    // dialog, not the read-only reference-management window.
                    var wrong=Application.Current.Windows.OfType<CatalogWindow>().SingleOrDefault(w=>w.Owner==main);
                    if(wrong is not null)
                    {
                        wrong.Close();
                        throw new InvalidOperationException("toolbar opened browse-only catalogue instead of owned picker");
                    }
                    dialog=Application.Current.Windows.OfType<CatalogPickerWindow>().SingleOrDefault(w=>w.Owner==main);
                    if(dialog is null||!dialog.IsLoaded)return;
                    Need(opened is null||ReferenceEquals(opened,dialog),"actual picker was replaced");
                    opened=dialog;
                    var owner=Field<Func<bool>?>(dialog,"_scopedOwner");
                    Need(owner is not null&&owner()&&ReferenceEquals(main.FindName("PageHost"),host)&&
                        ReferenceEquals(host.Content,page)&&ReferenceEquals(grid.SelectedItem,row)&&
                        ReferenceEquals(grid.CurrentItem,row)&&grid.SelectedItems.Count==1,
                        "native placement owner/selection changed");
                    var filter=Field<TextBox>(dialog,"_filter");
                    var items=Field<DataGrid>(dialog,"_items");
                    var buttons=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog).ToArray();
                    Button Action(string caption)=>buttons.Single(b=>Equals(b.Content,caption));
                    var mark=Action("\u041e\u0442\u043c\u0435\u0442\u0438\u0442\u044c \u0441\u0442\u0440\u0430\u043d\u0438\u0446\u0443");
                    var clear=Action("\u0421\u043d\u044f\u0442\u044c \u043d\u0430 \u0441\u0442\u0440\u0430\u043d\u0438\u0446\u0435");
                    var cancel=buttons.Single(b=>b.IsCancel&&Equals(b.Content,"\u041e\u0442\u043c\u0435\u043d\u0430"));
                    var prev=Field<Button>(dialog,"_prev");
                    var next=Field<Button>(dialog,"_next");
                    var add=Field<Button>(dialog,"_add");
                    var rows=Field<IReadOnlyList<CatalogPickRow>>(dialog,"_rows");
                    var chosen=Field<Dictionary<long,CatalogPickRow>>(dialog,"_chosen");
                    var ready=Field<bool>(dialog,"_pageReady");
                    var index=Field<int>(dialog,"_page");
                    Need(mark.IsVisible&&clear.IsVisible&&mark.IsLoaded&&clear.IsLoaded,
                        "actual page actions are not mounted");
                    Need(dialog.Picked.Count==0&&dialog.PickedScoped.Count==0,
                        "read-only test must never accept catalogue picks");
                    void CheckPage(IReadOnlyList<SqlServerWorkspaceNavigation.CatalogEntry> expected,int pageIndex)
                    {
                        Need(ready&&index==pageIndex&&rows.Count==expected.Count&&
                            ReferenceEquals(items.ItemsSource,rows)&&items.Items.OfType<CatalogPickRow>().SequenceEqual(rows)&&
                            rows.Select(r=>r.Id).SequenceEqual(expected.Select(r=>r.Id))&&
                            rows.Zip(expected).All(pair=>Equals(pair.First.ScopedOffer,pair.Second)&&
                                pair.First.Name==pair.Second.Name&&pair.First.Unit==pair.Second.Unit&&
                                pair.First.Price==pair.Second.Price&&pair.First.PurchasePrice==pair.Second.PurchasePrice&&pair.First.Qty=="1"),
                            "actual published page/original catalogue offers differ");
                    }
                    bool ExactRetained()=>retained is not null&&chosen.Count==retained.Count&&
                        retained.All(p=>chosen.TryGetValue(p.Key,out var kept)&&ReferenceEquals(kept,p.Value)&&kept.Selected&&kept.Qty=="1");
                    void InertActions(string part)
                    {
                        var markEnabled=mark.IsEnabled;var clearEnabled=clear.IsEnabled;
                        if(old)
                        {
                            Need(markEnabled&&clearEnabled,"baseline page actions are not both enabled at "+part);
                            Click(mark);Click(clear);oldActionClicks+=2;
                        }
                        else Need(!markEnabled&&!clearEnabled,"fixed page actions remain enabled at "+part);
                        Need(ExactRetained(),"inactive/empty page action lost retained selections at "+part);
                        Console.WriteLine($"FINAL_QA_CATALOG_PAGE_INERT phase={part} mark_enabled={markEnabled} clear_enabled={clearEnabled} actual_clicks={(old?2:0)} retained={chosen.Count} retained_exact=true");
                    }

                    if(phase==0)
                    {
                        if(!ready)return;
                        CheckPage(firstRows,0);
                        Need(mark.IsEnabled&&clear.IsEnabled&&next.IsEnabled&&!prev.IsEnabled&&chosen.Count==0&&
                            rows.All(r=>!r.Selected),"first genuine page actions are not initially ready");
                        Click(mark);
                        retained=chosen.ToDictionary(p=>p.Key,p=>p.Value);
                        Need(retained.Keys.ToHashSet().SetEquals(firstIds)&&rows.All(r=>r.Selected)&&ExactRetained(),
                            "actual mark-page did not select the whole visible page");
                        Console.WriteLine($"FINAL_QA_CATALOG_PAGE_MARK actual_marked={chosen.Count} exact_visible_page=true");
                        Search(filter,zeroSearch); // synchronous actual WPF Value/TextChanged
                        Need(!Field<bool>(dialog,"_pageReady")&&ReferenceEquals(Field<IReadOnlyList<CatalogPickRow>>(dialog,"_rows"),rows)&&
                            !add.IsEnabled&&!prev.IsEnabled&&!next.IsEnabled,"search did not synchronously invalidate the existing page");
                        InertActions("debounce");
                        phase=1;return;
                    }
                    if(!ready)return;
                    if(phase==1)
                    {
                        CheckPage([],0);
                        Need(filter.Text==zeroSearch&&ExactRetained()&&add.IsEnabled&&!prev.IsEnabled&&!next.IsEnabled,
                            "settled zero-page lost off-page selection/add semantics");
                        InertActions("settled_zero");
                        Search(filter,"");
                        phase=2;return;
                    }
                    if(phase==2)
                    {
                        CheckPage(firstRows,0);
                        Need(filter.Text==""&&ExactRetained()&&rows.All(r=>r.Selected&&ReferenceEquals(retained![r.Id],r))&&
                            mark.IsEnabled&&clear.IsEnabled&&next.IsEnabled&&!prev.IsEnabled,"cleared search did not restore exact marked page");
                        Click(next);phase=3;return;
                    }
                    if(phase==3)
                    {
                        CheckPage(secondRows,1);
                        Need(ExactRetained()&&rows.All(r=>!r.Selected)&&mark.IsEnabled&&clear.IsEnabled&&prev.IsEnabled,
                            "next page altered off-page marks");
                        Click(mark);
                        Need(chosen.Keys.ToHashSet().SetEquals(firstIds.Concat(secondIds))&&rows.All(r=>r.Selected)&&
                            retained!.All(p=>ReferenceEquals(chosen[p.Key],p.Value)),"mark second page lost first-page choices");
                        Click(clear);
                        Need(ExactRetained()&&rows.All(r=>!r.Selected),"clear second page removed first-page choices");
                        Console.WriteLine($"FINAL_QA_CATALOG_PAGE_ROUNDTRIP second_marked={rows.Count} second_cleared=true first_retained={chosen.Count}");
                        Click(prev);phase=4;return;
                    }
                    Need(phase==4,"unexpected actual picker phase");
                    CheckPage(firstRows,0);
                    Need(ExactRetained()&&rows.All(r=>r.Selected&&ReferenceEquals(retained![r.Id],r))&&
                        mark.IsEnabled&&clear.IsEnabled,"first page marks were not restored after Prev");
                    Click(clear);
                    Need(chosen.Count==0&&rows.All(r=>!r.Selected)&&dialog.Picked.Count==0&&dialog.PickedScoped.Count==0,
                        "actual clear-page did not remove exactly remaining visible choices");
                    phase=5;timer.Stop();Click(cancel);
                }
                catch(Exception ex)
                {
                    failure=ex;timer.Stop();
                    if(dialog is {IsLoaded:true}&&dialog.Owner==main)dialog.Close();
                }
            };
            step="actual_modal";
            timer.Start();
            try{Click(toolbar);}
            finally{timer.Stop();}
            if(failure is not null)throw failure;
            Need(phase==5&&opened is not null&&Field<bool>(opened,"_closed")&&
                opened.DialogResult==false&&opened.Picked.Count==0&&opened.PickedScoped.Count==0&&
                Field<Dictionary<long,CatalogPickRow>>(opened,"_chosen").Count==0&&
                !Application.Current.Windows.OfType<CatalogPickerWindow>().Any(w=>w.Owner==main)&&
                oldActionClicks==(old?4:0),
                "actual Cancel/temporary picker selection not fully closed");
            Program.PumpUntil(Ready,"exact clean estimate following actual picker Cancel");
            Need(ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentItem,row)&&
                grid.SelectedItems.Count==1&&AnchorAdmitted(),"actual Cancel lost original placement owner");
            step="native_terminal";
            var after=Native();
            var firstAgain=ReadPage("",0,after.Cursor);
            var secondAgain=ReadPage("",PageSize,firstAgain.Cursor);
            var emptyAgain=ReadPage(zeroSearch,0,secondAgain.Cursor);
            Need(after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&
                after.Metadata==before.Metadata&&after.Basis.Identity.SameNative(before.Basis.Identity)&&
                after.Basis.Controls==before.Basis.Controls&&after.Basis.Row==before.Basis.Row&&
                SqlLinkedFinancialGraph.Same(before.Graph,after.Graph)&&!File.Exists(guard.ReportPath)&&
                firstAgain.Rows.SequenceEqual(first.Rows)&&secondAgain.Rows.SequenceEqual(second.Rows)&&emptyAgain.Rows.Count==0&&
                firstAgain.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&secondAgain.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&
                emptyAgain.Cursor.IsSameCompletedCheckpoint(before.Cursor),
                "temporary page action or Cancel changed exact native originals/catalogue/journal");
            Console.WriteLine($"FINAL_QA_CATALOG_PAGE_RESULT actual_picker_cancel=true off_page_marks_exact=true invalid_actual_clicks={oldActionClicks} catalogue_offer_pages_exact=true full_native_originals_exact=true meta_rev=0 journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_CATALOG_PICKER_PAGE FAIL step="+step+" "+ex);return 1;}
        finally
        {
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
