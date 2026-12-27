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
