using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A1343 is UI publication authority only. Real mounted controls and their
// existing production guards; the inputs are synthetic and never a SQL target.
internal static class A1343EditorFenceChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("A1343 "+why);
    }

    private static object? Call(object target,string method,params object?[] values) =>
        target.GetType().GetMethod(method,Members)!.Invoke(target,values);

    internal static void Run()
    {
        Need(Environment.GetEnvironmentVariable("GMC_A1343_EDITOR_FENCES")=="1"&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")),
            "requires isolated desktop, exact selector and no SQL target");
        foreach(DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if(entry.Key is string name&&name.StartsWith("GMC_",StringComparison.OrdinalIgnoreCase)&&
                !string.IsNullOrEmpty(entry.Value as string))
                Need(name is "GMC_A1343_EDITOR_FENCES" or "GMC_RATE_TEST_ISOLATED_DESKTOP",
                    "unexpected GMC selector: "+name);
        var failures=new List<Exception>();
        void Surface(string name,Action body,string evidence)
        {
            try{body();Console.WriteLine("A1343_SURFACE_PASS "+name+" "+evidence);}
            catch(Exception ex){failures.Add(ex);Console.Error.WriteLine("A1343_SURFACE_FAIL "+name+" "+ex);}
        }
        ScopedEstimateEnterChecks.RunA1347Isolated(()=>
        {
            GridEditInteraction.Install();
            Surface("KP",()=>{CheckOpeningSource();CheckKp();CheckKpGeneration(Document(12));CheckKpPassive();},
                "actual_editor=true replace_remove_reentrant=true actual_caller_no_fallback=true navigation_search_zoom=true");
            Surface("MATERIALS",()=>{MaterialsPrewarmChecks.Run();CheckMaterialsActive();},
                "actual_grid=true passive_prefix=true stale_index=true already_editing_fence=true chevron_edit_defer=true settle=true");
            Surface("SUMMARY",()=>{SummaryOpeningInputChecks.Run();SummaryGroupEditorOwnerChecks.Run();CheckSummaryLatest();},
                "actual_editor=true reentrant_row_transaction=true stale_source=true latest_deferred_flush=true selection_structure_reentry=true search=true");
            Surface("TOTALS",CheckTotals,"actual_editor=true one_time=true poll_refused=true draft_retained=true");
            Surface("KS",CheckKs,"current_grid=true search_gate=true dependent_commands=false passive_navigation=true");
        });
        if(failures.Count!=0)throw new AggregateException("A1343 incomplete surfaces: "+failures.Count,failures);
        Console.WriteLine("A1343_RESULT 5/5 surfaces; real WPF publication fences; no native writes, no SQL target");
    }

    private static EstimateDocument Document(int id, int count=4)
    {
        var roots=Enumerable.Range(0,count).Select(i=>new EstimateRow(RowKind.Position,1,i+1,31+i,false,
            (i+1).ToString(),"Узел "+(i+1),"шт",2,10,20,5,false,""){SystemId=8}).ToArray();
        var heading=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,count*20m,null,false,""){SystemId=8};
        return new EstimateDocument(id,"КП","КП","","","",0m,true,false,"",1,count,[heading,..roots],roots,
            new(id,"kp","",0,count*20m,0,count*20m,count*20m,0,count)){
            RoundRows=true,SmrMode="sum",Statistics=new(count*20m,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[8]=0},NativeSectionSources=new Dictionary<int,long?>{[8]=null},
            NativePositionOrders=roots.Select((row,i)=>(row.Id,Order:(8,(int?)null,(int?)i,(long?)null,(bool?)false)))
                .ToDictionary(x=>x.Id,x=>x.Order)};
    }

    private static void PrepareKpCells(ScopedEnterHarness h,EstimateDocument doc)
    {
        var owner=new SqlSectionIdentity(doc.ContractId,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in doc.PositionsInOrder)
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                nums[(row.Id,f)]=ScopedEnterHarness.Number(h.Cursor,doc.ContractId,14,row,f,v);
        var type=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(type,Members|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,doc.PositionsInOrder.Select(r=>
            new SqlEstimateIdentityOriginal.Row(r.Id,8,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null))))
            {EstimateCells=true};
        h.Set("_scopedEstimateIdentity",identities);
        h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
    }

    private static void Mount(ScopedEnterHarness h,DataGrid grid)
    {
        h.Window.Left=20;h.Window.Top=20;h.Window.Activate();h.Window.UpdateLayout();
        grid.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
        h.Window.UpdateLayout();
        ScopedEnterHarness.Wait(()=>grid.IsLoaded&&grid.IsVisible&&ReferenceEquals(Window.GetWindow(grid),h.Window),"A1343 real grid mounted");
    }

    private static void Cancel(DataGrid grid)
    {
        grid.CancelEdit(DataGridEditingUnit.Cell);
        grid.CancelEdit(DataGridEditingUnit.Row);
    }

    private static void CheckKp()
    {
        var doc=Document(12);
        using(var h=new ScopedEnterHarness(doc))
        {
            PrepareKpCells(h,doc);
            var grid=(DataGrid)h.Page.FindName("EstimateGrid");
            var rows=grid.Items.OfType<EditableEstimateRow>().ToArray();
            var source=EstimateGridRowUpdates.CreateSource(rows);
            grid.ItemsSource=source;
            Mount(h,grid);
            var held=rows[^1];
            var col=grid.Columns.Single(c=>c.SortMemberPath=="price");
            var editor=ScopedEnterHarness.Begin(grid,held,col);
            Need(editor is not null&&GridEditInteraction.HasLayoutBlockingEdit(grid),"KP real editor unavailable");
            editor!.Text="37,125";
            var next=rows.ToArray();
            next[1]=new EditableEstimateRow(rows[1].Source with{Name="Новый"});
            try
            {
                Need(!EstimateGridRowUpdates.TryReplace(grid,next,out var replace)&&!replace,"KP active replace admitted");
                Need(!EstimateGridRowUpdates.TryRemove(grid,rows.Where(r=>!ReferenceEquals(r,rows[1])).ToArray(),out var remove)&&!remove,
                    "KP active remove admitted");
                Need(!EstimateGridRowUpdates.PublishFull(grid,next.ToList(),reuseSource:true)&&
                    ReferenceEquals(grid.ItemsSource,source)&&source.SequenceEqual(rows,ReferenceEqualityComparer.Instance)&&
                    ReferenceEquals(grid.CurrentCell.Item,held)&&ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),editor)&&
                    editor.Text=="37,125"&&h.Submitted.Length==0,"KP full fallback touched real draft");
            }
            finally{Cancel(grid);}
        }
        foreach(bool remove in new[]{false,true})
        {
            using var h=new ScopedEnterHarness(doc);
            var grid=(DataGrid)h.Page.FindName("EstimateGrid");
            var rows=grid.Items.OfType<EditableEstimateRow>().ToArray();
            var source=EstimateGridRowUpdates.CreateSource(rows);
            grid.ItemsSource=source;
            Mount(h,grid);
            var held=rows[^1];
            var view=(IEditableCollectionView)grid.Items;
            int events=0;
            source.CollectionChanged+=(_,_)=>{if(++events==1)view.EditItem(held);};
            var next=remove?new[]{rows[0],held}:rows.Select((r,i)=>i is 1 or 2?
                new EditableEstimateRow(r.Source with{Name="Обновлён"}) : r).ToArray();
            bool attempted;
            var published=remove?EstimateGridRowUpdates.TryRemove(grid,next,out attempted):EstimateGridRowUpdates.TryReplace(grid,next,out attempted);
            Need(!published&&attempted&&events==1&&view.IsEditingItem&&ReferenceEquals(view.CurrentEditItem,held)&&
                ReferenceEquals(grid.ItemsSource,source)&&(remove?source.Count==rows.Length-1:ReferenceEquals(source[2],rows[2]))&&
                !EstimateGridRowUpdates.PublishFull(grid,next.ToList(),reuseSource:true)&&events==1&&h.Submitted.Length==0,
                "KP reentrant sparse "+(remove?"remove":"replace")+" continued or fell back");
            view.CommitEdit();
        }
        CheckKpCaller(doc);
    }

    private static void CheckKpCaller(EstimateDocument doc)
    {
        using var h=new ScopedEnterHarness(doc);
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        var rows=grid.Items.OfType<EditableEstimateRow>().ToArray();
        var source=EstimateGridRowUpdates.CreateSource(rows);
        grid.ItemsSource=source;
        Mount(h,grid);
        var held=rows[^1];
        var view=(IEditableCollectionView)grid.Items;
        var raw=doc.Rows.Select((r,i)=>i is 1 or 2?r with{Name="Сверенная "+i}:r).ToArray();
        var next=rows.Select((r,i)=>i is 1 or 2?new EditableEstimateRow(raw[i]):r).ToList();
        var newer=doc with{Rows=raw,PositionsInOrder=raw.Where(r=>r.Kind==RowKind.Position).ToArray()};
        h.Set("_estimate",newer);h.Set("_rows",next);
        int events=0;
        source.CollectionChanged+=(_,e)=>{if(++events==1)view.EditItem(held);};
        var result=Call(h.Page,"ApplyFilterCore",false,false,false,false,null,false);
        Need(result is false&&events==1&&ReferenceEquals(grid.ItemsSource,source)&&source.Count==rows.Length&&
            view.IsEditingItem&&ReferenceEquals(view.CurrentEditItem,held)&&ReferenceEquals(source[2],rows[2])&&
            h.Submitted.Length==0,"KP actual ApplyFilterCore fell through to full publication");
        view.CommitEdit();
    }



    private static void CheckKpPassive()
    {
        var connection=A1358FocusWitness.OfflineConnection();
        using var sql=new SqlConnection(connection);
        var page=new EstimateView(sql,new DocRow(1,1,"kp","КП","","","","",false,0,0,0,0),connection);
        var window=new Window{Content=page,Width=1250,Height=820,Left=20,Top=20,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual};
        var before=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(page.Dispatcher));
        try
        {
            window.Show();window.Activate();window.UpdateLayout();
            ScopedEnterHarness.Wait(()=>typeof(EstimateView).GetField("_refreshing",Members)!.GetValue(page) is false&&
                typeof(EstimateView).GetField("_reloadCancellation",Members)!.GetValue(page) is null,"A1343 closed offline KP");
            KpCheckedOpeningChecks.RunMounted(page);
            // Its last stock case intentionally leaves the real Summary tab.
            // Return via the actual navigation radio, not by overriding the grid.
            var estimateTab=(RadioButton)page.FindName("EstimateModeTab");
            Need(estimateTab.IsEnabled&&estimateTab.IsVisible&&estimateTab.IsChecked!=true,"KP actual return command unavailable");
            estimateTab.IsChecked=true;
            page.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
            window.UpdateLayout();
            var grid=(DataGrid)page.FindName("EstimateGrid");
            var search=(TextBox)page.FindName("EstimateSearch");
            Need(grid.IsVisible&&grid.ItemsSource is null,"KP returning from Summary did not restore empty live table");
            var raw=Enumerable.Range(1,2601).Select(i=>new EstimateRow(RowKind.Position,1,i-1,i,false,
                i.ToString(),"P"+i,"шт",2,12.31m,24.62m,null,false,""){SystemId=1}).ToArray();
            var doc=new EstimateDocument(1,"КП","","","","",22m,false,false,"",1,raw.Length,raw,raw,
                new(1,"kp","",22m,0,0,0,0,0,0));
            var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),12,1,8);
            search.Clear();
            window.UpdateLayout();
            var budget=OpeningGridRows.MeasuredViewportBudget(grid);
            Need(budget>4&&budget<raw.Length,"KP measurable prefix missing");
            var offer=new EstimateRowViewIndex.OpeningPrefix(raw,
                EstimateRowViewIndex.PrepareInitialViewport(raw,new HashSet<int>(),new HashSet<int>(),true,budget,default),true);
            var tail=new TaskCompletionSource<IReadOnlyList<EditableEstimateRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool current=true;
            var paint=page.ShowInitialEstimateViewportAsync(7,doc,cursor,offer.Rows,()=>current,()=>current,()=>tail.Task,()=>current);
            try
            {
                window.UpdateLayout();
                Need(grid.ItemsSource is ObservableCollection<EditableEstimateRow> prefix&&prefix.Count>4&&prefix.Count<raw.Length&&
                    grid.IsEnabled&&grid.IsReadOnly&&!grid.CanUserSortColumns&&search.IsEnabled&&!paint.IsCompleted,
                    "KP passive prefix or independent search unavailable");
                var items=(ObservableCollection<EditableEstimateRow>)grid.ItemsSource;
                var row=items[4];
                var column=grid.Columns.Single(c=>c.SortMemberPath=="name");
                grid.CurrentCell=new DataGridCellInfo(row,column);grid.SelectedItem=row;
                grid.ScrollIntoView(row,column);window.UpdateLayout();grid.Focus();
                page.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
                Need(grid.IsKeyboardFocusWithin,"KP real passive focus unavailable");
                var font=grid.FontSize;
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(grid)!,Environment.TickCount,Key.Add)
                    {RoutedEvent=Keyboard.KeyDownEvent};
                Need(Call(page,"TryZoomShortcut",key,ModifierKeys.Control) is true&&key.Handled&&grid.FontSize>font&&
                    ReferenceEquals(grid.ItemsSource,items)&&grid.IsReadOnly&&!paint.IsCompleted,
                    "KP independent zoom disabled or changed native prefix");
                Need(!grid.BeginEdit(),"KP passive prefix admitted edit");
                search.Text="P9";
                Need(search.Text=="P9"&&ReferenceEquals(grid.ItemsSource,items)&&grid.IsReadOnly,
                    "KP search input discarded held owner");
                Console.WriteLine("A1343_KP_PASSIVE real_focus=true zoom_font_changed=true search_text=true same_owner=true edits_blocked=true");
            }
            finally
            {
                current=false;
                tail.TrySetResult([]);
                ScopedEnterHarness.Wait(()=>paint.IsCompleted,"A1343 KP retire zoom owner");
                paint.GetAwaiter().GetResult();
            }
        }
        finally{window.Content=null;window.Close();SynchronizationContext.SetSynchronizationContext(before);}
    }

    private static void CheckTotals()
    {
        TotalsOpeningChecks.Run();
        const int id=27,obj=14;
        var positions=new[]{new EstimateRow(RowKind.Position,1,1,31,false,"1","Материал","м",1,100,100,50,false,"")
            {SystemId=8,WorkPrice=10m}};
        var header=Totals.CalculateOne(new TagRules(),new(id,"kp","kp",0,"sum",10,10,4,3,0),
            [new(8,10)],positions.Select(p=>new TotalsPosition(8,p.Qty,p.Price,10m,false,false)).ToArray(),positions.Length);
        var doc=new EstimateDocument(id,"Fixture","КП","","","kp",0,false,false,"",1,positions.Length,positions,positions,header)
            {SmrMode="sum",RoundRows=true,Statistics=new(header.Materials,header.Smr,0)};
        using var h=new ScopedEnterHarness(doc);
        // Existing mounted fixture handoff; no published document during the
        // actual tab selection, so it cannot start the native SQL reader.
        h.Set("_estimate",null);
        ((RadioButton)h.Page.FindName("TotalsModeTab")).IsChecked=true;
        var view=(EstimateTotalsPanel)Call(h.Page,"EnsureTotalsView")!;
        var grid=view.TotalsGrid;
        h.WaitMountedCostGrid(grid);h.Set("_estimate",doc);
        var kinds=new HashSet<string>{SqlTotalsArticleCommand.FixtureKind};
        h.Set("_scopedFeedKinds",kinds);
        var type=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(type,Members|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),new Dictionary<(long,string),SqlScopedNumericCell>(),
             new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        var values=SqlTotalsArticlePolicy.Articles.Select(a=>SqlWriteValue.From((double)(a switch{
            SqlTotalsArticle.TransportAmount=>4,SqlTotalsArticle.PnrAmount=>3,SqlTotalsArticle.SmrAmount=>10,_=>0}))).ToArray();
        var original=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(Members).Single().Invoke(
            [(long)id,(long)obj,h.Cursor.ProtocolEpoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(false),
                SqlWriteValue.From("sum"),true,null,null,false,false,false,false]);
        var data=SqlServerCostTotals.ProjectTotals(new(50,0,5,0,0,0,header.Materials,header.Smr),
            header,0,true,false,true,0,3,0,4,0,0,0);
        var published=new SqlServerCostTotals.OwnedTotals(data,original,h.Cursor,kinds,false){Document=header};
        Call(h.Page,"PublishScopedTotals",published,h.Cursor,h.Get("_serverRevision"),null,null);
        h.Set("_totalsLoading",false);
        Call(h.Page,"SyncTotalsEditAvailability");
        Mount(h,grid);
        grid.Focus();
        h.Page.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
        Need(Call(h.Page,"CanPollScopedTotals") is true,"Totals idle poll positive control not exercised");
        var row=grid.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key=="pnr");
        var col=grid.Columns.Single(c=>c.SortMemberPath=="cost");
        var editor=ScopedEnterHarness.Begin(grid,row,col);
        Need(editor is not null&&GridEditInteraction.HasLayoutBlockingEdit(grid),"Totals real PNR cost editor not admitted");
        var source=grid.ItemsSource;
        var cursor=h.Get("_scopedCursor");
        var version=h.Get("_totalsLoadVersion");
        var revision=h.Get("_totalsRevision");
        var cancellation=h.Get("_scopedEstimatePollCancellation");
        var value=row.CostRaw;
        try
        {
            var binding=editor!.GetBindingExpression(TextBox.TextProperty);
            Need(binding?.ParentBinding.Mode==BindingMode.OneTime,"Totals actual textbox is not OneTime");
            editor.Text="17,1234";
            Need(row.CostRaw==value&&Call(h.Page,"CanPollScopedTotals") is false,
                "Totals draft changed confirmed row or allowed idle poll");
            // Both real refresh entrypoints must refuse at the editor fence.
            // Never call the positive idle poll: that would request native SQL.
            var poll=(Task)Call(h.Page,"PollScopedTotalsAsync")!;
            var load=(Task)Call(h.Page,"LoadCostTotalsAsync")!;
            Need(poll.IsCompletedSuccessfully&&load.IsCompletedSuccessfully&&
                ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(h.Get("_scopedCursor"),cursor)&&
                Equals(h.Get("_totalsLoadVersion"),version)&&Equals(h.Get("_totalsRevision"),revision)&&
                ReferenceEquals(h.Get("_scopedEstimatePollCancellation"),cancellation)&&
                ReferenceEquals(h.Get("_totalsPublishedRead"),published)&&ReferenceEquals(grid.CurrentCell.Item,row)&&
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),editor)&&
                editor.Text=="17,1234"&&row.CostRaw==value&&h.Submitted.Length==0,
                "Totals refresh touched real draft or started transport");
        }
        finally{Cancel(grid);}
        grid.Focus();h.Page.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
        Need(!GridEditInteraction.HasLayoutBlockingEdit(grid)&&row.CostRaw==value&&h.Submitted.Length==0&&
            Call(h.Page,"CanPollScopedTotals") is true,"Totals settled editor failed to restore idle poll eligibility");
    }



    private sealed class DraftRow(string text)
    {
        public string Text{get;set;}=text;
    }

    private static void CheckOpeningSource()
    {
        var grid=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false};
        var column=new DataGridTextColumn{Binding=new Binding(nameof(DraftRow.Text)){Mode=BindingMode.OneTime}};
        grid.Columns.Add(column);
        var window=new Window{Content=grid,Width=640,Height=420,Left=20,Top=20,ShowInTaskbar=false};
        var oldRows=Enumerable.Range(1,80).Select(i=>new DraftRow("Old "+i)).ToArray();
        var replacement=new DraftRow("Confirmed");
        var fresh=new ObservableCollection<DraftRow>{replacement,new("Other")};
        var undo=new Stack<Action>();
        var tail=new TaskCompletionSource<IReadOnlyList<DraftRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(grid.Dispatcher));
        try
        {
            window.Show();window.Activate();window.UpdateLayout();
            var paint=OpeningGridRows.Bind(grid,oldRows.Take(8).ToArray(),()=>true,undo,()=>tail.Task);
            var source=grid.ItemsSource as ObservableCollection<DraftRow>;
            Need(source is {Count:8}&&!paint.IsCompleted&&!grid.IsReadOnly,"shared opening exact incomplete source not exercised");
            Need(ScopedEnterHarness.Begin(grid,source![2],column) is null,"shared incomplete source admitted editor");
            grid.ItemsSource=fresh;window.UpdateLayout();
            var editor=ScopedEnterHarness.Begin(grid,replacement,column);
            Need(editor is not null&&GridEditInteraction.HasLayoutBlockingEdit(grid)&&!paint.IsCompleted,
                "old incomplete source blocked a new complete real editor");
            editor!.Text="Retained current draft";
            tail.SetResult(oldRows);
            ScopedEnterHarness.Wait(()=>paint.IsCompleted,"A1343 old shared tail retired");
            Need(!paint.GetAwaiter().GetResult(),"foreign old shared tail reported current");
            while(undo.TryPop(out var release))release();
            Need(ReferenceEquals(grid.ItemsSource,fresh)&&fresh.Count==2&&source.Count==8&&
                ReferenceEquals(grid.CurrentCell.Item,replacement)&&
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),editor)&&
                editor.Text=="Retained current draft"&&replacement.Text=="Confirmed",
                "old shared tail or cleanup touched foreign complete editor");
            Cancel(grid);
            Console.WriteLine("A1343_SHARED_SOURCE_PASS incomplete_edit_refused=true foreign_complete_editor_admitted=true old_tail_no_mutation=true draft_retained=true");
        }
        finally
        {
            tail.TrySetResult(oldRows);
            while(undo.TryPop(out var release))release();
            Cancel(grid);
            window.Content=null;window.Close();SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void CheckKpGeneration(EstimateDocument doc)
    {
        using var h=new ScopedEnterHarness(doc);
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        var rows=grid.Items.OfType<EditableEstimateRow>().ToArray();
        var source=EstimateGridRowUpdates.CreateSource(rows);
        grid.ItemsSource=source;Mount(h,grid);
        var begin=typeof(EstimateGridRowUpdates).GetMethod("BeginSelectionPublication",BindingFlags.Static|BindingFlags.NonPublic)!;
        var owner=(Func<bool>)begin.Invoke(null,[grid,source])!;
        Need(owner(),"initial KP generation not current");
        var next=rows.ToArray();
        next[1]=new EditableEstimateRow(rows[1].Source with{Name="New generation"});
        Need(EstimateGridRowUpdates.TryReplace(grid,next)&&ReferenceEquals(grid.ItemsSource,source)&&!owner(),
            "old KP generation retained authority on same source");
        var replacement=rows.Select(r=>new EditableEstimateRow(r.Source)).ToList();
        bool nested=false;
        source.CollectionChanged+=(_,_)=>{
            if(nested)return;
            nested=true;
            Need(EstimateGridRowUpdates.PublishFull(grid,replacement,reuseSource:false),"nested current KP publication refused");
        };
        var obsolete=next.ToArray();
        obsolete[2]=new EditableEstimateRow(next[2].Source with{Name="Obsolete"});
        Need(!EstimateGridRowUpdates.TryReplace(grid,obsolete,out var attempted)&&attempted&&nested&&
            !ReferenceEquals(grid.ItemsSource,source)&&grid.Items.Cast<EditableEstimateRow>().SequenceEqual(replacement,ReferenceEqualityComparer.Instance),
            "old KP publication changed nested exact owner");
    }

    private static void CheckKs()
    {
        var rows=Enumerable.Range(1,100).Select(i=>new SqlServerActs.ActSheetRow(
            i,1,i.ToString(),i==2?"Уникальный клапан":"Обычная позиция "+i,"шт",
            8m,12.31m,0m,false,"",i,2m,"",12.31m,0m,1m,0m,false)).ToArray();
        var sheet=new SqlServerActs.ActSheetData([new(1,"Раздел",false,0)],rows,
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,"");
        var all=ActsEditorView.PrepareActGridRows(sheet,null,false,default);
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),19,1,7);
        var owner=new ActsEditorView();
        var grid=(DataGrid)owner.FindName("ActGrid");
        var root=(Grid)owner.FindName("EditorRoot");
        var window=new Window{Content=owner,Width=1060,Height=630,Left=20,Top=20,ShowInTaskbar=false};
        var previous=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
        void Set(string name,object? value)=>typeof(ActsEditorView).GetField(name,Members)!.SetValue(owner,value);
        var tail=new TaskCompletionSource<IReadOnlyList<KsRowVm>>(TaskCreationOptions.RunContinuationsAsynchronously);
        string[] commands=["PropsButton","SaveButton","MoreButton","CloseVolumesButton","SignedCheck","AllPositionsButton","SearchBox"];
        bool Commands(bool enabled)=>commands.All(name=>((FrameworkElement)owner.FindName(name)).IsEnabled==enabled);
        try
        {
            window.Show();window.Activate();window.UpdateLayout();
            root.IsEnabled=false;
            Set("_building",true);
            var paint=owner.OfferActGridAsync(11,sheet,cursor,all.Take(50).ToArray(),()=>true,()=>true,()=>tail.Task);
            window.UpdateLayout();
            Need(grid.ItemsSource is ObservableCollection<KsRowVm> passive&&passive.Count>4&&passive.Count<all.Count&&
                grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled&&grid.IsReadOnly&&!grid.CanUserSortColumns&&Commands(false)&&
                Call(owner,"ActSearchBlocked") is true&&!paint.IsCompleted,"KS dependent pending commands or live prefix incorrect");
            var prefix=(ObservableCollection<KsRowVm>)grid.ItemsSource;
            var row=prefix[4];
            var col=grid.Columns[2];
            grid.CurrentCell=new DataGridCellInfo(row,col);
            if(!grid.SelectedCells.Contains(grid.CurrentCell))grid.SelectedCells.Add(grid.CurrentCell);
            grid.ScrollIntoView(row,col);grid.Focus();window.UpdateLayout();
            Need(grid.IsKeyboardFocusWithin&&ReferenceEquals(grid.CurrentCell.Item,row)&&!grid.BeginEdit(),
                "KS passive table navigation unavailable or edit admitted");
            tail.SetResult(all);
            ScopedEnterHarness.Wait(()=>paint.IsCompleted,"A1343 KS retained exact tail");
            var source=paint.GetAwaiter().GetResult();
            Need(source is not null&&ReferenceEquals(source,prefix)&&source.SequenceEqual(all,ReferenceEqualityComparer.Instance),
                "KS completed canonical rows lost exact owner");
            Set("_building",false);Set("_actLoadRequired",false);Set("_loadFailed",false);
            Set("_sheet",sheet);Set("_rows",source);Set("_connectionString","synthetic");
            Set("_contractId",2);Set("_actId",10L);Set("_publishedActId",10L);Set("_actLoadGeneration",11L);
            owner.CompleteOpeningActRows(11,sheet,cursor,source);
            window.UpdateLayout();
            Need(ReferenceEquals(grid.ItemsSource,source)&&Commands(true)&&Call(owner,"ActSearchActive") is true&&
                Call(owner,"ActSearchBlocked") is false,"KS complete owner did not restore dependent controls/search");
            var search=(TextBox)owner.FindName("SearchBox");
            var allButton=(Button)owner.FindName("AllPositionsButton");
            foreach(string cause in new[]{"_building","_loadFailed","_actLoadRequired","active-edit"})
            {
                search.Clear();
                allButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(grid.Items.Count==source!.Count&&Call(owner,"ActSearchBlocked") is false,
                    "KS idle search positive control "+cause);
                var edits=(IEditableCollectionView)grid.Items;
                if(cause=="active-edit")
                {
                    edits.EditItem(source[1]);
                    Need(owner.HasCacheActivity&&edits.IsEditingItem,"KS actual cache/editor activity absent");
                }
                else Set(cause,true);
                try
                {
                    search.Text="Уникальный клапан";
                    allButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Need(Call(owner,"ActSearchBlocked") is true&&grid.Items.Count==source.Count&&ReferenceEquals(grid.ItemsSource,source),
                        "KS blocked search altered current owner: "+cause);
                }
                finally
                {
                    if(cause=="active-edit")edits.CommitEdit();
                    else Set(cause,false);
                }
                allButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(Call(owner,"ActSearchBlocked") is false&&ReferenceEquals(grid.ItemsSource,source)&&
                    grid.Items.OfType<KsRowVm>().Where(r=>!r.IsSection).Select(r=>r.PositionId).SequenceEqual(new[]{2L}),
                    "KS latest complete search not applied: "+cause);
                Console.WriteLine("A1343_KS_SEARCH_GUARD_PASS cause="+cause+" same_source=true exact_latest=true");
            }
            var buildGrid=typeof(ActsEditorView).GetMethod("BuildGrid",Members,null,
                [typeof(Func<bool>),typeof(ObservableCollection<KsRowVm>)],null)!;
            var prepared=new ObservableCollection<KsRowVm>(all);
            var foreign=new ObservableCollection<KsRowVm>([all[1],all[3]]);
            Predicate<object> keepAll=_=>true;
            var foreignView=CollectionViewSource.GetDefaultView(foreign);
            foreignView.Filter=keepAll;
            var descriptor=DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(DataGrid))!;
            bool changed=false;
            void Replace(object? sender,EventArgs args)
            {
                if(changed||!ReferenceEquals(grid.ItemsSource,prepared))return;
                changed=true;Set("_rows",foreign);grid.ItemsSource=foreign;
            }
            descriptor.AddValueChanged(grid,Replace);
            try
            {
                Need(buildGrid.Invoke(owner,[(Func<bool>)(()=>true),prepared]) is false&&changed&&
                    ReferenceEquals(grid.ItemsSource,foreign)&&ReferenceEquals(foreignView.Filter,keepAll)&&foreign.Count==2,
                    "KS stale CurrentGrid filtered foreign source");
            }
            finally{descriptor.RemoveValueChanged(grid,Replace);}
            search.Clear();
            var editView=(IEditableCollectionView)grid.Items;
            editView.EditItem(foreign[0]);
            try
            {
                Need(editView.IsEditingItem&&GridEditInteraction.HasLayoutBlockingEdit(grid)&&
                    buildGrid.Invoke(owner,[(Func<bool>)(()=>true),prepared]) is false&&
                    ReferenceEquals(grid.ItemsSource,foreign)&&ReferenceEquals(editView.CurrentEditItem,foreign[0]),
                    "KS CurrentGrid changed a current row transaction");
            }
            finally{editView.CommitEdit();}
        }
        finally
        {
            tail.TrySetResult(all);
            window.Content=null;window.Close();SynchronizationContext.SetSynchronizationContext(previous);
        }
    }


    private static void CheckMaterialsActive()
    {
        var doc=Document(12);
        using var h=new ScopedEnterHarness(doc);
        h.Set("_estimate",null);
        ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
        var panel=(Border)h.Page.FindName("MaterialsPanel");
        Call(h.Page,"EnsureMaterialsView");
        var view=(EstimateMaterialsPanel)panel.Child;
        var grid=view.MaterialsGrid;
        h.WaitMountedCostGrid(grid);h.Set("_estimate",doc);
        var header=new EstimateView.MaterialsRow{IsSystemHeader=true,SystemId=1,Name="Система",IsExpanded=false};
        var held=new EstimateView.MaterialsRow{Parent=header,PositionId=1,SystemId=1,Name="Редактирование"};
        var match=new EstimateView.MaterialsRow{Parent=header,PositionId=2,SystemId=1,Name="Клапан"};
        var rows=new[]{header,held,match};
        var index=new MaterialsVisibleRows(rows);
        h.Set("_materialsVisibleRows",index);
        view.MaterialsSearch.Text="клапан";
        var filtered=index.FilterCurrent("клапан",false,false,null);
        var source=new ObservableCollection<EstimateView.MaterialsRow>(rows);
        grid.ItemsSource=source;Mount(h,grid);
        var edits=(IEditableCollectionView)grid.Items;
        edits.EditItem(held);
        bool expanded=header.IsExpanded;
        int notifications=0;
        header.PropertyChanged+=(_,_)=>notifications++;
        try
        {
            Need(edits.IsEditingItem&&GridEditInteraction.HasLayoutBlockingEdit(grid),"Materials active row transaction absent");
            Call(h.Page,"PublishMaterialsFilter",index,filtered,false);
            Need(ReferenceEquals(grid.ItemsSource,source)&&source.SequenceEqual(rows,ReferenceEqualityComparer.Instance)&&
                edits.IsEditingItem&&ReferenceEquals(edits.CurrentEditItem,held)&&h.Get("_materialsFilterDeferred") is true&&
                header.IsExpanded==expanded&&notifications==0&&h.Submitted.Length==0,
                "Materials direct filter changed source/chevron before existing editor ended");
        }
        finally{edits.CommitEdit();}
        Call(h.Page,"PublishMaterialsFilter",index,filtered,false);
        Need(grid.Items.Count==2&&!grid.Items.Contains(held)&&h.Get("_materialsFilterDeferred") is false&&h.Submitted.Length==0,
            "Materials idle authoritative filter did not settle");
        Console.WriteLine("A1343_MATERIALS_ACTIVE_PASS actual_row_transaction=true direct_guard=true chevron_unchanged=true idle_settled=true");
    }

    private static void CheckSummaryLatest()
    {
        var doc=Document(12);
        using var h=new ScopedEnterHarness(doc);
        var panel=(Border)h.Page.FindName("SummaryPanel");
        var summary=EstimateView.EnsureSummaryView(panel,h.Page);
        h.Set("_estimate",null);
        ((RadioButton)h.Page.FindName("SummaryModeTab")).IsChecked=true;
        var grid=summary.SummaryGrid;
        h.WaitMountedCostGrid(grid);h.Set("_estimate",doc);Mount(h,grid);
        static EstimateView.SummaryRow Row(long id)=>new(){Kind="pos",PositionId=id,SystemId=1,MemberIds=[id],Name="Позиция "+id};
        void Publish(List<EstimateView.SummaryRow> rows)=>Call(h.Page,"SummaryReplaceRows",rows,false,null,false,null);
        void Flush()=>Call(h.Page,"FlushDeferredSummaryRows");
        long[] Ids()=>grid.Items.OfType<EstimateView.SummaryRow>().Select(r=>r.PositionId).ToArray();
        var held=Row(2);
        var source=new EstimateGridRowUpdates.BatchRows<EstimateView.SummaryRow>([Row(1),held,Row(3)]);
        grid.ItemsSource=source;h.Window.UpdateLayout();
        var edits=(IEditableCollectionView)grid.Items;
        edits.EditItem(held);
        var first=new List<EstimateView.SummaryRow>{source[0],held,Row(4)};
        var latest=new List<EstimateView.SummaryRow>{source[0],held,Row(5)};
        try
        {
            Publish(first);
            Need(ReferenceEquals(h.Get("_summaryDeferredRows"),first),"Summary initial deferred snapshot missing");
            Publish(latest);
            Need(ReferenceEquals(h.Get("_summaryDeferredRows"),latest)&&ReferenceEquals(grid.ItemsSource,source)&&
                Ids().SequenceEqual(new[]{1L,2L,3L})&&ReferenceEquals(edits.CurrentEditItem,held),
                "Summary superseding deferred snapshot changed editor/source or lost latest");
        }
        finally{edits.CommitEdit();}
        Flush();
        Need(ReferenceEquals(grid.ItemsSource,source)&&Ids().SequenceEqual(new[]{1L,2L,5L})&&
            h.Get("_summaryDeferredRows") is null,"Summary did not flush newest exact deferred structure");
        Console.WriteLine("A1343_SUMMARY_LATEST_PASS first_retired=true latest_exact=true same_source=true");
        foreach(bool viaSelection in new[]{true,false})
        {
            var a=Row(11);var b=Row(12);var c=Row(13);held=Row(14);
            source=new EstimateGridRowUpdates.BatchRows<EstimateView.SummaryRow>([a,b,c,held]);
            grid.ItemsSource=source;h.Window.UpdateLayout();
            edits=(IEditableCollectionView)grid.Items;
            int events=0;
            bool began=false;
            var target=new List<EstimateView.SummaryRow>{held,Row(15),Row(16)};
            if(viaSelection)
            {
                grid.CurrentCell=new DataGridCellInfo(a,grid.Columns[1]);
                if(!grid.SelectedCells.Contains(grid.CurrentCell))grid.SelectedCells.Add(grid.CurrentCell);
                Need(grid.SelectedCells.Count>0,"Summary actual selection reentry fixture unavailable");
            }
            else{grid.UnselectAllCells();grid.CurrentCell=default;}
            void StartEditor()
            {
                if(began)return;began=true;edits.EditItem(held);
            }
            void Selected(object? sender,SelectedCellsChangedEventArgs args){if(viaSelection)StartEditor();}
            void Changed(object? sender,NotifyCollectionChangedEventArgs args){events++;if(!viaSelection)StartEditor();}
            grid.SelectedCellsChanged+=Selected;source.CollectionChanged+=Changed;
            try
            {
                Publish(target);
                Need(began&&edits.IsEditingItem&&ReferenceEquals(edits.CurrentEditItem,held)&&
                    ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(h.Get("_summaryDeferredRows"),target)&&
                    events==(viaSelection?0:1),"Summary reentry did not pause structure at exact first boundary");
            }
            finally
            {
                grid.SelectedCellsChanged-=Selected;source.CollectionChanged-=Changed;
                if(edits.IsEditingItem)edits.CommitEdit();
            }
            Flush();
            Need(ReferenceEquals(grid.ItemsSource,source)&&Ids().SequenceEqual(new[]{14L,15L,16L})&&
                h.Get("_summaryDeferredRows") is null&&h.Submitted.Length==0,
                "Summary deferred reentrant structure did not settle");
            Console.WriteLine("A1343_SUMMARY_REENTRY_PASS boundary="+(viaSelection?"selection":"first-structure")+" exact_settle=true");
        }
    }

}
