using System.Reflection;
using System.IO;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ScopedEstimateEnterChecks
{
    internal static void CheckWaitingInput() => Scenario(false,"price",waitingText:true);

    internal static void Run()
    {
        if(Environment.GetEnvironmentVariable("GMC_KP_REPEAT_INDEPENDENT_CHECK")=="1")
        {
            Scenario(false,"price",repeatAfterIndependent:true);
            Scenario(false,"price",unknownB:true,repeatAfterIndependent:true);
            return;
        }
        if(Environment.GetEnvironmentVariable("GMC_A1347_KP_DRAFT")=="1")
        {RunA1347Isolated(CheckA1347EstimateDrafts);return;}
        if(Environment.GetEnvironmentVariable("GMC_CTX021_VIEW")=="1")
        {CheckTemporaryView();return;}
        if(Environment.GetEnvironmentVariable("GMC_KP_SAME_GROUP_READ") is "1" or "company-procurement")
        {SameGroupReadback(company:Environment.GetEnvironmentVariable("GMC_KP_SAME_GROUP_READ")=="company-procurement");return;}
        if(Environment.GetEnvironmentVariable("GMC_KP_RETURN_SCALAR") is {} returned && returned is
            ("qty-price" or "qty-qty" or "price-price" or "price-qty" or "price-stale-token" or "price-stale-row" or
                "price-stale-visit" or "price-stale-session" or "price-stale-receipt" or "price-stale-peer" or
                "qty-reject" or "price-reject" or "price-reject-token" or "price-reject-row" or "price-reject-visit" or
                "price-reject-session" or "price-reject-native" or "price-reject-raw" or "price-reject-active" or
                "price-reject-conflict" or "price-reject-unknown"))
        {
            Scenario(false,returned.EndsWith("qty",StringComparison.Ordinal)?"qty":"price",returnedScalar:returned);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK") == "1")
        {
            Scenario(holdRead:false,nextField:"price",discardDraft:true);
            return;
        }
        Scenario(holdRead:false,nextField:"price"); // Enter A while SQL cannot complete; then admit B.
        Scenario(false,"price",repeatAfterIndependent:true);
        Scenario(false,"price",unknownB:true,repeatAfterIndependent:true);
        Scenario(holdRead:true,nextField:"qty");
        Scenario(holdRead:true,nextField:"price");
        Scenario(holdRead:false,nextField:"price",unknownB:true);
        Scenario(holdRead:false,nextField:"price",discardDraft:true);
        Scenario(holdRead:false,nextField:"price",expiryProbe:true);
        Scenario(holdRead:true,nextField:"qty",expiryPending:true);
    }


    // All A1347 additions share the private settings/desktop guard. The
    // ScopedEnterHarness uses a nonexistent local named pipe and controlled
    // delegates; this profile also isolates standalone DataGrid settings.
    internal static void RunA1347Isolated(Action run)
    {
        if(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("A1347 requires private desktop and no SQL target");
        var oldTable=TableColumnMenu.TestProfileDirectory;
        var oldEstimate=EstimateUiSettings.CheckProfileDirectory;
        var profile=Path.Combine(Path.GetTempPath(),"gmc-a1347-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        TableColumnMenu.TestProfileDirectory=profile; EstimateUiSettings.CheckProfileDirectory=profile;
        try{run();}
        finally
        {
            TableColumnMenu.TestProfileDirectory=oldTable; EstimateUiSettings.CheckProfileDirectory=oldEstimate;
            if(Directory.Exists(profile)&&Path.GetFileName(profile).StartsWith("gmc-a1347-",StringComparison.Ordinal))
                Directory.Delete(profile,true);
        }
    }

    private static void CheckA1347EstimateDrafts()
    {
        foreach(var field in new[]{"name","unit","area_manual"})
        {
            const int contract=12,obj=14,system=8;
            var heading=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,40,null,false,""){SystemId=system};
            var position=new EstimateRow(RowKind.Position,1,1,31,false,"1","Воздуховод 400x300","м",2,10,20,5,false,""){SystemId=system};
            var other=new EstimateRow(RowKind.Position,1,2,42,false,"2","Клапан","шт",2,10,20,5,false,""){SystemId=system};
            var doc=new EstimateDocument(contract,"КП","КП","","","",0m,true,false,"",1,2,[heading,position,other],[position,other],
                new(contract,"kp","",0,40,0,40,40,0,2)){RoundRows=true,SmrMode="pos",Statistics=new(40,0,0),
                NativeSectionOrders=new Dictionary<int,int?>{[system]=0},NativeSectionSources=new Dictionary<int,long?>{[system]=null},
                NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[31]=(system,null,0,null,false),[42]=(system,null,1,null,false)}};
            using var h=new ScopedEnterHarness(doc);
            const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
            void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("A1347 "+field+": "+why);}
            var owner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
            var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
            foreach(var r in new[]{position,other})
                foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                    nums[(r.Id,f)]=ScopedEnterHarness.Number(h.Cursor,contract,obj,r,f,v);
            var type=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
            var cells=Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,
                null,[new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null);
            h.Set("_scopedCells",cells);
            static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
            var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,new[]{position,other}.Select(r=>
                new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null))))
                {EstimateCells=true};
            h.Set("_scopedEstimateIdentity",identities);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
            var grid=(DataGrid)h.Page.FindName("EstimateGrid");
            var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==31);
            var sibling=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==42);
            var column=grid.Columns.Single(c=>c.SortMemberPath==(field=="area_manual"?"areaUnit":field));
            if(field=="area_manual")column.Visibility=Visibility.Visible;
            var source=grid.ItemsSource;var fifo=h.Get("_scopedQueue");var undo=h.Get("_scopedUndo");
            var revision=h.Get("_publishedEstimateRevision");
            h.Window.Left=20;h.Window.Top=20;h.Window.Activate();h.Window.UpdateLayout();
            var tab=(RadioButton)h.Page.FindName("SummaryModeTab");
            // Keep the normal non-forced destination reader held before SQL.
            // This does not retire or alter any of the current draft owners.
            h.Set("_summaryBusy",true);
            var editor=ScopedEnterHarness.Begin(grid,row,column);
            Need(editor is not null&&GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))==editor,
                "real focused editor was not admitted");
            var binding=editor!.GetBindingExpression(TextBox.TextProperty);
            var property=field switch{"name"=>nameof(EditableEstimateRow.Name),"unit"=>nameof(EditableEstimateRow.Unit),
                _=>nameof(EditableEstimateRow.AreaUnitEditText)};
            var trigger=binding?.ParentBinding.UpdateSourceTrigger;
            bool lostFocus=trigger==UpdateSourceTrigger.LostFocus||
                trigger==UpdateSourceTrigger.Default&&TextBox.TextProperty.GetMetadata(typeof(TextBox)) is FrameworkPropertyMetadata
                    { DefaultUpdateSourceTrigger: UpdateSourceTrigger.LostFocus };
            Need(binding?.ParentBinding.Mode==BindingMode.TwoWay&&binding.ParentBinding.Path?.Path==property&&
                lostFocus&&h.Get("_estimateTabDraft") is not null,
                "expected actual LostFocus binding and exact captured draft");
            string Value()=>field switch{"name"=>row.Name,"unit"=>row.Unit,_=>row.AreaUnitEditText};
            var before=Value();var draft=field=="area_manual"?"0.777":field=="unit"?"мм":"Незавершённое имя";
            var rowBasis=row.Source;var siblingBasis=sibling.Source;
            editor.Text=draft;
            // Deliberately model the binding-update-before-LostFocus race:
            // verify that the row is dirty locally, not merely editor.Text.
            binding!.UpdateSource();
            Need(Value()==draft&&h.Submitted.Length==0,"actual binding did not carry the unsent local draft");
            try
            {
                if(field=="name")
                {
                    var route=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                        {RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent,Source=tab};
                    tab.RaiseEvent(route);
                    Need(!route.Handled&&GridEditInteraction.EditingCellContent(grid) is null&&Value()==before,
                        "actual preview mouse did not restore just the local text");
                }
                else if(field=="unit")
                {
                    var route=new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice,Environment.TickCount,editor,tab)
                        {RoutedEvent=Keyboard.PreviewGotKeyboardFocusEvent,Source=tab};
                    tab.RaiseEvent(route);
                    Need(!route.Handled&&GridEditInteraction.EditingCellContent(grid) is null&&Value()==before,
                        "actual preview focus did not restore just the local text");
                }
                tab.IsChecked=true; // direct Checked additionally covers m²
                h.Window.UpdateLayout();
                Need(tab.IsChecked==true&&Equals(h.Get("_visibleEstimateMode"),"summary")&&
                    ((FrameworkElement)h.Page.FindName("SummaryPanel")).IsVisible&&
                    !((FrameworkElement)h.Page.FindName("EstimateTablePanel")).IsVisible&&
                    GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid)&&Value()==before&&
                    ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(row.Source,rowBasis)&&
                    ReferenceEquals(sibling.Source,siblingBasis)&&ReferenceEquals(h.Get("_estimate"),doc)&&
                    ReferenceEquals(h.Get("_scopedEstimateIdentity"),identities)&&ReferenceEquals(h.Get("_scopedCells"),cells)&&
                    ReferenceEquals(h.Get("_scopedQueue"),fifo)&&ReferenceEquals(h.Get("_scopedUndo"),undo)&&
                    Equals(h.Get("_publishedEstimateRevision"),revision)&&
                    h.Get("_summaryBusy") is true&&h.Get("_summaryLoading") is false&&h.Submitted.Length==0,
                    "tab switch submitted/discarded the wrong identity or did not restore original field");
                Console.WriteLine($"A1347_KP_LOSTFOCUS_PASS field={field} route={(field=="name"?"preview_mouse":field=="unit"?"preview_focus":"direct_checked")} draft_restored=true original_exact=true submissions=0");
            }
            finally
            {
                if(GridEditInteraction.EditingCellContent(grid) is not null)
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
            }
        }
        CheckA1347ReentrantEditor();
        Console.WriteLine("A1347_KP_EXTRA_PASS name/unit/area_manual=3/3 reentrant=true sql=NONE");
    }

    private sealed class A1347DraftProbe
    {
        public string Text {get;set;}="";
    }

    private static void CheckA1347ReentrantEditor()
    {
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("A1347 reentrant: "+why);}
        var old=new A1347DraftProbe{Text="old"};var replacement=new A1347DraftProbe{Text="replacement"};
        var oldSource=new System.Collections.ObjectModel.ObservableCollection<A1347DraftProbe>{old};
        var freshSource=new System.Collections.ObjectModel.ObservableCollection<A1347DraftProbe>{replacement};
        var grid=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,ItemsSource=oldSource};
        var column=new DataGridTextColumn{Header="Draft",Binding=new Binding(nameof(A1347DraftProbe.Text))
            {Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.LostFocus}};
        grid.Columns.Add(column);
        var window=new Window{Content=grid,Width=640,Height=360,Left=20,Top=20,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual};
        try
        {
            window.Show();window.Activate();window.UpdateLayout();
            var first=ScopedEnterHarness.Begin(grid,old,column);
            Need(first is not null,"first real editor unavailable");
            first!.Text="old draft";first.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Need(old.Text=="old draft","old draft source did not receive LostFocus value");
            TextBox? next=null;
            bool cancelled=GridEditInteraction.TryCancelTabEditor(grid,()=>true,_=>
            {
                // A synchronous application callback can retire the active
                // source and mount another editor before the original cancel
                // resumes. It must not be caught by the old cancellation.
                old.Text="old";first.GetBindingExpression(TextBox.TextProperty)!.UpdateTarget();grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
                grid.ItemsSource=freshSource;grid.UpdateLayout();
                next=ScopedEnterHarness.Begin(grid,replacement,column);
                Need(next is not null,"replacement real editor unavailable");next!.Text="new draft";
            });
            Need(!cancelled&&next is not null&&ReferenceEquals(grid.ItemsSource,freshSource)&&
                ReferenceEquals(grid.CurrentCell.Item,replacement)&&ReferenceEquals(grid.CurrentCell.Column,column)&&
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),next)&&
                next.Text=="new draft"&&old.Text=="old"&&replacement.Text=="replacement","old cancellation touched the replacement editor");
            Need(GridEditInteraction.TryCancelTabEditor(grid,()=>ReferenceEquals(grid.ItemsSource,freshSource))&&
                GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid)&&replacement.Text=="replacement",
                "replacement's own cancellation did not finish its idle row without commit");
            Console.WriteLine("A1347_REENTRANT_PASS original_refused=true replacement_retained=true own_idle_row_finished=true");
        }
        finally
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            window.Content=null;window.Close();
        }
    }

    // CTX-021: synthetic read-only native-shaped rows on the actual КП view.
    // The existing private WPF harness supplies no real SQL connection.
    private static void CheckTemporaryView()
    {
        if (!A1358FocusWitness.Enabled ||
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("CTX-021 requires the private Windows desktop/settings profile, no SQL target.");
        A1358FocusWitness.VerifyAdmission();
        using var profile = A1358FocusWitness.EnterPrivateProfile();
        const int contract=12, obj=14, system1=8, system2=9;
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        int sort=0;
        EstimateRow Section(int system,string name) =>
            new EstimateRow(RowKind.System,0,sort++,0,false,"",name,"",0,0,0,null,false,""){SystemId=system};
        EstimateRow Pos(int id,int system,string name,decimal price,int? parent=null,bool area=false) =>
            new EstimateRow(RowKind.Position,parent is null ? 1:2,sort++,id,parent is not null,
                id.ToString(),name,area?"м²":"шт",2,price,2*price,5,false,"")
                {SystemId=system,ParentPositionId=parent,IsAreaSummary=area};
        string longName="Клапан CTX021-long "+new string('Ж',120);
        var fixture=new List<EstimateRow>{Section(system1,"П1"),
            Pos(101,system1,"Вентилятор Ø200",30),Pos(111,system1,"Комплектующая CTX021",0,101),
            Pos(102,system1,longName,91),Pos(120,system1,"Площадь воздуховодов",0,area:true),
            Pos(121,system1,"Воздуховод CTX021 площадь",0,120),Section(system2,"В1"),
            Pos(201,system2,"Вентилятор Ø200",30),Pos(202,system2,"Решётка CTX021",17)};
        for(int i=0;i<2500;i++) fixture.Add(Pos(1000+i,system2,"Воздуховод лист "+i,1+i%3));
        var positions=fixture.Where(row=>row.Id>0).ToArray();
        var sum=positions.Sum(row=>row.Amount);
        var doc=new EstimateDocument(contract,"CTX-021","КП","","","",0,true,false,"",2,positions.Length,fixture,positions,
            new(contract,"kp","",0,sum,0,sum,sum,0,positions.Length))
        {
            RoundRows=true,SmrMode="pos",Statistics=new(sum,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[system1]=0,[system2]=1},
            NativeSectionSources=new Dictionary<int,long?>{[system1]=null,[system2]=null},
            NativePositionOrders=positions.ToDictionary(r=>r.Id,r=>(r.SystemId,r.ParentPositionId,(int?)r.SortKey,(long?)null,(bool?)false))
        };
        using var h=new ScopedEnterHarness(doc);
        var page=h.Page;
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var group=(Button)page.FindName("GroupButton");
        var sorting=(Button)page.FindName("SortButton");
        var search=(TextBox)page.FindName("EstimateSearch");
        object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,members)!.Invoke(page,args);
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("CTX-021 "+why);}
        void Apply()=>Need(Call("ApplyFilter",false,false,false,false,null,false) is true,"actual projection did not bind");
        EditableEstimateRow[] Shown()=>grid.Items.OfType<EditableEstimateRow>().ToArray();
        int[] Physical()=>Shown().Where(r=>!r.IsSystem&&!r.IsVirtual).Select(r=>r.Id).ToArray();
        var physical=(List<EditableEstimateRow>)h.Get("_rows")!;
        var stable=physical.ToArray();
        var stored=stable.Select(r=>(r.Id,r.Num,r.Name,r.Unit,r.QtyText,r.PriceText,r.Source)).ToArray();
        var rev=h.Get("_serverRevision"); var estimateIdentity=h.Get("_estimate");
        void Unchanged(string phase)=>Need(ReferenceEquals(h.Get("_rows"),physical)&&physical.SequenceEqual(stable)&&
            stable.Select(r=>(r.Id,r.Num,r.Name,r.Unit,r.QtyText,r.PriceText,r.Source)).SequenceEqual(stored)&&
            ReferenceEquals(h.Get("_estimate"),estimateIdentity)&&Equals(h.Get("_serverRevision"),rev)&&
            ReferenceEquals(h.Get("_scopedCursor"),h.Cursor)&&h.Submitted.Length==0,phase+" changed physical rows or submitted a write");
        ContextMenu Open(Button owner)=>CostTabToolbarChecks.OpenMenu(owner,()=>CostTabToolbarChecks.Click(owner));
        MenuItem Command(ContextMenu menu,string prefix)=>
            menu.Items.OfType<MenuItem>().Single(i=>i.Header is string title&&title.StartsWith(prefix,StringComparison.Ordinal));
        void Click(ContextMenu menu,MenuItem item)
        {
            Need(menu.IsOpen&&item.IsEnabled,"actual enabled menu item "+item.Header);
            menu.IsOpen=false; item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        void Choose(Button owner,string prefix)
        {
            var menu=Open(owner); Click(menu,Command(menu,prefix));
        }
        void CurrentGroup(string key,string label)
        {
            var menu=Open(group);
            try
            {
                var choices=menu.Items.OfType<MenuItem>().Take(5).ToArray();
                Need(choices.Length==5&&Equals(choices[0].Header,"Как группировать")&&!choices[0].IsEnabled&&
                    choices.Skip(1).All(i=>i.IsCheckable)&&choices.Skip(1).Count(i=>i.IsChecked)==1&&Command(menu,label).IsChecked,
                    "exclusive actual grouping menu selection "+key);
            }
            finally{menu.IsOpen=false;}
            Need(Equals(h.Get("_temporaryGroupMode"),key)&&Equals(h.Get("_flatTemporaryView"),key=="list"),"exclusive group mode "+key);
        }
        h.Window.Left=20;h.Window.Top=20;h.Window.Activate();h.Window.UpdateLayout();
        Need(grid.IsLoaded&&grid.IsVisible&&group.IsLoaded&&group.IsVisible&&sorting.IsLoaded&&sorting.IsVisible&&
            ReferenceEquals(Window.GetWindow(grid),h.Window),"real visible КП window required");
        Apply(); Choose(group,"Развернуть всё"); CurrentGroup("kp","По системам");
        Need(Physical().ToHashSet().SetEquals(positions.Select(r=>r.Id)),"expanded document must show every physical row");
        Choose(group,"Свернуть все вложенные");
        Need(Physical().Contains(101)&&Physical().Contains(120)&&!Physical().Contains(111)&&!Physical().Contains(121)&&
            Shown().Count(r=>r.IsSystem&&!r.IsVirtual)==2&&h.Get("_ordinaryComponentsCollapsed") is true,
            "collapse must keep systems/area roots and hide both component kinds");
        Choose(group,"Развернуть всё");
        Need(Physical().Contains(111)&&Physical().Contains(121)&&h.Get("_ordinaryComponentsCollapsed") is false,
            "expand did not restore ordinary and area descendants");
        Choose(group,"Одинаковые позиции"); CurrentGroup(EstimateGroups.Same,"Одинаковые позиции");
        var duplicate=Shown().SingleOrDefault(r=>r.IsGroup&&r.GroupMemberIds.ToHashSet().SetEquals(new long[]{101,201}));
        Need(duplicate is not null&&duplicate.IsCollapsed,"actual equal-position virtual group missing");
        Choose(group,"Развернуть всё");
        Need(Physical().Contains(101)&&Physical().Contains(201)&&Physical().Contains(111)&&Physical().Contains(121),
            "Expand all lost equal-position or nested descendants");
        Choose(group,"Свернуть все вложенные");
        Need(!Physical().Contains(111)&&!Physical().Contains(121)&&Shown().Any(r=>r.IsGroup&&r.IsCollapsed),
            "Collapse nested did not fold grouped descendants");
        Choose(group,"По типу изделия"); CurrentGroup(EstimateGroups.Type,"По типу изделия");
        Need(Shown().Count(r=>r.IsTypeHeader)>=2&&Shown().Where(r=>r.IsTypeHeader).All(r=>!string.IsNullOrWhiteSpace(r.Name)),
            "type grouping headers absent");
        Choose(group,"Одним списком"); CurrentGroup("list","Одним списком");
        Need(!Shown().Any(r=>r.IsSystem||r.IsTypeHeader||r.IsGroup),"flat mode displays structural or synthetic headings");
        Choose(group,"Развернуть всё");
        var unsorted=Physical();
        var sortMenu=Open(sorting);
        Need(sortMenu.Items.OfType<MenuItem>().Any(item=>item.Header is string title&&title.Contains("Сортировка — один раз",StringComparison.Ordinal)&&
            title.Contains("Пересортировать",StringComparison.Ordinal)&&!item.IsEnabled),"missing frozen-sort explanation");
        Click(sortMenu,Command(sortMenu,"По цене"));
        var sorted=Physical();
        Need(Equals(h.Get("_temporarySort"),EstimateViewProjection.ByPrice)&&!sorted.SequenceEqual(unsorted)&&sorted.ToHashSet().SetEquals(unsorted),
            "temporary price sort did not reorder the same physical set");
        Apply(); Need(Physical().SequenceEqual(sorted),"frozen temporary order drifted on reapply");
        Choose(group,"Одинаковые позиции"); CurrentGroup(EstimateGroups.Same,"Одинаковые позиции");
        Need(Equals(h.Get("_temporarySort"),EstimateViewProjection.ByPrice),"group mode unexpectedly reset sort");
        Choose(group,"Вернуть как в КП");
        CurrentGroup("kp","По системам");
        Need(Equals(h.Get("_temporarySort"),EstimateViewProjection.DocumentOrder),"reset did not clear sort and grouping together");
        Choose(group,"Развернуть всё");
        Need(Physical().SequenceEqual(positions.Select(r=>r.Id)),"reset did not restore document order");
        Unchanged("group, sort and disclosure");
        Console.WriteLine("CTX021_GROUP_SORT_DISCLOSURE_PASS modes=kp/same/type/flat reset=true area=true components=true");

        // A genuine ordinary КП text editor. Reuse the same prepared identity
        // and numeric baseline pattern as ordinary ScopedEstimateEnterChecks;
        // never press Enter and never submit the synthetic draft.
        var editRow=positions.Single(r=>r.Id==102);
        var owner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",91),("purchase_price",5),("work_price",null),("area_manual",null)})
            nums[(editRow.Id,f)]=ScopedEnterHarness.Number(h.Cursor,contract,obj,editRow,f,v);
        var scopedType=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(scopedType,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,
            null,[new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        h.Set("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,owner,
            [new SqlEstimateIdentityOriginal.Row(editRow.Id,system1,null,null,false,V(editRow.Name),V(editRow.Unit),V((long)editRow.Id+100),V(2d),V(null),V(null),V(null))])
            {EstimateCells=true});
        h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        // Produce the real current menu item before showing the editor. Its
        // retained routed action must still revalidate CanChangeEstimateView.
        var retainedMenu=Open(group);var retained=Command(retainedMenu,"Одним списком");
        Need(retained.IsEnabled,"actual grouping action unavailable");retainedMenu.IsOpen=false;
        var bound=Shown().Single(r=>r.Id==102); var oldSource=grid.ItemsSource;
        var editor=ScopedEnterHarness.Begin(grid,bound,grid.Columns.Single(c=>c.SortMemberPath=="qty"));
        Need(editor is not null,"actual ordinary qty editor unavailable"); editor!.Text="777";
        try
        {
            retained.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Need(Equals(h.Get("_temporaryGroupMode"),"kp")&&ReferenceEquals(oldSource,grid.ItemsSource)&&
                GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))==editor&&editor.Text=="777"&&
                h.Submitted.Length==0,"view change lost draft or changed actual active editor");
        }
        finally{grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
        Need(GridEditInteraction.EditingCellContent(grid) is null,"draft editor was not cancelled");
        Unchanged("active editor");
        Console.WriteLine("CTX021_ACTIVE_EDITOR_PASS draft_retained=true submissions=0");

        // Actual text wrapping preference from the same real grouping menu,
        // restricted to the private profile; observe its mounted name cell.
        var nameCol=grid.Columns.Single(c=>c.SortMemberPath=="name");
        var oldWrap=NameWrapPreference.Current.IsEnabled;
        TextBlock NameCell()
        {
            var row=Shown().Single(r=>r.Id==102);
            grid.ScrollIntoView(row,nameCol);grid.UpdateLayout();h.Window.UpdateLayout();
            var content=nameCol.GetCellContent(row);
            Need(content is not null,"long name cell not mounted");
            return CostTabToolbarChecks.Walk<TextBlock>(content!).Single(t=>t.Text==longName);
        }
        void ToggleWrap()
        {
            var menu=Open(group); var item=Command(menu,"В несколько строк");
            var previous=NameWrapPreference.Current.IsEnabled;
            try
            {
                Need(item.IsEnabled&&item.IsCheckable&&item.IsChecked==previous,"actual checked wrap command");
                var peer=new MenuItemAutomationPeer(item);
                if(peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
                else if(peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
                else throw new InvalidOperationException("CTX-021 actual wrap menu has no Invoke/Toggle provider");
                ScopedEnterHarness.Wait(()=>item.IsChecked!=previous&&NameWrapPreference.Current.IsEnabled==item.IsChecked,
                    "CTX-021 native wrap menu toggle and preference");
            }
            finally{menu.IsOpen=false;}
        }
        try
        {
            Need(NameCell().TextWrapping==(oldWrap?TextWrapping.Wrap:TextWrapping.NoWrap),"initial actual wrap display");
            ToggleWrap();
            Need(NameWrapPreference.Current.IsEnabled!=oldWrap&&NameCell().TextWrapping==(!oldWrap?TextWrapping.Wrap:TextWrapping.NoWrap),
                "mounted name wrapping did not change");
        }
        finally{if(NameWrapPreference.Current.IsEnabled!=oldWrap)ToggleWrap();}
        Need(NameCell().TextWrapping==(oldWrap?TextWrapping.Wrap:TextWrapping.NoWrap),"name wrap preference was not restored");
        Unchanged("name wrap");
        Console.WriteLine("CTX021_WRAP_PASS real_name_cell=true private_preference_restored=true");

        search.Text="Решётка CTX021";
        ScopedEnterHarness.Wait(()=>Physical().SequenceEqual(new[]{202}),"CTX-021 real search debounce");
        Need(Shown().Any(r=>r.IsSystem&&r.Source.SystemId==system2),"search lost physical system heading");
        search.Text="";
        ScopedEnterHarness.Wait(()=>Physical().Length==positions.Length,"CTX-021 search clear");
        Unchanged("search");
        Console.WriteLine("CTX021_SEARCH_PASS real_text_changed=true");

        // Native-shaped synthetic allocation snapshot, read-only by design.
        // No real stage loader is invoked; actual WPF stage columns/filter use
        // this exact snapshot and their production projection route.
        var stage=new SqlServerStages.StageInfo(7001,1,false,"Этап 1","Этап 1",null);
        var stageRows=new[]{
            new SqlServerStages.StageTableRow(system1,"П1",101,"Вентилятор Ø200","шт",2,30,[2m],0m),
            new SqlServerStages.StageTableRow(system1,"П1",102,longName,"шт",2,91,[0m],2m),
            new SqlServerStages.StageTableRow(system2,"В1",201,"Вентилятор Ø200","шт",2,30,[3m],-1m)
        };
        var metrics=StageAllocationPresentation.Summarize(1,stageRows.Select(row=>(row.Price,row.Rest,(IReadOnlyList<decimal>)row.PerStage)),
            out var allocation);
        var snapshotType=typeof(EstimateView).GetNestedType("InlineStagesSnapshot",BindingFlags.NonPublic)!;
        var snapshot=snapshotType.GetConstructors(members|BindingFlags.Public).Single(c=>c.GetParameters().Length==12).Invoke(
            [new List<SqlServerStages.StageInfo>{stage},stageRows.ToDictionary(row=>(int)row.SrcId),null,
                new Dictionary<long,decimal>{[stage.Id]=150m},(string)rev!,
                StageAllocationPresentation.IndexSourcesBySystem(stageRows.Select(row=>(row.SystemId,row.SrcId))),metrics,
                "CTX-021 read-only allocation fixture",allocation,null,h.Cursor,false]);
        h.Set("_inlineStagesOn",true);h.Set("_inlineStagesData",snapshot);
        h.Set("_blankStageLabels",Array.AsReadOnly(new[]{"",""}));
        ((FrameworkElement)page.FindName("InlineStagesBar")).Visibility=Visibility.Visible;
        Call("RebuildInlineStageColumns");Call("DrawInlineStageCards");Apply();
        var filter=(ComboBox)page.FindName("InlineStagesFilter");
        h.Window.UpdateLayout();
        Need(filter.IsLoaded&&filter.IsVisible&&ReferenceEquals(Window.GetWindow(filter),h.Window),"actual stage filter not mounted");
        void SelectFilter(string key,params int[] expected)
        {
            filter.SelectedItem=filter.Items.OfType<ComboBoxItem>().Single(item=>Equals(item.Tag,key));
            if(key==StageAllocationPresentation.All)Choose(group,"Развернуть всё");
            Need(Equals(h.Get("_inlineStagesFilter"),key)&&
                Physical().OrderBy(id=>id).SequenceEqual(expected.OrderBy(id=>id)),
                "stage filter "+key+" leaked/missed physical allocation identities");
        }
        SelectFilter(StageAllocationPresentation.Assigned,101,201);
        SelectFilter(StageAllocationPresentation.Undistributed,102,201);
        SelectFilter(StageAllocationPresentation.Overrun,201);
        Choose(group,"Одинаковые позиции");
        bool ExactOverrunGroup()=>Shown().Where(row=>row.IsGroup).ToArray() is [var match]&&
            match.GroupMemberIds.OrderBy(id=>id).SequenceEqual(new long[]{101,201});
        Choose(group,"Свернуть все вложенные");
        Need(ExactOverrunGroup()&&Physical().Length==0,"stage-filtered collapsed same group leaked unrelated rows");
        Choose(group,"Развернуть всё");
        Need(ExactOverrunGroup()&&Physical().SequenceEqual(new[]{201}),"stage-filtered expanded same group lost exact overrun member");
        Choose(group,"Вернуть как в КП");
        SelectFilter(StageAllocationPresentation.All,positions.Select(row=>row.Id).ToArray());
        Need(Physical().SequenceEqual(positions.Select(row=>row.Id)),"all stage rows did not restore document order");
        Unchanged("stage filter");
        Console.WriteLine("CTX021_STAGE_FILTER_PASS assigned/undistributed/overrun/all real_combo=true synthetic_read_only=true");

        // Width/layout evidence at the desktop's actual current DPI only.
        // This is not a physical monitor-scaling change.
        foreach(var (width,height) in new[]{(1250d,820d),(900d,620d)})
        {
            h.Window.Width=width;h.Window.Height=height;h.Window.UpdateLayout();grid.UpdateLayout();
            string SizeOf(string name)=>page.FindName(name) is FrameworkElement element
                ? $"{name}={element.ActualWidth:F1}x{element.ActualHeight:F1}/{element.Visibility}"
                : name+"=missing";
            var ids=Physical();
            var exact=ids.SequenceEqual(positions.Select(row=>row.Id));
            var bodyRows=page.Content is Grid rootGrid
                ? string.Join(",",rootGrid.RowDefinitions.Select(row=>row.ActualHeight.ToString("F1",System.Globalization.CultureInfo.InvariantCulture)))
                : "unavailable";
            var chrome=string.Join(" ",new[]{"DocumentHeaderLayout","EstimateToolsBar","TotalsFooterPanel","EstimateTablePanel",
                "InlineStagesBar","InlineStagesPanelBody"}.Select(SizeOf));
            Console.WriteLine($"CTX021_LAYOUT_DIAG requested={width}x{height} window={h.Window.ActualWidth:F1}x{h.Window.ActualHeight:F1} page={page.ActualWidth:F1}x{page.ActualHeight:F1} grid={grid.ActualWidth:F1}x{grid.ActualHeight:F1} desired={grid.DesiredSize.Width:F1}x{grid.DesiredSize.Height:F1} render={grid.RenderSize.Width:F1}x{grid.RenderSize.Height:F1} loaded={grid.IsLoaded} visible={grid.IsVisible} items={grid.Items.Count} physical={ids.Length} exact_order={exact} root_rows={bodyRows} stage_on={h.Get("_inlineStagesOn")} stage_filter={h.Get("_inlineStagesFilter")} {chrome}");
            Need(exact&&grid.Items.Count>2500,"large projection lost physical IDs/order after resize");
            Need(grid.IsLoaded&&grid.IsVisible&&grid.ActualWidth>0&&grid.ActualHeight>=85,
                $"large real grid must retain a usable viewport after {width}x{height} resize; see CTX021_LAYOUT_DIAG");
            var stageBar=(Border)page.FindName("InlineStagesBar");
            var stageBody=(FrameworkElement)page.FindName("InlineStagesPanelBody");
            var stageBodyTop=stageBody.TranslatePoint(new Point(),stageBar).Y;
            var filterTop=filter.TranslatePoint(new Point(),stageBar).Y;
            Need(stageBar.IsVisible&&stageBody.IsVisible&&stageBody.ActualHeight>0&&
                stageBodyTop>=0&&stageBodyTop+stageBody.ActualHeight<=stageBar.ActualHeight+1&&
                filter.IsVisible&&filter.ActualHeight>0&&filterTop>=0&&
                filterTop+filter.ActualHeight<=stageBar.ActualHeight+1&&
                h.Get("_inlineStagesOn") is true&&Equals(h.Get("_inlineStagesFilter"),StageAllocationPresentation.All),
                "expanded stage controls were clipped or hidden to make room for the table");
            var footerViewport=(ScrollViewer)page.FindName("TotalsCardsViewport");
            Need(footerViewport.IsVisible&&footerViewport.ActualHeight>0&&footerViewport.ViewportHeight>0&&
                footerViewport.ExtentHeight>0&&footerViewport.ActualHeight<=footerViewport.MaxHeight+1&&
                footerViewport.MaxHeight<=Math.Clamp(page.ActualHeight*.42,100,360)+1&&
                footerViewport.VerticalScrollBarVisibility==ScrollBarVisibility.Auto,
                "footer cards lost accessible viewport or existing internal scroll");
            if(footerViewport.ExtentHeight>footerViewport.ViewportHeight+1)
                Need(footerViewport.ScrollableHeight>0,"overflowing footer cards lost scroll access");
            Console.WriteLine($"CTX021_LAYOUT_CHROME_PASS stage_body={stageBody.ActualHeight:F1} stage_bar={stageBar.ActualHeight:F1} grid={grid.ActualHeight:F1} footer={footerViewport.ActualHeight:F1} footer_scroll={footerViewport.ScrollableHeight:F1}");
            var last=Shown().Single(row=>row.Id==3499);
            grid.ScrollIntoView(last,nameCol);grid.UpdateLayout();
            Need(nameCol.GetCellContent(last) is not null,"last physical row inaccessible on large sheet");
            var dpi=VisualTreeHelper.GetDpi(grid);
            Console.WriteLine($"CTX021_LAYOUT_PASS width={width} height={height} rows={grid.Items.Count} dpi={dpi.PixelsPerInchX:F0} physical_dpi_change=false");
        }
        Unchanged("large sheet layout");
        Console.WriteLine("CTX021_RESULT grouped_sort_reset_collapse_expand_active_edit_wrap_search_stage_large=PASS submissions=0 physical_dpi_change=NOT_RUN");
    }

    private static void SameGroupReadback(bool company=false)
    {
        const int contract=12, obj=14, system=8;
        EstimateRow Root(int id,int sort,string name)
        {
            var row=new EstimateRow(RowKind.Position,1,sort,id,false,sort.ToString(),name,"шт",2,10,20,5,false,""){SystemId=system};
            return company?row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(2d,10d,null)):row;
        }
        var roots=new[]{Root(31,1,"Group A"),Root(32,2,"Group A"),Root(41,3,"Group B"),Root(42,4,"Group B")};
        var heading=new EstimateRow(RowKind.System,0,0,0,false,"","Section","",0,0,80,null,false,""){SystemId=system};
        var doc=new EstimateDocument(contract,company?"KP":"КП","КП","","","",0m,!company,false,"",1,4,[heading,..roots],roots,
            new(contract,"kp","",0,80,0,80,80,0,4)){RoundRows=!company,RowRounding=company?TagRules.ParseRoundRows(null):null,SmrMode=company?"sum":"pos",Statistics=new(80,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[system]=0},NativeSectionSources=new Dictionary<int,long?>{[system]=null},
            NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.SortKey-1),(long?)null,(bool?)false))};
        using var h=new ScopedEnterHarness(doc,company?new DocRow(contract,obj,"kp","KP",doc.Title,"","","",false,80,0,80,4)
            {CompanyId=2,LegalIdentity=new(null,false,"","",null,"")}:null);
        long Procurement(int id)=>1000L+id;
        var owner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",company?2L:null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        if(!company)foreach(var row in roots)
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                nums[(row.Id,f)]=ScopedEnterHarness.Number(h.Cursor,contract,obj,row,f,v,noCatalog:true);
        var cellType=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(cellType,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,roots.Select(r=>
            new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V(null),V(2d),V(null),V(null),V(null))))
            {EstimateCells=true};
        h.Set("_scopedEstimateIdentity",identities);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        if(company)CompanySameFinancialFixture.Install(h,owner,roots,Procurement,estimateOnly:true);
        // Use the real Same projection, not synthetic header objects. It keeps
        // the actual four physical models and the complete published group map.
        h.Set("_temporaryGroupMode",EstimateGroups.Same);
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        if(typeof(EstimateView).GetMethod("ApplyGroupedFilter",members)!.Invoke(h.Page,[false,false,false,false]) is not true)
            throw new InvalidOperationException("KP Same: actual grouping projection failed");
        h.Window.Activate();h.Window.UpdateLayout();
        var source=grid.ItemsSource;
        var groups=grid.Items.OfType<EditableEstimateRow>().Where(r=>r.IsGroup).ToArray();
        var idsA=new long[]{31,32};var idsB=new long[]{41,42};
        var groupA=groups.Single(r=>r.GroupMemberIds.SequenceEqual(idsA));
        var groupB=groups.Single(r=>r.GroupMemberIds.SequenceEqual(idsB));
        var price=grid.Columns.Single(c=>c.SortMemberPath=="price");
        void Need(bool condition,string detail){if(!condition)throw new InvalidOperationException("KP Same: "+detail);}
        TextBox? Begin(EditableEstimateRow group)=>ScopedEnterHarness.Begin(grid,group,price);
        void Edit(EditableEstimateRow group,string text)
        {
            var box=Begin(group)??throw new InvalidOperationException("KP Same: genuine group editor refused");
            box.Text=text; ScopedEnterHarness.Enter(grid);
        }
        void Exact(SqlWritePreparedCommand cmd,EditableEstimateRow group,long[] ids,double after)
        {
            Need(cmd.Intent.AtomicGroupId is not null && cmd.Adapter is SqlPurchasePriceKeyCommand number &&
                (!company || number.IsCompanyEstimateMaterialGroup && number.IndependentGroupOwner==owner) &&
                number.MatchesOwnedEstimateNumericSelection(identities,group.GroupKey,ids,ids) &&
                cmd.Intent.Changes.Where(c=>c.Target.Field=="price").Select(c=>c.Target.Id).SequenceEqual(ids) &&
                cmd.Intent.Changes.Where(c=>c.Target.Field=="price").All(c=>c.Expected.Value is double before && before==10d && c.Desired.Value is double v && v==after) &&
                cmd.Intent.Changes.All(c=>ids.Contains(c.Target.Id) && (c.Target.Field=="price" || c.Target.Field=="formula_price" && c.Expected.Equals(c.Desired))),
                "native group ticket not exact");
        }
        bool Amount(EditableEstimateRow group,decimal amount)=>group.DisplayAmountText==EstimateVisualPolicy.AmountText(amount);
        bool Footer(decimal amount)=>((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(amount);
        Need(groups.Length==2&&groupA.IsCollapsed&&groupB.IsCollapsed&&Amount(groupA,40)&&Amount(groupB,40),"two-group canonical baseline absent");
        object? Member(object value,string name)=>value.GetType().GetProperty(name,members)?.GetValue(value)??value.GetType().GetField(name,members)?.GetValue(value);
        bool NativeAvailable(EditableEstimateRow row,bool readingOwn=false)=>typeof(EstimateView).GetMethod("CompanyEstimateGroupNative",members)!
            .Invoke(h.Page,[row,"price",readingOwn]) is not null;
        if(company)
        {
            var parent=h.Get("_scopedEstimateFinancial")!;
            Need(Member(parent,"FinancialRoots") is SqlFinancialGraphCommand.FinancialRootSeries series &&
                roots.All(r=>series.Operands[r.Id].ProcurementId==Procurement(r.Id) && series.Operands[r.Id].Fact.Value is null) &&
                NativeAvailable(groupA)&&NativeAvailable(groupB),"genuine company native parent group operands missing before first input");
            Console.WriteLine("PASS both company KP groups own current native parent price and distinct positive procurements");
        }
        Edit(groupA,"11");
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"KP Same A actual native group dispatched");
        Exact(h.Submitted[0],groupA,idsA,11d);
        ScopedEnterHarness.Wait(()=>Amount(groupA,44)&&Amount(groupB,40)&&Footer(84),"KP Same A canonical groups and contract total before ACK");
        h.AckNext();var read=h.HoldConfirmedReadback();
        var receipts=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
        var key=receipts.Keys.Cast<object>().Single();var receipt=receipts[key];
        if(company)
        {
            var burst=h.Get("_scopedCellBurst")!;var lane=Member(burst,"GroupLane")!;
            Need(ReferenceEquals(Member(lane,"CompanyBasis"),h.Get("_scopedEstimateFinancial")) &&
                Member(lane,"Owner") is Func<bool> own && own() &&
                typeof(EstimateView).GetMethod("CompleteGroupWorkReceipts",members)!.Invoke(h.Page,[burst]) is true &&
                NativeAvailable(groupB,readingOwn:true)&&!read.IsCancellationRequested,
                "company KP actual group A receipt or independent group B native source refused");
            Console.WriteLine("PASS company KP A owns actual receipt/read and disjoint B still owns native selector");
        }
        receipts.Remove(key);
        try{Need(Begin(groupB) is null&&!read.IsCancellationRequested&&h.Submitted.Length==1,"missing A receipt stole reader");}
        finally{receipts.Add(key,receipt);}
        Edit(groupB,"12");
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"KP Same B actual disjoint group dispatched");
        Exact(h.Submitted[1],groupB,idsB,12d);
        Need(read.IsCancellationRequested&&ReferenceEquals(source,grid.ItemsSource)&&h.Submitted[0].Intent.OperationId!=h.Submitted[1].Intent.OperationId&&
            !h.Submitted[0].DomainScope.ConflictsWith(h.Submitted[1].DomainScope),"independent group handoff did not retain original frame");
        ScopedEnterHarness.Wait(()=>Amount(groupA,44)&&Amount(groupB,48)&&Footer(92),"KP Same A+B canonical group and contract total before B ACK");
        h.FinishObsoleteRead(read);h.FinishCrossTab(2,false,false);
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        var first=(SqlPurchasePriceKeyCommand)history[0].Command.Adapter;
        Need(first.CreateInverse(h.Session,history[0].Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
            history[0].Result.Receipt!.Changes.Select(c=>new SqlWriteChange(c.Target,c.After,c.Before))),"A own Undo must restore all native members");
        if(company)CompanySameFinancialFixture.CheckReadback(h,roots,Procurement,history,estimate:true);
        _=h.HoldConfirmedReadback();
        Console.WriteLine("PASS KP Same group A own ACK/read -> disjoint group B: exact members, groups and contract total, both native receipts/Undo; missing receipt refused");
    }

    private static void Scenario(bool holdRead,string nextField,bool unknownB=false,bool discardDraft=false,bool expiryProbe=false,bool expiryPending=false,bool waitingText=false,string? returnedScalar=null,bool repeatAfterIndependent=false)
    {
        var heading=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,40,null,false,""){SystemId=8};
        EstimateRow Root(int id,int sort) => new EstimateRow(RowKind.Position,1,sort,id,false,sort.ToString(),
            "Узел "+id,"шт",2,10,20,null,false,""){SystemId=8};
        var a=Root(31,1);var b=Root(42,2);
        var original=new EstimateDocument(12,"КП","КП","","","",0m,true,false,"",1,2,[heading,a,b],[a,b],
            new(12,"kp","",0,40,0,40,40,0,2)){RoundRows=true,SmrMode="pos",Statistics=new(40,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[8]=0},NativeSectionSources=new Dictionary<int,long?>{[8]=null},
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[31]=(8,null,0,null,false),[42]=(8,null,1,null,false)}};
        using var h=new ScopedEnterHarness(original);
        var owner=new SqlSectionIdentity(12,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in new[]{a,b})
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("work_price",null),("area_manual",null)})
                nums[(row.Id,f)]=ScopedEnterHarness.Number(h.Cursor,12,14,row,f,v);
        var type=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,new[]{a,b}.Select(r=>
            new SqlEstimateIdentityOriginal.Row(r.Id,8,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null))))
            {EstimateCells=true};
        h.Set("_scopedEstimateIdentity",identities);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        var rows=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem).ToArray();
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>c.SortMemberPath==f);
        TextBox? Begin(int i,string f)=>ScopedEnterHarness.Begin(grid,rows[i],Col(f));
        h.Window.Activate();
        if(waitingText) { h.CheckWaitingInput(grid,rows[1],Col("price")); return; }
        var undoButton=(Button)h.Page.FindName("UndoButton");
        var redoButton=(Button)h.Page.FindName("RedoButton");
        List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>? repeatHistory=null;
        if(repeatAfterIndependent)
        {
            // The mounted fixture begins with a real same-session confirmed
            // history receipt for the already published B price. Its transport
            // is synthetic, just like the held FIFO below; no SQL is opened.
            var prior=SqlPurchasePriceKeyCommand.CreateOwnedLogical(h.Nonce,
                ScopedEnterHarness.Number(h.Cursor,12,14,b,"price",9),Guid.NewGuid(),h.Session,"10",
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            var priorPrepared=SqlWriteExecutor.Prepare(prior.Intent,prior);
            var receipt=new SqlWriteReceipt(prior.Intent,prior.Intent.Changes.Select(d=>
                new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
            repeatHistory=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
            repeatHistory.Add((priorPrepared,new(SqlWriteExecutionState.ConfirmedApplied,receipt)));
            typeof(EstimateView).GetMethod("UpdateUndoButtons",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,null);
            if(!undoButton.IsEnabled || redoButton.IsEnabled)
                throw new InvalidOperationException("The repeat fixture needs actual enabled own history before the first input.");
        }
        void Expire(SqlWriteFeedCursor floor,SqlWriteFeedCursor current,long minimum) => typeof(EstimateView)
            .GetMethod("RequestExpiredParentReadback",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,[floor,current,minimum]);
        SqlWriteFeedCursor Current() => new(h.Cursor.ProtocolEpoch,h.Cursor.Version+3,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
        var timer=(EstimateRefreshScheduler)h.Get("_reloadTimer")!;
        if(expiryProbe)
        {
            timer.Stop();var current=Current();var revision=h.Get("_publishedEstimateRevision");
            // Same numeric value does not make an obsolete publication the current owner.
            var retired=new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
            Expire(retired,current,h.Cursor.Version+1);Expire(h.Cursor,current,h.Cursor.Version);
            if(timer.IsEnabled || !Equals(revision,h.Get("_publishedEstimateRevision")))throw new Exception("Nonexpired or retired publication revoked the current editor");
            var draft=Begin(0,"qty")??throw new Exception("Expected real editable draft before expired feed hint");draft.Text="123";
            Expire(h.Cursor,current,h.Cursor.Version+1);
            if(!timer.IsEnabled || draft.Text!="123" || !Equals(revision,h.Get("_publishedEstimateRevision")) || h.Submitted.Length!=0)
                throw new Exception("History expiry lost unsubmitted draft instead of deferring fresh read");
            timer.Stop();grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            Expire(h.Cursor,current,h.Cursor.Version+1);
            if(!timer.IsEnabled || !Equals(h.Get("_publishedEstimateRevision"),"") || !ReferenceEquals(h.Get("_scopedCursor"),h.Cursor) ||
                !ReferenceEquals(h.Get("_scopedFeedCursor"),current) || h.Submitted.Length!=0 || h.Get("_serverConflict") is true)
                throw new Exception("History expiry did not schedule an authoritative refresh under the exact forward floor");
            timer.Stop(); // this offline check never starts a SQL read
            return;
        }
        if(returnedScalar is not null)
        {
            // Register the exact production visibility observers. This synthetic
            // test must never start an idle SQL/feed poll; retain only the observers.
            typeof(EstimateView).GetMethod("InitializeScopedEstimateFeed",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,null);
            if(h.Get("_scopedEstimatePollTimer") is not System.Windows.Threading.DispatcherTimer poll)throw new Exception("Missing visibility observer timer");
            poll.Stop();h.Set("_scopedEstimatePollTimer",null);
        }
        var firstField=returnedScalar?.StartsWith("price",StringComparison.Ordinal)==true?"price":"qty";
        var amountA=firstField=="qty"?30m:22m;
        var input=Begin(0,firstField)??throw new Exception("Eligible initial ordinary КП editor is unavailable");
        input.Text=firstField=="qty"?"3":"11";
        ScopedEnterHarness.Enter(grid);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Enter A accepted by held ordinary queue");
        if(repeatAfterIndependent && (undoButton.IsEnabled || redoButton.IsEnabled))
            throw new InvalidOperationException("Actual first FIFO admission left own history visually enabled.");
        if(rows[0].DisplayAmount!=amountA) throw new Exception("A line price should already show 3 × 10");
        ScopedEnterHarness.Wait(()=>((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(20m+amountA),
            "КП visible materials total before SQL ACK");
        if(returnedScalar is not null)
        {
            const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
            var slot=firstField=="price"?(PendingCellDisplay?)typeof(EditableEstimateRow).GetField("_pricePreview",members)!.GetValue(rows[0]):
                ((System.Collections.IDictionary?)typeof(EditableEstimateRow).GetField("_numericPreviews",members)!.GetValue(rows[0]))?[firstField] as PendingCellDisplay;
            var token=slot?.Current??throw new Exception("Missing A exact display token");
            void Need(bool condition,string detail){if(!condition)throw new InvalidOperationException(detail);}
            Need(slot!.OwnsPaint(token,false),"A token should be pending before ACK and navigation");
            var visit=(long)h.Get("_scopedEstimateVisit")!;
            var burst=h.Get("_scopedCellBurst");var published=grid.ItemsSource;
            var first=h.Submitted.Single();
            var targetName=firstField=="qty"?"SummaryModeTab":"MaterialsModeTab";
            var targetMode=firstField=="qty"?"summary":"materials";
            if(returnedScalar.Contains("-reject",StringComparison.Ordinal))
            {
                ScopedEnterHarness.Wait(()=>!GridEditInteraction.HasLayoutBlockingEdit(grid),"A editor row completion before failure check");
                ((RadioButton)h.Page.FindName(targetName)).IsChecked=true;
                Need(Equals(h.Get("_visibleEstimateMode"),targetMode),"Target radio did not actually open");
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                Need(Equals(h.Get("_visibleEstimateMode"),"estimate")&&ReferenceEquals(published,grid.ItemsSource)&&ReferenceEquals(burst,h.Get("_scopedCellBurst"))&&
                    (long)h.Get("_scopedEstimateVisit")!>=visit+2&&slot.OwnsPaint(token,false),"Failed actual visit return before A outcome");
                var expectedRaw=firstField=="qty"?"3":"11";
                var originalRaw=firstField=="qty"?EstimateVisualPolicy.Quantity(a.Qty):EstimateVisualPolicy.Money(a.Price);
                string Raw()=>firstField=="qty"?rows[0].QtyText:rows[0].PriceText;
                Need(Raw()==expectedRaw,"Fixture must retain the actual dirty WPF text");
                bool definite=returnedScalar is "qty-reject" or "price-reject";
                bool unknown=returnedScalar=="price-reject-unknown";
                bool peer=returnedScalar=="price-reject-conflict";
                TextBox? active=null;
                if(returnedScalar=="price-reject-active")
                {
                    active=Begin(1,"qty")??throw new InvalidOperationException("Independent native editor did not open after return");
                    active.Text="13";
                }
                var acceptedSlots=(System.Collections.IList)burst!.GetType().GetProperty("Accepted",members|BindingFlags.Public)!.GetValue(burst)!;
                var acceptedItem=acceptedSlots[0]!;
                var originalCallback=acceptedItem.GetType().GetProperty("PricePreview",members|BindingFlags.Public)!;
                var finish=(Action<PendingCellOutcome>)originalCallback.GetValue(acceptedItem)!;
                bool callbackObserved=false,callbackCorrect=false;
                originalCallback.SetValue(acceptedItem,(Action<PendingCellOutcome>)(outcome=>
                {
                    if(outcome!=(unknown?PendingCellOutcome.Uncertain:PendingCellOutcome.Rejected))return;
                    callbackObserved=true;
                    var owns=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
                    var originalHistory=(System.Collections.ICollection)h.Get("_scopedUndo")!;
                    var stillPending=slot.OwnsPaint(token,false);
                    Action restore=static()=>{};
                    PendingCellDisplay.Edit? replacementToken=null;
                    var expectedAfter=expectedRaw;
                    try
                    {
                        switch(returnedScalar)
                        {
                            case "price-reject-token":
                                _=rows[0].BeginNumericPreview("price",token.Text,token.Number);
                                replacementToken=slot.Current;
                                if(replacementToken is null||ReferenceEquals(replacementToken,token))return;
                                break;
                            case "price-reject-row":
                                var prior=(List<EditableEstimateRow>)h.Get("_rows")!;
                                var replacement=prior.ToList();var freshRow=new EditableEstimateRow(rows[0].Source);
                                replacement[replacement.IndexOf(rows[0])]=freshRow;
                                restore=()=>{h.Set("_rows",prior);grid.ItemsSource=(System.Collections.IEnumerable)published;};
                                h.Set("_rows",replacement);grid.ItemsSource=replacement;break;
                            case "price-reject-visit":
                                var actualVisit=(long)h.Get("_scopedEstimateVisit")!;
                                restore=()=>h.Set("_scopedEstimateVisit",actualVisit);
                                h.Set("_scopedEstimateVisit",actualVisit+1);break;
                            case "price-reject-session":
                                var actualSession=h.Session;restore=()=>h.Set("_scopedSession",actualSession);
                                h.Set("_scopedSession",Guid.NewGuid());break;
                            case "price-reject-native":
                                var actualCells=h.Get("_scopedCells")!;
                                var equalCells=Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
                                    [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null);
                                restore=()=>h.Set("_scopedCells",actualCells);h.Set("_scopedCells",equalCells);break;
                            case "price-reject-raw":
                                rows[0].PriceText="14";expectedAfter="14";break;
                        }
                        var editing=active is null||ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),active)&&active.Text=="13";
                        finish(outcome);
                        callbackCorrect=stillPending&&owns.Count==0&&originalHistory.Count==0&&h.Get("_scopedWritePending") is true&&
                            (definite?Raw()==originalRaw&&slot.Current is null&&rows[0].DisplayAmount==20m:
                                Raw()==expectedAfter&&(replacementToken is null?slot.OwnsPaint(token,false):slot.OwnsPaint(replacementToken,false))&&editing&&
                                (active is null||ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),active)&&active.Text=="13"));
                        Console.WriteLine($"KP_RETURN_REJECT {returnedScalar} observed={callbackObserved} correct={callbackCorrect} tokenBefore={stillPending} tokenAfter={slot.Current is not null} rawRestored={Raw()==originalRaw} amount={rows[0].DisplayAmount}");
                    }
                    finally { restore(); }
                }));
                h.RejectNext(unknown:unknown,isolated:peer);
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"returned A terminal failure collected");
                timer.Stop();
                Need(callbackObserved&&callbackCorrect,"RED returned rejection did not restore precisely its own original field, or touched an invalid owner");
                Need(h.Submitted.Length==1&&h.Get("_serverConflict") is true&&h.Get("_saveAwaitingReadback") is true&&
                    ((System.Collections.ICollection)h.Get("_scopedUndo")!).Count==0,"failure fabricated history, retried or lost mandatory reconciliation");
                if(definite)Need(Raw()==originalRaw&&rows[0].DisplayAmount==20m&&h.Get("_scopedUnresolved") is null,"Definite rejection did not retain original amount before native reload");
                if(unknown)Need(h.Get("_scopedUnresolved") is not null,"Unknown result treated as a definite rejection");
                Console.WriteLine($"PASS returned KP {returnedScalar} exact outcome display/recovery fence, no Undo or retry");
                return;
            }
            bool negative=returnedScalar.StartsWith("price-stale-",StringComparison.Ordinal);
            bool negativeObserved=false;
            if(negative)
            {
                // The real collector still installs A's valid receipt. During
                // only the display callback, invalidate one captured witness;
                // restore it before the ordinary terminal reconciliation.
                var accepted=(System.Collections.IList)burst!.GetType().GetProperty("Accepted",members|BindingFlags.Public)!.GetValue(burst)!;
                var item=accepted[0]!;
                var callback=item.GetType().GetProperty("PricePreview",members|BindingFlags.Public)!;
                var complete=(Action<PendingCellOutcome>)callback.GetValue(item)!;
                callback.SetValue(item,(Action<PendingCellOutcome>)(outcome=>
                {
                    var owns=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
                    if(outcome!=PendingCellOutcome.Confirmed||owns.Count!=1||owns.Single().Value.Receipt.OperationId!=first.Intent.OperationId)return;
                    var originalReceipt=owns.Single();
                    Action restore=static()=>{};
                    PendingCellDisplay.Edit? replacementToken=null;
                    try
                    {
                        switch(returnedScalar)
                        {
                            case "price-stale-token":
                                _=rows[0].BeginNumericPreview("price",token.Text,token.Number);
                                replacementToken=slot.Current;
                                if(replacementToken is null||ReferenceEquals(replacementToken,token))return;
                                break;
                            case "price-stale-row":
                                var prior=(List<EditableEstimateRow>)h.Get("_rows")!;
                                var replacement=prior.ToList();
                                var newRow=new EditableEstimateRow(rows[0].Source);
                                replacement[replacement.IndexOf(rows[0])]=newRow;
                                restore=()=>{h.Set("_rows",prior);grid.ItemsSource=(System.Collections.IEnumerable)published;};
                                h.Set("_rows",replacement);grid.ItemsSource=replacement;
                                if(ReferenceEquals(newRow,rows[0])||!ReferenceEquals(newRow.Source,rows[0].Source))return;
                                break;
                            case "price-stale-visit":
                                var returnedVisit=(long)h.Get("_scopedEstimateVisit")!;
                                restore=()=>h.Set("_scopedEstimateVisit",returnedVisit);
                                h.Set("_scopedEstimateVisit",returnedVisit+1);break;
                            case "price-stale-session":
                                var session=h.Session;restore=()=>h.Set("_scopedSession",session);
                                h.Set("_scopedSession",Guid.NewGuid());break;
                            case "price-stale-receipt":
                                restore=()=>owns.Add(originalReceipt.Key,originalReceipt.Value);
                                owns.Remove(originalReceipt.Key);break;
                            case "price-stale-peer":
                                var conflict=h.Get("_serverConflict");restore=()=>h.Set("_serverConflict",conflict);
                                h.Set("_serverConflict",true);break;
                        }
                        complete(outcome);
                        negativeObserved=replacementToken is not null?slot.OwnsPaint(replacementToken,false):slot.OwnsPaint(token,false);
                    }
                    finally { restore(); }
                }));
            }
            var unsubmitted=Begin(1,nextField)??throw new Exception("Independent draft before return unavailable");
            unsubmitted.Text="13";
            h.DiscardGridDraftAndSwitch(grid,targetName,targetMode,()=>rows[0].DisplayAmount==amountA&&rows[1].DisplayAmount==20m,preview:true);
            Need((long)h.Get("_scopedEstimateVisit")!>=visit+2&&ReferenceEquals(published,grid.ItemsSource)&&ReferenceEquals(burst,h.Get("_scopedCellBurst"))&&h.Submitted.Length==1,
                "Expected observed actual return and only A accepted");
            var ownedReader=(CancellationTokenSource?)h.Get("_reloadCancellation")??throw new Exception("Returned A mandatory reader absent");
            var receipts=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
            Need(h.Get("_inputReadback") is not null&&receipts.Count==1&&receipts.Single().Value.Receipt.OperationId==first.Intent.OperationId,
                "Returned A exact receipt unavailable");
            if(negative)
            {
                var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                Need(negativeObserved&&!slot.OwnsPaint(token,true)&&history.Count==1&&
                    ReferenceEquals(history[0].Result.Receipt,receipts.Single().Value.Receipt)&&h.Submitted.Length==1,
                    "A receipt settled an obsolete paint, or its real own history was lost");
                Console.WriteLine($"PASS returned KP {returnedScalar} refused obsolete display yet retained A receipt/Undo and mandatory reader");
                return;
            }
            var aSettled=slot.OwnsPaint(token,true);
            Console.WriteLine($"KP_RETURN_A {returnedScalar} visit={visit}->{h.Get("_scopedEstimateVisit")} pending={slot.OwnsPaint(token,false)} settled={aSettled}");
            Need(Begin(0,firstField) is null&&!ownedReader.IsCancellationRequested,"Same target stole A reader");
            var successor=Begin(1,nextField)??throw new Exception("RED independent returned KP B waits for A reader");
            Need(ownedReader.IsCancellationRequested&&h.Submitted.Length==1,"B did not retire only A reader");
            h.FinishObsoleteRead(ownedReader);
            successor.Text=nextField=="qty"?"4":"12";ScopedEnterHarness.Enter(grid);
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"returned KP B submitted on ordinary FIFO");
            var desired=nextField=="qty"?4d:12d;
            Need(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==b.Id&&d.Target.Field==nextField&&d.Expected.Value is double before&&before==(nextField=="qty"?2d:10d)&&
                d.Desired.Value is double after&&after==desired),"B native original or literal mismatched");
            var amountB=nextField=="qty"?40m:24m;
            ScopedEnterHarness.Wait(()=>rows[0].DisplayAmount==amountA&&rows[1].DisplayAmount==amountB&&
                ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(amountA+amountB),"returned A+B exact provisional row/total before B ACK");
            h.FinishCrossTab(2,false,false);_=h.HoldConfirmedReadback();
            Need(receipts.Count==2&&h.Submitted.Length==2,"Returned A+B exact receipts/terminal reader lost");
            Console.WriteLine($"PASS ordinary returned KP {returnedScalar} B admission, native amounts, two receipts/Undo; A settled={aSettled}");
            Need(aSettled,"RED returned KP positive receipt did not settle A original display token");
            return;
        }
        CancellationTokenSource? read=null;
        if(holdRead)
        {
            h.AckNext();
            read=h.HoldConfirmedReadback();
        }
        // Trying a real but conflicting editor must leave the held native reader alone.
        if(Begin(0,"name") is not null || read?.IsCancellationRequested==true) throw new Exception("Identity overlap stole predecessor");
        if(holdRead && (Begin(1,"name") is not null || read!.IsCancellationRequested))
            throw new Exception("Contract membership conflict must not steal an active read");
        h.Set("_serverConflict",true);
        if(Begin(1,nextField) is not null || read?.IsCancellationRequested==true) throw new Exception("Conflicting page admits edit");
        h.Set("_serverConflict",false);
        h.Set("_estimate",original with {Locked=true});
        if(Begin(1,nextField) is not null || read?.IsCancellationRequested==true) throw new Exception("Signed page admits edit");
        h.Set("_estimate",original);
        var next=Begin(1,nextField)??throw new Exception("Independent КП "+nextField+" waits for "+(holdRead?"readback":"SQL"));
        if(read is not null) h.FinishObsoleteRead(read);
        if(discardDraft)
        {
            next.Text="незавершённое";
            h.DiscardGridDraftAndSwitch(grid,"SummaryModeTab","summary",()=>rows[0].DisplayAmount==30m && rows[1].DisplayAmount==20m,preview:true);
            return;
        }
        next.Text=nextField=="qty"?"4":nextField=="price"?"11":"Затвор";
        ScopedEnterHarness.Enter(grid);
        if(repeatAfterIndependent)
        {
            void Require(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
            bool HistoryDisabled()=>!undoButton.IsEnabled && !redoButton.IsEnabled;
            bool Footer(decimal amount)=>((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(amount);
            Require(!holdRead && nextField=="price" && repeatHistory is not null &&
                h.Submitted.Length==1 && rows[0].DisplayAmount==30m && rows[1].DisplayAmount==22m && HistoryDisabled(),
                "A/B must both display before A's held ACK; history is unavailable.");
            ScopedEnterHarness.Wait(()=>Footer(52m),"actual A/B footer before ACK");
            var repeated=Begin(0,"qty")??throw new InvalidOperationException("Independent B blocked a repeated A quantity.");
            Require(NumberText.Parse(repeated.Text)==3m,"Repeated A editor must show its own latest projected native value, not 2.");
            repeated.Text="4";ScopedEnterHarness.Enter(grid);
            ScopedEnterHarness.Wait(()=>rows[0].DisplayAmount==40m && rows[1].DisplayAmount==22m && Footer(62m),
                "A/B/A row and canonical footer before first ACK");
            Require(h.Submitted.Length==1 && HistoryDisabled(),"Repeated input waited for ACK or advertised unusable Undo.");
            void Target(int index,int id,string field,double before,double after)
            {
                var value=h.Submitted[index].Intent.Changes.Single(d=>d.Target.Field==field);
                Require(value.Target.Entity==SqlWriteEntity.Position && value.Target.Id==id &&
                    value.Expected.MatchesNative(before) && value.Desired.MatchesNative(after),
                    "Exact FIFO cell/native original at index "+index);
            }
            Target(0,a.Id,"qty",2,3);
            h.AckNext();
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"A acknowledged, independent B dispatched");
            Target(1,b.Id,"price",10,11);
            Require(HistoryDisabled(),"Own A ACK must not enable history over the active FIFO.");
            if(unknownB)
            {
                h.RejectNext(unknown:true);
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"uncertain B terminal collection");
                Require(h.Submitted.Length==2 && h.Get("_serverConflict") is true && HistoryDisabled() &&
                    !repeatHistory!.Any(step=>step.Command.Intent.OperationId==h.Submitted[1].Intent.OperationId),
                    "Unknown intervening B dispatched A2, retried or gained history.");
                return;
            }
            h.AckNext();
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"B acknowledged, own repeated A dispatched");
            Target(2,a.Id,"qty",3,4);
            Require(h.Submitted.Select(x=>x.Intent.OperationId).Distinct().Count()==3 && HistoryDisabled(),
                "Repeated A must be another owned FIFO operation.");
            h.AckNext();
            // The input-continuation hook deliberately requires one receipt
            // per current cell. A/B/A must retain three FIFO events but only
            // two terminal keys; do not make that required read supersedable.
            // Observe the actual collector fence before the ordinary read can
            // open even the fixture's nonexistent SQL transport.
            ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
            var ready=typeof(EstimateView).GetMethod("ScopedHistoryReady",BindingFlags.NonPublic|BindingFlags.Instance)!;
            Require(HistoryDisabled() && h.Get("_saveAwaitingReadback") is true &&
                ready.Invoke(h.Page,[true,false]) is false && ready.Invoke(h.Page,[false,false]) is false &&
                h.Get("_scopedCellReadbacks") is System.Collections.IDictionary proofs && proofs.Count==2 &&
                repeatHistory!.Count==4 && repeatHistory.Skip(1).Select(x=>x.Command.Intent.OperationId)
                    .SequenceEqual(h.Submitted.Select(x=>x.Intent.OperationId)),
                "All three own receipts retain ordered Undo, but only two native terminal cells and no history before publication.");
            h.CheckOpposingPairTailReadback();
            foreach(var step in repeatHistory!.Skip(1))
            {
                var cmd=(SqlPurchasePriceKeyCommand)step.Command.Adapter;
                Require(cmd.CreateInverse(h.Session,step.Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
                    step.Result.Receipt!.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before))),
                    "Every own receipt retains its separate exact inverse.");
            }
            Require(h.Submitted.Length==3 && HistoryDisabled(),"Mandatory readback fence must not replay or auto-dispatch history.");
            Console.WriteLine("PASS KP direct A/B/A: three actual editors and local sums before held ACK; complete FIFO and separate inverses; history remains disabled at mandatory readback fence (synthetic transport).");
            return;
        }
        if(!holdRead)
        {
            if(h.Submitted.Length!=1 || rows[1].DisplayAmount!=22m)
                throw new Exception("Second input did not paint before first SQL completed");
            h.AckNext();
        }
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered durable admission of actual next editor");
        if(!h.Submitted[1].Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==b.Id && c.Target.Field==nextField))
            throw new Exception("Second editor wrote a different cell");
        if(unknownB)
        {
            h.RejectNext(unknown:true);
            ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"uncertain terminal collection");
            if(h.Submitted.Length!=2 || h.Get("_serverConflict") is not true) throw new Exception("Unknown result retried or accepted");
        }
        else
        {
            h.AckNext();
            var terminalRead=h.HoldConfirmedReadback();
            if(h.Get("_scopedCellReadbacks") is not System.Collections.IDictionary proofs || proofs.Count!=2 ||
                h.Get("_saveAwaitingReadback") is not true || h.Submitted[0].Intent.OperationId==h.Submitted[1].Intent.OperationId)
                throw new Exception("Second edit lost either independent receipt or required reconciliation");
            if(expiryPending)
            {
                var burst=h.Get("_scopedCellBurst");var observed=h.Get("_scopedFeedCursor");
                Expire(h.Cursor,Current(),h.Cursor.Version+1);
                if(!timer.IsEnabled || terminalRead.IsCancellationRequested || !ReferenceEquals(burst,h.Get("_scopedCellBurst")) ||
                    !ReferenceEquals(observed,h.Get("_scopedFeedCursor")) || proofs.Count!=2 || h.Submitted.Length!=2)
                    throw new Exception("History expiry stole the active own-receipt read or repeated SQL");
                timer.Stop();
            }
        }
    }
}
