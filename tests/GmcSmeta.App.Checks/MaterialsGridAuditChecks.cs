using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.App.Checks;

/// <summary>GRID-19: the real materials tab without SQL. Long money/quantity
/// values at 1366/1920 DIP; a cell may only clip when the table has no free
/// width and can scroll horizontally instead.</summary>
internal static class MaterialsGridAuditChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run(string output)
    {
        Directory.CreateDirectory(output);
        var profile = Path.Combine(output, "profile");
        if (Directory.Exists(profile)) Directory.Delete(profile, true);
        TableColumnMenu.TestProfileDirectory = profile;
        var panel = new EstimateMaterialsPanel();
        var window = new Window
        {
            Width = 1366,
            Height = 768,
            ShowInTaskbar = false,
            WindowState = WindowState.Normal,
            Content = panel,
        };
        var grid = (DataGrid)panel.FindName("MaterialsGrid");
        grid.ItemsSource = Rows();
        var result = new Dictionary<string, object>();
        try
        {
            window.Show();
            var states = new List<object>();
            foreach (var width in new[] { 1366d, 1920d })
            {
                window.Width = width;
                window.Height = width == 1366 ? 768 : 1080;
                Pump(window);
                var state = Audit(window, grid, width);
                states.Add(state);
                PairedDumpWriter.Capture(panel, Path.Combine(output, $"materials-{width:0}.png"));
                PairedDumpWriter.Capture(panel, Path.Combine(output, $"materials-{width:0}-144.png"), 144);
            }
            result["states"] = states;
            PairedDumpWriter.Write(output, "materials-grid-audit.json", result);
            foreach (var raw in states)
            {
                var state = (Dictionary<string, object>)raw;
                Require((int)state["clippedWithRoom"]! == 0,
                    $"GRID-19: {state["clippedWithRoom"]} clipped cells with free width at {(double)state["width"]:0} DIP.");
                Require((double)state["bottomGap"]! >= -0.5,
                    $"STATUS-05: table bottom is below the panel at {(double)state["width"]:0} DIP: " +
                    $"grid={(double)state["gridBottom"]:0.##}, panel={(double)state["panelBottom"]:0.##}.");
            }
            CheckStableScrollFrame(window,grid,profile);
            if(Environment.GetEnvironmentVariable("GMC_MATERIALS_STAR_PIXEL_PROBE")=="1") CheckStarPixelExperiment(output);
            Console.WriteLine("PASS GRID-19/STATUS-05 materials: long values measured at 1366/1920 DIP, no clipping while width is available, table bottom stays inside the panel.");
        }
        finally
        {
            window.Close();
            TableColumnMenu.TestProfileDirectory = null;
        }
    }

    private static void CheckStableScrollFrame(Window window,DataGrid grid,string profile)
    {
        const string longMoney="123 456 789 012 345 678 901,23";
        EstimateView.MaterialsRow Row(int i,bool widePrice=false,bool wideCost=false)=>new()
        {
            PositionId=i,Num=i.ToString(),Name="P"+i,Unit="pc",QtyText="1",
            PriceText=widePrice?longMoney:"1,00",AmountText="1,00",CostText=wideCost?longMoney:"1,00",
            CostSumText="1,00",MarginText="0,00",MarkupText="0",FactText="1,00"
        };
        var rows=Enumerable.Range(1,2500).Select(i=>Row(i,widePrice:i==2500)).ToArray();
        var price=grid.Columns.Single(c=>TableColumnMenu.GetFitDisplayPath(c)=="PriceText");
        var cost=grid.Columns.Single(c=>TableColumnMenu.GetFitDisplayPath(c)=="CostText");
        int fits=0,loads=0;
        using var phase=GridEditInteraction.ObserveInputPhases(grid,(name,_)=>
        {if(name=="document_viewport_fit")fits++;});
        grid.LoadingRow+=(_,_)=>loads++;
        grid.ItemsSource=rows;
        grid.ScrollIntoView(rows[0],price);
        Pump(window);
        Require(fits>0&&GridViewportOffsets.VisibleItems(grid).Contains(rows[0])&&
            GridViewportOffsets.RealizedRows(grid).Count()<100,"Materials first fit must be a bounded realized frame");
        CheckAutoFlex(window,grid,profile,rows,price);
        var frame=grid.Columns.Where(c=>c.Visibility==Visibility.Visible).Select(c=>(c,c.Width,c.ActualWidth,c.MinWidth)).ToArray();
        var costBefore=cost.Width.Value;
        fits=loads=0;
        foreach(var target in new[]{rows[449],rows[1299],rows[^1]})
        {
            grid.ScrollIntoView(target,price);Pump(window);
            Require(GridViewportOffsets.VisibleItems(grid).Contains(target),"Materials scroll failed to realize exact target");
            Require(frame.All(p=>p.c.Width==p.Width&&Math.Abs(p.c.ActualWidth-p.ActualWidth)<.1&&Math.Abs(p.c.MinWidth-p.MinWidth)<.1),
                "Materials ordinary scroll must keep every visible column width and minimum stationary");
        }
        Require(loads>0&&fits==0,"Realized Materials rows must recycle without a scalar width fit");
        var last=grid.ItemContainerGenerator.ContainerFromItem(rows[^1]) as DataGridRow;
        var cell=last is null?null:Descendants<DataGridCell>(last).SingleOrDefault(c=>ReferenceEquals(c.Column,price));
        var text=cell is null?null:Descendants<TextBlock>(cell).SingleOrDefault(t=>t.Text==longMoney);
        Require(text is {TextWrapping:TextWrapping.Wrap,TextTrimming:TextTrimming.None,IsVisible:true}&&
            text.ActualHeight>1.5*text.FontSize&&double.IsNaN(grid.RowHeight),
            "An unusually long later price must display as multiple complete lines without changing column widths");
        // Real named header gripper, not a manually injected test preference.
        var header=Descendants<DataGridColumnHeader>(grid).Single(h=>ReferenceEquals(h.Column,price));
        header.ApplyTemplate();
        var thumb=Descendants<Thumb>(header).Single(t=>t.Name=="PART_RightHeaderGripper");
        var widthBefore=price.ActualWidth;
        thumb.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
        thumb.RaiseEvent(new DragDeltaEventArgs(32,0){RoutedEvent=Thumb.DragDeltaEvent});
        window.UpdateLayout();
        thumb.RaiseEvent(new DragCompletedEventArgs(32,0,false){RoutedEvent=Thumb.DragCompletedEvent});
        Pump(window);
        var manual=price.Width.Value;
        Require(price.Width.IsAbsolute&&price.ActualWidth>widthBefore+2,"Materials actual resize must change the named price column");
        using(var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(profile,"estimate-materials.json"))))
            Require(json.RootElement.GetProperty("Widths").EnumerateObject().Any(p=>Math.Abs(p.Value.GetDouble()-manual)<.1),
                "Named manual price width must be persisted");
        fits=0;
        grid.ScrollIntoView(rows[699],price);Pump(window);
        Require(GridViewportOffsets.VisibleItems(grid).Contains(rows[699])&&fits==0&&Math.Abs(price.Width.Value-manual)<.1,
            "Named manual width must survive ordinary scroll without another fit");
        // A genuine new source must invalidate the retained first frame; the
        // unpinned cost fits its new value, the pinned price remains manual.
        var replacement=new[]{Row(3001,wideCost:true)};
        grid.ItemsSource=replacement;grid.ScrollIntoView(replacement[0],price);Pump(window);
        Require(fits>0&&GridViewportOffsets.VisibleItems(grid).Contains(replacement[0])&&cost.Width.Value>costBefore+2&&
            Math.Abs(price.Width.Value-manual)<.1,"Source replacement must refit the automatic cost but preserve the saved price width");
        Console.WriteLine("PASS MATERIALS_STABLE_SCROLL rows=2500 scrolls=3 realized=true fits=0 width_and_minimum_stationary=true long_value_wrapped=true manual_resize=true new_source_refit=true no_sql=true");
    }

    private static void CheckAutoFlex(Window window,DataGrid grid,string profile,EstimateView.MaterialsRow[] rows,DataGridColumn price)
    {
        var name=grid.Columns.Single(c=>c.ClipboardContentBinding is System.Windows.Data.Binding {Path.Path:"Name"});
        var viewer=GridViewportOffsets.FindScrollViewer(grid)??throw new InvalidOperationException("Materials flex viewer absent.");
        var beforeWidth=window.Width;
        var path=Path.Combine(profile,"estimate-materials.json");
        var nameId=TableColumnMenu.Title(name)+"#0";
        Dictionary<string,double> SavedWidths()
        {
            if(!File.Exists(path))return new();
            using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            return json.RootElement.GetProperty("Widths").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetDouble());
        }
        void AutoGeometry()
        {
            var others=grid.Columns.Where(c=>!ReferenceEquals(c,name)&&c.Visibility==Visibility.Visible).ToArray();
            var fixedWidth=others.Sum(c=>c.ActualWidth);
            var expected=Math.Clamp(viewer.ViewportWidth-fixedWidth,name.MinWidth,name.MaxWidth);
            Require(name.Width.IsAbsolute&&others.All(c=>c.Width.IsAbsolute)&&Math.Abs(name.ActualWidth-expected)<1.5&&
                Math.Abs(name.Width.Value-name.ActualWidth)<1.1&&!SavedWidths().ContainsKey(nameId),
                $"Materials auto name no longer matches the real viewport: name={name.ActualWidth}, expected={expected}, fixed={fixedWidth}, viewport={viewer.ViewportWidth}.");
        }
        MenuItem[] Menu()
        {
            var outer=new ContextMenu();TableColumnMenu.AppendDynamicMenu(grid,outer);
            return outer.Items.OfType<MenuItem>().Single().Items.OfType<MenuItem>().ToArray();
        }
        void Visible(DataGridColumn column,bool visible)
        {
            var item=Menu().Single(m=>m.IsCheckable&&Equals(m.Header,TableColumnMenu.Title(column)));
            item.IsChecked=visible;item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Pump(window);
            Require((column.Visibility==Visibility.Visible)==visible,"Materials visibility command did not apply.");
        }
        AutoGeometry();
        var wideName=name.ActualWidth;
        Require(wideName>name.MinWidth+50,"Wide Materials viewport must fill spare width with the automatic name.");
        Visible(price,false);AutoGeometry();
        Require(name.ActualWidth>wideName+2,"Hiding a fixed column must expand the automatic name.");
        Visible(price,true);AutoGeometry();
        Require(Math.Abs(name.ActualWidth-wideName)<1.5,"Showing the fixed column must restore the automatic name frame.");
        window.Width=780;Pump(window);AutoGeometry();
        Require(Math.Abs(name.ActualWidth-name.MinWidth)<1.1&&viewer.ScrollableWidth>100&&
            viewer.ComputedHorizontalScrollBarVisibility==Visibility.Visible,"Narrow Materials viewport must expose real overflow without squeezing the name below its minimum.");
        viewer.ScrollToHorizontalOffset(0);grid.ScrollIntoView(rows[449],price);Pump(window);
        var row=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rows[449]);
        int visible=grid.Columns.Count(c=>c.Visibility==Visibility.Visible);
        int realized=Descendants<DataGridCell>(row).Count();
        Require(GridViewportOffsets.VisibleItems(grid).Contains(rows[449])&&ScopedEnterHarness.VisibleCell(grid,rows[449],price) is {}&&
            grid.EnableColumnVirtualization&&realized>0&&realized<visible,"Automatic pixel name must retain actual target visibility and virtualize some horizontal cells.");
        AutoGeometry();
        // Real named manual preference survives viewport changes and reset
        // returns to automatic filling, without persisting an automatic width.
        var header=Descendants<DataGridColumnHeader>(grid).Single(h=>ReferenceEquals(h.Column,name));header.ApplyTemplate();
        var thumb=Descendants<Thumb>(header).Single(t=>t.Name=="PART_RightHeaderGripper");
        thumb.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
        thumb.RaiseEvent(new DragDeltaEventArgs(40,0){RoutedEvent=Thumb.DragDeltaEvent});window.UpdateLayout();
        thumb.RaiseEvent(new DragCompletedEventArgs(40,0,false){RoutedEvent=Thumb.DragCompletedEvent});Pump(window);
        var manual=name.ActualWidth;
        Require(manual>name.MinWidth+2&&SavedWidths().TryGetValue(nameId,out var stored)&&Math.Abs(stored-manual)<1,
            "Materials named header resize did not persist its exact manual target.");
        window.Width=beforeWidth;Pump(window);
        Require(Math.Abs(name.ActualWidth-manual)<1&&Math.Abs(SavedWidths()[nameId]-manual)<1,
            "Materials manual name must not be overwritten by viewport resizing.");
        var reset=Menu().Single(m=>Equals(m.Header,"Вернуть ширину столбцов по умолчанию"));
        reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Pump(window);AutoGeometry();
        Require(Math.Abs(name.ActualWidth-wideName)<1.5&&SavedWidths().Count==0,"Reset must restore automatic viewport fill without a manual width entry.");
        grid.ScrollIntoView(rows[0],price);Pump(window);
        Console.WriteLine($"PASS MATERIALS_AUTO_FLEX wide_fill=true narrow_overflow=true actual_cells={realized}/{visible} named_manual=true reset=true visibility=true no_sql=true");
    }

    private sealed record StarPixelSample(bool Pixel,int Run,int Target,double NativeMs,double ExplicitLayoutMs,
        int RealizedRows,int RealizedCells,int HorizontallyOffscreenCells,double TargetHeight);

    // Controlled actual WPF experiment, not a product mode or acceptance
    // shortcut. The original Materials checks run regardless of this probe.
    private static void CheckStarPixelExperiment(string output)
    {
        var previous=TableColumnMenu.TestProfileDirectory;
        TableColumnMenu.TestProfileDirectory=Path.Combine(output,"star-pixel-profile-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TableColumnMenu.TestProfileDirectory);
        var panel=new EstimateMaterialsPanel();
        var grid=(DataGrid)panel.FindName("MaterialsGrid");
        // Separate private baseline profile keeps the declared XAML Star. The real
        // Materials opt-in is verified above; this mode only isolates WPF star vs pixel.
        TableColumnMenu.SetKey(grid,"materials-star-pixel-diagnostic");
        var window=new Window { Width=780,Height=760,Content=panel,ShowActivated=false,ShowInTaskbar=false,
            Left=20,Top=20,WindowStartupLocation=WindowStartupLocation.Manual };
        const string wideMoney="123 456 789 012 345 678 901,23";
        var rows=Enumerable.Range(1,2500).Select(i=>new EstimateView.MaterialsRow
        {
            PositionId=i,Num=i.ToString(),Name=i%11==0?new string('W',100):"Material "+i,Unit="pc",
            QtyText="1",PriceText=i==2500?wideMoney:"12 345,67",AmountText="12 345,67",CostText="9 876,54",
            CostSumText="9 876,54",MarginText="2 469,13",MarkupText="25",FactText="9 876,54",Supplier="Supplier",NoteText="note"
        }).ToArray();
        grid.ItemsSource=rows;
        try
        {
            window.Show();Pump(window);
            var name=grid.Columns.Single(c=>c.Width.IsStar);
            var price=grid.Columns.Single(c=>TableColumnMenu.GetFitDisplayPath(c)=="PriceText");
            var viewer=GridViewportOffsets.FindScrollViewer(grid)??throw new InvalidOperationException("Star/pixel viewer absent.");
            var viewport=GridViewportOffsets.FindViewport(viewer)??throw new InvalidOperationException("Star/pixel viewport absent.");
            var starWidth=name.Width;
            var starPixels=name.ActualWidth;
            var starViewport=viewer.ViewportWidth;
            var starExtent=viewer.ExtentWidth;
            var initialWidths=grid.Columns.Where(c=>c.Visibility==Visibility.Visible).ToDictionary(c=>c,c=>c.ActualWidth);
            Console.WriteLine(FormattableString.Invariant(
                $"MATERIALS_STAR_PIXEL_PREFLIGHT window={window.ActualWidth:F2} panel={panel.ActualWidth:F2} grid={grid.ActualWidth:F2} viewport={starViewport:F2} viewport_actual={viewport.ActualWidth:F2} extent={starExtent:F2} scrollable={viewer.ScrollableWidth:F2} hbar={viewer.ComputedHorizontalScrollBarVisibility} name={starPixels:F2}/{starWidth.UnitType} column_virtualization={grid.EnableColumnVirtualization} row_virtualization={grid.EnableRowVirtualization} visible_columns={initialWidths.Count} widths={string.Join(",",initialWidths.Select(p=>p.Key.Header+":"+p.Value.ToString("F2",System.Globalization.CultureInfo.InvariantCulture)))}"));
            Require(starWidth.IsStar&&starPixels>0&&starExtent>starViewport+100&&grid.EnableColumnVirtualization&&grid.EnableRowVirtualization,
                "Experiment requires genuine horizontal overflow with the current star and virtualization enabled.");
            // Clamp the other columns to the exact measured frame in BOTH
            // private diagnostic modes. Do not involve profile saves, visibility,
            // scroll events or automatic fits between the measured gestures.
            foreach(var pair in initialWidths.Where(p=>!ReferenceEquals(p.Key,name)))
            {
                pair.Key.MinWidth=pair.Value;
                pair.Key.MaxWidth=pair.Value;
                pair.Key.Width=new DataGridLength(pair.Value);
            }
            Pump(window);
            void Geometry(bool pixels,string stage)
            {
                var differences=initialWidths.Where(p=>p.Key.Visibility!=Visibility.Visible||Math.Abs(p.Key.ActualWidth-p.Value)>=1).ToArray();
                var sameSource=ReferenceEquals(grid.ItemsSource,rows);
                var sameViewer=ReferenceEquals(viewer,GridViewportOffsets.FindScrollViewer(grid));
                var sameViewport=ReferenceEquals(viewport,GridViewportOffsets.FindViewport(viewer));
                var sameGeometry=Math.Abs(viewer.ViewportWidth-starViewport)<1&&Math.Abs(viewer.ExtentWidth-starExtent)<1;
                var valid=sameSource&&sameViewer&&sameViewport&&name.Width.IsStar!=pixels&&sameGeometry&&differences.Length==0&&
                    grid.EnableColumnVirtualization&&grid.EnableRowVirtualization;
                if(!valid)Console.WriteLine(FormattableString.Invariant(
                    $"MATERIALS_STAR_PIXEL_GEOMETRY_REFUSED mode={(pixels?"pixel":"star")} stage={stage} source={sameSource} viewer={sameViewer} viewport_object={sameViewport} viewport={viewer.ViewportWidth:F2}/{starViewport:F2} viewport_actual={viewport.ActualWidth:F2} extent={viewer.ExtentWidth:F2}/{starExtent:F2} offset={viewer.HorizontalOffset:F2} name={name.ActualWidth:F2}/{starPixels:F2}/{name.Width.UnitType} column_virtualization={grid.EnableColumnVirtualization} row_virtualization={grid.EnableRowVirtualization} different_columns={string.Join(";",differences.Select(p=>FormattableString.Invariant($"{p.Key.Header}:{p.Key.ActualWidth:F2}/{p.Value:F2}/{p.Key.Width.Value:F2}/{p.Key.Width.UnitType}/{p.Key.MinWidth:F2}/{p.Key.MaxWidth:F2}/{p.Key.Visibility}")))}"));
                Require(valid,"Star/pixel experiment changed the source, viewport, extent, column geometry or virtualization.");
            }
            Geometry(false,"pin-baseline");
            var targets=new[]{449,1299,2199,799,2499,124,1799,599,1449,2299,399,1949};
            var samples=new List<StarPixelSample>();
            var heights=new Dictionary<int,double>();
            void Reset()
            {
                viewer.ScrollToHorizontalOffset(0);grid.ScrollIntoView(rows[0],price);Pump(window);
                Require(GridViewportOffsets.VisibleItems(grid).Contains(rows[0])&&Math.Abs(viewer.HorizontalOffset)<1,
                    "Star/pixel initial viewport not identical.");
            }
            void Run(bool pixel,int run)
            {
                name.Width=pixel?new DataGridLength(starPixels):starWidth;
                Pump(window);Geometry(pixel,$"run{run}-switch");
                // Same warm-up and initial target for both modes. No extra
                // gesture or artificial wait inside the measured sequence.
                Reset();grid.ScrollIntoView(rows[1200],price);grid.UpdateLayout();Reset();Geometry(pixel,$"run{run}-warmup");
                foreach(var index in targets)
                {
                    var target=rows[index];
                    Require(!GridViewportOffsets.VisibleItems(grid).Contains(target),"Star/pixel target was already visible.");
                    long started=System.Diagnostics.Stopwatch.GetTimestamp();
                    grid.ScrollIntoView(target,price);
                    double nativeMs=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    started=System.Diagnostics.Stopwatch.GetTimestamp();
                    grid.UpdateLayout();
                    double explicitMs=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    Geometry(pixel,$"run{run}-target{index+1}");
                    Require(GridViewportOffsets.VisibleItems(grid).Contains(target)&&ScopedEnterHarness.VisibleCell(grid,target,price) is {}&&
                        Math.Abs(viewer.HorizontalOffset)<1,"Star/pixel exact target cell is not really visible.");
                    var targetRow=(DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(target);
                    Require(ReferenceEquals(targetRow.Item,target)&&targetRow.IsMeasureValid&&targetRow.IsArrangeValid,
                        "Star/pixel target row is not actually realized and arranged.");
                    if(heights.TryGetValue(index,out var height))Require(Math.Abs(height-targetRow.ActualHeight)<1,
                        "Star/pixel changed the target row height.");
                    else heights.Add(index,targetRow.ActualHeight);
                    if(index==2499)
                    {
                        var text=Descendants<TextBlock>(ScopedEnterHarness.VisibleCell(grid,target,price)!).Single(t=>t.Text==wideMoney);
                        Require(text.TextWrapping==TextWrapping.Wrap&&text.TextTrimming==TextTrimming.None&&text.ActualHeight>1.5*text.FontSize,
                            "Star/pixel lost full multiline money display.");
                    }
                    var realized=GridViewportOffsets.RealizedRows(grid).ToArray();
                    var cells=realized.SelectMany(Descendants<DataGridCell>).ToArray();
                    int offscreen=cells.Count(cell=>
                    {
                        if(cell.ActualWidth<=0||!viewport.IsAncestorOf(cell))return false;
                        var x=cell.TranslatePoint(new Point(),viewport).X;
                        return x+cell.ActualWidth<=0||x>=viewport.ActualWidth;
                    });
                    Require(realized.Length>0&&realized.Length<100&&cells.Length>0,"Star/pixel lost bounded row realization.");
                    samples.Add(new(pixel,run,index+1,nativeMs,explicitMs,realized.Length,cells.Length,offscreen,targetRow.ActualHeight));
                }
            }
            // Counterbalance cold/hot layout order using the very same mounted
            // grid, collection, columns, viewport and target sequence.
            Run(false,1);Run(true,2);Run(true,3);Run(false,4);
            foreach(var p in samples)Console.WriteLine(FormattableString.Invariant(
                $"MATERIALS_STAR_PIXEL_SAMPLE mode={(p.Pixel?"pixel":"star")} run={p.Run} target={p.Target} native_ms={p.NativeMs:F2} explicit_layout_ms={p.ExplicitLayoutMs:F2} rows={p.RealizedRows} cells={p.RealizedCells} horizontal_offscreen_cells={p.HorizontallyOffscreenCells} target_height={p.TargetHeight:F2}"));
            double Percentile(IEnumerable<double> values,double quantile)
            {var sorted=values.Order().ToArray();return sorted[Math.Clamp((int)Math.Ceiling(quantile*sorted.Length)-1,0,sorted.Length-1)];}
            var star=samples.Where(p=>!p.Pixel).ToArray();var pixel=samples.Where(p=>p.Pixel).ToArray();
            var starCells=Percentile(star.Select(p=>(double)p.RealizedCells),.5);var pixelCells=Percentile(pixel.Select(p=>(double)p.RealizedCells),.5);
            var starMedian=Percentile(star.Select(p=>p.NativeMs),.5);var pixelMedian=Percentile(pixel.Select(p=>p.NativeMs),.5);
            Console.WriteLine(FormattableString.Invariant(
                $"MATERIALS_STAR_PIXEL_TERMINAL geometry_exact=true targets_visible={samples.Count} viewport={starViewport:F2} extent={starExtent:F2} auto_name_pixels={starPixels:F2} star_cells_median={starCells:F0} pixel_cells_median={pixelCells:F0} star_offscreen_median={Percentile(star.Select(p=>(double)p.HorizontallyOffscreenCells),.5):F0} pixel_offscreen_median={Percentile(pixel.Select(p=>(double)p.HorizontallyOffscreenCells),.5):F0} star_native_p50={starMedian:F2} pixel_native_p50={pixelMedian:F2} star_native_p95={Percentile(star.Select(p=>p.NativeMs),.95):F2} pixel_native_p95={Percentile(pixel.Select(p=>p.NativeMs),.95):F2} fewer_cells={pixelCells<starCells} median_improved={pixelMedian<starMedian} no_sql=true"));
        }
        finally {window.Close();TableColumnMenu.TestProfileDirectory=previous;}
    }

    private static void Pump(Window window)
    {
        for (var pass = 0; pass < 30; pass++)
        {
            grid_Dispatcher(window);
            window.UpdateLayout();
        }
        static void grid_Dispatcher(Window window) =>
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static Dictionary<string, object> Audit(Window window, DataGrid grid, double width)
    {
        var viewer = Descendants<ScrollViewer>(grid).FirstOrDefault();
        var spare = viewer is null || viewer.ExtentWidth <= viewer.ViewportWidth + 1;
        var rows = Descendants<DataGridRow>(grid).Where(r => r.IsVisible).ToList();
        var texts = rows.SelectMany(r => Descendants<TextBlock>(r))
            .Concat(Descendants<DataGridColumnHeader>(grid).SelectMany(h => Descendants<TextBlock>(h)))
            .Where(t => t.IsVisible && t.Text.Trim().Length > 0).ToList();
        var clipped = new List<string>();
        foreach (var text in texts)
        {
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var need = text.DesiredSize.Width - text.Margin.Left - text.Margin.Right;
            window.UpdateLayout();
            if (need > text.ActualWidth + 1 && text.TextTrimming != TextTrimming.None)
            {
                var cell = Ancestors<DataGridCell>(text).FirstOrDefault();
                // Prose columns (name, supplier, notes) intentionally ellipsize;
                // only scalar display-fit columns are in GRID-19 scope.
                if (cell?.Column is { } column && DocumentColumnFit.IsScalarDisplayColumn(column))
                    clipped.Add($"{column.Header ?? "?"} | {text.Text} | cell {cell.ActualWidth:0.#} | text {text.ActualWidth:0.#} < {need:0.#}");
            }
        }
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).Select(c =>
            new Dictionary<string, object>
            {
                ["header"] = c.Header?.ToString() ?? "",
                ["width"] = c.Width.IsAbsolute ? c.Width.Value : -1,
                ["actual"] = c.ActualWidth,
            }).ToList();
        var panel = (FrameworkElement)window.Content;
        var gridBottom = grid.TranslatePoint(new Point(0, grid.ActualHeight), panel).Y;
        var panelBottom = panel.ActualHeight;
        return new Dictionary<string, object>
        {
            ["width"] = width,
            ["spareWidth"] = spare,
            ["viewportWidth"] = viewer?.ViewportWidth ?? -1,
            ["extentWidth"] = viewer?.ExtentWidth ?? -1,
            ["clipped"] = clipped.Count,
            ["clippedWithRoom"] = spare ? clipped.Count : 0,
            ["clippedSamples"] = clipped.Take(20).ToList(),
            ["columns"] = columns,
            ["gridWidth"] = grid.ActualWidth,
            ["gridBottom"] = gridBottom,
            ["panelBottom"] = panelBottom,
            ["bottomGap"] = panelBottom - gridBottom,
            ["rows"] = rows.Count,
        };
    }

    private static IReadOnlyList<EstimateView.MaterialsRow> Rows() => new[]
    {
        new EstimateView.MaterialsRow
        {
            Num = "1", Name = "Труба стальная Ду100 с изоляцией и покрытием усиленного типа", Unit = "м",
            QtyText = "1 250,125", PriceText = "12 345 678,90", AmountText = "1 480 353,12",
            CostText = "9 876 543,21", CostSumText = "1 234 567,89", MarkupText = "44,5",
            MarginText = "617 365,75", FactText = "9 800 000,00", Supplier = "ООО Поставщик с длинным названием",
            NoteText = "Длинная пометка для проверки обрезания в таблице материалов",
        },
        new EstimateView.MaterialsRow
        {
            Num = "2", Name = "Кабель силовой медный", Unit = "м",
            QtyText = "9 999,99", PriceText = "123 456 789,00", AmountText = "1 234 567 890,12",
            CostText = "98 765 432,10", CostSumText = "987 654 321,09", MarkupText = "125",
            MarginText = "246 913 569,03", FactText = "98 000 000,00", Supplier = "Завод",
            NoteText = "Пометка",
        },
    };

    private static IEnumerable<T> Ancestors<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T match) yield return match;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
