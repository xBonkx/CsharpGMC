using System.Collections.Specialized;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real, realized EstimateGrid and footer with controlled canonical DTOs.
// This measures projection work, NOT SQL, startup latency or physical input.
internal static class LinkedKpMoneyOpeningChecks
{
    // Different test process, profile and WPF tree: never change the Materials
    // prewarm fixture's footer geometry, viewport anchor or dispatcher timing.
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_R59_545_FOCUS") == "1")
        {
            ScopedEstimateEnterChecks.RunA1347Isolated(Check545ReloadFocus);
            return;
        }
        bool a1318 = Environment.GetEnvironmentVariable("GMC_A1318_KP_OPENING") == "1";
        if (a1318 && (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION"))))
            throw new InvalidOperationException("A1318 requires private desktop and no SQL target.");
        A1358FocusWitness.VerifyAdmission();
        using var strictProfile=A1358FocusWitness.EnterPrivateProfile();
        var profile=Path.Combine(Path.GetTempPath(),"gmc-linked-kp-opening-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        EstimateUiSettings.CheckProfileDirectory=profile;
        var previousTableProfile=TableColumnMenu.TestProfileDirectory;
        if (a1318) TableColumnMenu.TestProfileDirectory=profile;
        var window=new Window
        {
            Width=1280, Height=800, ShowActivated=false, ShowInTaskbar=false,
            Left=-10000, Top=-10000, WindowStartupLocation=WindowStartupLocation.Manual
        };
        try
        {
            var connection = A1358FocusWitness.OfflineConnection();
            var page=new EstimateView(new SqlConnection(connection),
                new DocRow(1,1,"kp","KP","","","","",false,0,0,0,0),connection);
            window.Content=page;
            window.Show();
            window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (a1318)
                KpCheckedOpeningChecks.RunMounted(page);
            else Run(page);
        }
        finally
        {
            window.Close();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
            if (a1318) TableColumnMenu.TestProfileDirectory=previousTableProfile;
            Directory.Delete(profile,recursive:true);
        }
    }

    // #545 / R59.07: ordinary owned KP, real mounted WPF reload and real
    // scoped editor admission. The existing ScopedEnterHarness holds only its
    // synthetic SQL execute delegate. No product gate/handler is removed,
    // reflected focus callback invoked, or DB write submitted.
    private static void Check545ReloadFocus()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        const int system = 8, obj = 14, firstId = 101, farId = 175, nearId = 105;
        static void Check(bool yes, string message)
        {
            if (!yes) throw new InvalidOperationException("R59.07 #545: " + message);
        }
        var publish = typeof(EstimateView).GetMethod("SetDocument", members)!;
        Check(publish.GetParameters().Length == 10, "actual SetDocument signature changed");

        EstimateDocument Document(int contract)
        {
            var positions = Enumerable.Range(1, 96).Select(i =>
                new EstimateRow(RowKind.Position, 1, i, 100+i, false, i.ToString(),
                    "Позиция " + i, "шт", 2m, 10m, 20m, 5m, false, "")
                { SystemId = system }).ToArray();
            var heading = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "Раздел", "",
                0, 0, positions.Length*20m, null, false, "") { SystemId = system };
            var raw = new[] { heading }.Concat(positions).ToArray();
            return new EstimateDocument(contract, "КП", "КП", "", "", "", 0m, true, false, "",
                1, positions.Length, raw, positions,
                new(contract, "kp", "", 0, positions.Length*20m, 0, positions.Length*20m, positions.Length*20m, 0, positions.Length))
            {
                RoundRows = true, SmrMode = "pos", Statistics = new(positions.Length*20m,0,0),
                NativeSectionOrders = new Dictionary<int,int?>{[system]=0},
                NativeSectionSources = new Dictionary<int,long?>{[system]=null},
                NativePositionOrders = positions.Select((r,i)=>(r,i)).ToDictionary(x=>x.r.Id,
                    x=>(system,(int?)null,(int?)x.i,(long?)null,(bool?)false))
            };
        }
        void Seed(ScopedEnterHarness h, EstimateDocument doc)
        {
            var positions = doc.Rows.Where(row=>row.Kind==RowKind.Position).ToArray();
            var owner = new SqlSectionIdentity(doc.ContractId,obj,h.Cursor.ProtocolEpoch,"","kp",
                null,null,null,"",null,null,null,false,true);
            var numbers = new Dictionary<(long,string),SqlScopedNumericCell>();
            foreach (var row in positions)
                foreach (var (field,value) in new (string,double?)[]
                    {("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                    numbers[(row.Id,field)] = ScopedEnterHarness.Number(h.Cursor,doc.ContractId,obj,row,field,value);
            var native = typeof(EstimateView).GetNestedType("ScopedCells", BindingFlags.NonPublic)!;
            var cells = Activator.CreateInstance(native,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,
                null,[new Dictionary<long,SqlNoteWriteBaseline>(),numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null);
            h.Set("_scopedCells",cells);
            static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
            var identities = new SqlEstimateIdentityOriginal(h.Nonce,owner,positions.Select(row=>
                new SqlEstimateIdentityOriginal.Row(row.Id,system,null,null,false,V(row.Name),V(row.Unit),
                    V((long)row.Id+100),V(2d),V(null),V(null),V(null)))) { EstimateCells=true };
            h.Set("_scopedEstimateIdentity",identities);
            h.Set("_scopedIdentityCursor",h.Cursor);
            h.Set("_scopedStructureIdentity",owner);
            Check(h.Get("_scopedReadNonce") as string==h.Nonce &&
                ReferenceEquals(h.Get("_scopedCursor"),h.Cursor) && h.Submitted.Length==0,
                "synthetic exact owned KP baseline unavailable");
        }
        static DataGrid Grid(ScopedEnterHarness h)=>(DataGrid)h.Page.FindName("EstimateGrid");
        static EditableEstimateRow Row(DataGrid grid,int id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id);
        static DataGridColumn Column(DataGrid grid,string field)=>grid.Columns.Single(c=>c.SortMemberPath==field);
        static TextBox? Editor(DataGrid grid)=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        static void LayoutLoaded(ScopedEnterHarness h,DataGrid grid)
        {
            h.Window.UpdateLayout();grid.UpdateLayout();
            // Loaded > Background. Never drain the actual queued focus work
            // while arranging the user's newer input.
            grid.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
            grid.UpdateLayout();
        }
        static void Drain(ScopedEnterHarness h,DataGrid grid)
        {
            grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            h.Window.UpdateLayout();grid.UpdateLayout();
            grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        }
        void Activate(ScopedEnterHarness h)
        {
            var work=SystemParameters.WorkArea;
            h.Window.Left=work.Left+20;h.Window.Top=work.Top+20;
            h.Window.Width=Math.Min(1250,work.Width-40);h.Window.Height=Math.Min(820,work.Height-40);
            h.Window.Activate();h.Window.UpdateLayout();
            var grid=Grid(h);
            LayoutLoaded(h,grid);
            Check(h.Window.IsVisible && grid.IsLoaded && grid.IsVisible && grid.IsEnabled &&
                PresentationSource.FromVisual(grid) is HwndSource { Handle:not 0 },"real mounted grid/window missing");
        }
        void Select(ScopedEnterHarness h,DataGrid grid,EditableEstimateRow row,DataGridColumn column,bool realize=true)
        {
            grid.SelectedItem=row;
            grid.CurrentCell=new DataGridCellInfo(row,column);
            if(realize)
            {
                grid.ScrollIntoView(row,column);LayoutLoaded(h,grid);
                var container=(DataGridRow?)grid.ItemContainerGenerator.ContainerFromItem(row);
                Check(container is not null && ReferenceEquals(container.Item,row),"selected row not realized");
                DataGridCell? cell=null;
                for(DependencyObject? node=column.GetCellContent(container!);node is not null;node=VisualTreeHelper.GetParent(node))
                    if(node is DataGridCell found){cell=found;break;}
                Check(cell is { IsLoaded:true,IsVisible:true,Focusable:true } && ReferenceEquals(cell.Column,column),
                    "actual selected cell not realized");
                cell!.Focus();Keyboard.Focus(cell);
                Check(ReferenceEquals(Keyboard.FocusedElement,cell),"actual cell focus not acquired");
            }
            Check(ReferenceEquals(grid.CurrentCell.Item,row) && ReferenceEquals(grid.CurrentCell.Column,column) &&
                ReferenceEquals(grid.SelectedItem,row),"exact cell/row selection not retained");
        }
        EstimateDocument Queue(ScopedEnterHarness h,EstimateDocument original,int target,bool edit)
        {
            var grid=Grid(h);var gate=(EstimateReloadGate)h.Get("_reloadGate")!;
            var visit=(long)h.Get("_scopedEstimateVisit")!;
            var meta=(DocRow)h.Get("_doc")!;
            var snapshot=original with {};
            Check(meta.Id==snapshot.ContractId && !meta.IsStage && !meta.StageRest &&
                Editor(grid) is null && (grid.SelectedItem as EditableEstimateRow)?.Id!=target,
                "reload must start from a distinct, idle ordinary KP row");
            h.Set("_focusAfterReload",target);h.Set("_editAfterReload",edit);
            long request=gate.NextRequest();
            Check(publish.Invoke(h.Page,[snapshot,meta,null,request,visit,CancellationToken.None,
                null,null,null,false]) is true,"real complete SetDocument rejected");
            Check(ReferenceEquals(h.Get("_estimate"),snapshot) && gate.IsLatest(request) &&
                ReferenceEquals(h.Get("_scopedCursor"),h.Cursor) && (grid.SelectedItem as EditableEstimateRow)?.Id==target &&
                h.Get("_focusAfterReload") is null && h.Get("_editAfterReload") is false,
                "actual SetDocument did not consume and enqueue its normal focus intent");
            return snapshot;
        }
        static GridViewportOffsets Offset(DataGrid grid)=>GridViewportOffsets.Capture(grid)
            ?? throw new InvalidOperationException("R59.07 #545: actual scrolling viewport absent");
        static bool SameOffset(GridViewportOffsets a,GridViewportOffsets b)=>
            Math.Abs(a.Vertical-b.Vertical)<=0.5 && Math.Abs(a.Horizontal-b.Horizontal)<=0.5;
        void NoWrites(ScopedEnterHarness h,DataGrid grid)
        {
            if(Editor(grid) is not null || GridEditInteraction.HasPendingEdit(grid))
            {
                grid.CancelEdit(DataGridEditingUnit.Cell);
                grid.CancelEdit(DataGridEditingUnit.Row);
            }
            Check(h.Submitted.Length==0 && Editor(grid) is null && !GridEditInteraction.HasPendingEdit(grid),"unsent fixture draft submitted or survived cancellation");
        }
        static bool InsideReloadCallback() => new StackTrace().GetFrames().Any(frame=>
        {
            var method=frame.GetMethod();
            return method is not null && method.Name.Contains("<SetDocument>",StringComparison.Ordinal) &&
                (method.DeclaringType==typeof(EstimateView) || method.DeclaringType?.DeclaringType==typeof(EstimateView));
        });
        static bool RowEventTarget(DependencyObject? node,EditableEstimateRow row)
        {
            for(;node is not null;node=node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : null)
                if(node is DataGridRow visual)return ReferenceEquals(visual.Item,row);
            return false;
        }
        foreach(string scenario in new[]{"normal","new-column","active-editor","column-replaced","scroll-callback","current-cell-callback","document-switch"})
        {
            var document=Document(12);
            using var h=new ScopedEnterHarness(document);
            Seed(h,document);
            var grid=Grid(h);
            // The new document must exist before queuing the old Background
            // callback. Constructing it afterwards could pump the old callback.
            var otherDocument=scenario=="document-switch"?Document(13):null;
            using var other=otherDocument is null?null:new ScopedEnterHarness(otherDocument);
            if(other is not null) Seed(other,otherDocument!);
            Activate(h);Drain(h,grid);
            var name=Column(grid,"name");var unit=Column(grid,"unit");var qty=Column(grid,"qty");
            Check(ReferenceEquals(grid.Columns[1],name),"real reload's generated edit column is not Name");
            Select(h,grid,Row(grid,firstId),qty);
            Drain(h,grid);
            int attempts=0,prepared=0;
            grid.BeginningEdit+=(_,_)=>attempts++;
            grid.PreparingCellForEdit+=(_,_)=>prepared++;
            int targetId=scenario is "scroll-callback" or "current-cell-callback"?nearId:farId;
            var snapshot=Queue(h,document,targetId,edit:true);
            var target=Row(grid,targetId);
            Check(attempts==0 && Editor(grid) is null,"deferred callback ran before user action");
            if(scenario is "new-column" or "active-editor" or "scroll-callback")
                Check(!ReferenceEquals(grid.CurrentCell.Column,unit),"oracle requires genuinely different newer Unit column");
            try
            {
                if(scenario=="normal")
                {
                    Drain(h,grid);
                    var editor=Editor(grid);
                    Check(attempts==1 && prepared==1 && editor is {IsLoaded:true,IsVisible:true,IsEnabled:true,IsReadOnly:false} &&
                        ReferenceEquals(Keyboard.FocusedElement,editor) && editor.IsKeyboardFocusWithin &&
                        ReferenceEquals(grid.CurrentCell.Item,target) && ReferenceEquals(grid.CurrentCell.Column,name) &&
                        ReferenceEquals(grid.SelectedItem,target) && GridViewportOffsets.VisibleItems(grid).Any(r=>ReferenceEquals(r,target)),
                        "ordinary reload did not actually scroll and open its native admitted Name editor");
                    Check(ReferenceEquals(h.Get("_estimate"),snapshot),"reload owner changed");
                    Console.WriteLine("R5907_545_PASS scenario=normal actual_editor=true");
                }
                else if(scenario=="new-column")
                {
                    Select(h,grid,target,unit);
                    var offset=Offset(grid);var focus=Keyboard.FocusedElement;
                    Drain(h,grid);
                    Check(ReferenceEquals(grid.CurrentCell.Item,target) && ReferenceEquals(grid.CurrentCell.Column,unit) &&
                        ReferenceEquals(grid.SelectedItem,target) && Editor(grid) is null && attempts==0 &&
                        SameOffset(offset,Offset(grid)) && ReferenceEquals(Keyboard.FocusedElement,focus),
                        "queued reload stole newer same-row selected column/focus/offset");
                    Console.WriteLine("R5907_545_PASS scenario=new-column offset_retained=true");
                }
                else if(scenario=="active-editor")
                {
                    var editor=ScopedEnterHarness.Begin(grid,target,unit);
                    Check(editor is {IsVisible:true,IsReadOnly:false} && ReferenceEquals(Editor(grid),editor),
                        "actual newer scoped Unit editor was not admitted");
                    editor!.Focus();Keyboard.Focus(editor);
                    Check(ReferenceEquals(Keyboard.FocusedElement,editor),"newer editor never acquired keyboard focus");
                    const string draft="draft-545";
                    editor.Text=draft;editor.CaretIndex=draft.Length;
                    var offset=Offset(grid);int before=attempts;var originalSource=target.Source;
                    Check(before==1 && h.Submitted.Length==0,"unexpected writer before deferred callback");
                    Drain(h,grid);
                    Check(ReferenceEquals(Editor(grid),editor) && editor.Text==draft &&
                        ReferenceEquals(Keyboard.FocusedElement,editor) &&
                        ReferenceEquals(grid.CurrentCell.Item,target) && ReferenceEquals(grid.CurrentCell.Column,unit) &&
                        ReferenceEquals(grid.SelectedItem,target) && ReferenceEquals(target.Source,originalSource) &&
                        attempts==before && SameOffset(offset,Offset(grid)) && h.Submitted.Length==0,
                        "deferred reload discarded/stole actual unsent same-row editor");
                    Console.WriteLine("R5907_545_PASS scenario=active-editor same_editor=true draft_retained=true offset_retained=true");
                }
                else if(scenario=="column-replaced")
                {
                    var retired=grid.CurrentCell.Column;
                    Check(retired is not null && grid.Columns.Contains(retired),"captured current column absent");
                    int slot=grid.Columns.IndexOf(retired!);
                    var replacement=new DataGridTextColumn{Header=retired!.Header,Binding=new Binding(nameof(EditableEstimateRow.Unit)),
                        Width=retired.Width,IsReadOnly=true};
                    grid.Columns.Remove(retired);grid.Columns.Insert(slot,replacement);
                    Select(h,grid,target,replacement);
                    var offset=Offset(grid);var focus=Keyboard.FocusedElement;
                    Drain(h,grid);
                    Check(!grid.Columns.Contains(retired) && ReferenceEquals(grid.CurrentCell.Item,target) &&
                        ReferenceEquals(grid.CurrentCell.Column,replacement) && ReferenceEquals(grid.SelectedItem,target) &&
                        attempts==0 && Editor(grid) is null && SameOffset(offset,Offset(grid)) &&
                        ReferenceEquals(Keyboard.FocusedElement,focus),"stale reload used retired column or moved replacement selection");
                    Console.WriteLine("R5907_545_PASS scenario=column-replaced exact_replacement=true offset_retained=true");
                }
                else if(scenario=="scroll-callback")
                {
                    bool witnessed=false;GridViewportOffsets? eventOffset=null;
                    void NewSelection()
                    {
                        if(witnessed || !InsideReloadCallback()) return;
                        witnessed=true;
                        grid.CurrentCell=new DataGridCellInfo(target,unit);grid.SelectedItem=target;
                        eventOffset=Offset(grid);
                    }
                    RequestBringIntoViewEventHandler bring=(_,e)=>
                    {
                        if(RowEventTarget(e.TargetObject,target)) NewSelection();
                    };
                    ScrollChangedEventHandler scrolled=(_,e)=>
                    {
                        if(ReferenceEquals(e.OriginalSource,GridViewportOffsets.FindScrollViewer(grid)))NewSelection();
                    };
                    grid.AddHandler(FrameworkElement.RequestBringIntoViewEvent,bring,true);
                    grid.AddHandler(ScrollViewer.ScrollChangedEvent,scrolled,true);
                    try{Drain(h,grid);}
                    finally
                    {
                        grid.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent,bring);
                        grid.RemoveHandler(ScrollViewer.ScrollChangedEvent,scrolled);
                    }
                    Check(witnessed && eventOffset is not null && ReferenceEquals(grid.CurrentCell.Item,target) &&
                        ReferenceEquals(grid.CurrentCell.Column,unit) && ReferenceEquals(grid.SelectedItem,target) &&
                        attempts==0 && Editor(grid) is null,"no real synchronous reload scrolling event, or it lost the newer selected column");
                    // RequestBringIntoView may fire before WPF finishes its
                    // intended scroll. Capture the settled actual viewport,
                    // then drain again without touching focus/selection. This
                    // is a post-scroll stability witness, not a claim that the
                    // mid-event offset could never legitimately move.
                    var settled=Offset(grid);
                    Drain(h,grid);
                    Check(SameOffset(settled,Offset(grid)) && ReferenceEquals(grid.CurrentCell.Item,target) &&
                        ReferenceEquals(grid.CurrentCell.Column,unit) && ReferenceEquals(grid.SelectedItem,target) &&
                        attempts==0 && Editor(grid) is null,
                        "settled scroll callback viewport or newer cell was disturbed by delayed work");
                    Console.WriteLine($"R5907_545_PASS scenario=scroll-callback actual_synchronous=true newer_column=true settled_offset_stable=true event={eventOffset!.Vertical:F2},{eventOffset.Horizontal:F2} settled={settled.Vertical:F2},{settled.Horizontal:F2}");
                }
                else if(scenario=="current-cell-callback")
                {
                    Check(!ReferenceEquals(grid.CurrentCell.Column,name),"current-cell oracle requires actual different captured column");
                    bool witnessed=false;
                    EventHandler<EventArgs> changed=(_,_) =>
                    {
                        if(witnessed || !InsideReloadCallback() || !ReferenceEquals(grid.CurrentCell.Item,target) ||
                            !ReferenceEquals(grid.CurrentCell.Column,name))return;
                        witnessed=true;
                        grid.CurrentCell=new DataGridCellInfo(target,unit);grid.SelectedItem=target;
                    };
                    grid.CurrentCellChanged+=changed;
                    try{Drain(h,grid);}
                    finally{grid.CurrentCellChanged-=changed;}
                    Check(witnessed && ReferenceEquals(grid.CurrentCell.Item,target) && ReferenceEquals(grid.CurrentCell.Column,unit) &&
                        ReferenceEquals(grid.SelectedItem,target) && attempts==0 && Editor(grid) is null,
                        "no real synchronous CurrentCellChanged in reload, or delayed BeginEdit stole newer column");
                    Console.WriteLine("R5907_545_PASS scenario=current-cell-callback actual_synchronous=true no_old_begin_edit=true");
                }
                else
                {
                    Check(other is not null,"foreign KP missing");
                    var foreign=Grid(other!);var foreignRow=Row(foreign,farId);
                    var foreignUnit=Column(foreign,"unit");
                    // Actual old-view unload (product owns detached/request
                    // retirement), then the already mounted other ordinary KP.
                    int actualUnloaded=0;
                    RoutedEventHandler unloaded=(_,_)=>actualUnloaded++;
                    h.Page.Unloaded+=unloaded;
                    try
                    {
                        h.Window.Content=null;h.Window.UpdateLayout();
                        // WPF broadcasts Unloaded at Loaded priority. Drain
                        // only that real higher-priority lifecycle, not the
                        // queued Background reload focus.
                        for(int i=0;i<4 && actualUnloaded==0;i++)
                        {
                            grid.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
                            h.Window.UpdateLayout();
                        }
                    }
                    finally{h.Page.Unloaded-=unloaded;}
                    Check(actualUnloaded==1 && h.Get("_detached") is true &&
                        PresentationSource.FromVisual(h.Page) is null && attempts==0 && Editor(grid) is null,
                        "actual old KP did not detach before queued Background focus");
                    Activate(other!);
                    var editor=ScopedEnterHarness.Begin(foreign,foreignRow,foreignUnit);
                    Check(editor is not null && ReferenceEquals(Editor(foreign),editor),"new document real editor unavailable");
                    editor!.Focus();Keyboard.Focus(editor);editor.Text="foreign-545";
                    var offset=Offset(foreign);
                    Drain(other!,foreign);
                    Check(ReferenceEquals(Editor(foreign),editor) && editor.Text=="foreign-545" &&
                        ReferenceEquals(Keyboard.FocusedElement,editor) && ReferenceEquals(foreign.CurrentCell.Item,foreignRow) &&
                        ReferenceEquals(foreign.CurrentCell.Column,foreignUnit) && SameOffset(offset,Offset(foreign)) &&
                        attempts==0 && Editor(grid) is null && h.Submitted.Length==0 && other!.Submitted.Length==0,
                        "detached document callback interfered with foreign KP editor/offset");
                    NoWrites(other!,foreign);
                    Console.WriteLine("R5907_545_PASS scenario=document-switch actual_detach=true foreign_editor_offset_retained=true");
                }
            }
            finally
            {
                NoWrites(h,grid);
                if(other is not null)NoWrites(other,Grid(other));
            }
        }
        Console.WriteLine("R5907_545_ALL_PASS ordinary_owned_reload=7 actual_WPF=true submitted=0 SQL=NONE");
    }

    private static void Run(EstimateView page)
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var meta=(DocRow)typeof(EstimateView).GetField("_doc",members)!.GetValue(page)!;
        long visit=Convert.ToInt64(typeof(EstimateView).GetField("_scopedEstimateVisit",members)!.GetValue(page));
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),12,1,8);
        var original=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(page.Dispatcher));
        try
        {
            foreach(var scenario in new[]{"sum","pos","percent","systems","stale","wrong-stage","no-cursor"})
            {
                string mode=scenario is "stale" or "wrong-stage" or "no-cursor" ? "sum":scenario;
                bool fallback=scenario is "wrong-stage" or "no-cursor";
                var raw=Enumerable.Range(1,2601).Select(i=>new EstimateRow(RowKind.Position,1,i-1,i,false,
                    i.ToString(),"P"+i,"m",2m,12.31m,24.62m,null,false,""){ SystemId=1,WorkPrice=3.91m }).ToArray();
                var totals=Totals.CalculateOne(new TagRules(),new TotalsContract(meta.Id,"kp","",22m,mode,303m,7.5m,13m,5m,0),
                    [new TotalsSystem(1,606m)], raw.Select(r=>new TotalsPosition(1,r.Qty,r.Price,r.WorkPrice!.Value,false,false)).ToArray(),raw.Length);
                var doc=new EstimateDocument(meta.Id,"P","KP","","","",22,false,false,"",1,raw.Length,raw,raw,totals)
                    { SmrMode=mode, MoneyFromStages=true, Statistics=new(totals.Materials,totals.Smr,0m) };
                var expected=EstimateView.FormatEstimateMoneyLabels(doc,false);
                var budget=OpeningGridRows.MeasuredViewportBudget(grid);
                Need(grid.IsVisible && budget>4 && budget<80,"missing actual viewport");
                int constructed=0;
                OrdinarySaleEvidence? Format(EstimateRow row){Interlocked.Increment(ref constructed);return null;}
                var entries=EstimateRowViewIndex.PrepareInitialViewport(raw,new HashSet<int>(),new HashSet<int>(),true,budget,default);
                var prefix=new EstimateRowViewIndex.OpeningPrefix(raw,entries,false,Format);
                var before=Labels();var editorBefore=Editors();
                var held=new TaskCompletionSource<IReadOnlyList<EditableEstimateRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool current=true;
                var actualCursor=scenario=="no-cursor"?null:cursor;
                var opening=page.ShowInitialEstimateViewportAsync(7,doc,actualCursor,prefix.Rows,()=>current,()=>current,()=>held.Task,
                    measuredPrefix:budget,moneyOwner:scenario=="wrong-stage"?meta with {StageOf=999}:meta);
                grid.UpdateLayout();
                var source=grid.ItemsSource as EstimateGridRowUpdates.BatchRows<EditableEstimateRow>;
                Need(source is not null && grid.IsReadOnly && constructed==budget && editorBefore.SequenceEqual(Editors()),
                    "prefix formatted hidden rows or touched editors");
                var visible=GridViewportOffsets.VisibleItems(grid).OfType<EditableEstimateRow>().Count();
                Need(visible>0 && source!.Count>=visible && source.Count<=visible+4 &&
                    source.SequenceEqual(prefix.Rows.Take(source.Count),ReferenceEqualityComparer.Instance),"wrong realized first viewport");
                var cache=page.OpeningMoneyForPublication(7,visit,doc,actualCursor);
                Need(fallback ? cache is null && before.SequenceEqual(Labels()) :
                    cache==expected && Labels()[0]==expected.Materials && Labels()[1]==expected.Total && Labels()[2]==expected.Vat &&
                    Labels()[3].StartsWith(expected.Caption+" (") && Labels()[4].StartsWith(expected.Compact+" ("),
                    "missing exact read-only amounts/loading status or preview beyond scope");
                Need(page.OpeningMoneyForPublication(7,visit,doc with {},actualCursor) is null &&
                    page.OpeningMoneyForPublication(8,visit,doc,actualCursor) is null &&
                    page.OpeningMoneyForPublication(7,visit+1,doc,actualCursor) is null &&
                    page.OpeningMoneyForPublication(7,visit,doc,new SqlWriteFeedCursor(cursor.ProtocolEpoch,12,1,8)) is null,
                    "foreign image, request, visit or cursor reused cached labels");
                var focus = scenario=="sum" ? A1358FocusWitness.Capture(grid, source![4],
                    grid.Columns.Single(c=>c.SortMemberPath=="name"), "KP") : null;
                focus?.ArmA1359("checked-opening",true);
                int initialCount=source!.Count, resets=0;
                source.CollectionChanged+=(_,e)=>{if(e.Action==NotifyCollectionChangedAction.Reset)resets++;};
                if(scenario=="stale")current=false;
                var worker=Task.Run(()=>
                {
                    var all=EstimateRowViewIndex.PrepareUnpublished(raw,false,default,prefix,Format);
                    return EstimateRowViewIndex.PrepareInitialProjection(all,raw,[],[],true,default,prefix).Visible;
                });
                Program.PumpUntil(()=>worker.IsCompleted,"linked opening projection");
                held.SetResult(worker.GetAwaiter().GetResult());
                Program.PumpUntil(()=>opening.IsCompleted,"linked opening tail");
                opening.GetAwaiter().GetResult();
                Need(constructed==raw.Length && resets==0,"duplicated row formatting or collection reset");
                if(current)
                {
                    Need(ReferenceEquals(grid.ItemsSource,source) && source.Count==raw.Length,"native tail lost grid/rows");
                    if(!fallback)
                    {
                        Need(ReferenceEquals(cache,page.OpeningMoneyForPublication(7,visit,doc,cursor)),"lost exact formatted frame");
                        typeof(EstimateView).GetMethod("PublishEstimateMoney",members)!.Invoke(page,
                            [doc,false,false,false,cache]);
                        Need(Labels().SequenceEqual(new[]{expected.Materials,expected.Total,expected.Vat,expected.Caption,expected.Compact}),
                            "terminal amounts differ or left loading status");
                    }
                    page.CompleteInitialEstimateViewport(7,doc,actualCursor);
                    focus?.Retained("opening-tail");
                    if (A1359ViewportWitness.Enabled && scenario=="sum")
                    {
                        // Exercise the real KP publication helpers on the now
                        // complete, actual grid. No native original/SQL is changed.
                        var heldRow=(EditableEstimateRow)grid.CurrentCell.Item;
                        var nameColumn=grid.CurrentCell.Column;
                        string? Key(object item)=>(item as EditableEstimateRow)?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var sparse=A1359ViewportWitness.Arm(grid,heldRow,nameColumn,"KP","sparse-identity",false)!;
                        var next=source.ToArray();
                        var index=Array.FindIndex(next,r=>ReferenceEquals(r,heldRow));
                        Need(index>0,"A1359 KP actual selected root missing");
                        var rebuilt=new EditableEstimateRow(heldRow.Source with {});
                        next[index]=rebuilt;
                        Need(EstimateGridRowUpdates.TryReplace(grid,next,out var attempted) && attempted,
                            "A1359 KP sparse native-row projection refused");
                        sparse.Verify(rebuilt,"sparse-identity",sameSource:true,identity:Key);
                        var structural=A1359ViewportWitness.Arm(grid,rebuilt,nameColumn,"KP","structural-identity",false)!;
                        var reduced=next.Where((r,i)=>i!=index-1).ToArray();
                        Need(EstimateGridRowUpdates.TryRemove(grid,reduced,out attempted) && attempted,
                            "A1359 KP structural projection refused");
                        structural.Verify(rebuilt,"structural-identity",sameSource:true,identity:Key);
                        Need(source.SequenceEqual(reduced,ReferenceEqualityComparer.Instance),
                            "A1359 KP structural path fabricated or duplicated a row");
                    }
                    grid.ItemsSource=null;
                }
                else Need(grid.ItemsSource is null && before.SequenceEqual(Labels()) && source.Count==initialCount,
                    "obsolete owner published a late frame or retained money");
                Console.WriteLine($"LINKED_KP_MONEY_OPENING mode={scenario} visible={visible} prefix={initialCount} source_rows={raw.Length} constructed={constructed} resets={resets} fallback={fallback} stale={!current}");
                grid.UpdateLayout();
            }
        }
        finally {SynchronizationContext.SetSynchronizationContext(original);}
        string[] Labels()=>new[]{"MaterialsText","TotalText","VatText","TotalCaption","TotalsSummary"}
            .Select(name=>((TextBlock)page.FindName(name)).Text).ToArray();
        string[] Editors()=>new[]{"TransportEdit","PnrEdit","SmrEdit"}.Select(name=>((TextBox)page.FindName(name)).Text).ToArray();
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Linked KP money opening: "+message);}
    }
}
